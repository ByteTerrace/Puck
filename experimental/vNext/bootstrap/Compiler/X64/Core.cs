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

/// <summary>A core's row for <paramref name="i"/>; throws if the core has none.</summary>
public delegate Timing Row(in Instruction i);

/// <summary>
/// One processor core as the price model runs code on it (<see cref="Pipeline"/>): how many instructions it starts a cycle and keeps in flight,
/// the queues before its ALUs, what a load, a forwarded store, a division and a wrong guess cost, its clock, and each instruction's row.
/// Each core is a value: <see cref="Zen2.Core"/> is the low end and <see cref="Zen4.Core"/> the upper.
/// </summary>
public sealed class Core {
    /// <summary>The core and the machine its numbers were measured on, as a reader is told.</summary>
    public required string Name { get; init; }
    /// <summary>Picoseconds that a number of cycles take, as a ratio: (2000, 7) is 3.5 GHz.</summary>
    public required (ulong Picoseconds, ulong Cycles) Clock { get; init; }
    /// <summary>Instructions dispatched a cycle; a compare fused with its jump is one.</summary>
    public required int Dispatch { get; init; }
    /// <summary>Operations (<see cref="Timing.Counts"/>) dispatched a cycle: an instruction of two may fill what fewer instructions leave.</summary>
    public required int Operations { get; init; }
    /// <summary>Instructions between dispatch and retirement (the reorder buffer).</summary>
    public required int Reorder { get; init; }
    /// <summary>Register writes between dispatch and retirement: the free registers to rename into.</summary>
    public required int Renames { get; init; }
    /// <summary>ALU scheduler queues, one before each ALU, and the entries of each. The ALUs are the lowest bits of a row's units.</summary>
    public required int Queues { get; init; }
    public required int Depth { get; init; }
    /// <summary>The units that load and the units that store, as masks over a row's units.</summary>
    public required int Loads { get; init; }
    public required int Stores { get; init; }
    /// <summary>The units on which a compare fused with its conditional jump runs.</summary>
    public required int Jumps { get; init; }
    /// <summary>Stores in flight that a later load is checked against (the store queue).</summary>
    public required int Kept { get; init; }
    /// <summary>Cycles from a load's address to its value from L1: a general register through base and displacement, through a scaled index, and a vector.</summary>
    public required (int Plain, int Scaled, int Vector) Load { get; init; }
    /// <summary>What a load costs that meets a store in flight.</summary>
    public required Forwarding Forward { get; init; }
    /// <summary>A division's latency is <c>Least</c> plus one cycle every <c>Bits</c> bits of quotient; it holds its unit <c>Held</c> cycles longer (shorter, if negative).</summary>
    public required (int Least, int Bits, int Held) Divide { get; init; }
    /// <summary>Where the high half of a widening product (<see cref="Uses.Later"/>) takes its second unit when the low half is done, and for how many cycles.</summary>
    public required (int Places, int Holds) High { get; init; }
    /// <summary>
    /// A <c>pdep</c> or <c>pext</c> takes <c>Least</c> cycles and <c>Each</c> more a set bit of its mask, and holds its unit <c>Held</c> cycles
    /// longer (shorter, if negative).
    /// </summary>
    public required (int Least, int Each, int Held) Scatter { get; init; }
    /// <summary>
    /// A wrong guess: dispatch stalls until <c>Again</c> cycles after the jump resolves, which charges <c>Penalty</c> cycles in all, and the
    /// share in percent of unresolved data jumps that fresh inputs make it guess wrong.
    /// </summary>
    public required (int Again, int Penalty, int Wrong) Miss { get; init; }
    /// <summary>Each instruction's row before the rule for VEX first sources.</summary>
    public required Row Rows { get; init; }
    /// <summary>True for an instruction that the core fuses with a conditional jump just after it.</summary>
    public required Func<Instruction, bool> Fuses { get; init; }

    /// <summary>
    /// This core guessing every jump right: a machine that met the same cases over and over until it learned them by heart, as the Steam
    /// Machine's column of spec/best.txt did. Every member is required, so one added later must be copied here.
    /// </summary>
    public Core Learned() => new() {
        Name = Name + ", its cases learned", Clock = Clock, Dispatch = Dispatch, Operations = Operations, Reorder = Reorder, Renames = Renames, Queues = Queues, Depth = Depth,
        Loads = Loads, Stores = Stores, Jumps = Jumps, Kept = Kept, Load = Load, Forward = Forward, Divide = Divide, High = High, Scatter = Scatter,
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

    /// <summary>
    /// The row of <paramref name="i"/> for the usual bits that set its time (<see cref="Hints.Widths"/>): a deposit's or extract's set mask bits,
    /// or a division's quotient bits.
    /// </summary>
    public Timing Sized(in Instruction i, in Timing f, int bits) => i is { Map: 2, Opcode: 0xF5 } ? Deposited(f, bits) : Divided(f, bits);

    /// <summary>Picoseconds that <paramref name="cycles"/> take, truncated, or <c>ulong.MaxValue</c> where the product would not fit.</summary>
    public ulong Picoseconds(ulong cycles) => cycles > ulong.MaxValue / Clock.Picoseconds ? ulong.MaxValue : cycles * Clock.Picoseconds / Clock.Cycles;

    /// <summary>Cycles a nanosecond.</summary>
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
