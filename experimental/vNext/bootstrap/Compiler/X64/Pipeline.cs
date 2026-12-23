namespace Puck.Compiler.X64;

/// <summary>
/// Runs machine code on a <see cref="Core"/>, assuming L1 hits: in-order dispatch, out-of-order issue, in-order retirement, bounded buffers.
/// </summary>
public sealed class Pipeline {
    /// <summary>The units a core may have: the busy table keeps a cycle's units in its low bits and the cycle above them.</summary>
    public const int Units = 24;
    const int Carry = 32, Flags = 33, Window = 512, Least = 32;

    /// <summary>The slot of the first dispatch group that the code began at; a copy keeps it.</summary>
    public int Slot { get; private set; }
    /// <summary>The core this pipeline runs.</summary>
    public Core Core { get; }
    /// <summary>The core's ALUs, the lowest bits of a row's units.</summary>
    readonly int alu;
    /// <summary>Cycle offset from fast-forwarded loops and memoized calls.</summary>
    public ulong Past;
    long now, retired, judged, taken = -1;
    /// <summary>Instructions and operations that the current cycle has dispatched.</summary>
    int started, filled;
    int order, writes, stores;
    readonly long[] ready = new long[34], ended, wrote, queue;
    /// <summary>
    /// The units each cycle holds, at the cycle modulo the table's length, with the cycle above them: a cycle that finds another there is free.
    /// The table spans <see cref="Window"/> cycles, but no cycle before <see cref="Low"/> is asked for again, so it holds the cycles from there
    /// through <see cref="top"/> (at least <see cref="Least"/>), and grows when a unit is taken further on; a copy keeps only those. Below
    /// <see cref="Window"/> no two cycles it holds meet; at it they meet as in a table of <see cref="Window"/>.
    /// </summary>
    long[] busy = new long[Least];
    /// <summary>The latest cycle a unit was taken for.</summary>
    long top;
    /// <summary>Symbolic registers and stack slots for address disambiguation and loop bounds.</summary>
    public Known Known { get; set; } = new();
    /// <summary>Last-write sequence per GPR, detecting identical address defs for store-to-load forwarding.</summary>
    readonly long[] wroteTo = [.. Enumerable.Range(1, 16).Select(r => (long)-r)];
    readonly record struct Place((long Of, long Index, long At) Where, int Size, (long Base, long Index) By, long Disp);
    readonly (Place Place, long Ready)[] kept;

    /// <param name="slot">
    /// The dispatch slots of the first cycle already taken: where in a group the code begins, which the code before it decides.
    /// </param>
    public Pipeline(Core core, int slot) {
        if (slot < 0 || slot >= core.Dispatch) {
            throw new ArgumentOutOfRangeException(nameof(slot), $"{core.Name} dispatches {core.Dispatch} a cycle, so a code begins at slot 0 to {core.Dispatch - 1}");
        }
        if ((uint)(core.Loads | core.Stores | core.Jumps | (1 << core.Queues) - 1) >= 1u << Units) {
            throw new ArgumentException($"{core.Name} has more units than the {Units} a pipeline keeps", nameof(core));
        }
        (Core, alu) = (core, (1 << core.Queues) - 1);
        (ended, wrote, queue, kept) = (new long[core.Reorder], new long[core.Renames], new long[core.Queues * core.Depth], new (Place, long)[core.Kept]);
        Array.Fill(queue, -1);
        (started, filled, Slot) = (slot, slot, slot);
    }

    Pipeline(Pipeline o) {
        (Core, alu) = (o.Core, o.alu);
        (ended, wrote, queue, kept) = (new long[o.ended.Length], new long[o.wrote.Length], new long[o.queue.Length], new (Place, long)[o.kept.Length]);
        Fill(o);
    }

    /// <summary>Makes this pipeline, of the same core, a copy of <paramref name="o"/>.</summary>
    void Fill(Pipeline o) {
        (Slot, Known, fooled, taken, judged, Past, now, retired, given, started, filled, counted, took, order, writes, stores, owed, top, copied) =
            (o.Slot, o.Known.Copy(), o.fooled, o.taken, o.judged, o.Past, o.now, o.retired, o.given, o.started, o.filled, o.counted, o.took, o.order, o.writes, o.stores, o.owed, o.top, true);
        o.ready.CopyTo(ready);
        o.ended.CopyTo(ended);
        o.wrote.CopyTo(wrote);
        o.queue.CopyTo(queue);
        o.wroteTo.CopyTo(wroteTo);
        o.kept.CopyTo(kept);
        busy = o.Live(o.top, busy);
    }

    /// <summary>The earliest cycle a unit can be asked for from now on: dispatch only moves on, but a call drains it back to retirement.</summary>
    long Low => Math.Min(now, retired);

    /// <summary>
    /// The busy table, as long as the cycles from <see cref="Low"/> through <paramref name="last"/> need, in <paramref name="into"/> if it is as
    /// long and not this pipeline's own table.
    /// </summary>
    long[] Live(long last, long[]? into = null) {
        var (low, length) = (Low, Least);
        while (length < Window && length <= last - low) {
            length <<= 1;
        }
        var live = into?.Length == length && into != busy ? into : new long[length];
        if (length == busy.Length) {
            busy.CopyTo(live);
            return live;
        }
        Array.Clear(live);
        foreach (var had in busy) {
            if (had >> Units >= low) {
                live[(had >> Units) & (length - 1)] = had;
            }
        }
        return live;
    }

    /// <summary>
    /// Copies that joins let go of on this thread, which the next copies fill in place of new ones: a run makes a copy at every branch it cannot
    /// decide, and drops one of the two at the join where they meet.
    /// </summary>
    [ThreadStatic] static Stack<Pipeline>? spare;
    const int Spares = 16;
    /// <summary>True if this pipeline is a copy, which a join may let go of; the pipeline a run begins with is never let go of.</summary>
    bool copied;

    /// <summary>Lets go of this pipeline, if it is a copy, for a later <see cref="Copy"/> to fill: nothing may use it after.</summary>
    public void Spend() {
        if (copied && (spare ??= new()).Count < Spares) {
            spare.Push(this);
        }
    }

    /// <summary>Lets go of no copy that this thread let go of before: each is in use again, or spent for good.</summary>
    public static void Forget() => spare?.Clear();

    /// <summary>Makes this pipeline again what <paramref name="o"/>, a copy of it, holds; it stays a copy or not as it was.</summary>
    public void Restore(Pipeline o) {
        var was = copied;
        Fill(o);
        copied = was;
    }

    public Pipeline Copy() {
        if (spare is { Count: > 0 } s && ReferenceEquals(s.Peek().Core, Core)) {
            var p = s.Pop();
            p.Fill(this);
            return p;
        }
        return new(this);
    }

    /// <summary>Cycles through the latest retirement, saturated at <c>ulong.MaxValue</c>.</summary>
    public ulong Cycles => Saturated(Past, (ulong)retired);
    public static ulong Saturated(ulong a, ulong b) => a + b < a ? ulong.MaxValue : a + b;

    /// <summary>
    /// Updates and returns the slower path (first on ties), merging register and flag readiness and retaining shared facts. The faster is spent:
    /// a copy is let go of, to be filled again by a later <see cref="Copy"/>, so nothing may use either path after the join but the one returned.
    /// </summary>
    public static Pipeline Join(Pipeline a, Pipeline b) {
        if (b.Cycles > a.Cycles) {
            (a, b) = (b, a);
        }
        var apart = a.Past - b.Past;
        for (var r = 0; r < a.ready.Length; r++) {
            a.ready[r] = Math.Max(a.ready[r], apart < long.MaxValue ? b.ready[r] - (long)apart : 0);
        }
        a.Known.Meet(b.Known);
        if (b != a) {
            b.Spend();
        }
        return a;
    }

    /// <summary>Drains to <c>retired</c>, adds <paramref name="cycles"/> for a call, and applies call clobbers.</summary>
    public void Wait(ulong cycles) {
        Known.Return();
        Past = Saturated(Past, cycles);
        Next(retired, 0);
        Array.Fill(ready, retired);
    }

    /// <summary>The cycles at which the arguments on the stack of a call that follows another (<see cref="Follow"/>) are there; empty for any other call.</summary>
    long[] given = [];

    /// <summary>
    /// Begins a call of <paramref name="arguments"/> words that wait for the answer in rax of the call that has just returned. Nothing drains: its instructions are
    /// dispatched behind those before it, and what needs no argument runs ahead.
    /// </summary>
    /// <remarks>A clock's loop loads every argument from a place that the answer names, and takes away the time of a loop that loads one. So the first
    /// is there with the answer, and the others as soon as the core's load units give them.</remarks>
    public void Follow(int arguments) {
        var (stack, answer) = (ready[4], ready[0]);
        Array.Fill(ready, answer);
        ready[4] = stack;
        ReadOnlySpan<int> registers = [7, 6, 2, 1, 8, 9];  // rdi, rsi, rdx, rcx, r8, r9: Convention.Puck
        given = new long[Math.Max(0, arguments - registers.Length)];
        for (var k = 0; k < arguments; k++) {
            var at = Free(Core.Loads, answer, 1);
            if (k < registers.Length) ready[registers[k]] = at;
            else given[k - registers.Length] = at;
        }
        // What the calls before stored has names that this one gives to other places.
        (Known, stores) = (new(), 0);
    }

    /// <summary>Reserves the earliest cycle &gt;= <paramref name="from"/> with a unit in <paramref name="places"/> free for <paramref name="holds"/> cycles.</summary>
    long Free(int places, long from, int holds) {
        for (var at = from; ; at++) {
            for (var one = places & -places; one <= places; one <<= 1) {
                if ((one & places) == 0) {
                    continue;
                }
                var free = true;
                for (var k = 0; free && k < holds; k++) {
                    var had = busy[(at + k) & (busy.Length - 1)];
                    free = had >> Units != at + k || (had & one) == 0;
                }
                if (free) {
                    if (at + holds - 1 - Low >= busy.Length && busy.Length < Window) {
                        busy = Live(at + holds - 1);
                    }
                    for (var k = 0; k < holds; k++) {
                        ref var had = ref busy[(at + k) & (busy.Length - 1)];
                        had = (had >> Units == at + k ? had : at + k << Units) | (long)one;
                    }
                    top = Math.Max(top, at + holds - 1);
                    return at;
                }
            }
        }
    }

    /// <summary>The cycle that <see cref="took"/> is of, and how many instructions each ALU queue took in it, four bits a queue.</summary>
    long counted = -1;
    int took;

    /// <summary>The least-loaded of the ALU queues <paramref name="places"/> at <c>now</c>, and its earliest-free slot. Where each has taken all that it takes in a cycle
    /// (<see cref="Core.Takes"/>), dispatch waits for the next one with this instruction of <paramref name="counts"/> operations.</summary>
    (int Place, int Spot) Queue(int places, int counts) {
        while (true) {
            if (counted != now) {
                (counted, took) = (now, 0);
            }
            var (best, least, spot) = (-1, int.MaxValue, 0);
            var depth = Core.Depth;
            for (var one = 0; one < Core.Queues; one++) {
                if ((places >> one & 1) == 0 || (took >> 4 * one & 15) >= Core.Takes) {
                    continue;
                }
                var (wait, first) = (0, one * depth);
                for (var k = one * depth; k < one * depth + depth; k++) {
                    wait += queue[k] >= now ? 1 : 0;
                    first = queue[k] < queue[first] ? k : first;
                }
                if (wait < least) {
                    (best, least, spot) = (one, wait, first);
                }
            }
            if (best >= 0) {
                took += 1 << 4 * best;
                return (1 << best, spot);
            }
            Next(now + 1, counts);
        }
    }

    void Start(int counts) {
        // An instruction's operations all go in one cycle. That is inferred, not measured by itself: 2 xchg with 3 movs take 1.25 cycles on Steam Deck,
        // where either limit alone allows 1.2.
        var (one, width) = (Math.Min(counts, 1), Core.Operations);
        if (started + one > Core.Dispatch || filled + counts > width) {
            Next(now + (counts > width ? counts / width : 1), 0);
        }
        started += one;
        filled += Math.Min(counts, width);
        Held(ended[order % ended.Length], counts);
    }

    /// <summary>Dispatch goes on at <paramref name="cycle"/>, which already takes one instruction of <paramref name="counts"/> operations, or none.</summary>
    void Next(long cycle, int counts) => (now, started, filled) = (cycle, Math.Min(counts, 1), counts);

    void Held(long until, int counts) {
        if (until > now) {
            Next(until, counts);
        }
    }

    /// <summary>Dispatches, schedules, and retires one instruction.</summary>
    public void Run(in Instruction i, in Timing f) {
        var uses = f.Uses;
        var (reg, rm, first) = (uses.HasFlag(Uses.RegVector) ? 16 + i.Reg : i.Reg, uses.HasFlag(Uses.RmVector) ? 16 + i.Rm : i.Rm, uses.HasFlag(Uses.Vectors) ? 16 + i.First : i.First);
        var stack = i.Map == 0 ? i.Opcode is >= 0x50 and < 0x58 || i.IsCall ? -8 : i.Opcode is >= 0x58 and < 0x60 || i.IsReturn ? 8 : 0 : 0;
        Start(f.Counts);
        var (places, spot) = (f.Places, 0);
        var works = places > 0 && places <= alu;
        // A load or a store waits in a queue that serves an AGU, with the operation that it is folded into if that can go there.
        var shared = Core.Shared != 0 && (stack != 0 || i.Memory && (uses & (Uses.RmIn | Uses.RmOut)) != 0 && !(i.Map == 0 && i.Opcode == 0x8D)) ? Core.Shared : 0;
        if (works || shared != 0) {
            (var chosen, spot) = Queue(!works ? shared : (places & shared) != 0 ? places & shared : places, f.Counts);
            places = works ? chosen : places;
            Held(queue[spot], f.Counts);
        }
        var writesWhole = (uses & (Uses.RegOut | Uses.RmOut | Uses.AxOut)) != 0 && !(i.Memory && !uses.HasFlag(Uses.RegOut));
        if (writesWhole) {
            Held(wrote[writes % wrote.Length], f.Counts);
        }
        var (start, inputs) = (now, 0L);
        void In(Uses use, int r) {
            if ((uses & use) != 0) {
                inputs = Math.Max(inputs, ready[r]);
            }
        }
        In(Uses.RegIn, reg);
        In(Uses.FirstIn, first);
        In(Uses.AxIn, 0);
        In(Uses.CxIn, 1);
        In(Uses.DxIn, 2);
        In(Uses.CarryIn, Carry);
        In(Uses.FlagsIn, Flags);
        if ((uses & (Uses.FlagsIn | Uses.RegIn)) == (Uses.FlagsIn | Uses.RegIn) && f.Counts == 2) {
            inputs = Math.Max(inputs, ready[Flags] + 1);
        }
        var address = 0L;
        var (reads, stored) = (i.Memory && uses.HasFlag(Uses.RmIn) || stack == 8 && !i.IsReturn, i.Memory && uses.HasFlag(Uses.RmOut) || stack == -8);
        if (i.Memory || i.Opcode == 0x8D && i.Map == 0) {
            address = Math.Max(i.Base < 0 ? 0 : ready[i.Base], i.Index < 0 ? 0 : ready[i.Index]);
        } else {
            In(Uses.RmIn, rm);
        }
        if (i.Map == 0 && i.Opcode == 0x8D) {
            (inputs, reads, stored) = (address, false, false);
        }
        var place = stack != 0 ? new((Known[4].Of, -1, Known[4].By + (stack < 0 ? -8 : 0)), 8, default, 0) : i.Memory ? new(Known.Address(i), i.Size, (i.Base < 0 ? 0 : wroteTo[i.Base], i.Index < 0 ? 0 : wroteTo[i.Index]), i.Disp) : default(Place);
        if (!works && shared != 0) {
            queue[spot] = Math.Max(start, address);
        }
        if (reads) {
            // A mov or a pop loads into a register alone; any other load is folded into what reads it.
            var folded = stack != 8 && !(i.Map == 0 && i.Opcode == 0x8B);
            inputs = Math.Max(inputs, Load(place, Math.Max(start, address), i.Scale > 1 || uses.HasFlag(Uses.RegVector), uses.HasFlag(Uses.RegVector), folded));
        }
        var done = Math.Max(start, inputs);
        if (f.Places != 0) {
            var at = Free(places, Math.Max(start, inputs), f.Holds);
            if (works) {
                queue[spot] = at;
            }
            done = at + f.Latency;
            if (uses.HasFlag(Uses.Later)) {
                Free(Core.High.Places, done, Core.High.Holds);
            }
        }
        var whole = done + (uses.HasFlag(Uses.Later) ? 1 : 0);
        if (stored) {
            kept[stores++ % kept.Length] = (place, done);
            // Zen 4 stores 64 bytes in four steps of its two store units, one each 2 cycles (design/zen4/evex).
            if (Core.Data != 0) {
                Free(Core.Data, done, 1);
            }
            done = whole = Math.Max(done, Free(Core.Stores, Math.Max(start, address), i.Size == 64 ? 4 : 1) + 1);
        }
        void Out(Uses use, int r, long when, bool memory = false) {
            if ((uses & use) == 0 || memory) {
                return;
            }
            ready[r] = when;
            if (r < 16) {
                wroteTo[r] = order;
            }
        }
        Out(Uses.FirstOut, first, done);
        Out(Uses.RegOut, reg, whole);
        Out(Uses.RmOut, rm, done, i.Memory);
        Out(Uses.AxOut, 0, done);
        Out(Uses.DxOut, 2, whole);
        Out(Uses.CxOut, 1, done);
        Out(Uses.BxOut, 3, done);
        Out(Uses.CarryOut, Carry, done);
        Out(Uses.FlagsOut, Flags, done);
        Known.Run(i, uses);
        if (i.IsConditional) {
            judged = done;
        }
        retired = Math.Max(retired, whole);
        ended[order++ % ended.Length] = retired;
        if (writesWhole) {
            wrote[writes++ % wrote.Length] = retired;
        }
        if (i.IsJump && !i.IsConditional || i.IsCall || i.IsReturn) {
            Taken();
        }
    }

    /// <summary>Models every <see cref="Guess"/> as wrong when true and correct when false.</summary>
    public bool Fooled { get => fooled; init => fooled = value; }
    bool fooled;

    /// <summary>When <see cref="Fooled"/>, stalls dispatch until the core's <see cref="Core.Miss"/> cycles after the branch resolves.</summary>
    public void Guess() {
        if (fooled) {
            Held(judged + Core.Miss.Again, 0);
        }
    }

    /// <summary>Cycles of expected branch mispredictions not yet charged as a whole cycle.</summary>
    double owed;

    /// <summary>
    /// Charges the expected cost of a jump taken with probability <paramref name="wrong"/> against a `workload` block prediction: that share of
    /// the core's misprediction penalty, or of the wait until the jump is judged and <see cref="Core.Miss"/>'s Again cycles after where that is longer,
    /// one whole stall cycle at a time.
    /// </summary>
    public void Expect(double wrong) {
        // A wrong guess holds dispatch until the jump is judged and the core's Again cycles after, as Missed does. Where dispatch runs ahead of a chain
        // that the jump waits for, as in a loop over the bits of a number, a hold of the Penalty from dispatch is hidden behind work already dispatched.
        owed += wrong * Math.Max(Core.Miss.Penalty, judged + Core.Miss.Again - now);
        if (owed >= 1) {
            var whole = (long)owed;
            owed -= whole;
            Held(now + whole, 0);
        }
    }

    /// <summary>Stalls dispatch until the core's <see cref="Core.Miss"/> cycles after the last branch resolves for a branch misprediction, whether <see cref="Fooled"/> is set or not.</summary>
    public void Missed() => Held(judged + Core.Miss.Again, 0);

    /// <summary>Advances dispatch by one cycle if a previous branch was taken this cycle.</summary>
    public void Taken() {
        if (now == taken) {
            Next(now + 1, 0);
        }
        taken = now;
    }

    /// <summary>Returns the L1 ready cycle (<see cref="Core.Load"/>) adjusted for the newest overlap among the stores the core keeps.</summary>
    /// <remarks>Partial overlap costs <see cref="Core.Forward"/>'s split cycles after both L1 and store data are ready. A covering store with
    /// unchanged address registers and displacement forwards to a scalar load (<c>mov</c> or <paramref name="folded"/>) immediately within that row's
    /// reach, and after that row's delay beyond it. Otherwise take the later of L1 and store data plus its forwarding cycles.</remarks>
    long Load(Place p, long from, bool slower, bool vector, bool folded) {
        var (load, forward) = (Core.Load, Core.Forward);
        // Zen 4 loads 64 bytes in two steps, one each cycle and a cycle later than 32 (design/zen4/evex): of its three load units two take vectors.
        var full = p.Size == 64;
        // The arguments that no register took lie above the return address. The clock's loop has loaded them (Follow).
        if (p.Where.Of == Known.Stack && p.Where.At >= 8 && p.Where.At / 8 <= given.Length) {
            return Math.Max(from, given[p.Where.At / 8 - 1]);
        }
        var at = Free(Core.Loads, from, full ? 3 : 1) + (vector ? load.Vector : slower ? load.Scaled : load.Plain) + (full ? 1 : 0);
        for (var k = stores - 1; k >= Math.Max(0, stores - kept.Length); k--) {
            var (s, there) = kept[k % kept.Length];
            if (s.Where.Of != p.Where.Of || s.Where.Index != p.Where.Index || s.Where.At >= p.Where.At + p.Size || p.Where.At >= s.Where.At + s.Size) {
                continue;
            }
            if (s.Where.At > p.Where.At || s.Where.At + s.Size < p.Where.At + p.Size) {
                return Math.Max(at, there) + forward.Split;
            }
            if (vector || s.By != p.By || s.Disp != p.Disp) {
                return Math.Max(at, there + (vector ? forward.Vector : forward.Plain));
            }
            var (reach, after) = folded ? forward.Folded : forward.Mov;
            return stores - k <= reach ? Math.Max(from, there) : Math.Max(at, there + after);
        }
        return at;
    }
}
