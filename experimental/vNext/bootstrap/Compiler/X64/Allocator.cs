namespace Puck.Compiler.X64;

/// <summary>
/// Where a virtual register lives for its whole life: a register, or an 8-byte slot of the frame. A packed vector takes
/// two or four, and the number is the lowest one's in memory, so it is the last.
/// </summary>
public readonly record struct Home(bool InRegister, int Number);

/// <summary>
/// Linear-scan register allocation (Poletto and Sarkar, TOPLAS 1999) over live ranges that have holes (Wimmer and Franz, <i>Linear Scan
/// Register Allocation on SSA Form</i>, CGO 2010), without splitting: a register lives in one place all its life. First the registers a
/// move joins become one where they are never alive together, the most often run move first (the coalescing of Chaitin, 1982, on ranges),
/// so what a loop carries, its next value and what it leaves are one register and no move. One that lives across a call takes only a
/// register calls preserve. When none is free, what is used least for its length goes to the frame, where the emitter reaches it through
/// x86's memory operands and the scratch registers nothing is given (rax, r10, r11; xmm14 and xmm15). rdx is given where no operation
/// in the range takes it (<see cref="Emitter.TakesRdx"/>), as the fixed ranges of that paper's section 4 are.
/// </summary>
public static class Allocator {
    static readonly Gpr[] Volatile = [Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.Rdx];
    /// <summary>The registers a call preserves (spec/abi.md §1), but rbp, which is the frame's.</summary>
    static readonly Gpr[] Preserved = [Gpr.Rbx, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];
    const int FloatRegisters = 14;
    /// <summary>Longer functions are not asked whether another order suits them better: it takes a second allocation.</summary>
    const int Reordered = 8192;

    /// <summary>
    /// When a register, or several that became one, holds a value: ranges in order, each from a time to the one before another. The
    /// operation n reads at 2n and writes at 2n + 1, so a result may take the register of an operand that ends there.
    /// </summary>
    sealed class Interval(int register) {
        public int Register { get; } = register;
        public List<(int From, int To)> Ranges { get; private set; } = [];
        public int Start => Ranges[0].From;
        public int End => Ranges[^1].To;
        public double Uses { get; set; }
        public bool CrossesCall { get; set; }
        /// <summary>Registers it would save a move by taking: an argument's place, or the one it is copied from.</summary>
        public List<int> Hints { get; } = [];
        public List<int> Copies { get; } = [];
        public double Weight => Uses / (End - Start);

        /// <summary>Adds a range before all the others, or that runs into the first. Until <see cref="Finish"/> they are last first.</summary>
        public void Open(int from, int to) {
            if (Ranges.Count > 0 && Ranges[^1].From <= to) {
                Ranges[^1] = (Math.Min(from, Ranges[^1].From), Math.Max(to, Ranges[^1].To));
            } else {
                Ranges.Add((from, to));
            }
        }

        /// <summary>The first range begins here, where its value is made; a value nothing reads still needs its place.</summary>
        public void Begin(int at) {
            if (Ranges.Count > 0 && Ranges[^1].From <= at && at < Ranges[^1].To) {
                Ranges[^1] = (at, Ranges[^1].To);
            } else {
                Ranges.Add((at, at + 1));
            }
        }

        public void Finish() => Ranges.Reverse();

        public bool Covers(int from, int to) => Ranges.Exists(r => r.From <= from && r.To >= to);

        public bool Meets(Interval other) {
            for (var (i, j) = (0, 0); i < Ranges.Count && j < other.Ranges.Count;) {
                var (a, b) = (Ranges[i], other.Ranges[j]);
                if (a.To <= b.From) {
                    i++;
                } else if (b.To <= a.From) {
                    j++;
                } else {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Takes in one that is never alive with it.</summary>
        public void Join(Interval other) {
            var all = new List<(int From, int To)>();
            foreach (var r in Ranges.Concat(other.Ranges).OrderBy(r => r.From)) {
                if (all.Count > 0 && all[^1].To == r.From) {
                    all[^1] = (all[^1].From, r.To);
                } else {
                    all.Add(r);
                }
            }
            Ranges = all;
            Uses += other.Uses;
            CrossesCall |= other.CrossesCall;
            Hints.AddRange(other.Hints);
            Copies.AddRange(other.Copies);
        }
    }

    /// <summary>Where everything lives, and how often a run reaches what lies in the frame.</summary>
    public sealed record Result(Home[] Homes, int Slots, Gpr[] Saved, double Reached);

    /// <summary>Gives each register its place. Where there are too few the operations go into another order (<see cref="Order"/>), if
    /// at most half as many reaches into the frame are left: the last lane then begins later, and measured on Zen 2 a smaller gain does not make up for that.</summary>
    public static Result Allocate(MachineFunction f) {
        var made = Allocated(f);
        if (made.Slots == 0 || f.Operations.Count > Reordered || Order.Run(f) is not { } order) {
            return made;
        }
        var first = f.Operations.ToArray();
        Become(order);
        var other = Allocated(f);
        if (2 * other.Reached <= made.Reached) {
            return other;
        }
        Become(first);
        return made;

        void Become(IEnumerable<Operation> operations) {
            f.Operations.Clear();
            f.Operations.AddRange(operations);
        }
    }

    static Result Allocated(MachineFunction f) {
        var (intervals, moves) = Intervals(f);
        var one = Joined(f, intervals, moves);
        var homes = new Home[f.IsFloat.Count];
        var slots = 0;
        var saved = new SortedSet<Gpr>();
        // A SHA round reads xmm0 whatever its operands are, so a function that packs leaves it to the emitter.
        var floats = f.Slots.Exists(s => s > 1) ? Enumerable.Range(1, FloatRegisters - 1).ToArray() : [.. Enumerable.Range(0, FloatRegisters)];
        // What the operations hold of rdx for themselves is worth more than any value.
        var taken = new Interval(-1) { Uses = double.PositiveInfinity };
        for (var i = f.Operations.Count - 1; i >= 0; i--) {
            if (Emitter.TakesRdx(f.Operations[i])) {
                taken.Open(2 * i, 2 * i + 2);
            }
        }
        taken.Finish();
        int[] preserved = [.. Preserved.Select(r => (int)r)], all = [.. Volatile.Select(r => (int)r), .. preserved];
        Home Spilled(int register) => new(false, (slots += f.Slots[register]) - 1);
        foreach (var isFloat in new[] { false, true }) {
            // What each register holds now or will hold again, after a hole.
            var held = new List<Interval>[16];
            foreach (var r in isFloat ? floats : all) {
                held[r] = [];
            }
            if (!isFloat && taken.Ranges.Count > 0) {
                held[(int)Gpr.Rdx].Add(taken);
            }
            foreach (var i in intervals.Where(i => one[i.Register] == i.Register && i.Ranges.Count > 0 && f.IsFloat[i.Register] == isFloat).OrderBy(i => i.Start).ThenBy(i => i.Register)) {
                var allowed = isFloat ? i.CrossesCall ? [] : floats : i.CrossesCall ? preserved : all;
                foreach (var r in allowed) {
                    held[r].RemoveAll(h => h.End <= i.Start);
                }
                var free = allowed.Where(r => !held[r].Exists(i.Meets)).ToList();
                if (free.Count > 0) {
                    var wanted = i.Hints.Concat(i.Copies.Select(c => one[c]).Where(c => homes[c].InRegister && f.IsFloat[c] == isFloat && intervals[c].Ranges.Count > 0 && intervals[c].Start <= i.Start).Select(c => homes[c].Number));
                    Take(wanted.Where(free.Contains).Append(free[0]).First());
                    continue;
                }
                // The register whose holders are worth least, all that stand in the way of this one together.
                var (least, register) = (i.Weight, -1);
                foreach (var r in allowed) {
                    var worth = held[r].Where(i.Meets).Sum(h => h.Weight);
                    if (worth < least) {
                        (least, register) = (worth, r);
                    }
                }
                if (register < 0) {
                    homes[i.Register] = Spilled(i.Register);
                    continue;
                }
                foreach (var h in held[register].Where(i.Meets).ToList()) {
                    held[register].Remove(h);
                    homes[h.Register] = Spilled(h.Register);
                }
                Take(register);

                void Take(int r) {
                    homes[i.Register] = new Home(true, r);
                    held[r].Add(i);
                }
            }
        }
        for (var r = 0; r < homes.Length; r++) {
            homes[r] = homes[one[r]];
            if (!f.IsFloat[r] && homes[r].InRegister && Preserved.Contains((Gpr)homes[r].Number) && intervals[r].Ranges.Count > 0) {
                saved.Add((Gpr)homes[r].Number);
            }
        }
        return new Result(homes, slots, [.. saved], intervals.Where(i => one[i.Register] == i.Register && i.Ranges.Count > 0 && !homes[i.Register].InRegister).Sum(i => i.Uses));
    }

    /// <summary>Which register each one became: itself, or the one it was joined to.</summary>
    static int[] Joined(MachineFunction f, Interval[] intervals, List<(int To, int From, double Weight)> moves) {
        var one = Enumerable.Range(0, intervals.Length).ToArray();
        int Of(int r) {
            while (one[r] != r) {
                r = one[r] = one[one[r]];
            }
            return r;
        }
        foreach (var (to, from, _) in moves.OrderByDescending(m => m.Weight)) {
            var (x, y) = (intervals[Of(to)], intervals[Of(from)]);
            if (x != y && f.IsFloat[x.Register] == f.IsFloat[y.Register] && f.Slots[x.Register] == f.Slots[y.Register] && !x.Meets(y)) {
                x.Join(y);
                one[y.Register] = x.Register;
            }
        }
        for (var r = 0; r < one.Length; r++) {
            one[r] = Of(r);
        }
        return one;
    }

    // ---- liveness

    /// <summary>Each register's interval, and every move from one to another with how often it runs.</summary>
    static (Interval[] Intervals, List<(int To, int From, double Weight)> Moves) Intervals(MachineFunction f) {
        var ops = f.Operations;
        var count = f.IsFloat.Count;
        var intervals = Enumerable.Range(0, count).Select(i => new Interval(i)).ToArray();
        // Blocks: each starts at a label or after a jump.
        var starts = new List<int> { 0 };
        for (var i = 0; i < ops.Count; i++) {
            if (i > 0 && (ops[i].Code == Code.Label || ops[i - 1].Code is Code.Jump or Code.JumpUnless or Code.Turn or Code.Return or Code.Fault) && starts[^1] != i) {
                starts.Add(i);
            }
        }
        var blocks = starts.Count;
        int End(int b) => b + 1 < blocks ? starts[b + 1] : ops.Count;
        var labels = new Dictionary<int, int>();
        for (var b = 0; b < blocks; b++) {
            if (starts[b] < ops.Count && ops[starts[b]].Code == Code.Label) {
                labels[ops[starts[b]].Number] = b;
            }
        }
        IEnumerable<int> Next(int b) {
            var last = ops[End(b) - 1];
            if (last.Code is Code.Jump or Code.JumpUnless or Code.Turn) {
                yield return labels[last.Number];
            }
            if (last.Code is not (Code.Jump or Code.Return or Code.Fault) && b + 1 < blocks) {
                yield return b + 1;
            }
        }
        // Backward dataflow to a fixed point (Aho et al. §9.2.5), over bit sets.
        var words = (count + 63) / 64;
        var (gen, kill) = (Sets(blocks, words), Sets(blocks, words));
        var (liveIn, liveOut) = (Sets(blocks, words), Sets(blocks, words));
        for (var b = 0; b < blocks; b++) {
            for (var i = End(b) - 1; i >= starts[b]; i--) {
                foreach (var d in ops[i].Defines) {
                    kill[b][d / 64] |= 1UL << d % 64;
                    gen[b][d / 64] &= ~(1UL << d % 64);
                }
                foreach (var u in ops[i].Uses.Where(u => u.IsRegister)) {
                    gen[b][u.Register / 64] |= 1UL << u.Register % 64;
                }
            }
        }
        for (var changed = true; changed;) {
            changed = false;
            for (var b = blocks - 1; b >= 0; b--) {
                foreach (var n in Next(b)) {
                    for (var w = 0; w < words; w++) {
                        liveOut[b][w] |= liveIn[n][w];
                    }
                }
                for (var w = 0; w < words; w++) {
                    var into = gen[b][w] | (liveOut[b][w] & ~kill[b][w]);
                    changed |= into != liveIn[b][w];
                    liveIn[b][w] = into;
                }
            }
        }
        // A block inside n loops counts its uses 8^n times: loops are the jumps that go back.
        var depth = new int[blocks];
        for (var b = 0; b < blocks; b++) {
            foreach (var n in Next(b).Where(n => n <= b)) {
                for (var k = n; k <= b; k++) {
                    depth[k]++;
                }
            }
        }
        var moves = new List<(int, int, double)>();
        for (var b = blocks - 1; b >= 0; b--) {
            var weight = Math.Pow(8, Math.Min(depth[b], 6));
            var (from, to) = (2 * starts[b], 2 * End(b));
            for (var w = 0; w < words; w++) {
                for (var left = liveOut[b][w]; left != 0; left &= left - 1) {
                    intervals[64 * w + System.Numerics.BitOperations.TrailingZeroCount(left)].Open(from, to);
                }
            }
            for (var i = End(b) - 1; i >= starts[b]; i--) {
                foreach (var d in ops[i].Defines) {
                    intervals[d].Begin(2 * i + 1);
                    intervals[d].Uses += weight;
                }
                foreach (var u in ops[i].Uses) {
                    if (u.IsRegister) {
                        intervals[u.Register].Open(from, 2 * i + 1);
                        intervals[u.Register].Uses += weight;
                    }
                }
                Hint(ops[i], intervals);
                if (ops[i].Code == Code.Moves) {
                    for (var k = 0; k < ops[i].Defines.Length; k++) {
                        if (ops[i].Uses[k].IsRegister) {
                            moves.Add((ops[i].Defines[k], ops[i].Uses[k].Register, weight));
                        }
                    }
                }
            }
        }
        foreach (var i in intervals) {
            i.Finish();
        }
        for (var i = 0; i < ops.Count; i++) {
            if (ops[i].Code == Code.Call) {
                foreach (var v in intervals) {
                    v.CrossesCall |= v.Covers(2 * i, 2 * i + 2);
                }
            }
        }
        return (intervals, moves);
    }

    static ulong[][] Sets(int blocks, int words) => [.. Enumerable.Range(0, blocks).Select(_ => new ulong[words])];

    static void Hint(Operation op, Interval[] intervals) {
        switch (op.Code) {
            case Code.Parameters:
                for (var i = 0; i < op.Defines.Length; i++) {
                    if (op.Call!.Arguments[i] is { Kind: not PlaceKind.Stack } p) {
                        intervals[op.Defines[i]].Hints.Add(p.Number);
                    }
                }
                break;
            case Code.Call:
                for (var i = 0; i < op.Call!.Arguments.Length; i++) {
                    if (op.Call.Arguments[i] is { Kind: not PlaceKind.Stack } p && op.Uses[i].IsRegister) {
                        intervals[op.Uses[i].Register].Hints.Add(p.Number);
                    }
                }
                break;
            case Code.Moves:
                for (var i = 0; i < op.Defines.Length; i++) {
                    if (op.Uses[i].IsRegister) {
                        intervals[op.Defines[i]].Copies.Add(op.Uses[i].Register);
                        intervals[op.Uses[i].Register].Copies.Add(op.Defines[i]);
                    }
                }
                break;
            case Code.Arith or Code.Accumulate or Code.Unary or Code.Convert or Code.Packed:
                // Each word of a result where that word of the first operand was: two operands of one word have one, and two pairs two.
                for (var i = 0; i < op.Defines.Length && (i == 0 || op.Uses.Length == 4); i++) {
                    if (i < op.Uses.Length && op.Uses[i].IsRegister) {
                        intervals[op.Defines[i]].Copies.Add(op.Uses[i].Register);
                    }
                }
                break;
        }
    }
}
