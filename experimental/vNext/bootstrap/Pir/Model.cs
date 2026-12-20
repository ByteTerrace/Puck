using System.Numerics;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>A PIR type: a kind (spec/pir.md §2), or a vector of 2 to 4 of one. <c>ptr</c> is a CPU address, only in sim, present and node code.</summary>
public sealed record PType(Kind Kind, int Lanes = 1) {
    public bool IsVector => Lanes > 1;
    public PType Element => this with { Lanes = 1 };
    public static PType Of(Kind k) => new(k);
    public static PType Vec(Kind k, int n) => new(k, n);
    public static readonly PType Bool = new(Kind.Bool), I32 = new(Kind.I32), U32 = new(Kind.U32), Float32 = new(Kind.Float32), Ptr = new(Kind.Ptr), Fixed64 = new(Kind.Fixed64);

    public bool IsFloat => Kind.IsFloat;
    public bool IsFixed => Kind.IsFixed;
    public bool IsInt => Kind.IsInt;
    public bool IsSigned => Kind.IsSigned;
    public bool IsNumeric => IsFloat || IsFixed || IsInt || Kind == Kind.Snorm16;
    /// <summary>The bits one lane's value takes.</summary>
    public int Width => Kind.Size * 8;

    public override string ToString() => Lanes == 1 ? Kind.Name : $"{Kind.Name}x{Lanes}";
}

/// <summary>An SSA value: its name (without the %) and its type.</summary>
public sealed record Value(string Name, PType Type) {
    public override string ToString() => "%" + Name;
}

/// <summary>Where a GPU entry's parameter comes from or its result goes (spec/pir.md §5).</summary>
public sealed record Binding(string Builtin, int Location = -1) {
    public static Binding At(int location) => new("location", location);
    public override string ToString() => Location >= 0 ? $"@location({Location})" : "@" + Builtin;
}

/// <summary>
/// What a function does, as a set, and one may call another whose effect its own holds (spec/pir.md §4): <c>Sim</c> reaches memory
/// through its parameters, <c>Floats</c> computes in floats, <c>Present</c> does both and <c>Node</c> everything a CPU does.
/// </summary>
[Flags]
public enum Effect { Pure = 0, Sim = 1, Floats = 2, Present = Sim | Floats, Node = 4 | Present, Gpu = 8 | Floats }
public enum Stage { None, Vertex, Fragment, Compute }

/// <summary>A region: a block with parameters, ending in its terminator (spec/pir.md §2).</summary>
public sealed record Region(Seq<Value> Params, Seq<Instr> Body);

/// <summary>A place in the source, for a person: it says nothing of what the code does, so all of them are equal.</summary>
public readonly record struct Mark(int At) {
    public bool Equals(Mark other) => true;
    public override int GetHashCode() => 0;
}

/// <summary>An instruction. Each record is one operation; spec/pir.md §3 gives each its text form and meaning.</summary>
public abstract record Instr {
    /// <summary>The statement it was made for. Two that do the same are equal wherever they stand.</summary>
    public Mark Mark { get; init; }
    /// <summary>The values this instruction defines.</summary>
    public virtual IEnumerable<Value> Defines => [];
    /// <summary>The values it uses, outside its regions.</summary>
    public virtual IEnumerable<Value> Uses => [];
    public virtual IEnumerable<Region> Regions => [];
    public bool IsTerminator => this is Yield or Next or Return;
}

/// <summary>
/// A literal, one entry per lane, as its bits: an integer or a fixed value's raw two's complement, a float's IEEE
/// bits, a bool's 0 or 1 (the low bits of the u128).
/// </summary>
public sealed record Const(Value Result, Seq<UInt128> Lanes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

public enum Arith { Add, Sub, Mul, Div, Rem, Min, Max, And, Or, Xor, Shl, Shr, Rotl, Rotr }
public enum Mode { Proved, Wrap, Sat }

/// <summary><c>add sub mul</c> carry a mode for integers (spec/arithmetic.md §3); a vector op a scalar broadcasts.</summary>
public sealed record Binary(Value Result, Arith Op, Mode Mode, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>The whole product of two 64-bit integers: u64 × u64 is a u128, and i64 × i64 an i128; or the u128 of two u64 multiplied without carries (spec/pir.md §3.5).</summary>
public sealed record MultiplyWide(Value Result, Value A, Value B, bool Carryless = false) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>CRC-32C of a state, a u32, and the eight bytes of a u64 after it (spec/arithmetic.md §3).</summary>
public sealed record Checksum(Value Result, Value State, Value Word) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [State, Word];
}

/// <summary>
/// One step of an addition or, when <see cref="Borrow"/>, a subtraction longer than a word (spec/pir.md §3.5): <c>a + b + in</c>
/// or <c>a - b - in</c> on u64, its low 64 bits and what it carries out or borrows.
/// </summary>
public sealed record Carry(Value Result, Value Out, bool Borrow, Value A, Value B, Value In) : Instr {
    public override IEnumerable<Value> Defines => [Result, Out];
    public override IEnumerable<Value> Uses => [A, B, In];
}

/// <summary>The last four read a word as bits: its bytes in the other order, its ones, and the zeros above and below them (spec/arithmetic.md §3).</summary>
public enum UnaryOp { Neg, Abs, Sqrt, Isqrt, Not, Bswap, Popcount, Lzcnt, Tzcnt, Direction }

/// <summary>What only a shader computes, over floats: bits that each device may round its own way (spec/pir.md §6). Floor and nearest give the whole number, the last that there is for one past it.</summary>
public enum ShadeOp { Sqrt, Sin, Cos, Atan2, Pow, Exp, Fract, SmoothStep, Floor, Nearest }

public sealed record Shade(Value Result, ShadeOp Op, Seq<Value> Args) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Args;
}

public sealed record Unary(Value Result, UnaryOp Op, Value A) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A];
}

public enum Cmp { Eq, Ne, Lt, Le, Gt, Ge }

public sealed record Compare(Value Result, Cmp Op, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

public sealed record Select(Value Result, Value Cond, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Cond, A, B];
}

public sealed record Clamp(Value Result, Value X, Value Lo, Value Hi) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [X, Lo, Hi];
}

/// <summary>
/// Conversions: <c>convert</c> is the exact or defined conversion for the pair; <c>round</c>/<c>floor</c> take a
/// fixed value to an integer; <c>narrow</c> saturates and <c>wrap</c> keeps the low bits (spec/arithmetic.md).
/// </summary>
public enum ConvertOp { Convert, Round, Floor, Narrow, Wrap, Raw }

public sealed record Conversion(Value Result, ConvertOp Op, Value A) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A];
}

/// <summary>
/// A fact the front end proved (spec/pir.md §3.3): the result is <see cref="A"/> unchanged, and lies from
/// <see cref="Low"/> to <see cref="High"/> (an integer's value, a fixed's raw value), and is not zero when
/// <see cref="NotZero"/> says so. The fact holds where the result is visible, so a condition's proof stays in its arm:
/// the π-nodes of Bodík, Gupta and Sarkar, <i>ABCD</i>, PLDI 2000.
/// </summary>
public sealed record Prove(Value Result, Value A, BigInteger Low, BigInteger High, bool NotZero) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A];
}

public sealed record Construct(Value Result, Seq<Value> Parts) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Parts;
}

public sealed record Extract(Value Result, Value Vector, int Lane) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Vector];
}

public sealed record Insert(Value Result, Value Vector, int Lane, Value Part) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Vector, Part];
}

/// <summary>A CPU load of the result's type from <c>address + offset</c> (little-endian, spec/layout.md).</summary>
public sealed record Load(Value Result, Value Address, int Offset) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address];
}

public sealed record Store(Value Stored, Value Address, int Offset) : Instr {
    public override IEnumerable<Value> Uses => [Stored, Address];
}

/// <summary>What an <see cref="Atomic"/> leaves in memory: the operand, the sum, or the operand where the word was as expected.</summary>
public enum AtomicOp { Exchange, Add, SwapIf }

/// <summary>
/// Node code only (spec/pir.md §3.4): reads a u32 or u64 word and writes it as one step, in the one order every thread
/// sees. The result is the word that was there.
/// </summary>
public sealed record Atomic(Value Result, AtomicOp Op, Value Address, int Offset, Value? Expected, Value Operand) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Expected is null ? [Address, Operand] : [Address, Expected, Operand];
    /// <summary>An operation's name in the text form, and in the language.</summary>
    public static string Name(AtomicOp op) => op switch { AtomicOp.Exchange => "exchange", AtomicOp.Add => "add", _ => "swap_if" };
}

public enum Sha256Op { Rnds2, Msg1, Msg2 }

/// <summary>
/// Node code only (spec/pir.md §3.6): one of the processor's SHA-256 steps on <c>u32x4</c>. Not every processor has them, so the
/// code around one asks <see cref="CpuId"/> first.
/// </summary>
public sealed record Sha256Step(Value Result, Sha256Op Op, Seq<Value> Words) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Words;
    public static int Takes(Sha256Op op) => op == Sha256Op.Rnds2 ? 3 : 2;
}

/// <summary>Node code only: what the processor says of itself, as (eax, ebx, ecx, edx) for a leaf and a subleaf.</summary>
public sealed record CpuId(Value Result, Value Leaf, Value Subleaf) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Leaf, Subleaf];
}

/// <summary>Node code only: the state enabled by the OS (XGETBV with ECX = 0). Requires CPUID.1:ECX.OSXSAVE.</summary>
public sealed record Xcr0(Value Result) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>An address a constant number of bytes past another.</summary>
public sealed record Offset(Value Result, Value Address, int Bytes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address];
}

/// <summary>A member of the function's push block, by name (its offset and type are the block's).</summary>
public sealed record PushLoad(Value Result, string Block, string Member) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>Ends a fragment without a colour: the last of an <c>if</c> that gives nothing (spec/pir.md §5).</summary>
public sealed record Discard : Instr;

/// <summary>The index-th u32 of the buffer that holds what the frame shows (spec/frame.md §3).</summary>
public sealed record ShownLoad(Value Result, Value Index) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Index];
}

public sealed record Call(Seq<Value> Results, string Callee, Seq<Value> Args) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => Args;
}

/// <summary>How the answers to an <see cref="If"/> come out. It says what the question costs, never what it gives.</summary>
public enum Answers {
    /// <summary>The processor learns them.</summary>
    Learnt,
    /// <summary>The program chooses by its data between two ways that both go on, so the processor may guess wrong.</summary>
    Guessed,
    /// <summary>The compiler asks for itself, as whether a sum fits one word, and nearly always the first arm runs.</summary>
    Mostly,
}

/// <summary>A structured conditional; its results are the values the taken region yields (the merge).</summary>
public sealed record If(Seq<Value> Results, Value Cond, Region Then, Region? Else) : Instr {
    public Answers Answers { get; init; }
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => [Cond];
    public override IEnumerable<Region> Regions => Else is null ? [Then] : [Then, Else];
}

/// <summary>Ends the program: nothing after it runs. The address is that of a text that says where, ended by a zero.</summary>
public sealed record Fault(Value At) : Instr {
    public override IEnumerable<Value> Uses => [At];
}

/// <summary>
/// A bounded loop: the body runs at least once and at most <see cref="Bound"/> times, or with 0 as long as it goes on. Its parameters are the
/// iteration index (when <see cref="Index"/> is set) then the carried values; <see cref="Next"/> ends it, and the
/// loop's results are the values the last <c>next</c> gave.
/// </summary>
public sealed record Loop(Seq<Value> Results, bool Index, long Bound, Seq<Value> Inits, Region Body, bool Ends = false) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => Inits;
    public override IEnumerable<Region> Regions => [Body];
}

public sealed record Yield(Seq<Value> Values) : Instr {
    public override IEnumerable<Value> Uses => Values;
}

/// <summary>Ends a loop body: iterate again with these values (while <see cref="While"/> holds, and the bound allows).</summary>
public sealed record Next(Seq<Value> Values, Value? While) : Instr {
    public override IEnumerable<Value> Uses => While is null ? Values : [.. Values, While];
}

public sealed record Return(Seq<Value> Values) : Instr {
    public override IEnumerable<Value> Uses => Values;
}

/// <summary>
/// CPU code only (spec/pir.md §3.2). One element of a read-only table: <c>@table[index]</c>. The front end proves the
/// index in range. Allowed wherever CPU code is, pure code included: the bytes never change.
/// </summary>
public sealed record Lookup(Value Result, string Table, Value Index) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Index];
}

/// <summary>Node code only: the address of a table, a data cell or a CPU function in its declared convention.</summary>
public sealed record AddressOf(Value Result, string Symbol) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>Node code only: a block of <see cref="Bytes"/> zeroed bytes in the function's frame, 16-aligned.</summary>
public sealed record Stack(Value Result, int Bytes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>An address a number of strides past another: <c>address + index × stride</c>, modulo 2^64.</summary>
public sealed record Indexed(Value Result, Value Address, Value Count, int Stride) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address, Count];
}

/// <summary>Node code only: a call through an address, by a named convention (a HostTable entry, or a foreign function).</summary>
public sealed record CallPointer(Seq<Value> Results, Convention Convention, bool Variadic, Value Target, Seq<Value> Args) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => [Target, .. Args];
}

/// <summary>A push block: members at explicit offsets, which the gpu layout rule must give (spec/layout.md §2).</summary>
public sealed record PushBlock(string Name, int Size, Seq<PushMember> Members);
public sealed record PushMember(int Offset, string Name, PType Type);

/// <summary>A function: its body is a region whose parameters are the function's.</summary>
public sealed record Function(
    string Name,
    Seq<Binding?> ParamBindings,
    Seq<PType> Results,
    Seq<Binding?> ResultBindings,
    Effect Effect,
    Stage Stage,
    string? Push,
    Region Body,
    Seq<int> LocalSize) {
    public Seq<Value> Params => Body.Params;
    /// <summary>The convention it is entered by: Puck's, or a foreign one for a function the OS or a driver calls
    /// (spec/abi.md §2, inbound), whose address <see cref="AddressOf"/> gives.</summary>
    public Convention Inbound { get; init; } = Convention.Puck;
}

/// <summary>A read-only table in the image's const section: <see cref="Values"/> as bits, one per element.</summary>
public sealed record Table(string Name, PType Element, Seq<UInt128> Values);

/// <summary>
/// A function this module calls and does not define (spec/pir.md §3.2). A Puck external is another module's export
/// (<see cref="Library"/> is the module, <see cref="Symbol"/> the export); a foreign one is a system library's, which
/// only an executable may import (spec/image.md §1: images import nothing from the OS).
/// </summary>
public sealed record External(string Name, Convention Convention, string Library, string Symbol, string? Version, Seq<PType> Params, Seq<PType> Results, bool Variadic, Effect Effect);

public sealed record Module(string Name, Seq<PushBlock> PushBlocks, Seq<Function> Functions) {
    public Seq<Table> Tables { get; init; } = Seq<Table>.Empty;
    /// <summary>64-byte writable cells the stub owns, one per mapped binding (spec/abi.md §7).</summary>
    public Seq<string> Cells { get; init; } = Seq<string>.Empty;
    public Seq<External> Externals { get; init; } = Seq<External>.Empty;
}
