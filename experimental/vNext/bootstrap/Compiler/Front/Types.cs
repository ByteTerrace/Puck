using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What a view or a reference shows, whether it may write it, and whether it shows <paramref name="One"/> value and no part of an array.</summary>
public readonly record struct Shows(Ty Of, bool Writes, bool One);

/// <summary>Represents a language type: PIR scalars and vectors, structs, enums, views, tables, and error sentinels.</summary>
public abstract record Ty {
    public static readonly Ty Bool = new Plain(PType.Bool), Fixed64 = new Plain(PType.Fixed64), Unit64 = new Plain(PType.Of(Kind.Unit64)), Fixed32 = new Plain(PType.Of(Kind.Fixed32)),
        Float32 = new Plain(PType.Float32), Ptr = new Plain(PType.Ptr), U32 = new Plain(PType.U32), I32 = new Plain(PType.I32),
        I64 = new Plain(PType.Of(Kind.I64)), U64 = new Plain(PType.Of(Kind.U64)), I128 = new Plain(PType.Of(Kind.I128)), U128 = new Plain(PType.Of(Kind.U128)), I256 = new Plain(PType.Of(Kind.I256)), U256 = new Plain(PType.Of(Kind.U256)), Vec2 = new Plain(PType.Vec(Kind.Fixed64, 2)), Words = new Plain(PType.Vec(Kind.U32, 4));
    /// <summary>Unit type returned by functions without a return value.</summary>
    public static readonly Ty None = new Special("nothing");
    /// <summary>Sentinel for an already-reported or unresolved type; compatible with any type to avoid cascading errors.</summary>
    public static readonly Ty Unknown = new Special("unknown");
    /// <summary>The <c>HostTable</c> pointer (<c>spec/abi.md §5</c>) whose members are host API entries.</summary>
    public static readonly Ty Host = new Special("Host");


    public sealed record Plain(PType Type, Bounds? Limits = null) : Ty {
        public override string ToString() => Type.ToString() + Limits?.Text(Type.Kind);
        public Plain Lane => new(Type.Element, Limits);
        /// <summary>Gets whether this is a scalar integer type.</summary>
        public bool IsWhole => Type is { IsInt: true, IsVector: false };
    }
    public Ty Bare => this is Plain { Limits: not null } p ? new Plain(p.Type) : this;
    public Range Domain => this is Plain { Limits: { } b } ? new(b.Low, b.High) : Held is { } t ? Range.Of(t.Element) : default;
    public bool CanStart => this switch {
        Record r => r.Members.All(m => m.Start is not null || m.Type.CanStart) && r.Failing(true) is null,
        Array a => a.Element.CanStart,
        Population => true,
        _ => HasZero,
    };
    /// <summary>Gets whether all-zero bytes form a valid value of this type (for enums, checks the payload of variant 0).</summary>
    internal bool HasZero => this switch {
        Plain { Limits: not null } => !Domain.ExcludesZero,
        Record r => r.Members.All(m => m.Type.HasZero) && r.Failing(false) is null,
        Array a => a.Element.HasZero,
        Population => true,
        Enum { Set: false } e => e.Values.Any(v => v.Number.IsZero && v.Of?.HasZero != false),
        Open o => o.Zeroed,
        _ => true,
    };
    public sealed record Special(string Name) : Ty { public override string ToString() => Name; }
    /// <summary>A type that a function or struct leaves open with <c>where T in any</c> (<c>spec/lang.md §4</c>). A value of it only moves and is compared, as one of an enum is.</summary>
    /// <remarks>It counts as one byte wherever a size is asked for: members and elements keep their order at any size, so what is known of them holds. Code takes the sizes from <see cref="Shape"/>.</remarks>
    /// <param name="At">Which of the types that the declaration leaves open it is, counted from 0 in the order of the clauses.</param>
    public sealed record Open(string Name, int At) : Ty {
        /// <summary>Gets whether it stands only for types of which all-zero bytes are a value (<c>where T in zeroed</c>), so that room of them can be made.</summary>
        public bool Zeroed { get; init; }
        /// <summary>Gets whether the function whose interface says this compares values of it or takes their hash, so that no type with views stands for it.</summary>
        public bool Compared { get; init; }
        public override string ToString() => Name;
    }
    /// <summary>Exact rational value of an untyped constant. <paramref name="Long"/> marks decimals with more than nine fractional digits, which round on use rather than inside a formula.</summary>
    /// <param name="Text">The source expression as written.</param>
    /// <param name="Cure">Rewritten declaration that preserves the fraction when integer division truncates, or an empty string.</param>
    public sealed record Exact(BigInteger Over, BigInteger Under, bool Whole, bool Long = false, string Text = "", string Cure = "") : Ty { public override string ToString() => Text; }
    public sealed record Table(Ty Element, int Count) : Ty {
        public override string ToString() => $"[{Element}; {Count}]";
        /// <summary>The element of the innermost rows, and how many rows or elements each level has, outermost first: `[[u8; 4]; 3]` has 3, then 4.</summary>
        public (Ty Element, int[] Levels) Flat => Element is Table row && row.Flat is var (element, levels) ? (element, [Count, .. levels]) : (Element, [Count]);
    }

    /// <summary>Fixed-size array stored in state or memory (<c>spec/lang.md §6</c>); accessed in place rather than copied by value.</summary>
    public sealed record Array(Ty Element, int Count) : Ty {
        public override string ToString() => $"[{Element}; {Count}]";
        /// <summary>Gets the innermost element type and flattened contiguous element count.</summary>
        public (Ty Element, int Count) Flat => Element is Array inner && inner.Flat is var (element, count) ? (element, checked(count * Count)) : (Element, Count);
    }
    /// <summary>
    /// At most <paramref name="Count"/> members that come and go, in the state field <paramref name="Field"/>, or in the member of a struct that it names as <c>Camp.army</c> (<c>spec/layout.md §3</c>). In memory it is
    /// a struct of <see cref="Places"/>, with the offsets of <see cref="Measure.Pool"/>.
    /// </summary>
    public sealed record Population(string Field, Ty Element, int Count) : Ty {
        public override string ToString() => $"[{Element}; ..={Count}]";
        /// <summary>How many words hold a bit for each place.</summary>
        public int Rows => (Count + 63) / 64;
        /// <summary>The key under which memory has it, where no struct has a name.</summary>
        public static string Key(string field) => field[(field.LastIndexOf('.') + 1)..];
        /// <summary>Whether it lies in a struct, of which there can be many.</summary>
        public bool IsWithin => Field.Contains('.');
        /// <summary>The module that declares it, once another looks at it.</summary>
        public string Home { get; init; } = "";
        /// <summary>One bit for each place that is taken, how often each was given, the number that tells this population from all others of its world, and the members.</summary>
        /// A population whose members hold populations counts how many it has made, behind its number.
        public Record Places => new("Population", Element.IsPeopled
            ? [("occupancy", new Array(U64, Rows)), ("generation", new Array(U32, Count)), ("number", U64), ("made", U64), ("member", new Array(Element, Count))]
            : [("occupancy", new Array(U64, Rows)), ("generation", new Array(U32, Count)), ("number", U64), ("member", new Array(Element, Count))]);
        /// <summary>What names one of its members: its place, the generation at which it was given that, and the number of the population.</summary>
        public static Record Id(string field, int count) => new($"{field}.Id", [("slot", new Plain(PType.U32, new Bounds(0, count - 1))), ("generation", U32), ("population", U64)], "") { Names = (field, count) };
        /// <summary>Gets the type of a name of one of these members.</summary>
        public Record Name => Id(Field, Count) with { Home = Home };
    }
    /// <summary>Borrowed reference to a struct in memory, passed as a pointer in PIR and the ABI.</summary>
    public sealed record Ref(Record Target) : Ty { public override string ToString() => $"&{Target}"; }

    /// <summary>Address of another module instance’s state for owner calls and reads of exported state (<c>spec/lang.md §8</c>).</summary>
    public sealed record Owner(string Module) : Ty { public override string ToString() => Module; }

    /// <summary>Read-only (<c>[T]</c>) or writable (<c>&amp;[T]</c>) view over contiguous elements (<c>spec/lang.md §11</c>). When <paramref name="Count"/> is set, the length is static and only the address is passed.</summary>
    public sealed record View(Ty Element, bool Writes, uint? Count = null) : Ty {
        /// <summary>Maximum view size in bytes. Length fits the <c>2^32 - 1</c> iteration limit for <c>length(view)</c>, and adding two lengths fits <c>u64</c>.</summary>
        public const long Most = uint.MaxValue;
        /// <summary>Gets whether this stands for the one element itself, which is reached where it lies: a struct with arrays or a population as a parameter.</summary>
        public bool One { get; init; }
        /// <summary>Returns the type of a name for a thing that is reached where it lies.</summary>
        public static View Of(Ty element, bool writes = false) => new(element, writes, 1) { One = true };
        public override string ToString() => $"{(Writes ? "&" : "")}{(!One ? $"[{Element}{(Count is { } n ? $"; {n}" : "")}]" : Element is Population p ? p.Field : $"{Element}")}";
        public int Stride => Formats.Measure.Of(Element.InMemory(), LayoutRule.State) is var (size, align) ? Math.Max(1, Formats.Measure.Round(size, align)) : 1;
        /// <summary>Gets the valid element-length range for this view.</summary>
        public Range Lengths => Count is { } n ? Range.Exactly(n) : new(0, Most / Stride);
    }
    /// <summary>What a parameter of type <c>fn(a: T) -&gt; R</c> stands for while compiling: a function or block that each call gives (<c>spec/lang.md §4</c>). It has no leaves, so no value holds it.</summary>
    public sealed record Behaviour(Seq<(string Name, Ty Type)> Takes, Ty Gives) : Ty {
        public override string ToString() => $"fn({string.Join(", ", Takes.Select(t => $"{t.Name}: {t.Type}"))}){(Gives == None ? "" : $" -> {Gives}")}";
    }
    /// <summary>Optional value type <c>T?</c>.</summary>
    public sealed record Maybe(Ty Of) : Ty { public override string ToString() => $"{Of}?"; }

    /// <summary>Struct member identified in saves by its name and earlier names (<c>spec/layout.md §5</c>).</summary>
    public sealed record Member(string Name, Ty Type, Seq<string> Was) {
        /// <summary>Explicit default value leaf by leaf; for arrays, either one repeated element or all elements in order.</summary>
        public Seq<Seq<UInt128>>? Start { get; init; }
    }

    /// <summary>Struct identity includes module, name and shape. <c>Home</c> is empty in the declaring module and null for built-ins.</summary>
    public sealed record Record(string Name, Seq<Member> Members, Seq<string> Retired, string? Home) : Ty {
        /// <summary>Gets the types that stand for those that the declaration leaves open: <c>Item</c> and <c>u32</c> in <c>Map(Item, u32)</c>. In the declaration itself each is an <see cref="Open"/>.</summary>
        public Seq<Ty> Of { get; init; } = Seq<Ty>.Empty;
        /// <summary>Gets whether this is the record of an input that asks another world (<c>spec/lang.md §8</c>). It is named after the function and stays in place.</summary>
        public bool Asks { get; init; }
        /// <summary>The field of the population whose members this names and the most it holds, or null (<see cref="Population.Id"/>).</summary>
        public (string Field, int Count)? Names { get; init; }
        /// <summary>Whether a value of it is written by the order of its members, without their names.</summary>
        public bool Positional { get; init; }
        /// <summary>What holds between its own members in every value of it. A name counts the members.</summary>
        public Seq<Fact> Facts { get; init; } = Seq<Fact>.Empty;
        public Record(string name, (string Name, Ty Type)[] members, string? home = null)
            : this(name, members.Select(m => new Member(m.Name, m.Type, Seq<string>.Empty)).ToArray(), Seq<string>.Empty, home) { }
        public override string ToString() => Of.Count == 0 ? Spell(Home, Name) : $"{Spell(Home, Name)}({string.Join(", ", Of)})";
        public int Find(string name) => Enumerable.Range(0, Members.Count).FirstOrDefault(i => Members[i].Name == name, -1);
        /// <summary>The layout with what the struct says of its numbers, by the bytes at which they lie.</summary>
        internal StructType Told(StructType st) {
            // Only numbers are kept in state: a view, whose length a fact can name, never is.
            if (Facts.Count == 0 || Facts.Any(f => f.Names.Any(n => Members[n.Of].Type is not Plain))) return st;
            var offsets = Measure.Struct(st, LayoutRule.State).Offsets;
            LayoutTerm Term(FactName n) => ((Plain)Members[n.Of].Type).Type.Element.Kind is var kind ? new((uint)(offsets[n.Of] + Math.Max(n.Lane, 0) * kind.Size), kind, n.Times) : null!;
            return st with { Facts = Facts.Select(f => new LayoutFact(f.Names.Select(Term).OrderBy(t => t.At).ToArray(), (Int128)f.Plus)).ToArray() };
        }

        /// <summary>Finds what the struct says that is not so where each member begins with its default, or with zero where it has none.</summary>
        /// <param name="defaults">Whether the defaults count. Without them every member is zero.</param>
        public Fact? Failing(bool defaults) => Facts.FirstOrDefault(f => !f.Holds(n => defaults && Members[n.Of] is var m && m.Start is { } start
            ? Literals.Value(m.Type.Leaves.ElementAt(n.Leaf).Element, start[n.Leaf][Math.Max(n.Lane, 0)]) : 0));
    }

    /// <summary>An enum variant or a flag in a flag set.</summary>
    public sealed record Value(string Name, BigInteger Number, Seq<string> Was) {
        /// <summary>Optional payload type, default payload leaves, and whether payload defaults may be omitted.</summary>
        public Ty? Of { get; init; }
        public Seq<Seq<UInt128>> Start { get; init; } = Seq<Seq<UInt128>>.Empty;
        public bool Begins { get; init; }
        /// <summary>Earlier variant names matched without their former payload.</summary>
        public Seq<string> Bare { get; init; } = Seq<string>.Empty;
    }

    /// <summary>Enum or flag set (<see cref="Set"/>) over an integer type (<c>spec/lang.md §10</c>). Flag sets admit any bit pattern of <paramref name="Whole"/>.</summary>
    public sealed record Enum(string Name, PType Whole, bool Set, Seq<Value> Values, Seq<Value> Retired, string? Home) : Ty {
        /// <summary>Gets whether variants carry explicit numbers for conversion to and from integers.</summary>
        public bool Numbered { get; init; }
        /// <summary>Gets whether this enum represents a stored optional type <c>T?</c> (<c>none</c> or <c>some(T)</c>).</summary>
        public bool Optional { get; init; }
        public static Enum Perhaps(Ty of) => new("?", PType.Of(Kind.U8), false, new Value[] { new("none", 0, Seq<string>.Empty), new("some", 1, Seq<string>.Empty) { Of = of, Start = of.Starts.ToArray(), Begins = of.Begins } }, Seq<Value>.Empty, null) { Optional = true };
        public Value Some => Values[1];
        /// <summary>Gets the tag-only enum containing only variant names and numbers.</summary>
        public Enum Bared => this with { Optional = false, Values = Values.Select(v => new Value(v.Name, v.Number, v.Was)).ToArray() };
        /// <summary>Gets whether any variant carries a payload; such enums are encoded as words with the tag in byte 0.</summary>
        public bool Holds => Values.Any(v => v.Of is not null);
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Enum, int[]> Measured = [];
        /// <summary>Gets the total byte size and payload byte offset under state layout rules.</summary>
        public (int Size, int Room) Placed => Measured.GetValue(this, e => Measure.Named((EnumType)e.ToLayout(), LayoutRule.State) is var (size, _, room) ? [size, room] : []) is [var size, var room] ? (size, room) : default;
        public IEnumerable<PType> WordTypes => Placed.Size is var size && size > 8 ? Enumerable.Repeat(PType.Of(Kind.U64), size / 8) : [PType.Of(size switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, _ => Kind.U64 })];
        /// <summary>Encodes a constant variant and payload leaves into packed integer words.</summary>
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
        /// <summary>Formats <paramref name="number"/> as a variant shorthand or explicit conversion.</summary>
        public string Spelled(BigInteger number) => Values.FirstOrDefault(v => v.Number == number) is { } v ? $".{v.Name}" : $"{this}({number})";
        /// <summary>Gets the inclusive interval between the lowest and highest variant numbers.</summary>
        public Range Numbers => new(Values.Min(v => v.Number), Values.Max(v => v.Number));
    }

    /// <summary>Returns the byte offset of the <paramref name="leaf"/>-th scalar or vector within <paramref name="t"/>.</summary>
    public static int LeafOffset(LType t, int leaf, LayoutRule rule, out LType type) {
        if (t is HandleType) {
            // The place and the generation, of 32 bits, and the number of the population, of 64.
            type = LType.Of(leaf == 2 ? Kind.U64 : Kind.U32);
            return leaf * 4;
        }
        if (t is not StructType st) {
            type = t;
            return leaf * 8;  // Multi-word tagged enums store their words at 8-byte offsets.
        }
        var (_, _, offsets) = Measure.Struct(st, rule);
        for (var i = 0; ; i++) {
            var n = LeavesOf(st.Fields[i].Type);
            if (leaf < n) {
                return offsets[i] + LeafOffset(st.Fields[i].Type, leaf, rule, out type);
            }
            leaf -= n;
        }
    }

    static int LeavesOf(LType t) => t is StructType st ? st.Fields.Sum(f => LeavesOf(f.Type)) : t is EnumType { Holds: true } e ? Math.Max(1, Measure.Named(e, LayoutRule.State).Size / 8) : t is ScalarType { Kind.IsWide: true } ? PType.WideWords : t is HandleType ? 3 : 1;

    /// <summary>Serializes a value's leaf representations into state-layout bytes.</summary>
    public static byte[] Image(Ty type, IReadOnlyList<Seq<UInt128>> leaves) {
        var laid = type.ToLayout();
        var bytes = new byte[Measure.Of(laid, LayoutRule.State).Size];
        foreach (var (t, i) in type.Leaves.Select((t, i) => (t, i))) {
            var at = LeafOffset(laid, i, LayoutRule.State, out _);
            foreach (var bits in leaves[i]) {
                for (var k = 0; k < t.Kind.Size; k++) {
                    bytes[at++] = (byte)(bits >> (8 * k) & 255);
                }
            }
        }
        return bytes;
    }

    /// <summary>Encodes the elements of an array as state layout bytes, from one start value for all of them or from a list. Nested arrays lie flat in element order.</summary>
    public static byte[] Listed(Array array, IReadOnlyList<Seq<UInt128>> begins) {
        var (element, count) = array.Flat;
        var ((size, align), leaves) = (Measure.Of(element.ToLayout(), LayoutRule.State), element.Leaves.Count());
        var (stride, image) = (Measure.Round(size, align), new byte[Measure.Of(array.ToLayout(), LayoutRule.State).Size]);
        for (var k = 0; k < count; k++) {
            Image(element, [.. begins.Skip(begins.Count == leaves ? 0 : k * leaves).Take(leaves)]).CopyTo(image, k * stride);
        }
        return image;
    }

    /// <summary>Encodes the value that this type begins with as state layout bytes.</summary>
    public byte[] Begun() {
        if (!InPlace) {
            return Image(this, Starts.ToArray());
        }
        var image = new byte[Measure.Of(ToLayout(), LayoutRule.State).Size];
        Begin(this, 0);
        return image;

        // In-place arrays initialize each element from its struct defaults.
        void Begin(Ty type, int at) {
            if (type is Array a && a.BeginsApart) {
                var (size, align) = Measure.Of(a.Element.ToLayout(), LayoutRule.State);
                for (var i = 0; i < a.Count; i++) {
                    Begin(a.Element, at + (i * Measure.Round(size, align)));
                }
            } else if (type is Record r && r.BeginsApart) {
                var (_, _, offsets) = Measure.Struct((StructType)r.ToLayout(), LayoutRule.State);
                for (var i = 0; i < r.Members.Count; i++) {
                    var (member, from) = (r.Members[i], at + offsets[i]);
                    if (member is { Start: { } each, Type: Array many }) {
                        Listed(many, each).CopyTo(image, from);
                    } else if (member.Start is { } start && member.Type is not Record) {
                        Image(member.Type, start).CopyTo(image, from);
                    } else {
                        Begin(member.Start is { } given ? Said((Record)member.Type, new(given)) : member.Type, from);
                    }
                }
            }
        }
        // Applies member-level overrides to a nested struct record.
        static Record Said(Record r, Queue<Seq<UInt128>> given) => r with {
            Members = r.Members.Select(m => m.Type is Record inner ? m with { Type = Said(inner, given), Start = null } : m with { Start = m.Type.Leaves.Select(_ => given.Dequeue()).ToArray() }).ToArray(),
        };
    }

    static string Spell(string? home, string name) => string.IsNullOrEmpty(home) ? name : $"{home}.{name}";

    /// <summary>Qualifies locally declared types with <paramref name="module"/> for external interfaces.</summary>
    public Ty Homed(string module) => this switch {
        // A type given to a struct of another module can be one of this module.
        Record r when r.Home is { Length: 0 } || r.Of.Count > 0 => r with { Home = r.Home is { Length: 0 } ? module : r.Home, Of = r.Of.Select(t => t.Homed(module)).ToArray(), Members = r.Members.Select(m => m with { Type = m.Type.Homed(module) }).ToArray() },
        Enum { Optional: true } e => Enum.Perhaps(e.Some.Of!.Homed(module)),
        Enum { Home: "" } e => e with { Home = module, Values = e.Values.Select(v => v with { Of = v.Of?.Homed(module) }).ToArray() },
        Array a => a with { Element = a.Element.Homed(module) },
        Population p => p with { Element = p.Element.Homed(module), Home = p.Home.Length == 0 ? module : p.Home },
        Table t => t with { Element = t.Element.Homed(module) },
        Ref r => new Ref((Record)r.Target.Homed(module)),
        View v => v with { Element = v.Element.Homed(module) },
        Maybe m => new Maybe(m.Of.Homed(module)),
        Behaviour b => new Behaviour(b.Takes.Select(t => (t.Name, t.Type.Homed(module))).ToArray(), b.Gives.Homed(module)),
        // Strip source range spelling for external interfaces; only endpoint bounds matter across modules.
        Plain { Limits: { Written: not null } b } p => p with { Limits = b with { Written = null } },
        _ => this,
    };

    /// <summary>Gets whether this type is or holds one that is left open.</summary>
    public bool IsOpen => this switch {
        Open => true, Record r => r.Of.Any(t => t.IsOpen), Enum e => e.Values.Any(v => v.Of?.IsOpen == true), Array a => a.Element.IsOpen, Table t => t.Element.IsOpen, Ref r => r.Target.IsOpen, View v => v.Element.IsOpen, Maybe m => m.Of.IsOpen,
        Behaviour b => b.Gives.IsOpen || b.Takes.Any(t => t.Type.IsOpen), _ => false,
    };

    /// <summary>The types that this one leaves open. What a behaviour takes or gives is not looked at, since nothing holds that.</summary>
    public IEnumerable<Open> Opens => this switch {
        Open o => [o], Record r => r.Of.SelectMany(t => t.Opens), Enum { Optional: true } e => e.Some.Of!.Opens, Array a => a.Element.Opens, Ref r => r.Target.Opens, View v => v.Element.Opens, Maybe m => m.Of.Opens, _ => [],
    };

    /// <summary>Returns this type with <paramref name="with"/> for those that are left open, each at its <see cref="Open.At"/>.</summary>
    public Ty Closed(Seq<Ty> with) => !IsOpen ? this : this switch {
        Open o => with[o.At],
        Record r => r with { Of = r.Of.Select(t => t.Closed(with)).ToArray(), Members = r.Members.Select(m => m with { Type = m.Type.Closed(with) }).ToArray(), Facts = Closed(r.Facts, [.. r.Members.Select(m => m.Type)], None, with) },
        Enum { Optional: true } e => Enum.Perhaps(e.Some.Of!.Closed(with)),
        Array a => a with { Element = a.Element.Closed(with) }, Table t => t with { Element = t.Element.Closed(with) }, Ref r => new Ref((Record)r.Target.Closed(with)), View v => v with { Element = v.Element.Closed(with) }, Maybe m => new Maybe(m.Of.Closed(with)),
        Behaviour b => new Behaviour(b.Takes.Select(t => (t.Name, t.Type.Closed(with))).ToArray(), b.Gives.Closed(with)),
        _ => throw new InvalidOperationException($"`{this}` cannot leave a type open"),
    };

    /// <summary>Returns facts about values of the types <paramref name="of"/> and a result with <paramref name="with"/> for the types left open: what they name may be another of the numbers that hold a value.</summary>
    internal static Seq<Fact> Closed(Seq<Fact> facts, IReadOnlyList<Ty> of, Ty result, Seq<Ty> with) {
        return facts.Select(f => f with { Names = f.Names.Select(n => n with { Leaf = LeafIn(n.Of < 0 ? result : of[n.Of], with, n.Leaf) }).ToArray() }).ToArray();
    }

    /// <summary>Which of the values that hold a <paramref name="type"/> value number <paramref name="leaf"/> is once <paramref name="with"/> stand for the types left open.</summary>
    internal static int LeafIn(Ty type, Seq<Ty> with, int leaf) {
        switch (type) {
            case { IsOpen: false } or View or Ref: return leaf;
            case Open o: return leaf == 0 ? 0 : with[o.At].Leaves.Count() + leaf - 1;
            case Maybe m: return LeafIn(m.Of, with, leaf);
            case Record r: {
                var before = 0;
                foreach (var member in r.Members) {
                    var many = member.Type.Leaves.Count();
                    if (leaf < many) return before + LeafIn(member.Type, with, leaf);
                    (leaf, before) = (leaf - many, before + member.Type.Closed(with).Leaves.Count());
                }
                return before + leaf;
            }
            default: throw new InvalidOperationException($"No values hold `{type}`");
        }
    }

    /// <summary>Gets how this type lies in memory, for code that does not know its names or leaves it open.</summary>
    public Shape Shape => this switch {
        Open o => new Shape.Leaf(PType.Open(o.At)),
        Plain { Type.IsWide: true } => new Shape.Parts(Leaves.Select(word => (Shape)new Shape.Leaf(word)).ToArray()),
        Plain p => new Shape.Leaf(p.Type),
        Enum { Holds: false } e => new Shape.Leaf(e.Whole),
        Enum { IsOpen: false } e => new Shape.Parts(e.WordTypes.Select(w => (Shape)new Shape.Leaf(w)).ToArray(), Measure.Of(e.ToLayout(), LayoutRule.State).Align),
        Record r => new Shape.Parts(r.Members.Select(m => m.Type.Shape).ToArray()),
        Array a => new Shape.Many(a.Element.Shape, a.Count),
        View { Count: null } => new Shape.Parts([new Shape.Leaf(PType.Ptr), new Shape.Leaf(PType.Of(Kind.U64))]),
        _ => throw new InvalidOperationException($"`{this}` has no shape"),
    };

    /// <summary>Gets whether a value of this type can stand for one that is left open: numbers, vectors, enums, views and structs of these.</summary>
    public bool Stands => this is Open or Plain or Record or Enum { Optional: false } or View { Count: null, One: false } && !InPlace && !HoldsAddress && !IsBroken;

    /// <summary>Gets whether a value of this type is or holds a raw address, which no view is.</summary>
    bool HoldsAddress => this switch { View => false, Record r => r.Members.Any(m => m.Type.HoldsAddress), _ => Parts.Any(p => p.Kind == Kind.Ptr) };

    /// <summary>Gets whether a value of this type is or holds an optional one of a type left open. Its bytes are packed by a size that is not known.</summary>
    public bool Packs => this switch { Enum { Optional: true } e => e.Some.Of!.IsOpen, Record r => r.Members.Any(m => m.Type.Packs), Array a => a.Element.Packs, Maybe m => m.Of.Packs, _ => false };

    /// <summary>Gets whether a member of a population can be this: a value, or a struct with arrays of values, which is made and read in its place.</summary>
    /// A member may hold a population of its own, whose members hold none.
    public bool Lodges => IsKept || this is Record { Asks: false } r && r.Members.All(m => m.Type is Population p ? p.Element.Lodges && !p.Element.IsPeopled : m.Type is Array a ? a.Flat.Element.Lodges : m.Type.Lodges);

    /// <summary>Gets whether this is a population or holds one, whose number and generations outlast its members.</summary>
    public bool IsPeopled => this is Population || this is Array a && a.Element.IsPeopled || this is Record r && r.Members.Any(m => m.Type.IsPeopled);

    /// <summary>Gets whether this type can be stored as an enum payload or stored optional <c>T?</c>.</summary>
    public bool IsKept => !InPlace && !HoldsView && !IsPlace && this is not (Maybe or Table or Behaviour) && !Parts.Any(l => l.IsFloat || l.Kind == Kind.Ptr);

    /// <summary>Gets whether a value of this type holds the name of a member of a population, which means nothing in another world.</summary>
    public bool HoldsName => this switch {
        Record r => r.Names is not null || r.Members.Any(m => m.Type.HoldsName), Enum e => e.Values.Any(v => v.Of?.HoldsName == true),
        Array a => a.Element.HoldsName, Maybe m => m.Of.HoldsName, _ => false,
    };

    /// <summary>Gets whether a seat can supply this zero-initialized struct or an array of optional structs, one per place.</summary>
    public bool IsSeat => this is Record ? IsKept && CanStart && !BeginsApart : this is Array { Element: Enum { Optional: true, Some.Of: Record } };
    /// <summary>Gets whether a port can supply this type: a value that is <c>none</c> until the other world's export has arrived.</summary>
    public bool IsPort => this is Enum { Optional: true };
    /// <summary>Gets the layout of a seat's command or a port's record for plan identity. Wraps an array in a struct with one <c>places</c> field, and any other type in one with a <c>value</c> field.</summary>
    public LayoutDescriptor InputLayout => new(LayoutRule.State, ToLayout() as StructType ?? new StructType(new Field(this is Array ? "places" : "value", ToLayout())));

    /// <summary>Result structs for <c>add_carry</c> and <c>sub_borrow</c> (<c>spec/lang.md §4</c>).</summary>
    public static readonly Record AddCarry = new("AddCarry", [("sum", U64), ("carry", Bool)]);
    public static readonly Record SubBorrow = new("SubBorrow", [("difference", U64), ("borrow", Bool)]);

    /// <summary>Gets the PIR type for primitives, vectors, and addresses, or null for enums and aggregates.</summary>
    public PType? Pir => this is Plain p ? p.Type : this == Host || this is Ref or Owner ? PType.Ptr : null;
    public PType? Scalar => this is Plain { Type.IsVector: false } p ? p.Type : null;
    /// <summary>Gets the single PIR type for this value, including a packed enum of at most eight bytes, or null if none.</summary>
    public PType? Held => this is Enum e ? !e.Holds ? e.Whole : e.Placed.Size <= 8 ? e.WordTypes.First() : null : Pir;
    public bool IsUnknown => this == Unknown;

    /// <summary>Gets the ordered scalar and vector leaves that compose this type in PIR.</summary>
    public IEnumerable<PType> Leaves => this switch {
        Plain { Type.IsWide: true } => Enumerable.Repeat(PType.Of(Kind.U64), PType.WideWords),
        Plain p => [p.Type],
        Enum e => e.Holds ? e.WordTypes : [e.Whole],
        Record r => r.Members.SelectMany(m => m.Type.Leaves),
        _ when this == Host || this is Ref or Owner => [PType.Ptr],
        View { Count: not null } => [PType.Ptr],
        View => [PType.Ptr, PType.Of(Kind.U64)],
        Open o => [PType.Open(o.At)],
        // An optional view uses ulong.MaxValue for none, beyond every valid length. Other transient optionals add a bool.
        Maybe { Of: View { Count: null } } m => m.Of.Leaves,
        Maybe m => [.. m.Of.Leaves, PType.Bool],
        _ => [],
    };

    /// <summary>Gets for each of <see cref="Leaves"/> which word of which number it is, if that has several, or null.</summary>
    public IEnumerable<(Kind Of, int Word)?> WordOf => this switch {
        Record r => r.Members.SelectMany(m => m.Type.WordOf), Maybe m => [.. m.Of.WordOf, null],
        Plain { Type: { IsWide: true } t } => Enumerable.Range(0, PType.WideWords).Select(k => ((Kind, int)?)(t.Kind, k)), _ => Leaves.Select(_ => ((Kind, int)?)null),
    };

    /// <summary>Gets whether an initializer may be omitted because every part has a default.</summary>
    public bool Begins => this is Plain { Limits: not null } ? CanStart : this is Enum { Optional: true } or Record { Names: not null } || this is Record r && r.Members.All(m => m.Start is not null || m.Type.Begins);
    /// <summary>Gets whether any default value in this type is nonzero.</summary>
    public bool BeginsApart => this is Record r ? r.Members.Any(m => m.Start is { } s ? s.Any(l => l.Any(x => x != 0)) : m.Type.BeginsApart) : this is Array a && a.Element.BeginsApart;
    /// <summary>Gets default leaf values in order, using zero where unspecified.</summary>
    public IEnumerable<Seq<UInt128>> Starts => this is Record r ? r.Members.SelectMany(m => m.Start ?? m.Type.Starts) : Leaves.Select(l => new Seq<UInt128>(new UInt128[l.Lanes]));

    /// <summary>Gets whether values of this type are read where they lie instead of copied: arrays, structs with arrays, and the optional array of a port.</summary>
    public bool InPlace => this is Array or Population || (this is Record r && (r.Asks || r.Members.Any(m => m.Type.InPlace))) || (this is Enum { Optional: true } e && e.Some.Of is Array);

    /// <summary>Gets the record of one question if an input of this type asks another world, and how many places the input has, each with its own question.</summary>
    public (Record Record, int Places)? Asking => this switch {
        Record { Asks: true } r => (r, 1),
        Array { Element: Record { Asks: true } r } a => (r, a.Count),
        _ => null,
    };

    /// <summary>Gets whether this type is or contains a view.</summary>
    public bool HoldsView => this is View || (this is Record r && r.Members.Any(m => m.Type.HoldsView)) || (this is Array a && a.Element.HoldsView);

    /// <summary>Gets the views and references in a value of this type, without those that lie in what they show.</summary>
    public IEnumerable<Shows> Views => this switch {
        View v => [new(v.Element, v.Writes, v.One)], Ref r => [new(r.Target, true, true)], Maybe m => m.Of.Views, Array a => a.Element.Views,
        Record r => r.Members.SelectMany(m => m.Type.Views), _ => [],
    };

    /// <summary>Gets whether this is <c>[u8]</c> to read, as a text literal gives it.</summary>
    public bool IsText => this is View { Writes: false, Count: null, One: false, Element: Plain { Limits: null, Type: { Kind: Kind.U8, IsVector: false } } };
    /// <summary>Gets whether this is a view to read of numbers or of enums that are one number, such as a text. A constant can hold what it shows.</summary>
    public bool IsRun => this is View { Writes: false, Count: null, One: false, Element: Plain or Enum } v && v.Element.Held is { IsVector: false, IsWide: false, Kind: not Kind.Ptr };
    /// <summary>Gets whether a constant can hold a value of this type: numbers, enums, runs of them and structs of these.</summary>
    public bool IsConstant => IsRun || (this is Record r ? !InPlace && r.Members.All(m => m.Type.IsConstant) : !InPlace && !HoldsView && Leaves.Any() && Leaves.All(l => l.Kind != Kind.Ptr));
    /// <summary>For each number that holds a value of this type, whether it says where a run begins. The next one is its length.</summary>
    public IEnumerable<bool> TextLanes => this is Record r ? r.Members.SelectMany(m => m.Type.TextLanes) : IsRun ? [true, false] : Enumerable.Repeat(false, Leaves.Sum(l => l.Lanes));

    /// <summary>Gets whether this type is pinned to a single storage location (references, owner inputs, or fixed-length views) and restricted to parameters and inferred <c>let</c> bindings (<c>spec/lang.md §11</c>).</summary>
    public bool IsPlace => this is Ref or Owner or View { Count: not null };

    /// <summary>Gets whether every bit pattern represents a valid value of this type.</summary>
    public bool IsTotal => this switch {
        Plain p => p.Limits is null && p.Type.IsInt, Enum e => e.Set, Array a => a.Element.IsTotal, Record r => r.Members.All(m => m.Type.IsTotal), _ => false,
    };

    /// <summary>Checks for <c>Unknown</c> directly or through arrays, views, optional results and struct members.</summary>
    public bool IsBroken => IsUnknown || (this is Array a && a.Element.IsBroken) || (this is Population p && p.Element.IsBroken) || (this is View v && v.Element.IsBroken) || (this is Maybe m && m.Of.IsBroken) || (this is Behaviour h && (h.Gives.IsBroken || h.Takes.Any(t => t.Type.IsBroken))) || (this is Record r && r.Members.Any(m => m.Type.IsBroken));

    /// <summary>Gets all scalar and vector types nested within this type, descending through arrays.</summary>
    public IEnumerable<PType> Parts => this switch {
        Array a => a.Element.Parts,
        Population p => p.Element.Parts,
        Record r => r.Members.SelectMany(m => m.Type.Parts),
        _ => Leaves,
    };

    /// <summary>Returns the state-layout descriptor for this type (<c>spec/layout.md §2</c>), substituting <c>u8</c> for broken struct members.</summary>
    public LType ToLayout() => this switch {
        // Compare layouts by numeric bounds only, ignoring how the source spelled them.
        Plain { Limits: { } b } p => p.Type.IsVector ? new VecType(p.Type.Kind, p.Type.Lanes, b with { Written = null }) : new ScalarType(p.Type.Kind, b with { Written = null }),
        Plain { Type.Kind: Kind.Ptr } => throw new Refusal("PIR10", "Push blocks cannot contain pointer types. Pass values instead of addresses."),
        Plain p => p.Type.IsVector ? new VecType(p.Type.Kind, p.Type.Lanes) : LType.Of(p.Type.Kind),
        Enum e => new EnumType(e.Whole.Kind, e.Set, Laid(e.Values), Laid(e.Retired)) { Optional = e.Optional },
        Record { Names: var (field, count) } => new HandleType(Population.Key(field), count),
        Population p => new PoolType(p.Element.ToLayout(), p.Count, p.Element.Begun()),
        Record r => r.Told(new StructType(r.Members.Select(m => new Field(m.Name, m.Name, m.Type.IsBroken ? LType.Of(Kind.U8) : m.Type.ToLayout(), m.Was)).ToArray(), r.Retired)),
        Array a => new ArrayType(a.Element.ToLayout(), a.Count),
        Open => LType.Of(Kind.Open),
        _ => throw new InvalidOperationException($"{this} has no state layout"),
    };

    static Seq<EnumValue> Laid(Seq<Value> values) => values.Select(v => new EnumValue(v.Name, (Int128)v.Number, v.Was) {
        Bare = v.Bare, Of = v.Of?.ToLayout(), Begins = v.Begins, Start = v.Of is null ? Seq<byte>.Empty : Image(v.Of, v.Start),
    }).ToArray();

    /// <summary>Returns the in-memory layout for node code, encoding pointers as <c>u64</c> and unsized views as <c>(at, length)</c>.</summary>
    public LType InMemory() => this switch {
        Plain { Type.Kind: Kind.Ptr } => LType.Of(Kind.U64),
        View { Count: null } => new StructType([new Field("at", LType.Of(Kind.U64)), new Field("length", LType.Of(Kind.U64))]),
        Record r => new StructType(r.Members.Select(m => new Field(m.Name, m.Type.IsBroken ? LType.Of(Kind.U8) : m.Type.InMemory())).ToArray()),
        Array a => new ArrayType(a.Element.InMemory(), a.Count),
        Population p => p.Places.InMemory(),
        _ => ToLayout(),
    };

    /// <summary>Reconstructs a predecessor field type (<c>old.field</c>) from its layout descriptor.</summary>
    /// <param name="field">The field that has the type, after which the names of a population's members are called.</param>
    public static Ty FromLayout(LType t, string field = "") => t switch {
        ArrayType a => new Array(FromLayout(a.Element), a.Count),
        ScalarType s => new Plain(PType.Of(s.Kind), s.Limits),
        VecType v => new Plain(PType.Vec(v.Element, v.Count), v.Limits),
        EnumType { Optional: true } e => Enum.Perhaps(FromLayout(e.Values[1].Of!)),
        EnumType e => new Enum("old", PType.Of(e.Whole), e.Set, Named(e.Values), Named(e.Retired), null) { Numbered = !e.Holds },
        StructType st => new Record("old", st.Fields.Select(f => (f.Key, FromLayout(f.Type, f.Key))).ToArray()),
        PoolType p => new Population(field, FromLayout(p.Element), p.Capacity),
        HandleType h => Population.Id(h.Pool, h.Capacity),
        _ => Unknown,
    };

    static Seq<Value> Named(Seq<EnumValue> values) => values.Select(v => v.Of is null ? new Value(v.Key, v.Number, v.Was) : FromLayout(v.Of) is var of ? new Value(v.Key, v.Number, v.Was) { Of = of, Start = of.Starts.ToArray() } : null!).ToArray();
}

/// <summary>
/// Closed interval proved for an integer value or fixed-point raw integer, with an optional nonzero flag.
/// </summary>
/// <remarks>
/// Uses exact interval arithmetic (Moore 1966) over <see cref="BigInteger"/> so products of two <c>u128</c> values
/// remain exact at 256 bits.
/// </remarks>
public readonly record struct Range(BigInteger Low, BigInteger High, bool NotZero = false) {
    public static Range Exactly(BigInteger v) => new(v, v, v != 0);
    /// <summary>Fallback interval from -2^512 to 2^512, wide enough for a product of two <c>u256</c> values.</summary>
    public static readonly Range Any = new(-(BigInteger.One << 512), BigInteger.One << 512);

    /// <summary>Returns the scalar range for <paramref name="t"/>, or <see cref="Any"/> for a float.</summary>
    public static Range Of(PType t) => t.Kind switch {
        Kind.Bool => new(0, 1),
        Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64 => new(Formats.Fixed.Least(t.Kind), Formats.Fixed.Max(t.Kind)),
        Kind.Snorm16 => new(short.MinValue, short.MaxValue),
        Kind.Ptr => new(0, ulong.MaxValue),
        Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 => new(Int.MinOf(IntOf(t)), Int.MaxOf(IntOf(t))),
        Kind.Float16 or Kind.Float32 or Kind.Open => Any,
    };

    public static Kind IntOf(PType t) => t.Kind;

    /// <summary>Empty interval for unreachable code. Fits any range and contributes nothing to a union.</summary>
    public static readonly Range Nothing = new(1, 0);
    static Range Some(Range r) => r.Low > r.High ? Nothing : r;

    public bool ExcludesZero => NotZero || Low > 0 || High < 0;
    public bool Within(Range r) => IsEmpty || Low >= r.Low && High <= r.High;
    public bool IsEmpty => Low > High;

    public Range Join(Range o) => IsEmpty ? o : o.IsEmpty ? this : new(BigInteger.Min(Low, o.Low), BigInteger.Max(High, o.High), ExcludesZero && o.ExcludesZero);
    public Range Meet(Range o) => Some(new(BigInteger.Max(Low, o.Low), BigInteger.Min(High, o.High), NotZero || o.NotZero));
    /// <summary>Applies a monotone non-decreasing function <paramref name="f"/> to both endpoints.</summary>
    public Range Through(Func<BigInteger, BigInteger> f, bool notZero = false) => IsEmpty ? Nothing : new(f(Low), f(High), notZero);

    /// <summary>Clamps this range to <paramref name="limits"/>; clears <see cref="NotZero"/> if clamping can produce zero.</summary>
    public Range Saturate(Range limits) => IsEmpty ? Nothing : new(
        BigInteger.Clamp(Low, limits.Low, limits.High),
        BigInteger.Clamp(High, limits.Low, limits.High),
        NotZero && (Low >= 0 || limits.Low < 0) && (High <= 0 || limits.High > 0));

    /// <summary>Bounds an unsigned carryless product. The highest set bit positions add, so two nonzero operands cannot give zero.</summary>
    public static Range Carryless(Range a, Range b) {
        static BigInteger Over(BigInteger x, BigInteger y) => x.IsZero || y.IsZero ? 0 : BigInteger.One << (int)(x.GetBitLength() + y.GetBitLength() - 2);
        return a.IsEmpty || b.IsEmpty ? Nothing : new(Over(a.Low, b.Low), BigInteger.Max(0, (2 * Over(a.High, b.High)) - 1), a.ExcludesZero && b.ExcludesZero);
    }

    /// <summary>Trims zero from either endpoint and marks the range nonzero.</summary>
    public Range Without0() => IsEmpty ? this : Some(Low == 0 ? new(1, High, true) : High == 0 ? new(Low, -1, true) : this with { NotZero = true });

    static Range Corners(Range a, Range b, Func<BigInteger, BigInteger, BigInteger> f) {
        var (w, x, y, z) = (f(a.Low, b.Low), f(a.Low, b.High), f(a.High, b.Low), f(a.High, b.High));
        return new(BigInteger.Min(BigInteger.Min(w, x), BigInteger.Min(y, z)), BigInteger.Max(BigInteger.Max(w, x), BigInteger.Max(y, z)));
    }

    /// <summary>Bounds an integer result before wrapping or saturation. Returns <see cref="Any"/> for unsupported cases.</summary>
    public static Range Arith(Arith op, Range a, Range b) => a.IsEmpty || b.IsEmpty ? Nothing : op switch {
        Pir.Arith.Add => new(a.Low + b.Low, a.High + b.High),
        Pir.Arith.Sub => new(a.Low - b.High, a.High - b.Low),
        Pir.Arith.Mul => Corners(a, b, (x, y) => x * y) with { NotZero = a.ExcludesZero && b.ExcludesZero },
        Pir.Arith.Min => new(BigInteger.Min(a.Low, b.Low), BigInteger.Min(a.High, b.High)),
        Pir.Arith.Max => new(BigInteger.Max(a.Low, b.Low), BigInteger.Max(a.High, b.High)),
        Pir.Arith.Div => Quotients(a, b),
        Pir.Arith.Rem => Remainders(a, b),
        Pir.Arith.And when a.Low >= 0 || b.Low >= 0 => new(0, a.Low >= 0 && b.Low >= 0 ? BigInteger.Min(a.High, b.High) : a.Low >= 0 ? a.High : b.High),
        // OR keeps all set bits, so either operand can guarantee a negative or nonzero result.
        Pir.Arith.Or => new(a.Low >= 0 && b.Low >= 0 ? BigInteger.Max(a.Low, b.Low) : BigInteger.Min(a.Low, b.Low),
            a.High < 0 || b.High < 0 ? -1 : Ones(BigInteger.Max(a.High, b.High)), a.ExcludesZero || b.ExcludesZero),
        Pir.Arith.Xor when a.Low >= 0 && b.Low >= 0 => new(0, Ones(BigInteger.Max(a.High, b.High))),
        // Two's complement numbers in `-2^k..2^k` keep AND and XOR there, and AND keeps no more than the larger operand.
        Pir.Arith.And when Covering(a, b) is { } k => new(-k, BigInteger.Max(a.High, b.High)),
        Pir.Arith.Xor when Covering(a, b) is { } k => new(-k, k - 1),
        Pir.Arith.Shr when b.Low >= 0 && b.High < MostWidth => Corners(a, b, (x, n) => x >> (int)n),
        Pir.Arith.Shl when b.Low >= 0 && b.High < MostWidth => Corners(a, b, (x, n) => x << (int)n) with { NotZero = a.ExcludesZero },
        Pir.Arith.And or Pir.Arith.Xor or Pir.Arith.Shr or Pir.Arith.Shl or Pir.Arith.Rotl or Pir.Arith.Rotr => Any,
    };

    /// <summary>The bits of the widest integer type.</summary>
    internal const int MostWidth = 256;

    /// <summary>Returns the smallest power of two <c>2^k</c> whose signed span <c>-2^k..2^k</c> covers both ranges, or null past the widest type.</summary>
    static BigInteger? Covering(Range a, Range b) {
        var (low, high) = (BigInteger.Min(a.Low, b.Low), BigInteger.Max(a.High, b.High));
        for (var k = BigInteger.One; k <= BigInteger.One << (MostWidth - 1); k <<= 1) {
            if (-k <= low && high < k) {
                return k;
            }
        }
        return null;
    }

    /// <summary>Returns the smallest all-ones bitmask covering nonnegative <paramref name="v"/>, or zero for zero.</summary>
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
