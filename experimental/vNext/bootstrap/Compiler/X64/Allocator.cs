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
/// A spilled value stays in its slot, which the form reads or writes as a memory operand, unless the form takes it only in a register
/// (<see cref="Demand.Inputs"/>): then <see cref="Result.Reloads"/> names a register free there for it.
/// What each operation declares in its <see cref="Demand"/> becomes fixed intervals on physical registers (Wimmer and Franz, §4), temps
/// that live within the operation, and pairs of intervals that never share a register.
/// </remarks>
public static class Allocator {
    /// <summary>Caller-saved integer registers in the order allocation tries them: those the forms still take for themselves last.</summary>
    static readonly Gpr[] Volatile = [Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9, Gpr.Rdx, Gpr.R10, Gpr.R11, Gpr.Rax];
    /// <summary>Callee-saved integer registers (spec/abi.md §1), excluding frame pointer <c>rbp</c>.</summary>
    static readonly Gpr[] Preserved = [.. Abi.Preserved.Where(r => r != "rbp").Select(Places.Register)];
    const int FloatRegisters = 16;
    /// <summary>8-byte slots a function keeps for <see cref="ParallelMove"/> to borrow a register into when a copy finds none free (<see cref="Spare.SlotBytes"/>).</summary>
    public const int ParkSlots = Spare.SlotBytes / 8;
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
        /// <summary>Intervals that never share this one's register: inputs read after this definition is written, or the reverse.</summary>
        public List<int> Apart { get; } = [];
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
            Apart.AddRange(other.Apart);
        }
    }

    /// <summary>For tests: the registers allocation may use, as a <see cref="Demand"/> mask, to force pressure.</summary>
    public static readonly AsyncLocal<ulong?> Narrow = new();

    /// <summary>
    /// Register assignments, spill slots, registers to save, weighted reads and writes of spilled intervals, and each operation's temps:
    /// its general registers, then its vector registers, as numbers.
    /// </summary>
    /// <remarks>
    /// <see cref="Reloads"/> lists, for each operation that reads or writes a spilled value (copies, calls, returns, parameters and loop back-edges
    /// aside, which take slots as they are), the register it has there: loaded from the slot before the operation, unless an operation before it
    /// left the value there, and stored to it after.
    /// </remarks>
    public sealed record Result(Home[] Homes, int Slots, Gpr[] Saved, double Reached, IReadOnlyDictionary<int, int[]> Temps, IReadOnlyDictionary<int, Reload[]> Reloads) {
        /// <summary>How many times allocation ran before every reload had a register.</summary>
        public int Rounds { get; init; } = 1;
        /// <summary>For each copy, call, return and parameter list: the registers no value holds at its read or its definition, which it
        /// may stage through (general in bits 0 to 15, vector from <see cref="Demand.Vectors"/>); 0 for any other operation.</summary>
        public ulong[] Free { get; init; } = [];
        /// <summary>The first of <see cref="ParkSlots"/> slots kept for a copy with no register free of a class, or -1.</summary>
        public int Parked { get; init; } = -1;
    }

    /// <summary>A spilled value one operation has in a register of its class: loaded for it (<see cref="Before"/>), written by it (<see cref="After"/>), or there already.</summary>
    public readonly record struct Reload(int Value, int Register, bool Before, bool After);

    /// <summary>How many times allocation runs again when some reload finds no register; and from which round it reserves for the whole function.</summary>
    const int Rounds = 12, LocalRounds = 6;

    /// <summary>How far ahead a reload looks for a register that stays free, in positions of <see cref="Interval"/>.</summary>
    const int Far = 64;

    /// <summary>
    /// Assigns physical homes for all virtual registers in <paramref name="f"/>.
    /// </summary>
    /// <remarks>
    /// If spilling occurs within <see cref="Reordered"/> operations, tries <see cref="Order.Run"/> and changes the function in place
    /// only if weighted spill accesses fall by at least half. On Zen 2 smaller reductions did not offset starting the last lane later.
    /// </remarks>
    public static Result Allocate(MachineFunction f) {
        var made = Solved(f);
        if (made.Slots == 0 || f.Operations.Count > Reordered || Order.Run(f) is not { } order) {
            return made;
        }
        var first = f.Operations.ToArray();
        Become(order);
        var other = Solved(f);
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

    /// <summary>
    /// Allocates until every reload has a register. Where one finds none, the round reserves a register of its class at that operation for
    /// the next, whose allocation leaves it free there; from round <see cref="LocalRounds"/> on, what was reserved anywhere is reserved
    /// everywhere, since a register reserved at one operation can spill a value whose reload then fails at another. No round reserves a register
    /// that a temp of the operation has, and an operation with temps keeps out of what is reserved everywhere, so a temp always finds one.
    /// </summary>
    static Result Solved(MachineFunction f) {
        var reserved = new Dictionary<int, ulong>();
        var everywhere = 0UL;
        for (var round = 0; round < Rounds; round++) {
            var made = Allocated(f, reserved, everywhere, out var asked);
            if (asked.Count == 0) {
                return made with { Rounds = round + 1 };
            }
            foreach (var (op, bits) in asked) {
                reserved[op] = reserved.GetValueOrDefault(op) | bits;
            }
            if (round + 1 >= LocalRounds) {
                everywhere |= reserved.Values.Aggregate(0UL, (m, b) => m | b);
            }
        }
        throw new InvalidOperationException($"{f.Name}: after {Rounds} rounds some reload still has no register");
    }

    static Result Allocated(MachineFunction f, IReadOnlyDictionary<int, ulong> reserved, ulong everywhere, out Dictionary<int, ulong> asked) {
        var (intervals, moves) = Intervals(f);
        var one = Joined(f, intervals, moves);
        var count = intervals.Length;
        var ops = f.Operations;
        var demands = ops.Select(Emitter.Demands).ToArray();
        // Temps: an interval over the whole of their operation, never spilled. They follow the virtual registers.
        var temps = new List<(Interval Interval, bool Float, int Op)>();
        for (var i = 0; i < ops.Count; i++) {
            for (var t = 0; t < demands[i].Temps + demands[i].VectorTemps; t++) {
                var temp = new Interval(count + temps.Count) { Uses = double.PositiveInfinity };
                temp.Open(2 * i, 2 * i + 2);
                temps.Add((temp, t >= demands[i].Temps, i));
            }
        }
        var homes = new Home[count + temps.Count];
        bool Float(int r) => r < count ? f.IsFloat[r] : temps[r - count].Float;
        int One(int r) => r < count ? one[r] : r;
        var slots = 0;
        var saved = new SortedSet<Gpr>();
        var narrow = Narrow.Value ?? ulong.MaxValue;
        int[] floats = [.. Enumerable.Range(0, FloatRegisters).Where(x => (narrow >> Demand.Vectors + x & 1) != 0)];
        // A register an operation names is held for its phases: no other value lives there then.
        var named = new Interval?[64];
        ulong Kept(int i) => reserved.GetValueOrDefault(i) | (demands[i].Temps + demands[i].VectorTemps == 0 ? everywhere : 0);
        for (var i = ops.Count - 1; i >= 0; i--) {
            var d = demands[i];
            var clobbered = d.Clobbered | Kept(i);
            for (var left = d.Held | clobbered; left != 0; left &= left - 1) {
                var bit = System.Numerics.BitOperations.TrailingZeroCount(left);
                var (early, late) = (((d.Read | clobbered) >> bit & 1) != 0, ((d.Written | clobbered) >> bit & 1) != 0);
                (named[bit] ??= new Interval(-1) { Uses = double.PositiveInfinity }).Open(early ? 2 * i : 2 * i + 1, late ? 2 * i + 2 : 2 * i + 1);
            }
        }
        foreach (var n in named) {
            n?.Finish();
        }
        int[] preserved = [.. Preserved.Select(r => (int)r).Where(r => (narrow >> r & 1) != 0)], all = [.. Volatile.Select(r => (int)r).Where(r => (narrow >> r & 1) != 0), .. preserved];
        Home Spilled(int register) => register < count ? new(false, (slots += f.Slots[register]) - 1)
            : throw new InvalidOperationException($"{f.Name}: operation {temps[register - count].Op} has no register free for a temp");
        foreach (var isFloat in new[] { false, true }) {
            // Intervals currently occupying or later re-occupying each physical register (for hole checks).
            var held = new List<Interval>[16];
            foreach (var r in isFloat ? floats : all) {
                held[r] = [];
                if (named[(isFloat ? Demand.Vectors : 0) + r] is { Ranges.Count: > 0 } n) {
                    held[r].Add(n);
                }
            }
            var sweep = intervals.Where(i => one[i.Register] == i.Register && i.Ranges.Count > 0 && f.IsFloat[i.Register] == isFloat)
                .Concat(temps.Where(t => t.Float == isFloat).Select(t => t.Interval)).OrderBy(i => i.Start).ThenBy(i => i.Register);
            foreach (var i in sweep) {
                var allowed = isFloat ? i.CrossesCall ? [] : floats : i.CrossesCall ? preserved : all;
                foreach (var r in allowed) {
                    held[r].RemoveAll(h => h.End <= i.Start);
                }
                // A register a partner of this interval already holds is not free for it, nor to be taken from others.
                var apart = i.Apart.Select(One).Where(p => Float(p) == isFloat && homes[p].InRegister).Select(p => homes[p].Number).ToHashSet();
                var free = allowed.Where(r => !apart.Contains(r) && !held[r].Exists(i.Meets)).ToList();
                if (free.Count > 0) {
                    var wanted = i.Hints.Concat(i.Copies.Select(c => one[c]).Where(c => homes[c].InRegister && f.IsFloat[c] == isFloat && intervals[c].Ranges.Count > 0 && intervals[c].Start <= i.Start).Select(c => homes[c].Number));
                    Take(wanted.Where(free.Contains).Append(free[0]).First());
                    continue;
                }
                // Pick the register whose overlapping occupants have the smallest combined spill weight.
                var (least, register) = (i.Weight, -1);
                foreach (var r in allowed.Where(r => !apart.Contains(r))) {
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
        var made = new Home[count];
        for (var r = 0; r < count; r++) {
            made[r] = homes[one[r]];
            if (!f.IsFloat[r] && made[r].InRegister && Preserved.Contains((Gpr)made[r].Number) && intervals[r].Ranges.Count > 0) {
                saved.Add((Gpr)made[r].Number);
            }
        }
        // A callee-saved register an operation names, or takes as a temp, is saved as one a value lives in.
        foreach (var r in Preserved.Where(r => demands.Any(d => d.Holds(r)) || temps.Exists(t => !t.Float && homes[t.Interval.Register].Number == (int)r))) {
            saved.Add(r);
        }
        var given = new Dictionary<int, int[]>();
        foreach (var g in temps.GroupBy(t => t.Op)) {
            given[g.Key] = [.. g.OrderBy(t => t.Float).ThenBy(t => t.Interval.Register).Select(t => homes[t.Interval.Register].Number)];
        }
        // What each point holds: every register a value, a temp or a demand has there, and what allocation may not use at all.
        ulong Of(int r, bool isFloat) => 1UL << (isFloat ? Demand.Vectors : 0) + r;
        var never = ~(all.Aggregate(0UL, (m, r) => m | Of(r, false)) | floats.Aggregate(0UL, (m, r) => m | Of(r, true)));
        var taken = new ulong[2 * ops.Count + 2];
        void Hold(Interval i, ulong bit) {
            foreach (var (from, to) in i.Ranges) {
                for (var p = from; p < to && p < taken.Length; p++) taken[p] |= bit;
            }
        }
        foreach (var i in intervals.Where(i => one[i.Register] == i.Register && i.Ranges.Count > 0 && homes[i.Register].InRegister)) {
            Hold(i, Of(homes[i.Register].Number, f.IsFloat[i.Register]));
        }
        var lent = new ulong[ops.Count];
        foreach (var (t, isFloat, op) in temps) {
            Hold(t, Of(homes[t.Register].Number, isFloat));
            lent[op] |= Of(homes[t.Register].Number, isFloat);
        }
        var values = (ulong[])taken.Clone();
        for (var bit = 0; bit < named.Length; bit++) {
            if (named[bit] is { } n) Hold(n, 1UL << bit);
        }
        var reloads = Reloads(f, made, demands, taken, lent, never, Kept, saved, out asked);
        // A copy stages through a register no value holds while it runs: a caller-saved one, or a callee-saved one the function saves anyway.
        var spare = (Volatile.Aggregate(0UL, (m, r) => m | Of((int)r, false)) | saved.Aggregate(0UL, (m, r) => m | Of((int)r, false)) | 0xFFFFUL << Demand.Vectors) & ~never;
        var loose = new ulong[ops.Count];
        var parked = -1;
        for (var n = 0; n < ops.Count; n++) {
            if (ops[n] is { Code: Code.Moves or Code.Parameters or Code.Return or Code.Call } o) {
                loose[n] = ~(values[2 * n] | values[2 * n + 1]) & spare;
                // A register the copy itself names is no use to it: where none other is free of a class, it borrows one through the slots.
                var names = o.Defines.Concat(o.Uses.Where(u => u.IsRegister).Select(u => u.Register)).Where(v => made[v].InRegister).Aggregate(0UL, (m, v) => m | Of(made[v].Number, f.IsFloat[v]))
                    | (o.Call is { } c ? c.Arguments.Concat(c.Results).Where(p => p.Kind != PlaceKind.Stack).Aggregate(0UL, (m, p) => m | Of(p.Number, p.Kind == PlaceKind.Xmm)) : 0)
                    | (o.Code == Code.Call ? Of((int)Gpr.R11, false) : 0);
                var left = loose[n] & ~names;
                if ((left & 0xFFFF) == 0 || (left >> Demand.Vectors & 0xFFFF) == 0) {
                    parked = slots;
                }
            }
        }
        if (parked >= 0) {
            slots += ParkSlots;
        }
        return new Result(made, slots, [.. saved], intervals.Where(i => one[i.Register] == i.Register && i.Ranges.Count > 0 && !homes[i.Register].InRegister).Sum(i => i.Uses), given, reloads) {
            Free = loose, Parked = parked,
        };
    }

    /// <summary>
    /// Assigns each spilled value that an operation reads or writes only in a register (<see cref="Demand.Inputs"/>, <see cref="Demand.Outputs"/>) one free there: free at its read for an input, at its definition
    /// for an output, both for one it reads and writes, and never one that a definition and an input it reads after writing it would share.
    /// Copies, calls, returns, parameters and loop back-edges take slots as they are. Where none is free, <paramref name="asked"/> names a register
    /// of the class to reserve at that operation. Up to the next of these, or the next label, a value is read again from the register that it was
    /// loaded into or stored from, as long as nothing else takes that.
    /// </summary>
    static Dictionary<int, Reload[]> Reloads(MachineFunction f, Home[] homes, Demand[] demands, ulong[] taken, ulong[] lent, ulong never, Func<int, ulong> kept,
        SortedSet<Gpr> saved, out Dictionary<int, ulong> asked) {
        var made = new Dictionary<int, Reload[]>();
        asked = [];
        var ops = f.Operations;
        ulong Of(int r, bool isFloat) => 1UL << (isFloat ? Demand.Vectors : 0) + r;
        // The registers that still hold spilled values, by value.
        var still = new Dictionary<int, int>();
        void Lose(ulong bits) {
            foreach (var v in still.Where(s => (Of(s.Value, f.IsFloat[s.Key]) & bits) != 0).Select(s => s.Key).ToList()) still.Remove(v);
        }
        // After operation n, what it wrote and what took a register over is lost, and what it had in one is there. A jump may be left out, and its reloads with it.
        void Pass(int n, Reload[] had) {
            var over = taken[2 * n + 1] & ~kept(n);
            Lose(over);
            foreach (var v in ops[n].Defines) still.Remove(v);
            foreach (var r in had) {
                var bit = Of(r.Register, f.IsFloat[r.Value]);
                Lose(bit);
                if (ops[n].Code != Code.JumpUnless && (over & bit) == 0) still[r.Value] = r.Register;
            }
        }
        // How long after operation n nothing takes a register, up to some operations.
        int Left(int n, ulong bit) {
            var p = 2 * n + 1;
            while (p < taken.Length && p < 2 * n + Far && (taken[p] & bit) == 0) p++;
            return p;
        }
        var targets = ops.Where(o => o.Code is Code.Jump or Code.JumpUnless or Code.Turn).Select(o => o.Number).ToHashSet();
        for (var n = 0; n < ops.Count; n++) {
            var o = ops[n];
            if (o.Code == Code.Label && !targets.Contains(o.Number)) continue;
            if (o.Code is Code.Moves or Code.Parameters or Code.Call or Code.Return or Code.Turn or Code.Label or Code.Jump) {
                still.Clear();
                continue;
            }
            Lose(taken[2 * n] & ~kept(n) | demands[n].Held);
            bool Spilled(int v) => !homes[v].InRegister;
            // What the form takes only in registers (Demand.Inputs and Outputs); it reads and writes any other spilled value in its slot.
            var (inputs, outputs) = (demands[n].Inputs, demands[n].Outputs);
            var reads = o.Uses.Select((u, j) => (u, j)).Where(x => x.u.IsRegister && Spilled(x.u.Register) && (inputs >> x.j & 1) != 0).Select(x => x.u.Register).Distinct().ToList();
            var writes = o.Defines.Where((v, k) => Spilled(v) && (outputs >> k & 1) != 0).Distinct().ToList();
            // The emitter sees a value in one place through the whole operation, so one it both reads and writes there is loaded and stored.
            var shared = o.Uses.Where(u => u.IsRegister).Select(u => u.Register).Intersect(o.Defines).Where(v => reads.Contains(v) || writes.Contains(v)).ToList();
            reads = [.. reads.Union(shared)];
            writes = [.. writes.Union(shared)];
            if (reads.Count == 0 && writes.Count == 0) {
                Pass(n, []);
                continue;
            }
            // Free for a reload: what nothing holds, and what was reserved here for reloads.
            var (read, written) = (~taken[2 * n] & ~never | kept(n), ~taken[2 * n + 1] & ~never | kept(n));
            // Inputs read after each definition is written, by register.
            var late = new Dictionary<int, HashSet<int>>();
            if (demands[n].Late is { } lates) {
                for (var k = 0; k < lates.Length && k < o.Defines.Length; k++) {
                    var set = late[o.Defines[k]] = [];
                    for (var left = lates[k]; left != 0; left &= left - 1) {
                        var u = o.Uses[System.Numerics.BitOperations.TrailingZeroCount(left)];
                        foreach (var x in u.IsMemory ? u.Index is { } ix ? new[] { o.Uses[u.From], o.Uses[ix] } : [o.Uses[u.From]] : [u]) {
                            if (x.IsRegister) set.Add(x.Register);
                        }
                    }
                }
            }
            var given = new Dictionary<int, int>();
            ulong Where(int v) => given.TryGetValue(v, out var r) ? Of(r, f.IsFloat[v]) : homes[v].InRegister ? Of(homes[v].Number, f.IsFloat[v]) : 0;
            // Registers a value may not share at this operation: the definitions it is read after, or the inputs read after it is written.
            ulong Apart(int v) {
                var m = 0UL;
                foreach (var (d, inputs) in late) {
                    if (d == v) foreach (var x in inputs) m |= Where(x);
                    if (inputs.Contains(v)) m |= Where(d);
                }
                return m;
            }
            var failed = 0UL;
            bool Give(int v, ulong free, ulong prefer) {
                var isFloat = f.IsFloat[v];
                // Every register of the class, in allocation's order: what Narrow leaves out is never free, but may be reserved.
                var order = isFloat ? Enumerable.Range(0, FloatRegisters) : Volatile.Select(r => (int)r).Concat(Preserved.Select(r => (int)r));
                var open = free & ~Apart(v);
                // The value stays longest where nothing else goes soon. A register that holds another one comes later, and one to be saved for this last.
                var others = still.Where(s => s.Key != v).Aggregate(0UL, (m, s) => m | Of(s.Value, f.IsFloat[s.Key]));
                var r = order.Where(x => (open & Of(x, isFloat)) != 0).OrderBy(x => (prefer & Of(x, isFloat)) == 0).ThenBy(x => !isFloat && Preserved.Contains((Gpr)x) && !saved.Contains((Gpr)x))
                    .ThenBy(x => (others & Of(x, isFloat)) != 0).ThenByDescending(x => Left(n, Of(x, isFloat))).Select(x => (int?)x).FirstOrDefault();
                if (r is not { } got) {
                    // Reserve the last register of the class that no demand and no temp of the operation holds and that is not reserved here already.
                    var fixedHere = demands[n].Held | lent[n] | kept(n);
                    var spare = order.Reverse().Where(x => (fixedHere & Of(x, isFloat)) == 0).Select(x => (int?)x).FirstOrDefault();
                    if (spare is not { } s) throw new InvalidOperationException($"{f.Name}: operation {n} ({o.Code}) holds every register a reload could take");
                    failed |= Of(s, isFloat);
                    return false;
                }
                given[v] = got;
                if (!isFloat && Preserved.Contains((Gpr)got)) saved.Add((Gpr)got);
                return true;
            }
            foreach (var v in reads.OrderBy(v => !still.ContainsKey(v))) {
                var both = writes.Contains(v);
                if (Give(v, both ? read & written : read, still.TryGetValue(v, out var there) ? Of(there, f.IsFloat[v]) : 0)) {
                    read &= ~Where(v);
                    if (both) written &= ~Where(v);
                }
            }
            // An output may take the register its first input was loaded into, as a definition may take a dying input's.
            var first = o.Uses.Length > 0 && o.Uses[0].IsRegister && given.TryGetValue(o.Uses[0].Register, out var x0) ? Of(x0, f.IsFloat[o.Uses[0].Register]) : 0;
            foreach (var v in writes.Where(w => !reads.Contains(w))) {
                if (Give(v, written, first)) written &= ~Where(v);
            }
            if (failed != 0) {
                asked[n] = failed;
                continue;
            }
            made[n] = [.. given.Select(g => new Reload(g.Key, g.Value, reads.Contains(g.Key) && !(still.TryGetValue(g.Key, out var at) && at == g.Value), writes.Contains(g.Key)))];
            Pass(n, made[n]);
        }
        return made;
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
            if (x != y && f.IsFloat[x.Register] == f.IsFloat[y.Register] && f.Slots[x.Register] == f.Slots[y.Register] && !x.Meets(y) && !x.Apart.Exists(p => Of(p) == y.Register) && !y.Apart.Exists(p => Of(p) == x.Register)) {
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
        var live = Liveness.Of(f);
        var blocks = live.Starts.Length;
        // Approximate loop nesting via back edges; weight uses by 8^depth (clamped at 8^6).
        var depth = new int[blocks];
        for (var b = 0; b < blocks; b++) {
            foreach (var n in live.Next(b).Where(n => n <= b)) {
                for (var k = n; k <= b; k++) {
                    depth[k]++;
                }
            }
        }
        var moves = new List<(int, int, double)>();
        for (var b = blocks - 1; b >= 0; b--) {
            var weight = Math.Pow(8, Math.Min(depth[b], 6));
            var (from, to) = (2 * live.Starts[b], 2 * live.End(b));
            for (var w = 0; w < live.Out[b].Length; w++) {
                for (var left = live.Out[b][w]; left != 0; left &= left - 1) {
                    intervals[64 * w + System.Numerics.BitOperations.TrailingZeroCount(left)].Open(from, to);
                }
            }
            for (var i = live.End(b) - 1; i >= live.Starts[b]; i--) {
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
                Part(ops[i], intervals);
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

    /// <summary>Keeps each definition apart from the inputs its operation reads after writing it, a memory input's base and index with it.</summary>
    static void Part(Operation op, Interval[] intervals) {
        if (Emitter.Demands(op).Late is not { } late) {
            return;
        }
        for (var k = 0; k < late.Length && k < op.Defines.Length; k++) {
            for (var left = late[k]; left != 0; left &= left - 1) {
                var u = op.Uses[System.Numerics.BitOperations.TrailingZeroCount(left)];
                foreach (var r in u.IsMemory ? u.Index is { } x ? new[] { op.Uses[u.From], op.Uses[x] } : [op.Uses[u.From]] : [u]) {
                    if (r.IsRegister && r.Register != op.Defines[k]) {
                        intervals[op.Defines[k]].Apart.Add(r.Register);
                        intervals[r.Register].Apart.Add(op.Defines[k]);
                    }
                }
            }
        }
    }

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
            case Code.Return:
                for (var i = 0; i < op.Uses.Length; i++) {
                    if (op.Call!.Results[i] is { Kind: not PlaceKind.Stack } p && op.Uses[i].IsRegister) {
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
            case Code.Carry:
                // A carry step adds or subtracts in place (Emitter.Carry): its word shares the first input's register, or for an add the
                // second's, so that a chain of words runs without a move between its links where an input dies.
                if (op.Uses[0].IsRegister) intervals[op.Defines[0]].Copies.Add(op.Uses[0].Register);
                if (op.Arith == Pir.Arith.Add && op.Uses[1].IsRegister) intervals[op.Defines[0]].Copies.Add(op.Uses[1].Register);
                break;
            case Code.Arith or Code.Accumulate or Code.Unary or Code.Convert or Code.Packed or Code.Checksum:
                // Hint the first output from the first input. With four inputs, hint the second word too.
                for (var i = 0; i < op.Defines.Length && (i == 0 || op.Uses.Length == 4); i++) {
                    if (i < op.Uses.Length && op.Uses[i].IsRegister) {
                        intervals[op.Defines[i]].Copies.Add(op.Uses[i].Register);
                    }
                }
                // A commutative operation runs in place over either input (Emitter.IntegerArith swaps them): where the first has no register
                // free for the result, as when it is spilled or lives on, the second's is tried next, and a spilled first is read in its
                // slot. Only where the operation folds (Operation.Folds).
                if (op is { Folds: true, Code: Code.Arith, Arith: Pir.Arith.Add or Pir.Arith.Mul or Pir.Arith.And or Pir.Arith.Or or Pir.Arith.Xor, Uses: [_, { IsRegister: true } y], Defines.Length: 1 }) {
                    intervals[op.Defines[0]].Copies.Add(y.Register);
                }
                // A table runs over any of its three inputs (Emitter.Table).
                if (op is { Code: Code.Packed, PackedOp: PackedOp.Table }) {
                    foreach (var u in op.Uses[1..]) intervals[op.Defines[0]].Copies.Add(u.Register);
                }
                break;
            case Code.Label or Code.Jump or Code.JumpUnless or Code.Turn or Code.Compare or Code.Select or Code.Load or Code.Store or Code.Update
                or Code.Atomic or Code.Address or Code.AddressOf or Code.Buffer or Code.Divide or Code.MultiplyWide or Code.MultiplyCarryless
                or Code.Deposit or Code.Extract or Code.Xcr0 or Code.Fault:
                break;
            default:
                throw new UnreachableException($"`{op.Code}` has no arm");
        }
    }
}
