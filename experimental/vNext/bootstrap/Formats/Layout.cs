using System.Buffers.Binary;
using System.Numerics;

namespace Puck.Formats;

/// <summary>Makes a <see cref="Seq{T}"/> of a collection expression.</summary>
public static class Seqs {
    public static Seq<T> Of<T>(ReadOnlySpan<T> items) => new(items.ToArray());
}

/// <summary>Represents a sequence compared element-by-element for structural record equality.</summary>
[System.Runtime.CompilerServices.CollectionBuilder(typeof(Seqs), nameof(Seqs.Of))]
public sealed class Seq<T> : IEquatable<Seq<T>>, IReadOnlyList<T> {
    readonly T[] items;
    public Seq(IEnumerable<T> items) => this.items = [.. items];
    public static Seq<T> Empty { get; } = new([]);
    public int Count => items.Length;
    public T this[int i] => items[i];
    public ReadOnlySpan<T> AsSpan() => items;
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => items.GetEnumerator();
    public bool Equals(Seq<T>? other) => other is not null && items.AsSpan().SequenceEqual(other.items);
    public override bool Equals(object? obj) => obj is Seq<T> s && Equals(s);
    public static bool operator ==(Seq<T>? a, Seq<T>? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(Seq<T>? a, Seq<T>? b) => !(a == b);
    public override int GetHashCode() {
        var h = new HashCode();
        foreach (var x in items) {
            h.Add(x);
        }
        return h.ToHashCode();
    }
    public override string ToString() => "[" + string.Join(", ", items) + "]";
    public static implicit operator Seq<T>(T[] items) => new(items);
}

/// <summary>Selects the field-layout alignment rules: <see cref="State"/> for deterministic simulation arenas, or <see cref="Gpu"/> for push and uniform blocks.</summary>
public enum LayoutRule { State = 1, Gpu = 2 }

/// <summary>Base record for types that can appear in a layout descriptor.</summary>
public abstract record LType {
    public static LType Of(Kind s) => new ScalarType(s);
}

/// <summary>Inclusive raw lane limits, encoded in the lane's own representation.</summary>
public sealed record Bounds(BigInteger Low, BigInteger High) {
    // The spelling belongs to diagnostics. Type identity and both encodings use only the ends.
    public string? Written { get; init; }
    public bool Equals(Bounds? other) => other is not null && Low == other.Low && High == other.High;
    public override int GetHashCode() => HashCode.Combine(Low, High);
    public static Bounds Full(Kind k) => k.IsFixed ? new(Fixed.Least(k), Fixed.Max(k)) : new(Int.MinOf(k), Int.MaxOf(k));
    public bool Contains(Bounds other) => Low <= other.Low && other.High <= High;
    public static string Spell(Kind k, BigInteger n) => k.IsFixed ? Fixed.Shortest(k, (long)n) : n.ToString();
    /// <summary>Formats an inclusive range for diagnostics: <c>`8`</c>, <c>`0..=7`</c>, or <c>any `u64`</c> for the full type. Integers past the type keep their ends.</summary>
    public static string Show(Kind k, BigInteger low, BigInteger high) => low == high ? $"`{Spell(k, low)}`"
        : (k.IsFixed ? new Bounds(low, high).Contains(Full(k)) : new Bounds(low, high) == Full(k)) ? $"any `{k.Name}`" : $"`{Spell(k, low)}..={Spell(k, high)}`";
    public string Text(Kind k) => Written ?? $" in {Spell(k, Low)}..={Spell(k, High)}";
    public void Write(ByteWriter w, Kind k) {
        Span<byte> bytes = stackalloc byte[k.Size];
        foreach (var end in new[] { Low, High }) {
            Int.Write(k, end, bytes);
            w.Bytes(bytes);
        }
    }
    public static Bounds Read(ref ByteReader r, Kind k) {
        Require.That(k.IsInt || k.IsFixed, "LAY04", $"Type {k.Name} does not support range bounds. Use an integer or fixed-point type.");
        var b = new Bounds(new(r.Bytes(k.Size, "lower bound"), !Int.Signed(k)), new(r.Bytes(k.Size, "upper bound"), !Int.Signed(k)));
        Require.That(b.Low <= b.High && Full(k).Contains(b), "LAY04", $"Invalid range bounds for {k.Name}: lower bound must not exceed upper bound and both must fit in the type.");
        return b;
    }
}

public sealed record ScalarType(Kind Kind, Bounds? Limits = null) : LType {
    public override string ToString() => Kind.Name + Limits?.Text(Kind);
}

public sealed record VecType(Kind Element, int Count, Bounds? Limits = null) : LType {
    public ScalarType Lane => new(Element, Limits);
    public override string ToString() => $"{Element.Name}x{Count}" + Limits?.Text(Element);
}

public sealed record ArrayType(LType Element, int Count) : LType {
    public override string ToString() => $"[{Element}; {Count}]";
}

public sealed record StructType(Seq<Field> Fields, Seq<string> Retired) : LType {
    public StructType(params Field[] fields) : this(fields, Seq<string>.Empty) { }
    /// <summary>What holds between its members in every value.</summary>
    public Seq<LayoutFact> Facts { get; init; } = Seq<LayoutFact>.Empty;
    public override string ToString() => "{" + string.Join(", ", Fields.Select(f => $"{f.Key}: {f.Type}")) + "}" + (Facts.Count == 0 ? "" : $" where {string.Join(" and ", Facts.Select(Said))}");

    /// <summary>The number at a byte of the struct: its field, its lane or -1, and its kind, or null where none begins.</summary>
    public (int Field, int Lane, Kind Kind)? NumberAt(uint at) {
        var offsets = Measure.Struct(this, LayoutRule.State).Offsets;
        for (var i = 0; i < Fields.Count; i++) {
            if (Fields[i].Type is ScalarType s && offsets[i] == at) return (i, -1, s.Kind);
            if (Fields[i].Type is VecType v && at >= offsets[i] && (at - offsets[i]) % v.Element.Size == 0 && (at - offsets[i]) / v.Element.Size < v.Count) return (i, (int)(at - offsets[i]) / v.Element.Size, v.Element);
        }
        return null;
    }

    /// <summary>A fact as an author would write it: <c>low + 3 &lt;= high</c>.</summary>
    public string Said(LayoutFact fact) {
        string Side(int sign, Int128 plus) {
            var names = fact.Terms.Where(t => Math.Sign(t.Times) == sign).Select(t => {
                var (field, lane, _) = NumberAt(t.At)!.Value;
                return $"{(Math.Abs(t.Times) == 1 ? "" : $"{Math.Abs(t.Times)} * ")}{Fields[field].Key}{(lane < 0 ? "" : $".{"xyzw"[lane]}")}";
            }).ToList();
            var kind = NumberAt(fact.Terms[0].At)!.Value.Kind;
            if (plus > 0 || names.Count == 0) names.Add(Bounds.Spell(kind, (BigInteger)Int128.Max(plus, 0)));
            return string.Join(" + ", names);
        }
        return $"{Side(1, fact.Plus)} <= {Side(-1, -fact.Plus)}";
    }
}

/// <summary>One number of a struct in a fact: the byte at which it begins, its kind, and how often it counts. A fixed-point number counts its steps.</summary>
public sealed record LayoutTerm(uint At, Kind Kind, long Times) {
    public bool Signed => Kind.IsFixed || Int.Signed(Kind);
}

/// <summary>What a struct says of its members: the terms and <paramref name="Plus"/> add up to at most 0.</summary>
public sealed record LayoutFact(Seq<LayoutTerm> Terms, Int128 Plus) {
    /// <summary>The most terms of a fact. With factors of 32 bits, any sum of them fits 128 bits.</summary>
    public const int Most = 4;
    /// <summary>The furthest that half the constant of a fact lies from zero.</summary>
    public static readonly Int128 Furthest = Int128.One << 100;

    public bool Holds(ReadOnlySpan<byte> value) {
        BigInteger sum = Plus;
        foreach (var t in Terms) sum += t.Times * Int.Read(t.Kind, value[(int)t.At..]);
        return sum <= 0;
    }

    public static void Write(ByteWriter w, Seq<LayoutFact> facts) {
        w.U16(facts.Count);
        foreach (var f in facts) {
            w.U64((ulong)(UInt128)f.Plus).U64((ulong)((UInt128)f.Plus >> 64)).U16(f.Terms.Count);
            foreach (var t in f.Terms) w.U32(t.At).U8(t.Kind.Size).U8(t.Signed ? 1 : 0).U8((int)t.Kind).U8(0).U64((ulong)t.Times);
        }
    }

    public static Seq<LayoutFact> Read(ref ByteReader r, string code) {
        var facts = new LayoutFact[r.U16("fact count")];
        for (var i = 0; i < facts.Length; i++) {
            var (low, high) = (r.U64("fact"), r.U64("fact"));
            var terms = new LayoutTerm[r.U16("fact term count")];
            for (var k = 0; k < terms.Length; k++) {
                var (at, size, signed, kind) = (r.U32("fact term"), r.U8("fact term size"), r.U8("fact term sign"), (Kind)r.U8("fact term kind"));
                r.Zeros(1, "fact term's reserved byte", code);
                Require.That(Enum.IsDefined(kind) && (kind.IsInt || kind.IsFixed) && kind.Size == size, code, $"A fact names a number of invalid kind {kind}. Build the plan again.");
                terms[k] = new(at, kind, (long)r.U64("fact factor"));
                Require.That(terms[k].Signed == (signed == 1), code, "A fact names a number with another sign than its kind has. Build the plan again.");
            }
            facts[i] = new(terms, (Int128)(((UInt128)high << 64) | low));
        }
        return facts;
    }
}

public sealed record Field(string Key, string Name, LType Type, Seq<string> Was) {
    public Field(string key, LType type) : this(key, key, type, Seq<string>.Empty) { }
}

/// <summary>Represents one enum variant: its stable key, encoded numeric value, and prior keys for migration lineage.</summary>
public sealed record EnumValue(string Key, Int128 Number, Seq<string> Was) {
    /// <summary>Gets the variant payload type, or <see langword="null"/> if the variant carries no payload.</summary>
    public LType? Of { get; init; }
    /// <summary>Gets the initial payload bytes. <see cref="Begins"/> says whether migration can use them without an authored value.</summary>
    public Seq<byte> Start { get; init; } = Seq<byte>.Empty;
    public bool Begins { get; init; }
    /// <summary>Gets prior keys migrated into this variant without keeping their former payload.</summary>
    public Seq<string> Bare { get; init; } = Seq<string>.Empty;
}

/// <summary>
/// Represents a numbered enum, flag set, enum with payloads, or optional value stored over an integer backing type.
/// </summary>
/// <remarks>
/// Flag names denote bits. Numbered enums can retain retired values in memory. Sorting by number keeps the layout independent of declaration order.
/// </remarks>
public sealed record EnumType(Kind Whole, bool Set, Seq<EnumValue> Values, Seq<EnumValue> Retired) : LType {
    /// <summary>Gets whether any variant currently holds a payload or migrated from a key that held one (<see cref="EnumValue.Bare"/>).</summary>
    public bool Holds => Values.Any(v => v.Of is not null || v.Bare.Count > 0);
    /// <summary>Gets whether this type encodes an optional value (<c>T?</c>) with <c>none</c> and <c>some</c> variants.</summary>
    public bool Optional { get; init; }
    public override string ToString() => Optional ? $"{Values[1].Of}?" : Holds ? $"enum {{{string.Join(" ", Values.Select(v => v.Of is null ? v.Key : $"{v.Key}({v.Of})"))}}}" : $"{(Set ? "flags" : "enum")} over {Whole.Name}";
}

/// <summary>Represents the members of a population. <see cref="Start"/> gives a member that a migration adds to the element its value: the block's default image has no members.</summary>
public sealed record PoolType(LType Element, int Capacity, Seq<byte> Start) : LType {
    public override string ToString() => $"[{Element}; ..={Capacity}]";
}

/// <summary>Represents the name of a member of the pool with the key <see cref="Pool"/>, in this block or another, whose place is below <see cref="Capacity"/>.</summary>
public sealed record HandleType(string Pool, int Capacity) : LType {
    public override string ToString() => $"{Pool}.Id";
}

/// <summary>
/// Sizes, alignments and places of layout types. The rules are <c>src/std/contracts/measures.puck</c>, by which the node opens a layout; this walks a type and asks them for
/// each part (<see cref="Rules"/>).
/// </summary>
public static class Measure {
    /// <summary>
    /// Answers a table of <c>Front.measure</c> (<c>src/compiler/front.puck</c>) in place, or says <see langword="false"/> for a type that no layout has. The
    /// compiler sets it when it is loaded, as it carries the rules as machine code.
    /// </summary>
    public delegate bool Rule(Span<uint> table);
    public static Rule? Rules { get; set; }

    /// <summary>The questions of <c>Front.measure</c>.</summary>
    enum Ask : uint { Struct, Array, Vector, ShaderVector, Tagged, Pool, PoolThatMakes }
    /// <summary>Where the parts begin in the table, two numbers for each.</summary>
    const int Parts = 8;
    /// <summary>The most parts whose table lies on the stack.</summary>
    const int Few = 28;

    static void Answer(Ask what, int count, Span<uint> table) {
        (table[0], table[1]) = ((uint)what, checked((uint)count));
        if (!(Rules ?? throw new InvalidOperationException(
            "Nothing measures layouts here. The compiler sets `Measure.Rules` when it is loaded (`Puck.Compiler.Front.Serve`); a program that measures layouts without the compiler has to set it too."))(table)) {
            throw new OverflowException("No layout has a type of this size.");
        }
    }

    static (int Size, int Align) One(Ask what, int count, (int Size, int Align) part) {
        Span<uint> table = stackalloc uint[Parts + 2];
        (table[Parts], table[Parts + 1]) = ((uint)part.Size, (uint)part.Align);
        Answer(what, count, table);
        return ((int)table[2], (int)table[3]);
    }

    /// <summary>Returns <paramref name="x"/> rounded up to a multiple of <paramref name="a"/>.</summary>
    public static int Round(int x, int a) => (x + a - 1) / a * a;

    public static (int Size, int Align) Of(LType t, LayoutRule rule) => t switch {
        ScalarType s => (s.Kind.Size, s.Kind.Align),
        VecType v => One(rule == LayoutRule.State ? Ask.Vector : Ask.ShaderVector, v.Count, (v.Element.Size, v.Element.Align)),
        ArrayType a => One(Ask.Array, a.Count, Of(a.Element, rule)),
        EnumType e => Named(e, rule) is var (size, align, _) ? (size, align) : default,
        StructType st => Struct(st, rule) is var (size, align, _) ? (size, align) : default,
        PoolType p => (Pool(p, rule).Size, Math.Max(8, Of(p.Element, rule).Align)),
        HandleType => (Handle, 8),
        _ => throw new ArgumentException($"Unknown layout type `{t}`"),
    };

    /// <summary>Returns the size and the alignment of an enum, and where the values of its variants begin: its own size where none holds one.</summary>
    public static (int Size, int Align, int Room) Named(EnumType e, LayoutRule rule) {
        var count = e.Values.Count(v => v.Of is not null);
        if (count == 0) return (e.Whole.Size, e.Whole.Size, e.Whole.Size);
        Span<uint> table = count <= Few ? stackalloc uint[Parts + (2 * Few)] : new uint[Parts + (2 * count)];
        var at = Parts;
        foreach (var v in e.Values) {
            if (v.Of is not { } of) continue;
            var (size, align) = Of(of, rule);
            (table[at], table[at + 1]) = ((uint)size, (uint)align);
            at += 2;
        }
        Answer(Ask.Tagged, count, table);
        return ((int)table[2], (int)table[3], (int)table[4]);
    }

    public static (int Size, int Align, int[] Offsets) Struct(StructType st, LayoutRule rule) {
        var count = st.Fields.Count;
        Span<uint> table = count <= Few ? stackalloc uint[Parts + (2 * Few)] : new uint[Parts + (2 * count)];
        for (var i = 0; i < count; i++) {
            var (size, align) = Of(st.Fields[i].Type, rule);
            (table[Parts + (2 * i)], table[Parts + (2 * i) + 1]) = ((uint)size, (uint)align);
        }
        Answer(Ask.Struct, count, table);
        var offsets = new int[count];
        for (var i = 0; i < count; i++) offsets[i] = (int)table[Parts + (2 * i)];
        return ((int)table[2], (int)table[3], offsets);
    }

    /// <summary>The bytes of a handle: the slot, its generation and the number of the pool.</summary>
    public const int Handle = 16;

    /// <summary>Returns where a pool keeps its number, behind the generations.</summary>
    public static int Number(PoolType p, LayoutRule rule) => Pool(p, rule).Number;

    /// <summary>Whether the members of a pool hold pools: then the pool counts the pools it has made, behind its number (`spec/layout.md` §3).</summary>
    public static bool Makes(PoolType p, LayoutRule rule) => Pools(p.Element, rule).Any();

    /// <summary>Returns where a pool whose members hold pools keeps how many it has made, behind its number.</summary>
    public static int Made(PoolType p, LayoutRule rule) => Number(p, rule) + 8;

    /// <summary>Returns the pools anywhere in a value of <paramref name="t"/> that lies at <paramref name="at"/>, each with the way to it: a key for each member and an index for each element (`spec/layout.md` §3).</summary>
    public static IEnumerable<(PoolType Pool, int At, Seq<object> Way)> Pools(LType t, LayoutRule rule, int at = 0) {
        switch (t) {
            case PoolType p:
                yield return (p, at, Seq<object>.Empty);
                break;
            case StructType st: {
                var offsets = Struct(st, rule).Offsets;
                for (var i = 0; i < offsets.Length; i++) {
                    foreach (var x in Pools(st.Fields[i].Type, rule, at + offsets[i])) yield return x with { Way = x.Way.Prepend(st.Fields[i].Key).ToArray() };
                }
                break;
            }
            case ArrayType a: {
                var (size, align) = Of(a.Element, rule);
                var each = Pools(a.Element, rule).ToList();
                for (var i = 0; i < (each.Count == 0 ? 0 : a.Count); i++) {
                    foreach (var x in each) yield return (x.Pool, at + (i * Round(size, align)) + x.At, x.Way.Prepend((uint)i).ToArray());
                }
                break;
            }
        }
    }

    /// <summary>Returns how a pool lies: its words of occupancy, where the generations, the number and the slots begin, the bytes from one slot to the next, and its size.</summary>
    public static (int Words, int Generations, int Number, int Slots, int Stride, int Size) Pool(PoolType p, LayoutRule rule) {
        Span<uint> table = stackalloc uint[Parts + 2];
        var (size, align) = Of(p.Element, rule);
        (table[Parts], table[Parts + 1]) = ((uint)size, (uint)align);
        Answer(Makes(p, rule) ? Ask.PoolThatMakes : Ask.Pool, p.Capacity, table);
        return ((int)table[6] / 8, (int)table[6], (int)table[7], (int)table[4], (int)table[5], (int)table[2]);
    }
}

/// <summary>
/// Describes a block's layout rule, root struct type, computed size/alignment, and canonical default image.
/// </summary>
/// <remarks>The SHA-256 content digest of <see cref="Encode"/> is the layout hash.</remarks>
public sealed class LayoutDescriptor {
    public LayoutRule Rule { get; }
    public StructType Root { get; }
    public int Size { get; }
    public int Align { get; }
    /// <summary>Gets the shared default byte array, retained by reference when supplied (<see cref="Size"/> bytes).</summary>
    public byte[] Defaults { get; }

    readonly byte[] text;

    /// <summary>Lays out <paramref name="root"/>, which begins as <paramref name="defaults"/> or as zeros. Throws a <see cref="Refusal"/> for a type that <paramref name="rule"/> has no layout of.</summary>
    public LayoutDescriptor(LayoutRule rule, StructType root, byte[]? defaults = null) : this(rule, root, defaults, Given(Writer)(rule, root, defaults ?? [])) { }

    LayoutDescriptor(LayoutRule rule, StructType root, byte[]? defaults, byte[] text) {
        (Rule, Root, this.text) = (rule, root, text);
        (Size, Align) = (BinaryPrimitives.ReadInt32LittleEndian(text.AsSpan(12)), BinaryPrimitives.ReadInt32LittleEndian(text.AsSpan(16)));
        Defaults = defaults ?? new byte[Size];
        if (defaults is not null && rule == LayoutRule.State) {
            Restore.Check(this, Defaults);
        }
    }

    /// <summary>
    /// The writer of descriptors, and what checks one and gives its default image. Both are written in Puck (<c>src/compiler/layout_writer.puck</c>) and run as
    /// machine code that the compiler carries, so the compiler sets them when it is loaded.
    /// </summary>
    public static Func<LayoutRule, StructType, byte[], byte[]>? Writer { get; set; }
    public static Func<byte[], byte[]>? Checker { get; set; }
    internal static T Given<T>(T? what) where T : class => what ?? throw new InvalidOperationException(
        "Nothing writes or reads layouts and states here. The compiler sets what does when it is loaded (`Puck.Compiler.Front.Serve`); a program that has layouts without the compiler has to set it too.");

    public byte[] Encode() => [.. text];
    /// <summary>The bytes of <see cref="Encode"/> themselves, for one who only reads them.</summary>
    internal byte[] Text => text;
    public Digest Hash => Digest.Of(text);

    public static LayoutDescriptor Decode(ReadOnlySpan<byte> bytes) {
        var text = bytes.ToArray();
        // After the check the records can be taken as they stand.
        var image = Given(Checker)(text);
        // What only crosses between worlds has no defaults, and zeros need not be a value of it.
        return new((LayoutRule)BinaryPrimitives.ReadUInt32LittleEndian(text.AsSpan(8)), LayoutTypes.Read(text), image.AsSpan().ContainsAnyExcept((byte)0) ? image : null, text);
    }

    /// <summary>Returns the byte offset and type of the field at slash-separated key path <paramref name="path"/> (for example <c>body/vel</c>).</summary>
    public (int Offset, LType Type) Locate(string path) {
        var at = 0;
        LType t = Root;
        foreach (var key in path.Split('/')) {
            if (t is not StructType st) {
                throw new ArgumentException($"Field path `{path}` crosses a type without fields, `{t}`");
            }
            var (_, _, offsets) = Measure.Struct(st, Rule);
            var i = Enumerable.Range(0, st.Fields.Count).FirstOrDefault(k => st.Fields[k].Key == key, -1);
            if (i < 0) {
                throw new ArgumentException($"Unknown field key `{key}` in path `{path}`");
            }
            at += offsets[i];
            t = st.Fields[i].Type;
        }
        return (at, t);
    }
}

/// <summary>Makes the types that a descriptor says, whose bytes <see cref="LayoutDescriptor.Checker"/> has found right.</summary>
static class LayoutTypes {
    /// <summary>Stands in place of a type where a variant holds nothing.</summary>
    const uint Nothing = 0xFFFFFFFF;

    public static StructType Read(byte[] text) {
        var r = new ByteReader(text, "LAY01", "layout descriptor") { Position = 8 };
        var (rule, _, _, count, _, _) = ((LayoutRule)r.U32("rule"), r.U32("size"), r.U32("alignment"), r.U32("type count"), r.U32("root"), r.U32("default run count"));
        var table = new LType[count];
        for (var i = 0; i < table.Length; i++) {
            var tag = r.U32("type kind");
            table[i] = (tag & 255) switch {
                26 => new ScalarType((Kind)(tag >> 8), Bounds.Read(ref r, (Kind)(tag >> 8))),
                16 => table[r.U32("vector element")] is ScalarType lane ? new VecType(lane.Kind, (int)r.U32("vector width"), lane.Limits) : throw new InvalidOperationException("a vector whose lanes are no numbers passed the check"),
                17 => new ArrayType(table[r.U32("array element")], (int)r.U32("array length")),
                18 => Struct(ref r, table),
                27 => Struct(ref r, table) with { Facts = LayoutFact.Read(ref r, "LAY05") },
                19 => Pool(ref r, rule, table),
                20 => new HandleType(r.Str("handle pool", "LAY11"), (int)r.U32("handle capacity")),
                24 => Enum(ref r, rule, table),
                var kind => LType.Of((Kind)kind),
            };
        }
        return (StructType)table[^1];
    }

    static StructType Struct(ref ByteReader r, LType[] table) {
        var fields = new Field[r.U32("field count")];
        for (var i = 0; i < fields.Length; i++) {
            var (key, name, type, _) = (r.Str("field key", "LAY11"), r.Str("field name", "LAY11"), table[r.U32("field type")], r.U32("field offset"));
            fields[i] = new(key, name, type, Keys(ref r));
        }
        return new(fields, Keys(ref r));
    }

    static PoolType Pool(ref ByteReader r, LayoutRule rule, LType[] table) {
        var element = table[r.U32("pool element")];
        return new(element, (int)r.U32("pool capacity"), Start(ref r, element, rule));
    }

    static EnumType Enum(ref ByteReader r, LayoutRule rule, LType[] table) {
        var kind = ((ScalarType)table[r.U32("enum's whole type")]).Kind;
        var form = r.U32("enum form");
        var lists = new[] { Seq<EnumValue>.Empty, Seq<EnumValue>.Empty };
        for (var list = 0; list < 2; list++) {
            var values = new EnumValue[r.U32("enum value count")];
            for (var i = 0; i < values.Length; i++) {
                // A signed number has its sign in 64 bits.
                var (key, bits) = (r.Str("enum value key", "LAY11"), r.U64("enum value's number"));
                var one = new EnumValue(key, kind.IsSigned ? unchecked((long)bits) : bits, Keys(ref r));
                if (form >= 2) {
                    if (r.U32("what a name holds") is var type && type != Nothing) {
                        one = one with { Of = table[type], Begins = r.U32("whether it begins") != 0 };
                        one = one with { Start = Start(ref r, one.Of, rule) };
                    }
                    one = one with { Bare = Keys(ref r) };
                }
                values[i] = one;
            }
            lists[list] = values;
        }
        return new(kind, form == 1, lists[0], lists[1]) { Optional = form == 3 };
    }

    static Seq<string> Keys(ref ByteReader r) {
        var keys = new string[r.U16("key count")];
        for (var i = 0; i < keys.Length; i++) keys[i] = r.Str("key", "LAY11");
        return keys;
    }

    /// <summary>What something begins as, which the descriptor leaves out where it is zero.</summary>
    static Seq<byte> Start(ref ByteReader r, LType of, LayoutRule rule) =>
        r.U32("length of a start value") is > 0 and var length ? r.Bytes((int)length, "a start value").ToArray() : new byte[Measure.Of(of, rule).Size];
}
