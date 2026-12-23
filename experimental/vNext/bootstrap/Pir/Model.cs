using System.Numerics;
using Puck.Formats;

namespace Puck.Pir;

/// <summary>Represents a PIR scalar or vector (2–4 lanes, or the 32 bytes of <see cref="Full"/>, which only a pass of the back end makes) type. <c>ptr</c> is a CPU address valid only in simulation, present, and node code.</summary>
public sealed record PType(Kind Kind, int Lanes = 1) {
    public bool IsVector => Lanes > 1;
    public PType Element => this with { Lanes = 1 };
    public static PType Of(Kind k) => new(k);
    public static PType Vec(Kind k, int n) => new(k, n);
    /// <summary>The 32 bytes that the compiler runs steps of a loop in, by what one lane holds: <c>u8x32</c>, <c>u16x16</c> or <c>u32x8</c>.</summary>
    public static PType Full(Kind k) => k is Kind.U8 or Kind.U16 or Kind.U32 or Kind.U64 ? new(k, 32 / k.Size) : throw new ArgumentOutOfRangeException(nameof(k));
    public bool IsFull => Kind is Kind.U8 or Kind.U16 or Kind.U32 or Kind.U64 && Lanes == 32 / Kind.Size;
    /// <summary>The type that a function leaves open as the <paramref name="at"/>-th <see cref="AnyType"/> among its <see cref="Function.Takes"/>.</summary>
    public static PType Open(int at) => new(Kind.Open) { At = at };
    public bool IsOpen => Kind == Kind.Open;
    /// <summary>Gets which type of the function an open one is, else 0.</summary>
    public int At { get; init; }
    public static readonly PType Bool = new(Kind.Bool), I32 = new(Kind.I32), U32 = new(Kind.U32), Float32 = new(Kind.Float32), Ptr = new(Kind.Ptr), Fixed64 = new(Kind.Fixed64);

    /// <summary>The 64-bit words of a <see cref="IsWide"/> number.</summary>
    public const int WideWords = 4;
    /// <summary>Gets whether this is an integer of 256 bits. The source has such numbers; PIR has their words, and no value of this type.</summary>
    public bool IsWide => Kind.IsWide;
    public bool IsFloat => Kind.IsFloat;
    public bool IsFixed => Kind.IsFixed;
    public bool IsInt => Kind.IsInt;
    public bool IsSigned => Kind.IsSigned;
    public bool IsNumeric => IsFloat || IsFixed || IsInt || Kind == Kind.Snorm16;
    /// <summary>True for shader values, including the two-word scalar used by exact formulas.</summary>
    public bool OnGpu => Kind is Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32 or Kind.I64 or Kind.U64 or Kind.Fixed64 or Kind.Unit64 || Width == 128 && !IsVector && IsInt;
    /// <summary>Gets the width of one scalar lane, in bits.</summary>
    public int Width => Kind.Size * 8;
    /// <summary>Gets the ABI scalar kind of this type (<c>spec/abi.md</c> §4), or <see langword="null"/> if it has none.</summary>
    public Kind? Abi => Kind switch {
        Kind.Fixed64 or Kind.Unit64 => Kind.I64, Kind.Fixed32 => Kind.I32, Kind.Snorm16 => Kind.I16,
        Kind.I128 or Kind.U128 or Kind.I256 or Kind.U256 or Kind.Float16 or Kind.Open => null,
        Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.Float32 or Kind.Ptr => Kind,
    };
    /// <summary>Gets the registers of this number in a signature: one for each lane, and for an integer of more than 64 bits one for each word, the lowest first. Null for what cannot cross.</summary>
    public Kind[]? Words {
        get {
            Kind[]? lane = Kind.IsInt && Kind.Size > Kind.U64.Size ? [.. Enumerable.Repeat(Kind.U64, Kind.Size / Kind.U64.Size)] : Abi is { } k ? [k] : null;
            return lane is null ? null : [.. Enumerable.Repeat(lane, Lanes).SelectMany(l => l)];
        }
    }

    public override string ToString() => IsOpen ? $"{Kind.Name}{At}" : Lanes == 1 ? Kind.Name : $"{Kind.Name}x{Lanes}";
}

/// <summary>Represents an SSA value identified by name (without <c>%</c>) and type.</summary>
public sealed record Value(string Name, PType Type) {
    public override string ToString() => "%" + Name;
}

/// <summary>Describes the built-in or numbered location binding on a GPU stage entry parameter or result.</summary>
public sealed record Binding(string Builtin, int Location = -1) {
    public static Binding At(int location) => new("location", location);
    public override string ToString() => Location >= 0 ? $"@{Builtin}({Location})" : "@" + Builtin;
}

/// <summary>
/// Bitmask of capabilities permitted in a function. A caller must include every effect of each callee.
/// </summary>
/// <remarks>
/// <see cref="Sim"/> accesses memory through parameters; <see cref="Floats"/> permits floating-point arithmetic;
/// <see cref="Present"/> combines both; <see cref="Node"/> adds raw OS and thread access.
/// </remarks>
[Flags]
public enum Effect { Pure = 0, Sim = 1, Floats = 2, Present = Sim | Floats, Node = 4 | Present, Gpu = 8 | Floats }
public enum Stage { None, Vertex, Fragment, Compute }

/// <summary>Represents a basic block with parameters and instructions ending in a terminator.</summary>
public sealed record Region(Seq<Value> Params, Seq<Instr> Body);

/// <summary>Stores a diagnostic source position excluded from instruction equality and hashing.</summary>
/// <param name="At">The statement. For an instruction that stands in a caller of its function, the statement of that call.</param>
/// <param name="In">The function that wrote an instruction which stands in a caller, or null.</param>
/// <param name="Of">The statement of that function.</param>
public readonly record struct Mark(int At, string? In = null, int Of = 0) {
    public bool Equals(Mark other) => true;
    public override int GetHashCode() => 0;
}

/// <summary>Base record for all PIR instructions.</summary>
public abstract record Instr {
    /// <summary>Gets the source position marker associated with this instruction.</summary>
    public Mark Mark { get; init; }
    /// <summary>Gets the SSA values defined by this instruction.</summary>
    public virtual IEnumerable<Value> Defines => [];
    /// <summary>Gets the SSA values read directly by this instruction (excluding nested regions).</summary>
    public virtual IEnumerable<Value> Uses => [];
    public virtual IEnumerable<Region> Regions => [];
    public bool IsTerminator => this is Yield or Next or Return;
}

/// <summary>
/// Defines a scalar or vector constant, with one <see cref="UInt128"/> bit pattern per lane.
/// </summary>
/// <remarks>
/// Uses the low bits of each lane. Stores two's-complement raw bits for integers and fixed-point numbers, IEEE-754 bits for floats, and <c>0</c>/<c>1</c> for <c>bool</c>.
/// </remarks>
public sealed record Const(Value Result, Seq<UInt128> Lanes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

public enum Arith { Add, Sub, Mul, Div, Rem, Min, Max, And, Or, Xor, Shl, Shr, Rotl, Rotr }
/// <summary>
/// States how an integer result that overflows is handled. <c>Proved</c> asserts the exact result fits without loss.
/// Left shifts that may lose bits or the sign use <c>Wrap</c>. The interpreter rejects a claim that does not hold.
/// </summary>
public enum Mode { Proved, Wrap, Sat }

/// <summary>Performs a binary arithmetic or bitwise operation. Integer add, subtract, multiply and left shift carry an overflow mode. Scalar operands broadcast when paired with a vector.</summary>
public sealed record Binary(Value Result, Arith Op, Mode Mode, Value A, Value B) : Instr {
    /// <summary>Gets the mean quotient bit width from <c>workload</c> cases for integer division or remainder, or <see langword="null"/> if unmeasured. Used only by timing estimates.</summary>
    public int? Bits { get; init; }
    /// <summary>Gets the fraction of <c>workload</c> cases in which a <c>bool</c> result held, or <see langword="null"/> if unmeasured. Used only by timing estimates.</summary>
    public double? Holds { get; init; }
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>Multiplies matching <c>u64</c> or <c>i64</c> operands into <c>u128</c> or <c>i128</c> respectively. Carry-less multiplication uses <c>u64</c> inputs and returns <c>u128</c>.</summary>
public sealed record MultiplyWide(Value Result, Value A, Value B, bool Carryless = false) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>
/// Deposits the low bits of <see cref="Bits"/> at the set bits of <see cref="Mask"/>, lowest first, and clears the rest (x86 <c>PDEP</c>), or with
/// <see cref="Extracts"/> gathers the bits of <see cref="Bits"/> under the set bits of <see cref="Mask"/> into the low bits, lowest first (<c>PEXT</c>).
/// Operands and result are one <c>u32</c> or <c>u64</c> type.
/// </summary>
public sealed record Deposit(Value Result, Value Bits, Value Mask, bool Extracts = false) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Bits, Mask];
}

/// <summary>
/// Any bitwise function of three vectors, given by its table: a result bit is bit <c>4a + 2b + c</c> of <see cref="Table"/> for the bits <c>a</c>,
/// <c>b</c> and <c>c</c> at its place (x86 <c>vpternlog</c>). An operand that is a scalar stands for all lanes.
/// </summary>
/// <remarks>Only the back end makes one, in code for ISA 2, so no text of a module holds it.</remarks>
public sealed record Ternary(Value Result, byte Table, Value A, Value B, Value C) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B, C];

    /// <summary>The table of the same function with its first operand and its second or third exchanged.</summary>
    public static byte Exchanged(byte table, bool third) {
        var other = 0;
        for (var i = 0; i < 8; i++) {
            var to = third ? i & 2 | (i & 1) << 2 | i >> 2 : i & 1 | (i & 2) << 1 | (i & 4) >> 1;
            other |= (table >> i & 1) << to;
        }
        return (byte)other;
    }
}

/// <summary>Whether two vectors of 32 bytes (<see cref="PType.Full"/>) are the same, lane by lane: every bit of the lane set, or none.</summary>
public sealed record MatchLanes(Value Result, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>Takes each lane of <c>A</c> where every bit of the mask's lane is set, and of <c>B</c> where none is.</summary>
public sealed record BlendLanes(Value Result, Value Mask, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Mask, A, B];
}

/// <summary>What <see cref="GatherLanes"/> makes of all lanes.</summary>
public enum Gather {
    /// <summary>The sums of the lanes in each eight bytes, a <c>u64x4</c>.</summary>
    Sum,
    /// <summary>The top bit of each byte, the first byte's lowest, a <c>u32</c>.</summary>
    Bits,
    /// <summary>The least lane.</summary>
    Least,
}

/// <summary>One value of all lanes of 32 bytes (<see cref="PType.Full"/>).</summary>
public sealed record GatherLanes(Value Result, Gather How, Value A) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A];
}

/// <summary>
/// Whether the <see cref="SizeA"/> bytes from <see cref="A"/> on and the <see cref="SizeB"/> bytes from <see cref="B"/> on have none in common. Only the compiler asks this,
/// to choose between two bodies that leave the same results, so that no result depends on where memory lies.
/// </summary>
public sealed record Disjoint(Value Result, Value A, Value SizeA, Value B, Value SizeB) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, SizeA, B, SizeB];
}

/// <summary>Updates CRC-32C state <see cref="State"/> (<c>u32</c>) with 8 little-endian bytes from <see cref="Word"/> (<c>u64</c>).</summary>
public sealed record Checksum(Value Result, Value State, Value Word) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [State, Word];
}

/// <summary>
/// Performs one 64-bit add-with-carry (<c>a + b + in</c>) or subtract-with-borrow (<c>a - b - in</c>), returning the low 64 bits and carry/borrow flag.
/// </summary>
public sealed record Carry(Value Result, Value Out, bool Borrow, Value A, Value B, Value In) : Instr {
    public override IEnumerable<Value> Defines => [Result, Out];
    public override IEnumerable<Value> Uses => [A, B, In];
}

/// <summary>Identifies a unary operation. The last four bit operations (<c>Bswap</c>, <c>Popcount</c>, <c>Lzcnt</c>, <c>Tzcnt</c>) treat operands as unsigned bit patterns.</summary>
public enum UnaryOp { Neg, Abs, Sqrt, Isqrt, Not, Bswap, Popcount, Lzcnt, Tzcnt, Direction }

/// <summary>Identifies GPU-only floating-point math operations whose rounding may vary by device. Floor and Nearest clamp to the last representable float32 inside the target integer range.</summary>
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

public static class Cmps {
    extension(Cmp c) {
        /// <summary>Gets the comparison that holds with swapped operands (<c>a &lt; b</c> becomes <c>b &gt; a</c>).</summary>
        public Cmp Mirrored => c switch { Cmp.Eq => Cmp.Eq, Cmp.Ne => Cmp.Ne, Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le };
        /// <summary>Gets the negation of this comparison for ordered operands (<c>a &lt; b</c> becomes <c>a &gt;= b</c>).</summary>
        public Cmp Inverse => c switch { Cmp.Eq => Cmp.Ne, Cmp.Ne => Cmp.Eq, Cmp.Lt => Cmp.Ge, Cmp.Le => Cmp.Gt, Cmp.Gt => Cmp.Le, Cmp.Ge => Cmp.Lt };
    }
}

public sealed record Compare(Value Result, Cmp Op, Value A, Value B) : Instr {
    /// <summary>Gets the fraction of <c>workload</c> cases in which the comparison held, or <see langword="null"/> if unmeasured. Used only by timing estimates.</summary>
    public double? Holds { get; init; }
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

/// <summary>
/// Hashes the values that hold one value of a type, at least one of which is open. A version of its function has <see cref="Hashing"/> written
/// out in its place, and code that knows the type has that from the start.
/// </summary>
public sealed record HashValues(Value Result, Seq<Value> Of, Value? Seed) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Seed is null ? Of : Of.Append(Seed);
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
/// Identifies a numeric conversion: <c>Convert</c> (exact/defined), <c>Round</c>/<c>Floor</c> (fixed-point to integer),
/// <c>Narrow</c> (saturating), <c>Wrap</c> (low bits), or <c>Raw</c> (bit transfer with the excluded fixed64 minimum clamped; of a float32, to u32 only).
/// </summary>
public enum ConvertOp { Convert, Round, Floor, Narrow, Wrap, Raw }

public sealed record Conversion(Value Result, ConvertOp Op, Value A) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A];
}

/// <summary>
/// Carries a front-end range proof on <see cref="A"/> (π-node style; Bodík, Gupta and Sarkar, <i>ABCD</i>, PLDI 2000).
/// </summary>
/// <remarks>
/// <see cref="Low"/> and <see cref="High"/> are inclusive integer or raw fixed-point bounds; <see cref="NotZero"/> excludes zero.
/// The result aliases the input unchanged. The fact holds wherever <see cref="Result"/> dominates.
/// </remarks>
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

/// <summary>Loads a little-endian value from CPU memory at <c>Address + Offset</c>.</summary>
public sealed record Load(Value Result, Value Address, int Offset) : Instr {
    /// <summary>Gets the bytes that can be read through a loaded pointer for the whole call, as <see cref="Function.Holds"/> says of a parameter, or 0 where nothing says how many.</summary>
    public int Holds { get; init; }
    /// <summary>
    /// Gets the number of the buffer that a loaded pointer lies in, or 0 where nothing says which. What this function reads or writes through pointers into two numbered buffers does not
    /// overlap if either is written. <see cref="Split"/> asked before it handed the pointers over.
    /// </summary>
    public int Buffer { get; init; }
    /// <summary>Gets what comes on top of the offset once the types left open are known.</summary>
    public Seq<Distance> Past { get; init; } = [];
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address];
}

public sealed record Store(Value Stored, Value Address, int Offset) : Instr {
    /// <summary>Gets what comes on top of the offset once the types left open are known.</summary>
    public Seq<Distance> Past { get; init; } = [];
    public override IEnumerable<Value> Uses => [Stored, Address];
}

/// <summary>Selects a replacement, a wrapping sum, or a replacement conditional on the expected word matching.</summary>
public enum AtomicOp { Exchange, Add, SwapIf }

/// <summary>
/// Performs a sequentially consistent atomic read-modify-write on a <c>u32</c> or <c>u64</c> word (node code only), returning the prior value.
/// </summary>
public sealed record Atomic(Value Result, AtomicOp Op, Value Address, int Offset, Value? Expected, Value Operand) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Expected is null ? [Address, Operand] : [Address, Expected, Operand];
}

public enum Sha256Op { Rnds2, Msg1, Msg2 }

/// <summary>
/// Executes a hardware SHA-256 step on <c>u32x4</c> lanes (node code only). Callers must check <see cref="CpuId"/> before executing.
/// </summary>
public sealed record Sha256Step(Value Result, Sha256Op Op, Seq<Value> Words) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Words;
}

/// <summary>Queries CPUID for <see cref="Leaf"/> and <see cref="Subleaf"/>, returning <c>(eax, ebx, ecx, edx)</c> (node code only).</summary>
public sealed record CpuId(Value Result, Value Leaf, Value Subleaf) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Leaf, Subleaf];
}

/// <summary>Reads XCR0 via <c>XGETBV</c> with <c>ECX = 0</c> (node code only; requires <c>CPUID.1:ECX.OSXSAVE</c>).</summary>
public sealed record Xcr0(Value Result) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>Says how many bytes can be read from a pointer on for the whole call: <c>Bytes</c>, or as many for each of <c>Times</c>, a <c>u64</c> below 2^32. 0 says nothing.</summary>
public readonly record struct Extent(int Bytes, Value? Times = null) {
    public override string ToString() => Times is null ? $"{Bytes}" : $"{Bytes} by {Times}";
}

/// <summary>Adds constant byte offset <see cref="Bytes"/> to <see cref="Address"/>.</summary>
public sealed record Offset(Value Result, Value Address, int Bytes) : Instr {
    /// <summary>Gets what comes on top of the bytes once the types left open are known.</summary>
    public Seq<Distance> Past { get; init; } = [];
    /// <summary>Gets what can be read from the result on wherever this instruction runs, as <see cref="Function.Holds"/> said of the parameter of a call that stood here.</summary>
    public Extent Holds { get; init; }
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Holds.Times is { } n ? [Address, n] : [Address];
}

/// <summary>Reads a named member from the shader entry's push constant block.</summary>
public sealed record PushLoad(Value Result, string Block, string Member) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>Discards the current fragment without emitting a color (alone before yield in a fragment entry's result-free if without else).</summary>
public sealed record Discard : Instr;

/// <summary>Reads the <see cref="Index"/>-th <c>u32</c> word from the frame's shown-data buffer.</summary>
public sealed record ShownLoad(Value Result, Value Index, bool Computed = false) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Index];
}

public sealed record Call(Seq<Value> Results, string Callee, Seq<Value> Args) : Instr {
    /// <summary>Gets what fills the callee's <see cref="Function.Takes"/>, in their order.</summary>
    public Seq<Filler> With { get; init; } = [];
    /// <summary>Gets whether this call hands anything over, of whatever kind.</summary>
    public bool Hands => With.Count > 0;
    /// <summary>Gets the values that the functions among <see cref="With"/> change. Their last values follow the callee's own results.</summary>
    public Seq<Value> Carried { get; init; } = Seq<Value>.Empty;
    /// <summary>Gets the values that these functions only read.</summary>
    public Seq<Value> Shared { get; init; } = Seq<Value>.Empty;
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => !Hands ? Args : [.. Args, .. Carried, .. Shared];
}

/// <summary>What a function leaves open, for each call to fill. Its body uses it by <paramref name="Name"/> until <see cref="Versions"/> makes a version for what a call hands over.</summary>
public abstract record Opening(string Name) {
    public Opening Renamed(Func<string, string> name) => this with { Name = name(Name) };
}
/// <summary>A function that the body calls.</summary>
public sealed record Behaviour(string Name, Seq<PType> Params, Seq<PType> Results) : Opening(Name);
/// <summary>A type whose values the body only moves and compares, as <see cref="PType.Open"/> with its place among these.</summary>
public sealed record AnyType(string Name) : Opening(Name);

/// <summary>What a call hands over for one <see cref="Opening"/> of its callee.</summary>
public abstract record Filler {
    /// <summary>Gets the names that it uses.</summary>
    public abstract IEnumerable<string> Symbols { get; }
    public abstract Filler Renamed(Func<string, string> name);

    /// <summary>A function, or the <see cref="Behaviour"/> of that name that the caller leaves open itself.</summary>
    public sealed record Function(string Name) : Filler {
        public override IEnumerable<string> Symbols => [Name];
        public override Filler Renamed(Func<string, string> name) => new Function(name(Name));
        public override string ToString() => $"call @{Name}";
    }

    /// <summary>A type for an <see cref="AnyType"/>, which can hold types that the caller leaves open itself.</summary>
    public sealed record Type(Shape Shape) : Filler {
        public override IEnumerable<string> Symbols => [];
        public override Filler Renamed(Func<string, string> name) => this;
        public override string ToString() => $"type {Shape}";
    }
}

/// <summary>
/// Runs steps <c>0..Count</c> of a loop whose steps do not depend on each other, in ranges that several threads may take side by side and in any order.
/// </summary>
/// <remarks>
/// <see cref="Body"/> is a function <c>(context: ptr, from: u32, to: u32, place: u32) -> u32</c> that runs the steps <c>from..to</c>, of which there is at least one. It returns
/// the first step that left the loop, or <c>to</c> if none did. The result is the least step that left, or <see cref="Count"/>. Every range before that
/// step has run; a range after it may have. No range is still running when the instruction ends. Two ranges that run at one time have
/// different places, each below <see cref="Places"/>, so that what a range adds up can be kept by place. A fault in a range counts only if no earlier step left.
/// <see cref="Grain"/> is the number of steps in a range that is worth handing to a thread.
/// </remarks>
public sealed record Split(Value Result, string Body, Value Context, Value Count, int Grain) : Instr {
    /// <summary>The most threads that work on one loop, with the one that began it.</summary>
    public const int Places = 16;
    /// <summary>The results of <see cref="Body"/>.</summary>
    public static readonly Seq<PType> Results = new[] { PType.U32 };
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Context, Count];
}

/// <summary>How predictable the condition of an <see cref="If"/> is. It affects only the estimated time, never the result.</summary>
public enum Answers {
    /// <summary>The processor predicts it correctly.</summary>
    Learnt,
    /// <summary>The program chooses by its data between two paths that both continue, so the processor may mispredict.</summary>
    Guessed,
    /// <summary>The compiler added the check, for example whether a sum fits one word, and the first branch nearly always runs.</summary>
    Mostly,
}

/// <summary>Branches on <see cref="Cond"/>; <see cref="Results"/> receive the values yielded by the executed region.</summary>
public sealed record If(Seq<Value> Results, Value Cond, Region Then, Region? Else) : Instr {
    public Answers Answers { get; init; }
    /// <summary>Gets the fraction of <c>workload</c> cases in which the condition held, or <see langword="null"/> if unmeasured. Used only by timing estimates.</summary>
    public double? Holds { get; init; }
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => [Cond];
    public override IEnumerable<Region> Regions => Else is null ? [Then] : [Then, Else];
}

/// <summary>Aborts execution with the NUL-terminated message at <see cref="At"/>.</summary>
public sealed record Fault(Value At) : Instr {
    public override IEnumerable<Value> Uses => [At];
}

/// <summary>
/// Repeats <see cref="Body"/> at least once and at most <see cref="Bound"/> times (or unbounded when <see cref="Bound"/> is 0 in node code).
/// </summary>
/// <remarks>
/// Region parameters start with the optional <c>u32</c> iteration index (when <see cref="Index"/> is set) followed by carried values.
/// <see cref="Results"/> receive the carried values from the final <see cref="Next"/>. For a finite limit, <see cref="Ends"/> promises the <c>while</c> condition is false by the last iteration.
/// </remarks>
public sealed record Loop(Seq<Value> Results, bool Index, long Bound, Seq<Value> Inits, Region Body, bool Ends = false) : Instr {
    /// <summary>Gets the mean iteration count from <c>workload</c> cases, or <see langword="null"/> if unmeasured. Used only by timing estimates.</summary>
    public double? Usual { get; init; }
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => Inits;
    public override IEnumerable<Region> Regions => [Body];
}

public sealed record Yield(Seq<Value> Values) : Instr {
    public override IEnumerable<Value> Uses => Values;
}

/// <summary>Continues a loop if the iteration limit permits and the optional While condition is absent or true.</summary>
public sealed record Next(Seq<Value> Values, Value? While) : Instr {
    public override IEnumerable<Value> Uses => While is null ? Values : [.. Values, While];
}

public sealed record Return(Seq<Value> Values) : Instr {
    public override IEnumerable<Value> Uses => Values;
}

/// <summary>
/// Reads one element from read-only table <see cref="Table"/> at <see cref="Index"/> (CPU code only, including <c>pure</c>).
/// </summary>
/// <remarks>The front end must prove <see cref="Index"/> within bounds.</remarks>
public sealed record Lookup(Value Result, string Table, Value Index) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Index];
}

/// <summary>Returns the address of a table (sim, present or node), or of a data cell or CPU function (node only).</summary>
public sealed record AddressOf(Value Result, string Symbol) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

/// <summary>
/// Allocates <see cref="Bytes"/> 16-byte-aligned bytes in the function frame (sim, present or node). All are zeroed, or only the first
/// <see cref="Used"/>, a <c>u64</c> proved to be at most <see cref="Bytes"/>; the rest must not be read.
/// </summary>
public sealed record Stack(Value Result, int Bytes, Value? Used = null) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => Used is null ? [] : [Used];
    /// <summary>The steps of 16 bytes that are cleared on average, from the cases of a `workload` block. Only the estimate reads it.</summary>
    public double? Usual { get; init; }
}

/// <summary>Computes <c>Address + Count * Stride</c> modulo <c>2^64</c>.</summary>
public sealed record Indexed(Value Result, Value Address, Value Count, int Stride) : Instr {
    /// <summary>Gets the element whose size the stride will be once the types left open are known, or <see langword="null"/>.</summary>
    public Shape? Of { get; init; }
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address, Count];
}

/// <summary>Calls a function pointer using <see cref="Convention"/> (node code only, e.g. HostTable or foreign calls).</summary>
public sealed record CallPointer(Seq<Value> Results, Convention Convention, bool Variadic, Value Target, Seq<Value> Args) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => [Target, .. Args];
}

/// <summary>Describes a GPU push constant block with explicit <c>std430</c>-rule offsets.</summary>
public sealed record PushBlock(string Name, int Size, Seq<PushMember> Members);
public sealed record PushMember(int Offset, string Name, PType Type);

/// <summary>Represents a PIR function whose body region parameters are the function parameters.</summary>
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
    /// <summary>Separator used in compiler-generated symbol names (float overloads, examples, table columns) so they cannot collide with source identifiers.</summary>
    public const string Made = "'";
    public Seq<Value> Params => Body.Params;
    /// <summary>Gets the entry calling convention (non-Puck for OS or driver callbacks whose address is taken by <see cref="AddressOf"/>).</summary>
    public Convention Inbound { get; init; } = Convention.Puck;
    /// <summary>Gets the bytes that can be read through each parameter for the whole call, 0 where it is no pointer or nothing says how many. A view says it by the parameter that is its length. Empty is 0 for each.</summary>
    public Seq<Extent> Holds { get; init; } = [];
    /// <summary>Returns this function with only the parameters at the places that <paramref name="kept"/> names, and with what is said of them.</summary>
    public Function Keeping(Func<int, bool> kept) => this with {
        ParamBindings = ParamBindings.Where((_, k) => kept(k)).ToArray(),
        Body = Body with { Params = Params.Where((_, k) => kept(k)).ToArray() },
        Holds = Holds.Where((_, k) => kept(k)).Select(h => h.Times is { } n && !kept(Params.ToList().IndexOf(n)) ? default : h).ToArray(),
        Behind = Behind.Where((_, k) => kept(k)).ToArray(),
    };
    /// <summary>Gets what this function leaves open. With any, it has no machine code of its own.</summary>
    public Seq<Opening> Takes { get; init; } = [];
    /// <summary>Gets whether this function leaves anything open, of whatever kind.</summary>
    public bool IsOpen => Takes.Count > 0;
    /// <summary>Gets the most calls open at once of this function and of those on its cycle of calls that state a depth too, or 0 for one that states none (<see cref="Recursion"/>).</summary>
    /// <remarks>A <see cref="Counted"/> function counts with the other counted ones. The others count from the last call of a counted one.</remarks>
    public uint Depth { get; init; }
    /// <summary>Gets whether <see cref="Depth"/> is kept by counting while the code runs. Otherwise each call was proved to need fewer open calls than its caller.</summary>
    public bool Counted { get; init; }
    /// <summary>Gets the most calls of all functions on its cycle, from one call from outside the cycle until that returns, or 0 for a function that states no depth.</summary>
    public ulong Calls { get; init; }
    /// <summary>Gets how many types it leaves open.</summary>
    public int Types => Takes.Count(t => t is AnyType);
    /// <summary>Gets the blocks written in this function, until they stand beside it in their module.</summary>
    public Seq<Function> Blocks { get; init; } = Seq<Function>.Empty;
    /// <summary>Gets for each parameter the shape of what lies behind it where that hangs on a type left open, so that <see cref="Holds"/> can say its size in a version. Empty is none for each.</summary>
    public Seq<Shape?> Behind { get; init; } = [];
}

/// <summary>Defines a read-only table of bit patterns, one per element, placed in the image's <c>const</c> section.</summary>
public sealed record Table(string Name, PType Element, Seq<UInt128> Values);

/// <summary>
/// Declares an external function imported by this module (either another module's export named by <see cref="Library"/> and <see cref="Symbol"/>, or an OS library symbol in an executable).
/// </summary>
public sealed record External(string Name, Convention Convention, string Library, string Symbol, string? Version, Seq<PType> Params, Seq<PType> Results, bool Variadic, Effect Effect);

public sealed record Module(string Name, Seq<PushBlock> PushBlocks, Seq<Function> Functions) {
    public Seq<Table> Tables { get; init; } = Seq<Table>.Empty;
    /// <summary>Gets names of 64-byte writable cells owned by the stub (one per mapped binding).</summary>
    public Seq<string> Cells { get; init; } = Seq<string>.Empty;
    public Seq<External> Externals { get; init; } = Seq<External>.Empty;
}

/// <summary>What the operands of a <see cref="Binary"/> have to do with its result.</summary>
public static class Types {
    /// <summary>Returns whether the operands pair <c>unit64</c> with <c>fixed64</c> in either order.</summary>
    public static bool Mixed(PType a, PType b) => (a.Kind, b.Kind) is (Kind.Unit64, Kind.Fixed64) or (Kind.Fixed64, Kind.Unit64);
    public static PType Broadcast(PType a, PType b) => Mixed(a, b) ? new(Kind.Fixed64, Math.Max(a.Lanes, b.Lanes)) : a.IsVector ? a : b;
}
