using System.Buffers.Binary;
using System.Numerics;
using System.Text.RegularExpressions;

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
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)items).GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => items.GetEnumerator();
    public bool Equals(Seq<T>? other) => other is not null && items.AsSpan().SequenceEqual(other.items);
    public override bool Equals(object? obj) => obj is Seq<T> s && Equals(s);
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
            if (plus > 0 || names.Count == 0) names.Add(kind.IsFixed ? $"{(decimal)plus / (decimal)(BigInteger)Fixed.Scale(kind)}" : $"{Int128.Max(plus, 0)}");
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

/// <summary>Computes sizes, alignments, and field offsets under <see cref="LayoutRule.State"/> and <see cref="LayoutRule.Gpu"/>.</summary>
public static class Measure {
    public static int Round(int x, int a) => (x + a - 1) / a * a;

    public static (int Size, int Align) Of(LType t, LayoutRule rule) => t switch {
        ScalarType s => (s.Kind.Size, s.Kind.Align),
        VecType v => Vec(v, rule),
        ArrayType a => ArraySize(a, rule),
        EnumType e => Named(e, rule) is var (size, align, _) ? (size, align) : default,
        StructType st => StructSize(st, rule),
        PoolType p => (Pool(p, rule).Size, Math.Max(8, Of(p.Element, rule).Align)),
        HandleType => (Handle, 8),
        _ => throw new ArgumentException($"Unknown layout type `{t}`"),
    };

    /// <summary>
    /// Computes the total size, alignment, and payload offset for an enum.
    /// </summary>
    /// <remarks>
    /// Tagged enums place the largest payload after the tag, aligned for all variants. Total size rounds up to 1, 2, 4, or a multiple of 8 bytes so comparisons operate on whole words.
    /// </remarks>
    public static (int Size, int Align, int Room) Named(EnumType e, LayoutRule rule) {
        var (room, align, number) = (0, 1, e.Whole.Size);
        foreach (var (s, a) in e.Values.Where(v => v.Of is not null).Select(v => Of(v.Of!, rule))) {
            (room, align) = (Math.Max(room, s), Math.Max(align, a));
        }
        if (room == 0) {
            return (number, number, number);
        }
        var at = Round(number, align);
        var end = checked(at + room);
        align = Math.Max(align, end > 8 ? 8 : (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)end));
        return (Round(end, align), align, at);
    }

    static (int, int) StructSize(StructType st, LayoutRule rule) {
        var (size, align, _) = Struct(st, rule);
        return (size, align);
    }

    static (int, int) ArraySize(ArrayType a, LayoutRule rule) {
        var (s, al) = Of(a.Element, rule);
        return (checked(a.Count * Round(s, al)), al);
    }

    static (int, int) Vec(VecType v, LayoutRule rule) {
        var s = v.Element.Size;
        if (rule == LayoutRule.State) {
            return (v.Count * s, s);
        }
        return (v.Count * s, v.Count == 2 ? 2 * s : 4 * s);
    }

    public static (int Size, int Align, int[] Offsets) Struct(StructType st, LayoutRule rule) {
        var offsets = new int[st.Fields.Count];
        var end = 0;
        var align = 1;
        for (var i = 0; i < st.Fields.Count; i++) {
            var (s, a) = Of(st.Fields[i].Type, rule);
            var at = Round(end, a);
            offsets[i] = at;
            end = checked(at + s);
            align = Math.Max(align, a);
        }
        return (Round(end, align), align, offsets);
    }

    /// <summary>The bytes of a handle: the slot, its generation and the number of the pool.</summary>
    public const int Handle = 16;

    /// <summary>Returns where a pool keeps its number, behind the generations.</summary>
    public static int Number(PoolType p, LayoutRule rule) => Round(Pool(p, rule).Generations + (4 * p.Capacity), 8);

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

    /// <summary>Returns the pool layout metrics: occupancy word count, generation array offset, slot array offset, slot stride, and total size in bytes.</summary>
    public static (int Words, int Generations, int Slots, int Stride, int Size) Pool(PoolType p, LayoutRule rule) {
        var words = (p.Capacity + 63) / 64;
        var (s, a) = Of(p.Element, rule);
        var stride = Round(s, a);
        var gens = 8 * words;
        // The number, of 64 bits, stands on an 8-byte boundary behind the generations.
        var slots = Round(Round(gens + 4 * p.Capacity, 8) + 8 + (Pools(p.Element, rule).Any() ? 8 : 0), a);
        return (words, gens, slots, stride, Round(checked(slots + p.Capacity * stride), Math.Max(8, a)));
    }
}

/// <summary>Represents a non-zero default-image byte run, optionally repeated <see cref="Count"/> times at <see cref="Stride"/>-byte intervals (stride 0 for a single occurrence).</summary>
public readonly record struct DefaultRun(int At, byte[] Bytes, int Count, int Stride);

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

    public LayoutDescriptor(LayoutRule rule, StructType root, byte[]? defaults = null) {
        Rule = rule;
        Root = root;
        (Size, Align, _) = Measure.Struct(root, rule);
        Defaults = defaults ?? new byte[Size];
        if (Defaults.Length != Size) {
            throw new ArgumentException($"Default image size `{Defaults.Length}` differs from block size `{Size}` in bytes");
        }
        LayoutCheck.Types(rule, root);
        if (defaults is not null && rule == LayoutRule.State) {
            Restore.Check(this, Defaults);
        }
    }

    /// <summary>Gets the default image encoded as nonzero byte runs, maximal within each plain or repeated region.</summary>
    public IReadOnlyList<DefaultRun> DefaultRuns => LayoutCodec.Runs(Root, Rule, Defaults);

    public byte[] Encode() {
        var bytes = LayoutCodec.Encode(Rule, Root, Size, Align, Defaults);
        Heard?.Invoke(this, bytes);
        return bytes;
    }
    /// <summary>Hears each descriptor that is written, for the law that compares this writer with the one in Puck. It may be called by many threads at once.</summary>
    public static Action<LayoutDescriptor, byte[]>? Heard { get; set; }
    public Digest Hash => Digest.Of(Encode());
    public static LayoutDescriptor Decode(ReadOnlySpan<byte> bytes) => LayoutCodec.Decode(bytes);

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

static partial class LayoutCheck {
    [GeneratedRegex("^[A-Za-z0-9_]{1,64}$")]
    private static partial Regex KeyPattern();

    public static void Key(string key) =>
        Require.That(KeyPattern().IsMatch(key), "LAY11", $"Invalid key `{key}`: keys must be 1 to 64 ASCII letters, digits, or underscores. Rename the key.");

    public static void Types(LayoutRule rule, LType t) {
        switch (t) {
            case ScalarType s:
                Allowed(rule, s.Kind, t);
                break;
            case VecType v:
                Require.That(v.Count is >= 2 and <= 4 && !v.Element.IsWide, "LAY05", $"Invalid vector `{v}`: it has 2, 3 or 4 lanes, of at most 128 bits each. Rebuild the layout descriptor.");
                Allowed(rule, v.Element, t);
                break;
            case ArrayType a:
                Require.That(a.Count >= 1, "LAY05", $"Invalid array length {a.Count}; expected at least 1. Rebuild the layout descriptor.");
                Types(rule, a.Element);
                break;
            case PoolType p:
                StateOnly(rule, t);
                Require.That(p.Capacity >= 1, "LAY05", $"Invalid pool capacity {p.Capacity}; expected at least 1. Rebuild the layout descriptor.");
                Types(rule, p.Element);
                Require.That(p.Start.Count == Measure.Of(p.Element, rule).Size, "LAY05", $"The start value of a member of `{p}` has {p.Start.Count} bytes, not the element's {Measure.Of(p.Element, rule).Size}. Rebuild the layout descriptor.");
                break;
            case HandleType:
                StateOnly(rule, t);
                break;
            case EnumType e:
                StateOnly(rule, t);
                Named(e);
                foreach (var v in e.Values) {
                    foreach (var bare in v.Bare) {
                        Require.That(v.Was.Contains(bare), "LAY06", $"Variant `{v.Key}` lists bare migration key `{bare}`, which is absent from its prior keys. Add `{bare}` to the variant's prior keys.");
                    }
                    if (v.Of is { } of) {
                        Types(rule, of);
                        Require.That(!e.Set && e.Whole == Kind.U8 && v.Start.Count == Measure.Of(of, rule).Size, "LAY05", $"Invalid payload layout for variant `{v.Key}`. A `{of}` payload requires a `u8` tag, no flag set and exactly its size in default bytes. Found {v.Start.Count} default {(v.Start.Count == 1 ? "byte" : "bytes")}.");
                    }
                }
                break;
            case StructType st:
                var seen = new HashSet<string>(StringComparer.Ordinal);
                void Use(string key) => Once(seen, key);
                foreach (var f in st.Fields) {
                    Use(f.Key);
                    foreach (var w in f.Was) {
                        Use(w);
                    }
                    Types(rule, f.Type);
                }
                foreach (var r in st.Retired) {
                    Use(r);
                }
                foreach (var fact in st.Facts) {
                    Require.That(rule == LayoutRule.State && fact.Terms.Count is > 0 and <= LayoutFact.Most && Int128.Abs(fact.Plus >> 1) <= LayoutFact.Furthest && fact.Terms.Zip(fact.Terms.Skip(1)).All(p => p.First.At < p.Second.At)
                        && fact.Terms.All(t => t.Times != 0 && Math.Abs(t.Times) <= int.MaxValue && st.NumberAt(t.At) is var (_, _, kind) && kind == t.Kind),
                        "LAY05", "A fact of a struct does not name numbers of its members in order. Rebuild the layout descriptor.");
                }
                break;
        }
    }

    static void Once(HashSet<string> seen, string key) {
        Key(key);
        Require.That(seen.Add(key), "LAY06", $"Duplicate key `{key}` in struct or enum (including prior and retired keys). Choose a distinct key.");
    }

    /// <summary>Checks distinct keys and distinct in-range numbers. Live state can still hold retired values, so those count too.</summary>
    static void Named(EnumType e) {
        var (low, high) = e.Whole switch {
            Kind.I8 => ((Int128)sbyte.MinValue, (Int128)sbyte.MaxValue), Kind.I16 => (short.MinValue, short.MaxValue), Kind.I32 => (int.MinValue, int.MaxValue), Kind.I64 => (long.MinValue, long.MaxValue),
            Kind.U8 => (0, byte.MaxValue), Kind.U16 => (0, ushort.MaxValue), Kind.U32 => (0, uint.MaxValue), Kind.U64 => (0, ulong.MaxValue),
            // Only an integer word backs an enum: no number fits any other.
            Kind.Bool or Kind.Fixed64 or Kind.Fixed32 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Unit64 or Kind.Open or Kind.Ptr => (1, 0),
        };
        var (keys, numbers) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<Int128>());
        foreach (var v in e.Values.Concat(e.Retired)) {
            Once(keys, v.Key);
            foreach (var w in v.Was) {
                Once(keys, w);
            }
            Require.That(v.Number >= low && v.Number <= high && numbers.Add(v.Number), "LAY15", $"Variant `{v.Key}` value `{v.Number}` is out of range for `{e.Whole.ToString().ToLowerInvariant()}` or duplicates another active or retired variant value. Assign a unique in-range value.");
        }
    }

    static void StateOnly(LayoutRule rule, LType t) =>
        Require.That(rule == LayoutRule.State, "LAY04", $"Type {t} is not allowed under layout rule `gpu`. Use `i32`, `u32`, `float32`, `float16`, or their vectors, arrays, and structs.");

    static void Allowed(LayoutRule rule, Kind k, LType t) {
        var ok = rule == LayoutRule.State ? !k.IsFloat : k is Kind.I32 or Kind.U32 || k.IsFloat;
        Require.That(ok, "LAY04", $"Type {t} is not allowed under layout rule `{rule.ToString().ToLowerInvariant()}`. State blocks forbid floating-point types; GPU scalar types are `i32`, `u32`, `float32`, and `float16`.");
    }
}

static class LayoutCodec {
    /// <summary>Sentinel type index indicating that an enum variant carries no payload.</summary>
    const uint Nothing = 0xFFFFFFFF;
    static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x4C, 0x41, 0x59, 0x02];

    public static byte[] Encode(LayoutRule rule, StructType rootType, int size, int align, byte[] defaults) {
        var table = new List<LType>();
        var index = new Dictionary<LType, int>();
        int Visit(LType t) {
            if (index.TryGetValue(t, out var have)) {
                return have;
            }
            switch (t) {
                case VecType v: Visit(v.Lane); break;
                case ArrayType a: Visit(a.Element); break;
                case PoolType p: Visit(p.Element); break;
                case EnumType e:
                    Visit(LType.Of(e.Whole));
                    foreach (var v in e.Values.Where(v => v.Of is not null)) {
                        Visit(v.Of!);
                    }
                    break;
                case StructType st:
                    foreach (var f in st.Fields) {
                        Visit(f.Type);
                    }
                    break;
            }
            // In an acyclic type graph no child can add its parent during this visit.
            index[t] = table.Count;
            table.Add(t);
            return table.Count - 1;
        }
        var root = Visit(rootType);
        var runs = Runs(rootType, rule, defaults);
        var w = new ByteWriter().Bytes(Magic).U32((uint)rule).U32(size).U32(align)
            .U32(table.Count).U32(root).U32(runs.Count);
        foreach (var t in table) {
            switch (t) {
                case ScalarType { Limits: { } b } s: b.Write(w.U8(26).U8((int)s.Kind).Zeros(2), s.Kind); break;
                case ScalarType s: w.U8((byte)s.Kind).Zeros(3); break;
                case VecType v: w.U8(16).Zeros(3).U32(index[v.Lane]).U32(v.Count); break;
                case ArrayType a: w.U8(17).Zeros(3).U32(index[a.Element]).U32(a.Count); break;
                case StructType st:
                    w.U8(st.Facts.Count > 0 ? 27 : 18).Zeros(3).U32(st.Fields.Count);
                    var (_, _, offsets) = Measure.Struct(st, rule);
                    for (var i = 0; i < st.Fields.Count; i++) {
                        var f = st.Fields[i];
                        w.Str(f.Key).Str(f.Name).U32(index[f.Type]).U32(offsets[i]).U16(f.Was.Count);
                        foreach (var was in f.Was) {
                            w.Str(was);
                        }
                    }
                    w.U16(st.Retired.Count);
                    foreach (var r in st.Retired) {
                        w.Str(r);
                    }
                    if (st.Facts.Count > 0) LayoutFact.Write(w, st.Facts);
                    break;
                case PoolType p:
                    w.U8(19).Zeros(3).U32(index[p.Element]).U32(p.Capacity);
                    Start(w, p.Start);
                    break;
                case EnumType e:
                    w.U8(24).Zeros(3).U32(index[LType.Of(e.Whole)]).U32(e.Set ? 1 : e.Optional ? 3 : e.Holds ? 2 : 0);
                    foreach (var list in new[] { e.Values, e.Retired }) {
                        w.U32(list.Count);
                        foreach (var v in list) {
                            w.Str(v.Key).U64(unchecked((ulong)v.Number)).U16(v.Was.Count);
                            foreach (var was in v.Was) {
                                w.Str(was);
                            }
                            if (e.Holds) {
                                w.U32(v.Of is null ? Nothing : (uint)index[v.Of]);
                                if (v.Of is not null) {
                                    w.U32(v.Begins ? 1 : 0);
                                    Start(w, v.Start);
                                }
                                w.U16(v.Bare.Count);
                                foreach (var bare in v.Bare) {
                                    w.Str(bare);
                                }
                            }
                        }
                    }
                    break;
                case HandleType h: w.U8(20).Zeros(3).Str(h.Pool).U32(h.Capacity); break;
            }
        }
        foreach (var (at, bytes, times, stride) in runs) {
            w.U32(at);
            if (stride == 0) {
                w.U32(bytes.Length).Bytes(bytes);
            } else {
                w.U32((uint)bytes.Length | 0x80000000).U32(times).U32(stride).Bytes(bytes);
            }
        }
        return w.ToArray();
    }

    /// <summary>
    /// Encodes the non-zero bytes of <paramref name="image"/> as maximal runs within each plain or repeated region.
    /// </summary>
    /// <remarks>
    /// Arrays with identical non-zero elements emit the first element's runs with a repeat count and stride. Direct arrays of arrays flatten. Arrays inside an element's fields stay literal.
    /// </remarks>
    public static List<DefaultRun> Runs(StructType root, LayoutRule rule, byte[] image) {
        var repeats = new Queue<(int At, int Stride, int Count)>();
        void Walk(LType t, int at) {
            if (t is StructType st) {
                var (_, _, offsets) = Measure.Struct(st, rule);
                for (var i = 0; i < st.Fields.Count; i++) {
                    Walk(st.Fields[i].Type, at + offsets[i]);
                }
            } else if (t is ArrayType a) {
                var (element, count) = (a.Element, a.Count);
                while (element is ArrayType inner) {
                    (element, count) = (inner.Element, count * inner.Count);
                }
                var (size, align) = Measure.Of(element, rule);
                var stride = Measure.Round(size, align);
                var all = image.AsSpan(at, count * stride);
                if (count > 1 && all[..stride].IndexOfAnyExcept((byte)0) >= 0 && all[stride..].SequenceEqual(all[..^stride])) {
                    repeats.Enqueue((at, stride, count));
                }
            }
        }
        Walk(root, 0);
        var runs = new List<DefaultRun>();
        void Plain(int from, int to, int count, int stride) {
            for (var i = from; i < to; i++) {
                var start = i;
                while (i < to && image[i] != 0) {
                    i++;
                }
                if (i > start) {
                    runs.Add(new DefaultRun(start, image[start..i], count, stride));
                }
            }
        }
        var done = 0;
        while (repeats.TryDequeue(out var r)) {
            Plain(done, r.At, 1, 0);
            Plain(r.At, r.At + r.Stride, r.Count, r.Stride);
            done = r.At + (r.Count * r.Stride);
        }
        Plain(done, image.Length, 1, 0);
        return runs;
    }

    public static LayoutDescriptor Decode(ReadOnlySpan<byte> bytes) {
        var r = new ByteReader(bytes, "LAY01", "layout descriptor");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "LAY02", "Layout descriptor header magic is not `PUCKLAY` version 2. Rebuild with the matching compiler version.");
        r.Position = 8;
        var ruleValue = r.U32("rule");
        Require.That(ruleValue is 1 or 2, "LAY04", $"Invalid layout rule {ruleValue}; expected 1 (`state`) or 2 (`gpu`). Rewrite the layout descriptor.");
        var rule = (LayoutRule)ruleValue;
        var size = (int)r.U32("size");
        var align = (int)r.U32("alignment");
        var count = (int)r.U32("type count");
        var root = (int)r.U32("root");
        var runCount = (int)r.U32("default run count");
        var table = new List<LType>();
        LType Ref(uint i, string what) {
            Require.That(i < table.Count, "LAY03", $"Type {table.Count} references type {i} ({what}), which is not defined earlier in the table. Order child types before parents.");
            return table[(int)i];
        }
        for (var k = 0; k < count; k++) {
            var kind = r.U8("type kind");
            var bounded = kind == 26 ? (Kind)r.U8("bounded kind") : default;
            r.Zeros(kind == 26 ? 2 : 3, "type record's reserved bytes", "LAY99");
            LType t = kind switch {
                _ when Enum.IsDefined((Kind)kind) && (Kind)kind is not (Kind.Open or Kind.Ptr) => LType.Of((Kind)kind),
                26 => new ScalarType(bounded, Bounds.Read(ref r, bounded)),
                16 => Vector(Ref(r.U32("vector element"), "vector element"), (int)r.U32("vector width")),
                17 => new ArrayType(Ref(r.U32("array element"), "array element"), (int)r.U32("array length")),
                18 => ReadStruct(ref r, rule, Ref),
                27 => ReadStruct(ref r, rule, Ref) with { Facts = LayoutFact.Read(ref r, "LAY05") is { Count: > 0 } facts ? facts : throw new Refusal("LAY99", "A struct is marked to say facts, and says none. Rewrite the layout descriptor with the descriptor writer.") },
                19 => ReadPool(ref r, rule, Ref(r.U32("pool element"), "pool element")),
                20 => new HandleType(r.Str("handle pool", "LAY11"), (int)r.U32("handle capacity")),
                24 => ReadEnum(ref r, rule, Ref(r.U32("enum's whole type"), "enum's whole type"), Ref),
                _ => throw new Refusal("LAY99", $"Unknown type kind {kind} at byte {r.Position - 4}. Rewrite the layout descriptor with the descriptor writer."),
            };
            LayoutCheck.Types(rule, t);
            table.Add(t);
        }
        Require.That(count > 0 && root == count - 1 && table[root] is StructType, "LAY99", $"Root type index {root} is not the last record or is not a struct. Rewrite the layout descriptor with the descriptor writer.");
        var rootType = (StructType)table[root];
        var (wantSize, wantAlign, _) = Measure.Struct(rootType, rule);
        Require.That(size == wantSize, "LAY05", $"Block size is {size} {(size == 1 ? "byte" : "bytes")}, expected {wantSize} {(wantSize == 1 ? "byte" : "bytes")}. Recompute the layout.");
        Require.That(align == wantAlign, "LAY05", $"Block alignment is {align} {(align == 1 ? "byte" : "bytes")}, expected {wantAlign} {(wantAlign == 1 ? "byte" : "bytes")}. Recompute the layout.");
        var image = new byte[size];
        var end = -1;  // Exclusive end of the previous run's first occurrence.
        for (var k = 0; k < runCount; k++) {
            var at = (int)r.U32("default run offset");
            var len = (int)r.U32("default run length");
            var (times, stride) = (1u, 0u);
            if (len < 0) {
                (len, times, stride) = (len & int.MaxValue, r.U32("default run's count"), r.U32("default run's stride"));
            }
            var run = r.Bytes(len, "default run bytes");
            var canonical = len > 0 && at >= 0 && times > 0 && (stride == 0 ? times == 1 : times > 1 && len <= stride) && at + ((long)(times - 1) * stride) + len <= size && run.IndexOf((byte)0) < 0 && (at > end || at == end && times > 1);  // A run may end immediately before a repeated element run.
            Require.That(canonical, "LAY12", $"Default run at byte {at} is not canonical (runs must be sorted, non-empty, non-zero, in bounds, and properly repeated). Rewrite the layout descriptor with the descriptor writer.");
            for (var i = 0u; i < times; i++) {
                run.CopyTo(image.AsSpan((int)(at + (i * stride))));
            }
            end = at + len;
        }
        r.End("LAY99");
        // What only crosses between worlds has no defaults, and zeros need not be a value of it.
        var d = new LayoutDescriptor(rule, rootType, image.AsSpan().ContainsAnyExcept((byte)0) ? image : null);
        var again = d.Encode();
        if (!again.AsSpan().SequenceEqual(bytes)) {
            var at = 0;
            while (at < again.Length && at < bytes.Length && again[at] == bytes[at]) {
                at++;
            }
            throw new Refusal("LAY99", $"Layout descriptor is not in canonical form at byte {at}. Rewrite it with the descriptor writer.");
        }
        return d;
    }

    static VecType Vector(LType element, int count) {
        Require.That(element is ScalarType, "LAY03", "Vector element type must reference a scalar record");
        var lane = (ScalarType)element;
        return new VecType(lane.Kind, count, lane.Limits);
    }

    delegate LType Refer(uint index, string what);

    /// <summary>Writes the value that something begins as, and nothing for one of zeros alone.</summary>
    static void Start(ByteWriter w, Seq<byte> value) {
        var bytes = value.All(x => x == 0) ? [] : value.ToArray();
        w.U32(bytes.Length).Bytes(bytes);
    }

    static Seq<byte> ReadStart(ref ByteReader r, int size, string whose) {
        var length = (int)r.U32("length of a start value");
        Require.That(length == 0 || length == size, "LAY05", $"{whose} begins as {length} {(length == 1 ? "byte" : "bytes")}, expected 0 or {size}. Rewrite the layout descriptor.");
        return length == 0 ? new byte[size] : r.Bytes(length, "a start value").ToArray();
    }

    static PoolType ReadPool(ref ByteReader r, LayoutRule rule, LType element) =>
        new(element, (int)r.U32("pool capacity"), ReadStart(ref r, Measure.Of(element, rule).Size, "A member of a pool"));

    static EnumType ReadEnum(ref ByteReader r, LayoutRule rule, LType whole, Refer refer) {
        Require.That(whole is ScalarType { Limits: null, Kind: >= Kind.U8 and <= Kind.I64 }, "LAY04", $"Enum backing type {whole} is invalid; expected an 8- to 64-bit integer without a declared range.");
        var kind = ((ScalarType)whole).Kind;
        var form = r.U32("enum form");
        Require.That(form <= 3, "LAY99", $"Invalid enum form {form} at byte {r.Position - 4}; expected 0 (numbered enum), 1 (flag set), 2 (enum with payloads), or 3 (optional value). Rewrite the layout descriptor.");
        // The wire already sign-extends signed values to 64 bits. Interpret the same bits as a signed word.
        static Int128 Number(Kind kind, ulong bits) => kind.IsSigned ? unchecked((long)bits) : bits;
        var (values, retired) = (new List<EnumValue>(), new List<EnumValue>());
        foreach (var list in new[] { values, retired }) {
            for (var n = r.U32("enum value count"); n > 0; n--) {
                var (key, number) = (r.Str("enum value key", "LAY11"), Number(kind, r.U64("enum value's number")));
                var was = new List<string>();
                for (var k = r.U16("was count"); k > 0; k--) {
                    was.Add(r.Str("was key", "LAY11"));
                }
                var one = new EnumValue(key, number, was.ToArray());
                if (form >= 2) {
                    if (r.U32("what a name holds") is var type && type != Nothing) {
                        var of = refer(type, "what a name holds");
                        var begins = r.U32("whether it begins") != 0;
                        one = one with { Of = of, Begins = begins, Start = ReadStart(ref r, Measure.Of(of, rule).Size, $"Variant `{key}`") };
                    }
                    var bare = new List<string>();
                    for (var k = r.U16("bare count"); k > 0; k--) {
                        bare.Add(r.Str("bare key", "LAY11"));
                    }
                    one = one with { Bare = bare.ToArray() };
                }
                list.Add(one);
            }
            Require.That(list.Zip(list.Skip(1)).All(p => p.First.Number <= p.Second.Number), "LAY99", $"Enum variants before byte {r.Position} are not sorted by numeric value. Rewrite the layout descriptor with the descriptor writer.");
        }
        Require.That(form != 3 || values is [{ Key: "none", Of: null }, { Key: "some", Of: not null }] && retired.Count == 0, "LAY99", $"Optional enum before byte {r.Position} must contain only `none` (no payload) and `some` (with payload), with no retired variants. Rewrite the layout descriptor.");
        return new EnumType(kind, form == 1, values.ToArray(), retired.ToArray()) { Optional = form == 3 };
    }

    static StructType ReadStruct(ref ByteReader r, LayoutRule rule, Refer refer) {
        var n = (int)r.U32("field count");
        var fields = new List<Field>();
        var recorded = new List<int>();
        for (var i = 0; i < n; i++) {
            var key = r.Str("field key", "LAY11");
            var name = r.Str("field name", "LAY11");
            var type = refer(r.U32("field type"), "field type");
            recorded.Add((int)r.U32("field offset"));
            var wasCount = r.U16("was count");
            var was = new List<string>();
            for (var k = 0; k < wasCount; k++) {
                was.Add(r.Str("was key", "LAY11"));
            }
            fields.Add(new Field(key, name, type, was.ToArray()));
        }
        var retiredCount = r.U16("retired count");
        var retired = new List<string>();
        for (var k = 0; k < retiredCount; k++) {
            retired.Add(r.Str("retired key", "LAY11"));
        }
        var st = new StructType(fields.ToArray(), retired.ToArray());
        LayoutCheck.Types(rule, st);
        var (_, _, want) = Measure.Struct(st, rule);
        for (var i = 0; i < want.Length; i++) {
            Require.That(recorded[i] == want[i], "LAY05", $"Field `{st.Fields[i].Key}` offset is {recorded[i]}, expected {want[i]}. Recompute the layout.");
        }
        return st;
    }
}
