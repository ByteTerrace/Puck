using System.Buffers.Binary;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Puck.Formats;

/// <summary>A list compared by value, so records holding one compare structurally.</summary>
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

/// <summary>spec/layout.md §1.</summary>
public enum LayoutRule { State = 1, Gpu = 2 }

/// <summary>A type a block can hold (spec/layout.md §2).</summary>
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
    /// <summary>A range as a message shows it: <c>`8`</c>, <c>`0..=7`</c>, or <c>any `u64`</c> if it holds every value of the type.</summary>
    public static string Show(Kind k, BigInteger low, BigInteger high) => low == high ? $"`{Spell(k, low)}`"
        : new Bounds(low, high).Contains(Full(k)) ? $"any `{k.Name}`" : $"`{Spell(k, low)}..={Spell(k, high)}`";
    public string Text(Kind k) => Written ?? $" in {Spell(k, Low)}..={Spell(k, High)}";
    public void Write(ByteWriter w, Kind k) {
        foreach (var end in new[] { Low, High }) {
            for (var i = 0; i < k.Size; i++) w.U8((byte)((end >> (8 * i)) & 255));
        }
    }
    public static Bounds Read(ref ByteReader r, Kind k) {
        Require.That(k.IsInt || k.IsFixed, "LAY04", "only whole and fixed numbers take a range");
        var b = new Bounds(new(r.Bytes(k.Size, "lower bound"), !Int.Signed(k)), new(r.Bytes(k.Size, "upper bound"), !Int.Signed(k)));
        Require.That(b.Low <= b.High && Full(k).Contains(b), "LAY04", $"invalid range for {k.Name}");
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
    public override string ToString() => "{" + string.Join(", ", Fields.Select(f => $"{f.Key}: {f.Type}")) + "}";
}

public sealed record Field(string Key, string Name, LType Type, Seq<string> Was) {
    public Field(string key, LType type) : this(key, key, type, Seq<string>.Empty) { }
}

/// <summary>An enum's value: its key, which is its identity, the number memory holds for it, and its earlier keys.</summary>
public sealed record EnumValue(string Key, Int128 Number, Seq<string> Was) {
    /// <summary>What the name holds, or null where it is a name and nothing more.</summary>
    public LType? Of { get; init; }
    /// <summary>The bytes that what it holds begins as, zeros where its type says nothing, and whether a value of it may be left to them.</summary>
    public Seq<byte> Start { get; init; } = Seq<byte>.Empty;
    public bool Begins { get; init; }
    /// <summary>The earlier keys that are meant without what they held.</summary>
    public Seq<string> Bare { get; init; } = Seq<string>.Empty;
}

/// <summary>
/// Named numbers over a whole type (spec/layout.md §4): memory holds the number, and may hold one no name has. A set's names
/// are bits, joined. The values are in the order of their numbers, so a declaration's own order changes no layout.
/// </summary>
public sealed record EnumType(Kind Whole, bool Set, Seq<EnumValue> Values, Seq<EnumValue> Retired) : LType {
    /// <summary>Whether a name of it holds something, or did: then its number is followed by room for the largest, and the descriptor says what each holds.</summary>
    public bool Holds => Values.Any(v => v.Of is not null || v.Bare.Count > 0);
    /// <summary>Whether it is <c>T?</c>: its names are none and some, which hold nothing and a T.</summary>
    public bool Optional { get; init; }
    public override string ToString() => Optional ? $"{Values[1].Of}?" : Holds ? $"enum {{{string.Join(" ", Values.Select(v => v.Of is null ? v.Key : $"{v.Key}({v.Of})"))}}}" : $"{(Set ? "set" : "enum")} over {Whole.Name}";
}

public sealed record PoolType(LType Element, int Capacity) : LType {
    public override string ToString() => $"pool<{Element}, {Capacity}>";
}

public sealed record HandleType(string Pool) : LType {
    public override string ToString() => $"handle<{Pool}>";
}

public sealed record StreamType : LType {
    public override string ToString() => "stream";
}

/// <summary>Sizes, alignments and offsets by the rules of spec/layout.md §2 and §3.</summary>
public static class Measure {
    public static int Round(int x, int a) => (x + a - 1) / a * a;

    public static (int Size, int Align) Of(LType t, LayoutRule rule) => t switch {
        ScalarType s => (s.Kind.Size, s.Kind.Size),
        VecType v => Vec(v, rule),
        ArrayType a => ArraySize(a, rule),
        EnumType e => Named(e, rule) is var (size, align, _) ? (size, align) : default,
        StructType st => StructSize(st, rule),
        PoolType p => (Pool(p, rule).Size, Math.Max(8, Of(p.Element, rule).Align)),
        HandleType => (8, 4),
        StreamType => (16, 8),
        _ => throw new ArgumentException($"unknown type {t}"),
    };

    /// <summary>
    /// An enum: its number, then room for the largest of what its names hold, at the alignment that each of them can lie at. It is whole
    /// words, 1, 2, 4 or 8 bytes or as many eights, so that one compare asks for all of it.
    /// </summary>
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

    /// <summary>A pool's parts: occupancy words, the generation array's offset, the slot array's offset and stride.</summary>
    public static (int Words, int Generations, int Slots, int Stride, int Size) Pool(PoolType p, LayoutRule rule) {
        var words = (p.Capacity + 63) / 64;
        var (s, a) = Of(p.Element, rule);
        var stride = Round(s, a);
        var gens = 8 * words;
        var slots = Round(gens + 4 * p.Capacity, a);
        return (words, gens, slots, stride, Round(checked(slots + p.Capacity * stride), Math.Max(8, a)));
    }
}

/// <summary>Bytes of a default image that are not zero, and how often they stand, each a stride after the last; the stride is 0 where they stand once.</summary>
public readonly record struct DefaultRun(int At, byte[] Bytes, int Count, int Stride);

/// <summary>
/// A layout descriptor (spec/layout.md §4): a block's rule, its root struct and its default image. Its bytes are a
/// product; their SHA-256 is the layout hash.
/// </summary>
public sealed class LayoutDescriptor {
    public LayoutRule Rule { get; }
    public StructType Root { get; }
    public int Size { get; }
    public int Align { get; }
    /// <summary>The block's default image: <see cref="Size"/> bytes.</summary>
    public byte[] Defaults { get; }

    public LayoutDescriptor(LayoutRule rule, StructType root, byte[]? defaults = null) {
        Rule = rule;
        Root = root;
        (Size, Align, _) = Measure.Struct(root, rule);
        Defaults = defaults ?? new byte[Size];
        if (Defaults.Length != Size) {
            throw new ArgumentException($"a default image of {Defaults.Length} bytes for a block of {Size}");
        }
        LayoutCheck.Types(rule, root);
        Handles(root);
        if (defaults is not null && rule == LayoutRule.State) {
            Restore.Check(this, Defaults, defaults: true);
        }
    }

    /// <summary>The default image as the descriptor stores it: maximal runs of non-zero bytes.</summary>
    public IReadOnlyList<DefaultRun> DefaultRuns => LayoutCodec.Runs(Root, Rule, Defaults);

    void Handles(LType t) {
        switch (t) {
            case HandleType h:
                LType? target = null;
                try {
                    target = Locate(h.Pool).Type;
                } catch (ArgumentException) {
                }
                Require.That(target is PoolType, "LAY13", $"a handle names '{h.Pool}', which is not a pool in this block; name the field path of the pool it indexes");
                break;
            case StructType st:
                foreach (var f in st.Fields) {
                    Handles(f.Type);
                }
                break;
            case ArrayType a:
                Handles(a.Element);
                break;
            case PoolType p:
                Handles(p.Element);
                break;
        }
    }

    public byte[] Encode() => LayoutCodec.Encode(Rule, Root, Size, Align, Defaults);
    public Digest Hash => Digest.Of(Encode());
    public static LayoutDescriptor Decode(ReadOnlySpan<byte> bytes) => LayoutCodec.Decode(bytes);

    /// <summary>The offset and type of the field at a key path (<c>body/vel</c>).</summary>
    public (int Offset, LType Type) Locate(string path) {
        var at = 0;
        LType t = Root;
        foreach (var key in path.Split('/')) {
            if (t is not StructType st) {
                throw new ArgumentException($"'{path}' passes through {t}, which has no fields");
            }
            var (_, _, offsets) = Measure.Struct(st, Rule);
            var i = Enumerable.Range(0, st.Fields.Count).FirstOrDefault(k => st.Fields[k].Key == key, -1);
            if (i < 0) {
                throw new ArgumentException($"no field '{key}' in '{path}'");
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
        Require.That(KeyPattern().IsMatch(key), "LAY11", $"key '{key}' is not 1 to 64 characters of A-Z, a-z, 0-9 and _; rename it");

    public static void Types(LayoutRule rule, LType t) {
        switch (t) {
            case ScalarType s:
                Allowed(rule, s.Kind, t);
                break;
            case VecType v:
                Require.That(v.Count is >= 2 and <= 4, "LAY05", $"vector width is {v.Count} but the layout rules give 2, 3 or 4; recompute offsets with spec/layout.md §2");
                Allowed(rule, v.Element, t);
                break;
            case ArrayType a:
                Require.That(a.Count >= 1, "LAY05", $"array length is {a.Count} but the layout rules give at least 1; recompute offsets with spec/layout.md §2");
                NoStream(a.Element, "an array");
                Types(rule, a.Element);
                break;
            case PoolType p:
                StateOnly(rule, t);
                Require.That(p.Capacity >= 1, "LAY05", $"pool capacity is {p.Capacity} but the layout rules give at least 1; recompute offsets with spec/layout.md §2");
                NoStream(p.Element, "a pool");
                Types(rule, p.Element);
                break;
            case HandleType:
            case StreamType:
                StateOnly(rule, t);
                break;
            case EnumType e:
                StateOnly(rule, t);
                Named(e);
                foreach (var v in e.Values) {
                    foreach (var bare in v.Bare) {
                        Require.That(v.Was.Contains(bare), "LAY06", $"'{v.Key}' comes without what '{bare}' held, and does not come from it; name it among the earlier keys");
                    }
                    if (v.Of is { } of) {
                        NoStream(of, "an enum");
                        Types(rule, of);
                        Require.That(!e.Set && e.Whole == Kind.U8 && v.Start.Count == Measure.Of(of, rule).Size, "LAY05", $"'{v.Key}' holds {of}, and begins as {v.Start.Count} bytes; recompute offsets with spec/layout.md §2");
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
                break;
        }
    }

    static void Once(HashSet<string> seen, string key) {
        Key(key);
        Require.That(seen.Add(key), "LAY06", $"key '{key}' is used twice in a struct or an enum (as a field or value, a was entry or a retired key); keys are never reused, so pick a new key");
    }

    /// <summary>An enum's keys are distinct as a struct's are, and so are its numbers, a retired value's among them: live state may still hold it.</summary>
    static void Named(EnumType e) {
        var (low, high) = e.Whole switch {
            Kind.I8 => ((Int128)sbyte.MinValue, (Int128)sbyte.MaxValue), Kind.I16 => (short.MinValue, short.MaxValue), Kind.I32 => (int.MinValue, int.MaxValue), Kind.I64 => (long.MinValue, long.MaxValue),
            Kind.U8 => (0, byte.MaxValue), Kind.U16 => (0, ushort.MaxValue), Kind.U32 => (0, uint.MaxValue), Kind.U64 => (0, ulong.MaxValue), _ => (1, 0),
        };
        var (keys, numbers) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<Int128>());
        foreach (var v in e.Values.Concat(e.Retired)) {
            Once(keys, v.Key);
            foreach (var w in v.Was) {
                Once(keys, w);
            }
            Require.That(v.Number >= low && v.Number <= high && numbers.Add(v.Number), "LAY15", $"number {v.Number} of '{v.Key}' is another value's (or a retired one's), or is outside {e.Whole.ToString().ToLowerInvariant()}; give each value a number of its own");
        }
    }

    /// <summary>A stream is seeded by its field path, which array elements and pool slots share (LAY14).</summary>
    static void NoStream(LType t, string where) {
        switch (t) {
            case StreamType:
                throw new Refusal("LAY14", $"a stream inside {where} would share one seed with its neighbours; give each stream its own field");
            case StructType st:
                foreach (var f in st.Fields) {
                    NoStream(f.Type, where);
                }
                break;
            case ArrayType a:
                NoStream(a.Element, where);
                break;
            case PoolType p:
                NoStream(p.Element, where);
                break;
        }
    }

    static void StateOnly(LayoutRule rule, LType t) =>
        Require.That(rule == LayoutRule.State, "LAY04", $"{t} is not allowed by rule gpu: state holds no floats, and push and uniform blocks hold only i32, u32, float32, float16 and their vectors, arrays and structs");

    static void Allowed(LayoutRule rule, Kind k, LType t) {
        var ok = rule == LayoutRule.State ? !k.IsFloat : k is Kind.I32 or Kind.U32 || k.IsFloat;
        Require.That(ok, "LAY04", $"{t} is not allowed by rule {rule.ToString().ToLowerInvariant()}: state holds no floats, and push and uniform blocks hold only i32, u32, float32, float16 and their vectors, arrays and structs");
    }
}

static class LayoutCodec {
    /// <summary>Where a name holds nothing, in the place of the type that it would hold.</summary>
    const uint Nothing = 0xFFFFFFFF;
    static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x4C, 0x41, 0x59, 0x01];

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
            // a child visit may have added t already only if t contains itself, which records cannot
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
                    w.U8(18).Zeros(3).U32(st.Fields.Count);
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
                    break;
                case PoolType p: w.U8(19).Zeros(3).U32(index[p.Element]).U32(p.Capacity); break;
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
                                    var start = v.Start.All(x => x == 0) ? [] : v.Start.ToArray();
                                    w.U32(v.Begins ? 1 : 0).U32(start.Length).Bytes(start);
                                }
                                w.U16(v.Bare.Count);
                                foreach (var bare in v.Bare) {
                                    w.Str(bare);
                                }
                            }
                        }
                    }
                    break;
                case HandleType h: w.U8(20).Zeros(3).Str(h.Pool); break;
                case StreamType: w.U8(21).Zeros(3); break;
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
    /// The default image as runs of nonzero bytes. An array whose elements all begin alike, and not as zeros, is said by its first element's
    /// runs and how often they stand. Arrays of arrays count as one, and an array inside a repeated element is said as it lies there.
    /// </summary>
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
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "LAY02", "magic is not PUCKLAY version 1; this is not a layout descriptor, or it is from a newer compiler");
        r.Position = 8;
        var ruleValue = r.U32("rule");
        Require.That(ruleValue is 1 or 2, "LAY04", $"rule {ruleValue} is not 1 (state) or 2 (gpu); state holds no floats, and push and uniform blocks hold only i32, u32, float32, float16 and their vectors, arrays and structs");
        var rule = (LayoutRule)ruleValue;
        var size = (int)r.U32("size");
        var align = (int)r.U32("alignment");
        var count = (int)r.U32("type count");
        var root = (int)r.U32("root");
        var runCount = (int)r.U32("default run count");
        var table = new List<LType>();
        LType Ref(uint i, string what) {
            Require.That(i < table.Count, "LAY03", $"type {table.Count} points at type {i}, which is not earlier in the table; list types children first ({what})");
            return table[(int)i];
        }
        for (var k = 0; k < count; k++) {
            var kind = r.U8("type kind");
            var bounded = kind == 26 ? (Kind)r.U8("bounded kind") : default;
            r.Zeros(kind == 26 ? 2 : 3, "type record's reserved bytes", "LAY99");
            LType t = kind switch {
                >= 1 and <= 14 or 22 or 23 or 25 => LType.Of((Kind)kind),
                26 => new ScalarType(bounded, Bounds.Read(ref r, bounded)),
                16 => Vector(Ref(r.U32("vector element"), "vector element"), (int)r.U32("vector width")),
                17 => new ArrayType(Ref(r.U32("array element"), "array element"), (int)r.U32("array length")),
                18 => ReadStruct(ref r, rule, Ref),
                19 => new PoolType(Ref(r.U32("pool element"), "pool element"), (int)r.U32("pool capacity")),
                20 => new HandleType(r.Str("handle pool", "LAY11")),
                21 => new StreamType(),
                24 => ReadEnum(ref r, rule, Ref(r.U32("enum's whole type"), "enum's whole type"), Ref),
                _ => throw new Refusal("LAY99", $"type kind {kind} at byte {r.Position - 4} is unknown; layout descriptor is not in canonical form, so rewrite it with the descriptor writer"),
            };
            LayoutCheck.Types(rule, t);
            table.Add(t);
        }
        Require.That(count > 0 && root == count - 1 && table[root] is StructType, "LAY99", $"root type {root} is not the last record or not a struct; layout descriptor is not in canonical form, so rewrite it with the descriptor writer");
        var rootType = (StructType)table[root];
        var (wantSize, wantAlign, _) = Measure.Struct(rootType, rule);
        Require.That(size == wantSize, "LAY05", $"block size is {size} but the layout rules give {wantSize}; recompute offsets with spec/layout.md §2");
        Require.That(align == wantAlign, "LAY05", $"block alignment is {align} but the layout rules give {wantAlign}; recompute offsets with spec/layout.md §2");
        var image = new byte[size];
        var end = -1;  // the previous run's exclusive end
        for (var k = 0; k < runCount; k++) {
            var at = (int)r.U32("default run offset");
            var len = (int)r.U32("default run length");
            var (times, stride) = (1u, 0u);
            if (len < 0) {
                (len, times, stride) = (len & int.MaxValue, r.U32("default run's count"), r.U32("default run's stride"));
            }
            var run = r.Bytes(len, "default run bytes");
            var canonical = len > 0 && at >= 0 && times > 0 && (stride == 0 ? times == 1 : times > 1 && len <= stride) && at + ((long)(times - 1) * stride) + len <= size && run.IndexOf((byte)0) < 0 && (at > end || at == end && times > 1);  // a run ends where an array of alike elements begins
            Require.That(canonical, "LAY12", $"default run at {at} is not canonical (runs are maximal stretches of non-zero bytes, sorted, inside the block); rewrite it with the descriptor writer");
            for (var i = 0u; i < times; i++) {
                run.CopyTo(image.AsSpan((int)(at + (i * stride))));
            }
            end = at + len;
        }
        r.End("LAY99");
        var d = new LayoutDescriptor(rule, rootType, image);
        var again = d.Encode();
        if (!again.AsSpan().SequenceEqual(bytes)) {
            var at = 0;
            while (at < again.Length && at < bytes.Length && again[at] == bytes[at]) {
                at++;
            }
            throw new Refusal("LAY99", $"layout descriptor is not in canonical form at byte {at}; rewrite it with the descriptor writer");
        }
        return d;
    }

    static VecType Vector(LType element, int count) {
        Require.That(element is ScalarType, "LAY03", "a vector's element must be a scalar type record; list types children first");
        var lane = (ScalarType)element;
        return new VecType(lane.Kind, count, lane.Limits);
    }

    delegate LType Refer(uint index, string what);

    static EnumType ReadEnum(ref ByteReader r, LayoutRule rule, LType whole, Refer refer) {
        Require.That(whole is ScalarType { Limits: null, Kind: >= Kind.U8 and <= Kind.I64 }, "LAY04", $"{whole} is not allowed by an enum: its numbers are of a whole type of 8 to 64 bits");
        var kind = ((ScalarType)whole).Kind;
        var form = r.U32("enum form");
        Require.That(form <= 3, "LAY99", $"enum form {form} at byte {r.Position - 4} is not 0 (names), 1 (a set), 2 (names that hold values) or 3 (a value or none); layout descriptor is not in canonical form, so rewrite it with the descriptor writer");
        // A signed whole type's number is sign-extended to 64 bits.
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
                        var (size, begins, length) = (Measure.Of(of, rule).Size, r.U32("whether it begins") != 0, (int)r.U32("length of what it begins as"));
                        Require.That(length == 0 || length == size, "LAY05", $"'{key}' begins as {length} bytes but the layout rules give {size}; recompute offsets with spec/layout.md §2");
                        one = one with { Of = of, Begins = begins, Start = length == 0 ? new byte[size] : r.Bytes(length, "what a name begins as").ToArray() };
                    }
                    var bare = new List<string>();
                    for (var k = r.U16("bare count"); k > 0; k--) {
                        bare.Add(r.Str("bare key", "LAY11"));
                    }
                    one = one with { Bare = bare.ToArray() };
                }
                list.Add(one);
            }
            Require.That(list.Zip(list.Skip(1)).All(p => p.First.Number <= p.Second.Number), "LAY99", $"an enum's values before byte {r.Position} are not in the order of their numbers; layout descriptor is not in canonical form, so rewrite it with the descriptor writer");
        }
        Require.That(form != 3 || values is [{ Key: "none", Of: null }, { Key: "some", Of: not null }] && retired.Count == 0, "LAY99", $"an enum before byte {r.Position} is a value or none, and its names are others; layout descriptor is not in canonical form, so rewrite it with the descriptor writer");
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
            Require.That(recorded[i] == want[i], "LAY05", $"offset of field '{st.Fields[i].Key}' is {recorded[i]} but the layout rules give {want[i]}; recompute offsets with spec/layout.md §2");
        }
        return st;
    }
}
