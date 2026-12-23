namespace Puck.Compiler.X64;

/// <summary>Register, flag and r/m operand reads and writes, including delayed product results.</summary>
[Flags]
public enum Uses {
    None = 0, RegIn = 1, RegOut = 2, RmIn = 4, RmOut = 8, FirstIn = 16, FirstOut = 32, AxIn = 64, AxOut = 128, DxIn = 256, DxOut = 512, CxIn = 1024,
    CarryIn = 2048, CarryOut = 4096, FlagsIn = 8192, FlagsOut = 16384, RegVector = 32768, RmVector = 65536, Vectors = RegVector | RmVector,
    /// <summary>High half of a widening product (<c>rdx</c>/<c>reg</c>) is ready one cycle after the low half.</summary>
    Later = 131072,
    /// <summary>Writes <c>rcx</c> and <c>rbx</c> without naming them (<c>cpuid</c>).</summary>
    CxOut = 262144, BxOut = 524288,
    Sets = CarryOut | FlagsOut, Changes = RmIn | RmOut | Sets,
}

/// <summary>
/// A core's row for one instruction: latency in cycles, the units that may run it (a mask over the core's own units), operand uses, cycles it
/// holds its unit and operations to dispatch (0 for a jump fused with what is before it).
/// </summary>
public readonly record struct Timing(int Latency, int Places, Uses Uses, int Holds = 1, int Counts = 1);

/// <summary>Returns a core's timing entry for <paramref name="i"/>; throws if the core has none.</summary>
public delegate Timing Row(in Instruction i);

/// <summary>
/// Describes a processor core for the timing model (<see cref="Pipeline"/>): dispatch widths, in-flight capacities,
/// ALU queues, load/forwarding/division/misprediction costs, clock ratio, and per-instruction timing entries.
/// <see cref="Zen2.Core"/> is the baseline target and <see cref="Zen4.Core"/> is the upper target.
/// </summary>
public sealed class Core {
    /// <summary>Gets the core and machine description used for display.</summary>
    public required string Name { get; init; }
    /// <summary>Gets the picoseconds per cycle count as a ratio (for example <c>(2000, 7)</c> is 3.5 GHz).</summary>
    public required (ulong Picoseconds, ulong Cycles) Clock { get; init; }
    /// <summary>Gets instructions dispatched per cycle; a fused compare and jump counts as one.</summary>
    public required int Dispatch { get; init; }
    /// <summary>Gets operations (<see cref="Timing.Counts"/>) dispatched per cycle; a two-op instruction can fill slots left by fewer instructions.</summary>
    public required int Operations { get; init; }
    /// <summary>Gets instructions held between dispatch and retirement (the reorder buffer).</summary>
    public required int Reorder { get; init; }
    /// <summary>Gets register writes held between dispatch and retirement (physical rename registers).</summary>
    public required int Renames { get; init; }
    /// <summary>Gets the number of ALU scheduler queues (one per ALU). ALUs occupy the lowest bits of a row's unit mask.</summary>
    public required int Queues { get; init; }
    public required int Depth { get; init; }
    /// <summary>Gets the most instructions that one of those queues takes in a cycle.</summary>
    public required int Takes { get; init; }
    /// <summary>Gets the mask of those queues in which loads and stores wait too, until their address is there, or 0 where they have queues of their own.</summary>
    public required int Shared { get; init; }
    /// <summary>Gets the unit masks for loads and stores.</summary>
    public required int Loads { get; init; }
    public required int Stores { get; init; }
    /// <summary>Gets the unit mask of which every store takes one for a cycle beside its store unit, or 0 for none.</summary>
    public required int Data { get; init; }
    /// <summary>Gets the unit mask on which a fused compare and conditional jump runs.</summary>
    public required int Jumps { get; init; }
    /// <summary>Gets the number of in-flight stores checked against later loads (the store queue).</summary>
    public required int Kept { get; init; }
    /// <summary>Gets L1 load latencies in cycles: base+displacement GPR load, scaled-index GPR load, and vector load.</summary>
    public required (int Plain, int Scaled, int Vector) Load { get; init; }
    /// <summary>Gets store-to-load forwarding costs.</summary>
    public required Forwarding Forward { get; init; }
    /// <summary>Gets division timing: <c>Least</c> cycles plus one cycle per <c>Bits</c> quotient bits, holding the unit <c>Held</c> extra cycles (or fewer when negative).</summary>
    public required (int Least, int Bits, int Held) Divide { get; init; }
    /// <summary>Gets where and how long the high half of a widening product (<see cref="Uses.Later"/>) occupies a second unit after the low half completes.</summary>
    public required (int Places, int Holds) High { get; init; }
    /// <summary>
    /// Gets <c>pdep</c>/<c>pext</c> timing: <c>Least</c> cycles plus <c>Each</c> cycle per set mask bit, holding the unit <c>Held</c> extra cycles
    /// (or fewer when negative).
    /// </summary>
    public required (int Least, int Each, int Held) Scatter { get; init; }
    /// <summary>
    /// Gets branch misprediction timing: dispatch stalls for <c>Again</c> cycles after resolution (<c>Penalty</c> cycles total),
    /// and <c>Wrong</c> is the percentage of unresolved data branches mispredicted on unseen inputs.
    /// </summary>
    public required (int Again, int Penalty, int Wrong) Miss { get; init; }
    /// <summary>Gets each instruction's timing entry before applying VEX first-source rules.</summary>
    public required Row Rows { get; init; }
    /// <summary>Gets the predicate identifying instructions fused with an immediately following conditional jump.</summary>
    public required Func<Instruction, bool> Fuses { get; init; }

    /// <summary>
    /// Returns a copy of this core assuming zero branch mispredictions (matching the repeated-input column of <c>spec/best.txt</c>).
    /// Every member is required, so new properties must be copied here.
    /// </summary>
    public Core Learned() => new() {
        Name = Name + ", its cases learned", Clock = Clock, Dispatch = Dispatch, Operations = Operations, Reorder = Reorder, Renames = Renames, Queues = Queues, Depth = Depth, Takes = Takes, Shared = Shared,
        Loads = Loads, Stores = Stores, Data = Data, Jumps = Jumps, Kept = Kept, Load = Load, Forward = Forward, Divide = Divide, High = High, Scatter = Scatter,
        Miss = (0, 0, 0), Rows = Rows, Fuses = Fuses,
    };

    /// <summary>
    /// The timing of <paramref name="i"/>. A VEX operation on vectors reads its first source from VEX.vvvv and not its destination, except the
    /// forms whose vvvv the ISA reserves (<see cref="Instruction.Reserved"/>), which name no first source.
    /// </summary>
    public Timing Of(in Instruction i) {
        var t = Rows(i);
        if ((uint)t.Places >= 1u << Pipeline.Units) {
            throw new InvalidOperationException($"{Name} runs opcode {i.Map}/0x{i.Opcode:x2} on units 0x{t.Places:x}, past the {Pipeline.Units} a pipeline keeps");
        }
        return i.Vex && t.Uses.HasFlag(Uses.RegIn) && t.Uses.HasFlag(Uses.RegVector) && !i.Reserved ? t with { Uses = t.Uses & ~Uses.RegIn | Uses.FirstIn } : t;
    }

    /// <summary>Timings for a block: an instruction that <see cref="Fuses"/> takes its jump with it to <see cref="Jumps"/>, and the jump costs nothing more.</summary>
    public Timing[] Of(ReadOnlySpan<Instruction> steps) {
        var forms = new Timing[steps.Length];
        for (var k = 0; k < steps.Length; k++) {
            forms[k] = Of(steps[k]);
            if (k > 0 && steps[k].IsConditional && Fuses(steps[k - 1])) {
                (forms[k - 1], forms[k]) = (forms[k - 1] with { Places = Jumps }, forms[k] with { Latency = 0, Places = 0, Counts = 0 });
            }
        }
        return forms;
    }

    /// <summary>A division's row for a quotient of <paramref name="bits"/> bits, whatever its sign, operand width or divisor.</summary>
    public Timing Divided(in Timing f, int bits) => f with { Latency = Divide.Least + bits / Divide.Bits, Holds = Divide.Least + bits / Divide.Bits + Divide.Held };

    /// <summary>A <c>pdep</c> or <c>pext</c> row for a mask of <paramref name="ones"/> set bits.</summary>
    public Timing Deposited(in Timing f, int ones) => f with { Latency = Scatter.Least + Scatter.Each * ones, Holds = Scatter.Least + Scatter.Each * ones + Scatter.Held };

    /// <summary>Returns the timing entry for <paramref name="i"/> using the average bit count (<see cref="Hints.Widths"/>): set mask bits for <c>pdep</c>/<c>pext</c>, or quotient bits for division.</summary>
    public Timing Sized(in Instruction i, in Timing f, int bits) => i is { Map: 2, Opcode: 0xF5 } ? Deposited(f, bits) : Divided(f, bits);

    /// <summary>Returns truncated picoseconds for <paramref name="cycles"/>, or <see cref="ulong.MaxValue"/> on overflow.</summary>
    public ulong Picoseconds(ulong cycles) => cycles > ulong.MaxValue / Clock.Picoseconds ? ulong.MaxValue : cycles * Clock.Picoseconds / Clock.Cycles;

    /// <summary>Gets clock frequency in cycles per nanosecond (GHz).</summary>
    public double Gigahertz => Clock.Cycles * 1000.0 / Clock.Picoseconds;
}

/// <summary>What a load costs that meets a store in flight (<see cref="Core.Forward"/>).</summary>
/// <param name="Split">Cycles after both the load's address and the store's data are ready, for a load that covers only part of the store.</param>
/// <param name="Mov">
/// For a scalar load into a register alone (mov, pop) that a covering store with the same address registers and displacement meets: how many
/// stores back, that one counted, it takes the store's data for nothing, and the cycles after the store's data from further back.
/// </param>
/// <param name="Folded">The same for a scalar load folded into another instruction (an ALU op, cmp, test, mul, mulx).</param>
/// <param name="Plain">Cycles after the store's data for a covering scalar load through other address registers.</param>
/// <param name="Vector">Cycles after the store's data for a covering vector load.</param>
public readonly record struct Forwarding(int Split, (int Reach, int After) Mov, (int Reach, int After) Folded, int Plain, int Vector);
