using Puck.Formats;

namespace Puck.Pir;

/// <summary>PIR's scalar kinds (spec/pir.md §2). <c>ptr</c> is a CPU address, only in sim, present and node code.</summary>
public enum Kind { Bool, I8, I16, I32, I64, U8, U16, U32, U64, Fixed, Fixed32, Snorm16, F16, F32, Ptr }

/// <summary>A PIR type: a scalar kind, or a vector of 2 to 4 of one.</summary>
public sealed record PType(Kind Kind, int Lanes = 1) {
    public bool IsVector => Lanes > 1;
    public PType Element => this with { Lanes = 1 };
    public static PType Of(Kind k) => new(k);
    public static PType Vec(Kind k, int n) => new(k, n);
    public static readonly PType Bool = new(Kind.Bool), I32 = new(Kind.I32), U32 = new(Kind.U32), F32 = new(Kind.F32), Ptr = new(Kind.Ptr), Fixed = new(Kind.Fixed);

    public bool IsFloat => Kind is Kind.F16 or Kind.F32;
    public bool IsFixed => Kind is Kind.Fixed or Kind.Fixed32;
    public bool IsInt => Kind is >= Kind.I8 and <= Kind.U64;
    public bool IsSigned => Kind is >= Kind.I8 and <= Kind.I64;
    public bool IsNumeric => IsFloat || IsFixed || IsInt || Kind == Kind.Snorm16;

    public static string Name(Kind k) => k.ToString().ToLowerInvariant();
    public override string ToString() => Lanes == 1 ? Name(Kind) : $"vec{Lanes}<{Name(Kind)}>";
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

public enum Effect { Pure, Sim, Present, Gpu, Node }
public enum Stage { None, Vertex, Fragment, Compute }

/// <summary>A region: a block with parameters, ending in its terminator (spec/pir.md §2).</summary>
public sealed record Region(Seq<Value> Params, Seq<Instr> Body);

/// <summary>An instruction. Each record is one operation; spec/pir.md §3 gives each its text form and meaning.</summary>
public abstract record Instr {
    /// <summary>The values this instruction defines.</summary>
    public virtual IEnumerable<Value> Defines => [];
    /// <summary>The values it uses, outside its regions.</summary>
    public virtual IEnumerable<Value> Uses => [];
    public virtual IEnumerable<Region> Regions => [];
    public bool IsTerminator => this is Yield or Next or Return;
}

/// <summary>
/// A literal, one entry per lane, as its bits: an integer or a fixed value's raw two's complement, a float's IEEE
/// bits, a bool's 0 or 1 (low bits of the u64).
/// </summary>
public sealed record Const(Value Result, Seq<ulong> Lanes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

public enum Arith { Add, Sub, Mul, Div, Rem, Min, Max, And, Or, Xor, Shl, Shr }
public enum Mode { Proved, Wrap, Sat }

/// <summary><c>add sub mul</c> carry a mode for integers (spec/arithmetic.md §3); a vector op a scalar broadcasts.</summary>
public sealed record Binary(Value Result, Arith Op, Mode Mode, Value A, Value B) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [A, B];
}

public enum UnaryOp { Neg, Abs, Not }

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
public enum ConvertOp { Convert, Round, Floor, Narrow, Wrap }

public sealed record Conversion(Value Result, ConvertOp Op, Value A) : Instr {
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

/// <summary>An address a constant number of bytes past another.</summary>
public sealed record Offset(Value Result, Value Address, int Bytes) : Instr {
    public override IEnumerable<Value> Defines => [Result];
    public override IEnumerable<Value> Uses => [Address];
}

/// <summary>A member of the function's push block, by name (its offset and type are the block's).</summary>
public sealed record PushLoad(Value Result, string Block, string Member) : Instr {
    public override IEnumerable<Value> Defines => [Result];
}

public sealed record Call(Seq<Value> Results, string Callee, Seq<Value> Args) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => Args;
}

/// <summary>A structured conditional; its results are the values the taken region yields (the merge).</summary>
public sealed record If(Seq<Value> Results, Value Cond, Region Then, Region? Else) : Instr {
    public override IEnumerable<Value> Defines => Results;
    public override IEnumerable<Value> Uses => [Cond];
    public override IEnumerable<Region> Regions => Else is null ? [Then] : [Then, Else];
}

/// <summary>
/// A bounded loop: the body runs at least once and at most <see cref="Bound"/> times. Its parameters are the
/// iteration index (when <see cref="Index"/> is set) then the carried values; <see cref="Next"/> ends it, and the
/// loop's results are the values the last <c>next</c> gave.
/// </summary>
public sealed record Loop(Seq<Value> Results, bool Index, long Bound, Seq<Value> Inits, Region Body) : Instr {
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
}

public sealed record Module(string Name, Seq<PushBlock> PushBlocks, Seq<Function> Functions);
