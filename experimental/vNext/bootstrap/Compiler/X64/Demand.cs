namespace Puck.Compiler.X64;

/// <summary>
/// What one operation asks of physical registers beyond its operands' homes, by phase. The allocator keeps values out of what it names, the
/// emitter may use only what it names, and x86/declared holds the emitted code to it.
/// </summary>
/// <remarks>
/// Operation <c>n</c> reads its inputs at <c>2n</c> and defines its outputs at <c>2n + 1</c> (<see cref="Allocator"/>). <see cref="Read"/> holds a
/// register at the read, <see cref="Written"/> at the definition, <see cref="Clobbered"/> at both: no value of another lives there then.
/// A register mask has general registers in bits 0 to 15 and vector registers from bit 16 (<see cref="Vectors"/>), which leaves room for
/// zmm16 to zmm31 and the mask registers.
/// <see cref="Late"/>, when given, has one mask for each definition: the inputs, by index in <c>Uses</c>, read after that definition is
/// written (a memory input's base and index with it). Such an input never shares that definition's register.
/// <see cref="Temps"/> and <see cref="VectorTemps"/> are registers the operation writes and reads only within itself, as the allocator picks
/// them; they are never spilled.
/// <see cref="Inputs"/> and <see cref="Outputs"/> name, by index in <c>Uses</c> and <c>Defines</c>, the values the form takes only in registers.
/// A spilled one is loaded into a register free there before the operation, or stored from one after it
/// (<see cref="Allocator.Result.Reloads"/>); any other spilled value the form reads or writes in its slot.
/// </remarks>
public readonly record struct Demand(ulong Read = 0, ulong Written = 0, ulong Clobbered = 0, int Temps = 0, int VectorTemps = 0, ulong[]? Late = null,
    ulong Inputs = 0, ulong Outputs = 0) {
    public const int Vectors = 16;
    public static Demand None => default;

    public static ulong Bit(Gpr r) => 1UL << (int)r;
    public static ulong Bit(Xmm x) => 1UL << Vectors + (int)x;
    public static ulong Of(params Gpr[] rs) => rs.Aggregate(0UL, (m, r) => m | Bit(r));

    /// <summary>Every register the operation holds at some phase.</summary>
    public ulong Held => Read | Written | Clobbered;
    public bool Holds(Gpr r) => (Held & Bit(r)) != 0;
    public bool Holds(Xmm x) => (Held & Bit(x)) != 0;
}
