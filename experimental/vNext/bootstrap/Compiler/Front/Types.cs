using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>A type of the language: PIR's scalars and vectors, records, tables, and what stands for an error.</summary>
public abstract record Ty {
    public static readonly Ty Bool = new Plain(PType.Bool), Fixed = new Plain(PType.Fixed), Fixed32 = new Plain(PType.Of(Kind.Fixed32)),
        Float = new Plain(PType.F32), Ptr = new Plain(PType.Ptr), U32 = new Plain(PType.U32), I32 = new Plain(PType.I32),
        I64 = new Plain(PType.Of(Kind.I64)), U64 = new Plain(PType.Of(Kind.U64)), I128 = new Plain(PType.Of(Kind.I128)), U128 = new Plain(PType.Of(Kind.U128)), Vec2 = new Plain(PType.Vec(Kind.Fixed, 2)), Words = new Plain(PType.Vec(Kind.U32, 4));
    /// <summary>No value: what a function without a result gives.</summary>
    public static readonly Ty None = new Special("nothing");
    /// <summary>Already reported, or unknown without the predecessor's layout: fits everything, so one error is told once.</summary>
    public static readonly Ty Unknown = new Special("unknown");
    /// <summary>The HostTable (spec/abi.md §5): an address whose members are its entries.</summary>
    public static readonly Ty Host = new Special("Host");

    public sealed record Plain(PType Type) : Ty { public override string ToString() => Spell(Type); }
    public sealed record Special(string Name) : Ty { public override string ToString() => Name; }
    public sealed record Table(PType Element, int Count) : Ty { public override string ToString() => $"[{Spell(Element)}; {Count}]"; }

    /// <summary>An array that state or a struct in memory holds (spec/lang.md §6): reached in place, never a value.</summary>
    public sealed record Array(Ty Element, int Count) : Ty { public override string ToString() => $"[{Element}; {Count}]"; }
    /// <summary>A parameter that names a struct in memory: its address, in an ABI and in PIR.</summary>
    public sealed record Ref(Record Target) : Ty { public override string ToString() => $"&{Target}"; }

    public sealed record Record(string Name, Seq<(string Name, Ty Type)> Members) : Ty {
        public override string ToString() => Name;
        public int Find(string name) => Enumerable.Range(0, Members.Count).FirstOrDefault(i => Members[i].Name == name, -1);
    }

    /// <summary>std.input's Stick (spec/layout.md's `stick` vector): what a seat's command holds in the slice.</summary>
    public static readonly Record Stick = new("Stick", new (string, Ty)[] {
        ("x", new Plain(PType.Of(Kind.Snorm16))), ("y", new Plain(PType.Of(Kind.Snorm16))), ("buttons", new Plain(PType.Of(Kind.U16))),
    });

    /// <summary>What one step of a long sum gives, and of a long difference (spec/lang.md §4): the word, and whether it carries on.</summary>
    public static readonly Record AddCarry = new("AddCarry", new (string, Ty)[] { ("sum", U64), ("carry", Bool) });
    public static readonly Record SubBorrow = new("SubBorrow", new (string, Ty)[] { ("difference", U64), ("borrow", Bool) });

    public PType? Scalar => this is Plain { Type.IsVector: false } p ? p.Type : null;
    public PType? Pir => this is Plain p ? p.Type : this == Host || this is Ref ? PType.Ptr : null;
    public bool IsUnknown => this == Unknown;

    /// <summary>The scalar leaves and vectors a value is made of, in order: one PIR value each.</summary>
    public IEnumerable<PType> Leaves => this switch {
        Plain p => [p.Type],
        Record r => r.Members.SelectMany(m => m.Type.Leaves),
        _ when this == Host || this is Ref => [PType.Ptr],
        _ => [],
    };

    /// <summary>Whether it is or holds an array, so it is no value: PIR's values are scalars and vectors.</summary>
    public bool HoldsArray => this is Array || (this is Record r && r.Members.Any(m => m.Type.HoldsArray));

    /// <summary>Whether some part of it was already refused, so it has no layout.</summary>
    public bool IsBroken => IsUnknown || (this is Array a && a.Element.IsBroken) || (this is Record r && r.Members.Any(m => m.Type.IsBroken));

    /// <summary>Every scalar and vector type in it, through its arrays: what it may hold, not its values.</summary>
    public IEnumerable<PType> Parts => this switch {
        Array a => a.Element.Parts,
        Record r => r.Members.SelectMany(m => m.Type.Parts),
        _ => Leaves,
    };

    /// <summary>A type as the source spells it.</summary>
    public static string Spell(PType t) => !t.IsVector ? PType.Name(t.Kind)
        : t.Kind == Kind.Fixed ? $"vec{t.Lanes}" : t.Kind == Kind.F32 ? $"f32x{t.Lanes}" : $"vec{t.Lanes}<{PType.Name(t.Kind)}>";

    /// <summary>The layout of a type that state, a command or a push block holds (spec/layout.md §2).</summary>
    public LType ToLayout() => this switch {
        Plain p => Verifier.ToLayout(p.Type),
        Record r => new StructType(r.Members.Select(m => new Field(m.Name, m.Type.ToLayout())).ToArray()),
        Array a => new ArrayType(a.Element.ToLayout(), a.Count),
        _ => throw new InvalidOperationException($"{this} has no layout"),
    };

    /// <summary>The same for any memory of node code's, where a struct may also hold addresses, as the u64 each is.</summary>
    public LType InMemory() => this switch {
        Plain { Type.Kind: Kind.Ptr } => LType.Of(Formats.Scalar.U64),
        Record r => new StructType(r.Members.Select(m => new Field(m.Name, m.Type.InMemory())).ToArray()),
        Array a => new ArrayType(a.Element.InMemory(), a.Count),
        _ => ToLayout(),
    };

    /// <summary>A predecessor's field type, from its descriptor: what <c>old.name</c> is.</summary>
    public static Ty FromLayout(LType t) => t switch {
        ScalarType s => new Plain(PType.Of(KindOf(s.Kind))),
        VecType v => new Plain(PType.Vec(KindOf(v.Element), v.Count)),
        StructType st => new Record("old", st.Fields.Select(f => (f.Key, FromLayout(f.Type))).ToArray()),
        _ => Unknown,
    };

    static Kind KindOf(Scalar s) => Enum.Parse<Kind>(s.ToString());
}

/// <summary>
/// What is proved of an integer's value, or a fixed value's raw value: an interval, and whether zero is excluded
/// (choice 20: ranges come from loops and comparisons). Interval arithmetic is Moore's (1966), exact: a product of two u128 takes 256 bits.
/// </summary>
public readonly record struct Range(BigInteger Low, BigInteger High, bool NotZero = false) {
    public static Range Exactly(BigInteger v) => new(v, v, v != 0);
    /// <summary>Nothing proved: past the exact result of every operation, on both sides.</summary>
    public static readonly Range Any = new(-(BigInteger.One << 256), BigInteger.One << 256);

    /// <summary>Everything a scalar of the type can hold.</summary>
    public static Range Of(PType t) => t.Kind switch {
        Kind.Bool => new(0, 1),
        Kind.Fixed => new(-Formats.Fixed.Max(FixedType.Fixed), Formats.Fixed.Max(FixedType.Fixed)),
        Kind.Fixed32 => new(-Formats.Fixed.Max(FixedType.Fixed32), Formats.Fixed.Max(FixedType.Fixed32)),
        Kind.Snorm16 => new(short.MinValue, short.MaxValue),
        Kind.Ptr => new(0, ulong.MaxValue),
        _ when t.IsInt => new(Int.MinOf(IntOf(t)), Int.MaxOf(IntOf(t))),
        _ => Any,
    };

    public static IntType IntOf(PType t) => Enum.Parse<IntType>(t.Kind.ToString());

    public bool ExcludesZero => NotZero || Low > 0 || High < 0;
    public bool Within(Range r) => Low >= r.Low && High <= r.High;
    public bool IsEmpty => Low > High;

    public Range Join(Range o) => new(BigInteger.Min(Low, o.Low), BigInteger.Max(High, o.High), ExcludesZero && o.ExcludesZero);
    public Range Meet(Range o) => new(BigInteger.Max(Low, o.Low), BigInteger.Min(High, o.High), NotZero || o.NotZero);

    /// <summary>Saturation clamps both ends. A nonzero input can become zero at an unsigned type's lower limit.</summary>
    public Range Saturate(Range limits) => new(
        BigInteger.Clamp(Low, limits.Low, limits.High),
        BigInteger.Clamp(High, limits.Low, limits.High),
        NotZero && (Low >= 0 || limits.Low < 0));

    /// <summary>The range with a zero at either end cut off, once zero is excluded.</summary>
    public Range Without0() => Low == 0 ? new(1, High, true) : High == 0 ? new(Low, -1, true) : this with { NotZero = true };

    static Range Corners(Range a, Range b, Func<BigInteger, BigInteger, BigInteger> f) {
        var (w, x, y, z) = (f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High));
        return new(BigInteger.Min(BigInteger.Min(w, x), BigInteger.Min(y, z)), BigInteger.Max(BigInteger.Max(w, x), BigInteger.Max(y, z)));
    }

    /// <summary>The exact results of an integer operation, before any wrap or saturation.</summary>
    public static Range Arith(Arith op, Range a, Range b) => op switch {
        Pir.Arith.Add => new(a.Low + b.Low, a.High + b.High),
        Pir.Arith.Sub => new(a.Low - b.High, a.High - b.Low),
        Pir.Arith.Mul => Corners(a, b, (x, y) => x * y) with { NotZero = a.ExcludesZero && b.ExcludesZero },
        Pir.Arith.Min => new(BigInteger.Min(a.Low, b.Low), BigInteger.Min(a.High, b.High)),
        Pir.Arith.Max => new(BigInteger.Max(a.Low, b.Low), BigInteger.Max(a.High, b.High)),
        Pir.Arith.Div => Quotients(a, b),
        Pir.Arith.Rem => Remainders(a, b),
        Pir.Arith.And when a.Low >= 0 || b.Low >= 0 => new(0, a.Low >= 0 && b.Low >= 0 ? BigInteger.Min(a.High, b.High) : a.Low >= 0 ? a.High : b.High),
        Pir.Arith.Or or Pir.Arith.Xor when a.Low >= 0 && b.Low >= 0 => new(0, Ones(BigInteger.Max(a.High, b.High))),
        Pir.Arith.Shr when b.Low >= 0 && b.High < 128 => Corners(a, b, (x, n) => x >> (int)n),
        Pir.Arith.Shl when a.Low >= 0 && b.Low >= 0 && b.High < 128 => new(a.Low << (int)b.Low, a.High << (int)b.High),
        _ => Any,
    };

    /// <summary>The least run of ones at or above a value.</summary>
    static BigInteger Ones(BigInteger v) => (BigInteger.One << (int)v.GetBitLength()) - 1;

    static Range Quotients(Range a, Range b) {
        var m = BigInteger.Max(BigInteger.Abs(a.Low), BigInteger.Abs(a.High));
        if (b.Low > 0 || b.High < 0) {
            return Corners(a, b, (x, y) => x / y);
        }
        return a.Low >= 0 && b.Low >= 0 ? new(0, m) : new(-m, m);
    }

    static Range Remainders(Range a, Range b) {
        var d = BigInteger.Max(BigInteger.Abs(b.Low), BigInteger.Abs(b.High)) - 1;
        var m = BigInteger.Max(0, BigInteger.Min(d, BigInteger.Max(BigInteger.Abs(a.Low), BigInteger.Abs(a.High))));
        return new(a.Low < 0 ? -m : 0, a.High > 0 ? m : 0);
    }

    /// <summary>The results of a fixed operation on raw ranges: each is monotonic in each operand, so corners bound it.</summary>
    public static Range Fixed(Arith op, FixedType t, Range a, Range b) => op switch {
        Pir.Arith.Add => Corners(a, b, (x, y) => Formats.Fixed.Add(t, (long)x, (long)y)),
        Pir.Arith.Sub => Corners(a, b, (x, y) => Formats.Fixed.Sub(t, (long)x, (long)y)),
        Pir.Arith.Mul => Corners(a, b, (x, y) => Formats.Fixed.Mul(t, (long)x, (long)y)),
        Pir.Arith.Div when b.Low > 0 || b.High < 0 => Corners(a, b, (x, y) => Formats.Fixed.Div(t, (long)x, (long)y)),
        Pir.Arith.Min or Pir.Arith.Max => Arith(op, a, b),
        _ => new(-Formats.Fixed.Max(t), Formats.Fixed.Max(t)),
    };
}
