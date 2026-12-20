using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>A type of the language: PIR's scalars and vectors, records, tables, and what stands for an error.</summary>
public abstract record Ty {
    public static readonly Ty Bool = new Plain(PType.Bool), Fixed64 = new Plain(PType.Fixed64), Unit64 = new Plain(PType.Of(Kind.Unit64)), Fixed32 = new Plain(PType.Of(Kind.Fixed32)),
        Float32 = new Plain(PType.Float32), Ptr = new Plain(PType.Ptr), U32 = new Plain(PType.U32), I32 = new Plain(PType.I32),
        I64 = new Plain(PType.Of(Kind.I64)), U64 = new Plain(PType.Of(Kind.U64)), I128 = new Plain(PType.Of(Kind.I128)), U128 = new Plain(PType.Of(Kind.U128)), Vec2 = new Plain(PType.Vec(Kind.Fixed64, 2)), Words = new Plain(PType.Vec(Kind.U32, 4));
    /// <summary>No value: what a function without a result gives.</summary>
    public static readonly Ty None = new Special("nothing");
    /// <summary>Already reported, or unknown without the predecessor's layout: fits everything, so one error is told once.</summary>
    public static readonly Ty Unknown = new Special("unknown");
    /// <summary>The HostTable (spec/abi.md §5): an address whose members are its entries.</summary>
    public static readonly Ty Host = new Special("Host");

    public static readonly Ty Stream = new Special("stream");

    public sealed record Plain(PType Type, Bounds? Limits = null) : Ty {
        public override string ToString() => Type.ToString() + Limits?.Text(Type.Kind);
        public Plain Lane => new(Type.Element, Limits);
        /// <summary>Whether it is one whole number.</summary>
        public bool IsWhole => Type is { IsInt: true, IsVector: false };
    }
    public Ty Bare => this is Plain { Limits: not null } p ? new Plain(p.Type) : this;
    public Range Domain => this is Plain { Limits: { } b } ? new(b.Low, b.High) : Held is { } t ? Range.Of(t.Element) : default;
    public bool CanStart => this switch {
        Record r => r.Members.All(m => m.Start is not null || m.Type.CanStart),
        Array a => a.Element.CanStart,
        _ => HasZero,
    };
    /// <summary>Whether zeros are one of its values, so that a room of them is one: of an enum too, what its name for 0 holds.</summary>
    internal bool HasZero => this switch {
        Plain { Limits: not null } => !Domain.ExcludesZero,
        Record r => r.Members.All(m => m.Type.HasZero),
        Array a => a.Element.HasZero,
        Enum { Set: false } e => e.Values.Any(v => v.Number.IsZero && v.Of?.HasZero != false),
        _ => true,
    };
    public sealed record Special(string Name) : Ty { public override string ToString() => Name; }
    public sealed record Table(Ty Element, int Count) : Ty { public override string ToString() => $"[{Element}; {Count}]"; }

    /// <summary>An array that state or a struct in memory holds (spec/lang.md §6): reached in place, never a value.</summary>
    public sealed record Array(Ty Element, int Count) : Ty {
        public override string ToString() => $"[{Element}; {Count}]";
        /// <summary>What lies in it and in the arrays in it, and how many of that: they lie one behind the other.</summary>
        public (Ty Element, int Count) Flat => Element is Array inner && inner.Flat is var (element, count) ? (element, checked(count * Count)) : (Element, Count);
    }
    /// <summary>A parameter that names a struct in memory: its address, in an ABI and in PIR.</summary>
    public sealed record Ref(Record Target) : Ty { public override string ToString() => $"&{Target}"; }

    /// <summary>
    /// A module that another one asks, by its name: the address of an instance's state. Its functions that take <c>&amp;State</c> are asked through
    /// it, and what it exports of its state is read (spec/lang.md §8).
    /// </summary>
    public sealed record Owner(string Module) : Ty { public override string ToString() => Module; }

    /// <summary>
    /// <c>[T]</c>: where some elements lie and how many, which it only reads; <c>&[T]</c> writes them too (spec/lang.md §11). With a
    /// <see cref="Count"/> its length is in its type, and it is its address alone.
    /// </summary>
    public sealed record View(Ty Element, bool Writes, uint? Count = null) : Ty {
        /// <summary>The most bytes a view has, whoever makes it: a loop over it is never longer than a loop may be (spec/pir.md §3.1), and no sum of two lengths wraps.</summary>
        public const long Most = uint.MaxValue;
        public override string ToString() => $"{(Writes ? "&" : "")}[{Element}{(Count is { } n ? $"; {n}" : "")}]";
        public int Stride => Formats.Measure.Of(Element.InMemory(), LayoutRule.State) is var (size, align) ? Math.Max(1, Formats.Measure.Round(size, align)) : 1;
        /// <summary>What its length may be.</summary>
        public Range Lengths => Count is { } n ? Range.Exactly(n) : new(0, Most / Stride);
    }
    /// <summary><c>T?</c>: the result of a function that may have no answer, and nothing else's type.</summary>
    public sealed record Maybe(Ty Of) : Ty { public override string ToString() => $"{Of}?"; }

    /// <summary>A struct's member. Its name is its identity in state that outlives an edit (spec/layout.md §5).</summary>
    public sealed record Member(string Name, Ty Type, Seq<string> Was) {
        /// <summary>What it begins as, leaf by leaf, where the struct says so; of an array, what one element does that they all begin as, or each in order.</summary>
        public Seq<Seq<UInt128>>? Start { get; init; }
    }

    /// <summary>
    /// A struct. <see cref="Home"/> is the module that declares it: empty in that module itself, null for one of the
    /// language's. Two structs are one type only when they have one home, one name and one shape.
    /// </summary>
    public sealed record Record(string Name, Seq<Member> Members, Seq<string> Retired, string? Home) : Ty {
        public Record(string name, (string Name, Ty Type)[] members, string? home = null)
            : this(name, members.Select(m => new Member(m.Name, m.Type, Seq<string>.Empty)).ToArray(), Seq<string>.Empty, home) { }
        public override string ToString() => Spell(Home, Name);
        public int Find(string name) => Enumerable.Range(0, Members.Count).FirstOrDefault(i => Members[i].Name == name, -1);
    }

    /// <summary>A name an enum gives a number.</summary>
    public sealed record Value(string Name, BigInteger Number, Seq<string> Was) {
        /// <summary>What it holds, or null; the leaves that begins as, and whether they may be left out.</summary>
        public Ty? Of { get; init; }
        public Seq<Seq<UInt128>> Start { get; init; } = Seq<Seq<UInt128>>.Empty;
        public bool Begins { get; init; }
        /// <summary>The earlier names that are meant without what they held.</summary>
        public Seq<string> Bare { get; init; } = Seq<string>.Empty;
    }

    /// <summary>
    /// Named numbers over a whole type, or with <see cref="Set"/> named bits (spec/lang.md §10), in the order of their
    /// numbers. A value of it is any number of that type, so nothing is proved from the names. Its home is as a struct's.
    /// </summary>
    public sealed record Enum(string Name, PType Whole, bool Set, Seq<Value> Values, Seq<Value> Retired, string? Home) : Ty {
        /// <summary>Whether its source gives the numbers, because something outside has them: only then do they turn into names and back.</summary>
        public bool Numbered { get; init; }
        /// <summary>Whether it is <c>T?</c> where that is kept: <c>none</c>, or a T under a name that nobody writes.</summary>
        public bool Optional { get; init; }
        public static Enum Perhaps(Ty of) => new("?", PType.Of(Kind.U8), false, new Value[] { new("none", 0, Seq<string>.Empty), new("some", 1, Seq<string>.Empty) { Of = of, Start = of.Starts.ToArray(), Begins = of.Begins } }, Seq<Value>.Empty, null) { Optional = true };
        public Value Some => Values[1];
        /// <summary>Its names alone, as the number that stands first in a value of it.</summary>
        public Enum Bared => this with { Optional = false, Values = Values.Select(v => new Value(v.Name, v.Number, v.Was)).ToArray() };
        /// <summary>Whether a name of it holds something. Then a value of it is words: its number in the first byte, and what it holds behind it.</summary>
        public bool Holds => Values.Any(v => v.Of is not null);
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Enum, int[]> Measured = [];
        /// <summary>The bytes it takes, and where in them what a name holds lies.</summary>
        public (int Size, int Room) Placed => Measured.GetValue(this, e => Measure.Named((EnumType)e.ToLayout(), LayoutRule.State) is var (size, _, room) ? [size, room] : []) is [var size, var room] ? (size, room) : default;
        public IEnumerable<PType> WordTypes => Placed.Size is var size && size > 8 ? Enumerable.Repeat(PType.Of(Kind.U64), size / 8) : [PType.Of(size switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, _ => Kind.U64 })];
        /// <summary>The words of a value whose parts are all known.</summary>
        public UInt128[] Worded(Value name, IReadOnlyList<Seq<UInt128>> holds) {
            var bytes = new byte[Placed.Size];
            bytes[0] = (byte)name.Number;
            if (name.Of is { } of) {
                Image(of, holds).CopyTo(bytes, Placed.Room);
            }
            return [.. bytes.Chunk(Math.Min(8, bytes.Length)).Select(c => c.Reverse().Aggregate(UInt128.Zero, (n, b) => n << 8 | b))];
        }
        public override string ToString() => Optional ? $"{Some.Of}?" : Spell(Home, Name);
        public Value? Find(string name) => Values.FirstOrDefault(v => v.Name == name);
        public Value? Successor(string key) => Values.FirstOrDefault(v => v.Name == key || v.Was.Contains(key));
        public Ty Number => new Plain(Whole);
        /// <summary>What the source writes for a number: its name, or the conversion that makes one without a name.</summary>
        public string Spelled(BigInteger number) => Values.FirstOrDefault(v => v.Number == number) is { } v ? $".{v.Name}" : $"{this}({number})";
        /// <summary>What its numbers lie between.</summary>
        public Range Numbers => new(Values.Min(v => v.Number), Values.Max(v => v.Number));
    }

    /// <summary>The bytes of a value in memory, from what its leaves hold.</summary>
    public static byte[] Image(Ty type, IReadOnlyList<Seq<UInt128>> leaves) {
        var laid = type.ToLayout();
        var bytes = new byte[Measure.Of(laid, LayoutRule.State).Size];
        foreach (var (t, i) in type.Leaves.Select((t, i) => (t, i))) {
            var at = ModuleSymbol.LeafOffset(laid, i, LayoutRule.State, out _);
            foreach (var bits in leaves[i]) {
                for (var k = 0; k < t.Kind.Size; k++) {
                    bytes[at++] = (byte)(bits >> (8 * k) & 255);
                }
            }
        }
        return bytes;
    }

    static string Spell(string? home, string name) => string.IsNullOrEmpty(home) ? name : $"{home}.{name}";

    /// <summary>The type as other modules see it: what this module declares has its name for a home.</summary>
    public Ty Homed(string module) => this switch {
        Record { Home: "" } r => r with { Home = module, Members = r.Members.Select(m => m with { Type = m.Type.Homed(module) }).ToArray() },
        Enum { Optional: true } e => Enum.Perhaps(e.Some.Of!.Homed(module)),
        Enum { Home: "" } e => e with { Home = module, Values = e.Values.Select(v => v with { Of = v.Of?.Homed(module) }).ToArray() },
        Array a => a with { Element = a.Element.Homed(module) },
        Table t => t with { Element = t.Element.Homed(module) },
        Ref r => new Ref((Record)r.Target.Homed(module)),
        View v => v with { Element = v.Element.Homed(module) },
        Maybe m => new Maybe(m.Of.Homed(module)),
        // How a range was written is for its own module's messages. Another sees its ends, which are all that the interface has.
        Plain { Limits: { Written: not null } b } p => p with { Limits = b with { Written = null } },
        _ => this,
    };

    /// <summary>Whether a name of an enum can hold it, or a <c>T?</c> be it.</summary>
    public bool IsKept => !InPlace && !HoldsView && !IsPlace && this is not (Maybe or Table) && !Parts.Any(l => l.IsFloat || l.Kind == Kind.Ptr);

    /// <summary>Whether a seat can give it: a struct without arrays that is zeros at rest, or places for several, <c>[T?; n]</c>, of which one is none while nobody sits there.</summary>
    public bool IsSeat => this is Record ? IsKept && CanStart && !BeginsApart : this is Array { Element: Enum { Optional: true, Some.Of: Record } };
    /// <summary>The layout of a seat's command, which names it in a plan. What is no struct lies alone in one.</summary>
    public LayoutDescriptor SeatLayout => new(LayoutRule.State, ToLayout() as StructType ?? new StructType(new Field("places", ToLayout())));

    /// <summary>What one step of a long sum gives, and of a long difference (spec/lang.md §4): the word, and whether it carries on.</summary>
    public static readonly Record AddCarry = new("AddCarry", [("sum", U64), ("carry", Bool)]);
    public static readonly Record SubBorrow = new("SubBorrow", [("difference", U64), ("borrow", Bool)]);

    /// <summary>The PIR type of a number, a bool, a vector or an address: what operators and conversions take. An enum is none of them.</summary>
    public PType? Pir => this is Plain p ? p.Type : this == Host || this is Ref or Owner ? PType.Ptr : null;
    public PType? Scalar => this is Plain { Type.IsVector: false } p ? p.Type : null;
    /// <summary>The PIR type that holds one value of it, an enum's number among them: what code and an ABI carry.</summary>
    public PType? Held => this is Enum e ? !e.Holds ? e.Whole : e.Placed.Size <= 8 ? e.WordTypes.First() : null : Pir;
    public bool IsUnknown => this == Unknown;

    /// <summary>The scalar leaves and vectors a value is made of, in order: one PIR value each.</summary>
    public IEnumerable<PType> Leaves => this switch {
        Plain p => [p.Type],
        Enum e => e.Holds ? e.WordTypes : [e.Whole],
        Record r => r.Members.SelectMany(m => m.Type.Leaves),
        _ when this == Host || this is Ref or Owner => [PType.Ptr],
        View { Count: not null } => [PType.Ptr],
        View => [PType.Ptr, PType.Of(Kind.U64)],
        // A view's length says that there is none, since no view has all ones; anything else has a bool beside it.
        Maybe { Of: View } m => m.Of.Leaves,
        Maybe m => [.. m.Of.Leaves, PType.Bool],
        _ => [],
    };

    /// <summary>Whether a value of it may be left out, since each part says what it begins as.</summary>
    public bool Begins => this is Plain { Limits: not null } ? CanStart : this is Enum { Optional: true } || this is Record r && r.Members.All(m => m.Start is not null || m.Type.Begins);
    /// <summary>Whether it begins as anything but zeros.</summary>
    public bool BeginsApart => this is Record r ? r.Members.Any(m => m.Start is { } s ? s.Any(l => l.Any(x => x != 0)) : m.Type.BeginsApart) : this is Array a && a.Element.BeginsApart;
    /// <summary>What a value of it begins as, leaf by leaf: what its members say, and zero where nothing does.</summary>
    public IEnumerable<Seq<UInt128>> Starts => this is Record r ? r.Members.SelectMany(m => m.Start ?? m.Type.Starts) : Leaves.Select(l => new Seq<UInt128>(new UInt128[l.Lanes]));

    public bool InPlace => this == Stream || this is Array || (this is Record r && r.Members.Any(m => m.Type.InPlace));

    public bool HoldsStream => this == Stream || (this is Record r && r.Members.Any(m => m.Type.HoldsStream));

    /// <summary>Whether it is or holds a view.</summary>
    public bool HoldsView => this is View || (this is Record r && r.Members.Any(m => m.Type.HoldsView)) || (this is Array a && a.Element.HoldsView);

    /// <summary>
    /// A view whose elements hold views, or whose type says its length; or a reference. It names one place for good, so it stands in a parameter or a
    /// let and nowhere else: what lies there is a buffer of the function or its caller's, whichever way the code ran (spec/lang.md §11).
    /// </summary>
    public bool IsPlace => this is Ref or Owner or View { Count: not null } || (this is View v && v.Element.HoldsView);

    /// <summary>Whether every pattern of bits is one of its values, so that bytes may become it.</summary>
    public bool IsTotal => this switch {
        Plain p => p.Limits is null && p.Type.IsInt, Enum e => e.Set, Array a => a.Element.IsTotal, Record r => r.Members.All(m => m.Type.IsTotal), _ => false,
    };

    /// <summary>Whether some part of it was already refused, so it has no layout.</summary>
    public bool IsBroken => IsUnknown || (this is Array a && a.Element.IsBroken) || (this is View v && v.Element.IsBroken) || (this is Maybe m && m.Of.IsBroken) || (this is Record r && r.Members.Any(m => m.Type.IsBroken));

    /// <summary>Every scalar and vector type in it, through its arrays: what it may hold, not its values.</summary>
    public IEnumerable<PType> Parts => this switch {
        Array a => a.Element.Parts,
        Record r => r.Members.SelectMany(m => m.Type.Parts),
        _ => Leaves,
    };

    /// <summary>The layout of a type that state or a command holds (spec/layout.md §2). What was refused of a struct is a byte there: its other members are still asked for.</summary>
    public LType ToLayout() => this switch {
        _ when this == Stream => new StreamType(),
        // A layout has the ends alone: two of them are compared, and what one of them was written as may be another number in the other.
        Plain { Limits: { } b } p => p.Type.IsVector ? new VecType(p.Type.Kind, p.Type.Lanes, b with { Written = null }) : new ScalarType(p.Type.Kind, b with { Written = null }),
        Plain p => Verifier.ToLayout(p.Type),
        Enum e => new EnumType(e.Whole.Kind, e.Set, Laid(e.Values), Laid(e.Retired)) { Optional = e.Optional },
        Record r => new StructType(r.Members.Select(m => new Field(m.Name, m.Name, m.Type.IsBroken ? LType.Of(Kind.U8) : m.Type.ToLayout(), m.Was)).ToArray(), r.Retired),
        Array a => new ArrayType(a.Element.ToLayout(), a.Count),
        _ => throw new InvalidOperationException($"{this} has no layout"),
    };

    static Seq<EnumValue> Laid(Seq<Value> values) => values.Select(v => new EnumValue(v.Name, (Int128)v.Number, v.Was) {
        Bare = v.Bare, Of = v.Of?.ToLayout(), Begins = v.Begins, Start = v.Of is null ? Seq<byte>.Empty : Image(v.Of, v.Start),
    }).ToArray();

    /// <summary>The same for any memory of node code's, where a struct may also hold addresses, as the u64 each is.</summary>
    public LType InMemory() => this switch {
        Plain { Type.Kind: Kind.Ptr } => LType.Of(Kind.U64),
        View { Count: null } => new StructType([new Field("at", LType.Of(Kind.U64)), new Field("length", LType.Of(Kind.U64))]),
        Record r => new StructType(r.Members.Select(m => new Field(m.Name, m.Type.IsBroken ? LType.Of(Kind.U8) : m.Type.InMemory())).ToArray()),
        Array a => new ArrayType(a.Element.InMemory(), a.Count),
        _ => ToLayout(),
    };

    /// <summary>A predecessor's field type, from its descriptor: what <c>old.name</c> is.</summary>
    public static Ty FromLayout(LType t) => t switch {
        StreamType => Stream,
        ArrayType a => new Array(FromLayout(a.Element), a.Count),
        ScalarType s => new Plain(PType.Of(s.Kind), s.Limits),
        VecType v => new Plain(PType.Vec(v.Element, v.Count), v.Limits),
        EnumType { Optional: true } e => Enum.Perhaps(FromLayout(e.Values[1].Of!)),
        EnumType e => new Enum("old", PType.Of(e.Whole), e.Set, Named(e.Values), Named(e.Retired), null) { Numbered = !e.Holds },
        StructType st => new Record("old", st.Fields.Select(f => (f.Key, FromLayout(f.Type))).ToArray()),
        _ => Unknown,
    };

    static Seq<Value> Named(Seq<EnumValue> values) => values.Select(v => v.Of is null ? new Value(v.Key, v.Number, v.Was) : FromLayout(v.Of) is var of ? new Value(v.Key, v.Number, v.Was) { Of = of, Start = of.Starts.ToArray() } : null!).ToArray();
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
        _ when t.IsFixed => new(Formats.Fixed.Least(t.Kind), Formats.Fixed.Max(t.Kind)),
        Kind.Snorm16 => new(short.MinValue, short.MaxValue),
        Kind.Ptr => new(0, ulong.MaxValue),
        _ when t.IsInt => new(Int.MinOf(IntOf(t)), Int.MaxOf(IntOf(t))),
        _ => Any,
    };

    public static Kind IntOf(PType t) => t.Kind;

    /// <summary>No number at all: what is proved where no run comes. All that is made of it is nothing too, and it fits everywhere, so that knowing more of a name never refuses.</summary>
    public static readonly Range Nothing = new(1, 0);
    static Range Some(Range r) => r.Low > r.High ? Nothing : r;

    public bool ExcludesZero => NotZero || Low > 0 || High < 0;
    public bool Within(Range r) => IsEmpty || Low >= r.Low && High <= r.High;
    public bool IsEmpty => Low > High;

    public Range Join(Range o) => IsEmpty ? o : o.IsEmpty ? this : new(BigInteger.Min(Low, o.Low), BigInteger.Max(High, o.High), ExcludesZero && o.ExcludesZero);
    public Range Meet(Range o) => Some(new(BigInteger.Max(Low, o.Low), BigInteger.Min(High, o.High), NotZero || o.NotZero));
    /// <summary>The range of what gives more for more.</summary>
    public Range Through(Func<BigInteger, BigInteger> f, bool notZero = false) => IsEmpty ? Nothing : new(f(Low), f(High), notZero);

    /// <summary>A nonzero input can become zero at either end of a declared range.</summary>
    public Range Saturate(Range limits) => IsEmpty ? Nothing : new(
        BigInteger.Clamp(Low, limits.Low, limits.High),
        BigInteger.Clamp(High, limits.Low, limits.High),
        NotZero && (Low >= 0 || limits.Low < 0) && (High <= 0 || limits.High > 0));

    /// <summary>A product without carries: its highest one stands where the two highest ones come together, so it is zero only where one of them is.</summary>
    public static Range Carryless(Range a, Range b) {
        static BigInteger Over(BigInteger x, BigInteger y) => x.IsZero || y.IsZero ? 0 : BigInteger.One << (int)(x.GetBitLength() + y.GetBitLength() - 2);
        return a.IsEmpty || b.IsEmpty ? Nothing : new(Over(a.Low, b.Low), BigInteger.Max(0, (2 * Over(a.High, b.High)) - 1), a.ExcludesZero && b.ExcludesZero);
    }

    /// <summary>The range with a zero at either end cut off, once zero is excluded.</summary>
    public Range Without0() => IsEmpty ? this : Some(Low == 0 ? new(1, High, true) : High == 0 ? new(Low, -1, true) : this with { NotZero = true });

    static Range Corners(Range a, Range b, Func<BigInteger, BigInteger, BigInteger> f) {
        var (w, x, y, z) = (f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High));
        return new(BigInteger.Min(BigInteger.Min(w, x), BigInteger.Min(y, z)), BigInteger.Max(BigInteger.Max(w, x), BigInteger.Max(y, z)));
    }

    /// <summary>The exact results of an integer operation, before any wrap or saturation.</summary>
    public static Range Arith(Arith op, Range a, Range b) => a.IsEmpty || b.IsEmpty ? Nothing : op switch {
        Pir.Arith.Add => new(a.Low + b.Low, a.High + b.High),
        Pir.Arith.Sub => new(a.Low - b.High, a.High - b.Low),
        Pir.Arith.Mul => Corners(a, b, (x, y) => x * y) with { NotZero = a.ExcludesZero && b.ExcludesZero },
        Pir.Arith.Min => new(BigInteger.Min(a.Low, b.Low), BigInteger.Min(a.High, b.High)),
        Pir.Arith.Max => new(BigInteger.Max(a.Low, b.Low), BigInteger.Max(a.High, b.High)),
        Pir.Arith.Div => Quotients(a, b),
        Pir.Arith.Rem => Remainders(a, b),
        Pir.Arith.And when a.Low >= 0 || b.Low >= 0 => new(0, a.Low >= 0 && b.Low >= 0 ? BigInteger.Min(a.High, b.High) : a.Low >= 0 ? a.High : b.High),
        // A one set in either stays set, so the result is no less than each: and below zero, or not zero, where either is.
        Pir.Arith.Or => new(a.Low >= 0 && b.Low >= 0 ? BigInteger.Max(a.Low, b.Low) : BigInteger.Min(a.Low, b.Low),
            a.High < 0 || b.High < 0 ? -1 : Ones(BigInteger.Max(a.High, b.High)), a.ExcludesZero || b.ExcludesZero),
        Pir.Arith.Xor when a.Low >= 0 && b.Low >= 0 => new(0, Ones(BigInteger.Max(a.High, b.High))),
        Pir.Arith.Shr when b.Low >= 0 && b.High < 128 => Corners(a, b, (x, n) => x >> (int)n),
        Pir.Arith.Shl when b.Low >= 0 && b.High < 128 => Corners(a, b, (x, n) => x << (int)n) with { NotZero = a.ExcludesZero },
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
        return new(BigInteger.Min(0, BigInteger.Max(-d, a.Low)), BigInteger.Max(0, BigInteger.Min(d, a.High)));
    }

}
