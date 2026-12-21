using System.Diagnostics;
using Puck.Formats;

namespace Puck.Compiler.X64;

/// <summary>
/// Final assignment of a virtual register: a physical register, or an 8-byte stack slot.
/// </summary>
/// <remarks>
/// For spilled packed vectors (2 or 4 contiguous 8-byte slots), <see cref="Number"/> is the highest slot index,
/// corresponding to the lowest memory address below <c>rbp</c>.
/// </remarks>
public readonly record struct Home(bool InRegister, int Number);

/// <summary>
/// Performs linear-scan register allocation with live-range holes and copy coalescing, without live-range splitting.
/// </summary>
/// <remarks>
/// Combines linear scan (Poletto and Sarkar, TOPLAS 1999) with hole-aware SSA intervals (Wimmer and Franz,
/// <i>Linear Scan Register Allocation on SSA Form</i>, CGO 2010). Before allocation, moves are coalesced highest-weight first
/// when compatible intervals do not overlap (Chaitin, 1982). Values live across calls need preserved registers or spill slots.
/// Under pressure, spill the incoming interval unless a register’s overlapping occupants cost less together (weighted uses per unit of span).
/// Spills use memory operands or reserved scratch registers (<c>rax</c>, <c>r10</c>, <c>r11</c>, <c>xmm14</c>, <c>xmm15</c>).
/// <c>rdx</c> is modeled as a fixed interval around operations where <see cref="Emitter.TakesRdx"/> is true (Wimmer and Franz, §4).
/// </remarks>
public static class Allocator {
    static readonly Gpr[] Volatile = [Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.Rdx];
    /// <summary>Callee-saved integer registers (spec/abi.md §1), excluding frame pointer <c>rbp</c>.</summary>
    static readonly Gpr[] Preserved = [.. Abi.Preserved.Where(r => r != "rbp").Select(Places.Register)];
    const int FloatRegisters = 14;
    /// <summary>Operation count above which speculative <see cref="Order.Run"/> rescheduling is skipped to avoid a second allocation.</summary>
    const int Reordered = 8192;

    /// <summary>
    /// Live range for a virtual register (or coalesced group) as sorted half-open intervals <c>[From, To)</c>.
    /// Operation <c>n</c> reads at <c>2n</c> and defines at <c>2n + 1</c>, allowing a definition to reuse a dying operand's register.
    /// </summary>
    sealed class Interval(int register) {
        public int Register { get; } = register;
        public List<(int From, int To)> Ranges { get; private set; } = [];
        public int Start => Ranges[0].From;
        public int End => Ranges[^1].To;
        public double Uses { get; set; }
        public bool CrossesCall { get; set; }
        /// <summary>Preferred ABI registers for parameters and arguments. Copies also suggest registers used by move partners and operands.</summary>
        public List<int> Hints { get; } = [];
        public List<int> Copies { get; } = [];
        public double Weight => Uses / (End - Start);

        /// <summary>Prepends or merges <c>[from, to)</c>. Ranges remain in descending order until <see cref="Finish"/> reverses them.</summary>
        public void Open(int from, int to) {
            if (Ranges.Count > 0 && Ranges[^1].From <= to) {
                Ranges[^1] = (Math.Min(from, Ranges[^1].From), Math.Max(to, Ranges[^1].To));
            } else {
                Ranges.Add((from, to));
            }
        }

        /// <summary>Starts the interval at definition point <paramref name="at"/> so unused definitions still receive an assignment.</summary>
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

        /// <summary>Merges non-overlapping interval <paramref name="other"/> into this coalesced group.</summary>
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

    /// <summary>Register assignments, spill slots, registers to save and weighted reads and writes of spilled intervals.</summary>
    public sealed record Result(Home[] Homes, int Slots, Gpr[] Saved, double Reached);

    /// <summary>
    /// Assigns physical homes for all virtual registers in <paramref name="f"/>.
    /// </summary>
    /// <remarks>
    /// If spilling occurs within <see cref="Reordered"/> operations, tries <see cref="Order.Run"/> and changes the function in place
    /// only if weighted spill accesses fall by at least half. On Zen 2 smaller reductions did not offset starting the last lane later.
    /// </remarks>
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
        // Reserve xmm0 for SHA round instructions whenever the function uses packed vectors.
        var floats = f.Slots.Exists(s => s > 1) ? Enumerable.Range(1, FloatRegisters - 1).ToArray() : [.. Enumerable.Range(0, FloatRegisters)];
        // Reserve rdx throughout both the read and write phases of operations that may need it as scratch.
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
            // Intervals currently occupying or later re-occupying each physical register (for hole checks).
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
                // Pick the register whose overlapping occupants have the smallest combined spill weight.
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

    /// <summary>Coalesces non-overlapping copy pairs in descending weight order, returning each register's union-find representative.</summary>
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

    /// <summary>Computes liveness intervals for all virtual registers and weighted copy-move pairs for coalescing.</summary>
    static (Interval[] Intervals, List<(int To, int From, double Weight)> Moves) Intervals(MachineFunction f) {
        var ops = f.Operations;
        var count = f.IsFloat.Count;
        var intervals = Enumerable.Range(0, count).Select(i => new Interval(i)).ToArray();
        // Partition operations into basic blocks starting at labels or after terminators.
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
        // Backward iterative liveness dataflow (Aho et al. §9.2.5) over 64-bit word bitsets.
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
        // Approximate loop nesting via back edges; weight uses by 8^depth (clamped at 8^6).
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
                // Hint the first output from the first input. With four inputs, hint the second word too.
                for (var i = 0; i < op.Defines.Length && (i == 0 || op.Uses.Length == 4); i++) {
                    if (i < op.Uses.Length && op.Uses[i].IsRegister) {
                        intervals[op.Defines[i]].Copies.Add(op.Uses[i].Register);
                    }
                }
                break;
            case Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Return or Code.Compare or Code.Select or Code.Load or Code.Store or Code.Update
                or Code.Atomic or Code.Address or Code.AddressOf or Code.Buffer or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless or Code.Checksum
                or Code.Carry or Code.Xcr0 or Code.Fault:
                break;
            default:
                throw new UnreachableException($"`{op.Code}` has no arm");
        }
    }
}
