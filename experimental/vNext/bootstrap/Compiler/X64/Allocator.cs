namespace Puck.Compiler.X64;

/// <summary>
/// Where a virtual register lives for its whole life: a register, or an 8-byte slot of the frame. Four u32 take two slots,
/// and the number is the lower one's in memory, so it is the later.
/// </summary>
public readonly record struct Home(bool InRegister, int Number);

/// <summary>
/// Linear-scan register allocation (Poletto and Sarkar, TOPLAS 1999) over intervals from a liveness analysis. A register
/// is one interval, from its first live point to its last, without splitting; one that lives across a call takes only a
/// register calls preserve. When none is free, the interval with the least use for its length goes to the frame, where
/// the emitter reaches it through x86's memory operands and the four scratch registers no interval is given
/// (rax, rdx, r10, r11; xmm14 and xmm15).
/// </summary>
public static class Allocator {
    static readonly Gpr[] Volatile = [Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9];
    /// <summary>The registers a call preserves (spec/abi.md §1), but rbp, which is the frame's.</summary>
    static readonly Gpr[] Preserved = [Gpr.Rbx, Gpr.R12, Gpr.R13, Gpr.R14, Gpr.R15];
    const int FloatRegisters = 14;

    sealed class Interval(int register) {
        public int Register { get; } = register;
        public int Start { get; set; } = int.MaxValue;
        public int End { get; set; } = -1;
        public double Uses { get; set; }
        public bool CrossesCall { get; set; }
        /// <summary>Registers it would save a move by taking: an argument's place, or the one it is copied from.</summary>
        public List<int> Hints { get; } = [];
        public List<int> Copies { get; } = [];
        public double Weight => Uses / (End - Start + 1);
        public void Cover(int at) {
            Start = Math.Min(Start, at);
            End = Math.Max(End, at);
        }
    }

    public sealed record Result(Home[] Homes, int Slots, Gpr[] Saved);

    public static Result Allocate(MachineFunction f) {
        var intervals = Intervals(f);
        var homes = new Home[f.IsFloat.Count];
        var slots = 0;
        var saved = new SortedSet<Gpr>();
        // A SHA round reads xmm0 whatever its operands are, so a function that packs leaves it to the emitter.
        var floats = f.IsPacked.Contains(true) ? Enumerable.Range(1, FloatRegisters - 1) : Enumerable.Range(0, FloatRegisters);
        Home Spilled(int register) => new(false, (slots += f.IsPacked[register] ? 2 : 1) - 1);
        foreach (var isFloat in new[] { false, true }) {
            var active = new List<Interval>();
            var owner = new Dictionary<int, Interval>();
            foreach (var i in intervals.Where(i => i.End >= 0 && f.IsFloat[i.Register] == isFloat).OrderBy(i => i.Start).ThenBy(i => i.Register)) {
                foreach (var done in active.Where(a => a.End < i.Start).ToList()) {
                    active.Remove(done);
                    owner.Remove(homes[done.Register].Number);
                }
                IEnumerable<int> Allowed(Interval x) => isFloat ? x.CrossesCall ? [] : floats
                    : (x.CrossesCall ? Preserved : [.. Volatile, .. Preserved]).Select(r => (int)r);
                var free = Allowed(i).Where(r => !owner.ContainsKey(r)).ToList();
                var wanted = i.Hints.Concat(i.Copies.Where(c => homes[c].InRegister && f.IsFloat[c] == isFloat && intervals[c].End >= 0 && intervals[c].Start <= i.Start).Select(c => homes[c].Number)).Where(free.Contains).ToList();
                if (free.Count > 0) {
                    Take(i, wanted.Count > 0 ? wanted[0] : free[0]);
                    continue;
                }
                var allowed = Allowed(i).ToHashSet();
                var victim = active.Where(a => allowed.Contains(homes[a.Register].Number)).OrderBy(a => a.Weight).ThenBy(a => a.Register).FirstOrDefault();
                if (victim is null || victim.Weight >= i.Weight) {
                    homes[i.Register] = Spilled(i.Register);
                    continue;
                }
                var register = homes[victim.Register].Number;
                active.Remove(victim);
                owner.Remove(register);
                homes[victim.Register] = Spilled(victim.Register);
                Take(i, register);

                void Take(Interval x, int r) {
                    homes[x.Register] = new Home(true, r);
                    owner[r] = x;
                    active.Add(x);
                    if (!isFloat && Preserved.Contains((Gpr)r)) {
                        saved.Add((Gpr)r);
                    }
                }
            }
        }
        return new Result(homes, slots, [.. saved]);
    }

    // ---- liveness

    /// <summary>
    /// Each register's interval. Operation n reads at 2n and writes at 2n + 1, so a result may take the register of an
    /// operand that ends there; the emitter reads every operand before it writes a result.
    /// </summary>
    static Interval[] Intervals(MachineFunction f) {
        var ops = f.Operations;
        var count = f.IsFloat.Count;
        var intervals = Enumerable.Range(0, count).Select(i => new Interval(i)).ToArray();
        // Blocks: each starts at a label or after a jump.
        var starts = new List<int> { 0 };
        for (var i = 0; i < ops.Count; i++) {
            if (i > 0 && (ops[i].Code == Code.Label || ops[i - 1].Code is Code.Jump or Code.JumpUnless or Code.Turn or Code.Return) && starts[^1] != i) {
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
            if (last.Code is not (Code.Jump or Code.Return) && b + 1 < blocks) {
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
        for (var b = 0; b < blocks; b++) {
            var weight = Math.Pow(8, Math.Min(depth[b], 6));
            for (var r = 0; r < count; r++) {
                if ((liveIn[b][r / 64] >> r % 64 & 1) != 0) {
                    intervals[r].Cover(2 * starts[b]);
                }
                if ((liveOut[b][r / 64] >> r % 64 & 1) != 0) {
                    intervals[r].Cover(2 * End(b) - 1);
                }
            }
            for (var i = starts[b]; i < End(b); i++) {
                foreach (var u in ops[i].Uses.Where(u => u.IsRegister)) {
                    intervals[u.Register].Cover(2 * i);
                    intervals[u.Register].Uses += weight;
                }
                foreach (var d in ops[i].Defines) {
                    intervals[d].Cover(2 * i + 1);
                    intervals[d].Uses += weight;
                }
                Hint(ops[i], intervals);
            }
        }
        foreach (var (op, i) in ops.Select((o, i) => (o, i)).Where(x => x.o.Code == Code.Call)) {
            foreach (var v in intervals.Where(v => v.Start < 2 * i && v.End > 2 * i + 1)) {
                v.CrossesCall = true;
            }
            // The address a call goes through is read after its arguments are placed, from r11.
            _ = op;
        }
        return intervals;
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
            case Code.Arith or Code.Unary or Code.Convert or Code.Packed when op.Defines.Length > 0 && op.Uses.Length > 0 && op.Uses[0].IsRegister:
                intervals[op.Defines[0]].Copies.Add(op.Uses[0].Register);
                break;
        }
    }
}
