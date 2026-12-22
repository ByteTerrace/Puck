using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>Computes the 128-bit state fingerprint over arena blocks of 4 KiB, of which the last can be shorter. Used only for comparison, never as a content address.</summary>
public static class StateHash {
    public const int BlockSize = 4096;
    /// <summary>The bytes of an arena are a multiple of this many.</summary>
    public const int Line = 64;

    /// <summary>Computes the state fingerprint over <paramref name="arena"/>, whose size must be a positive multiple of <see cref="Line"/>.</summary>
    public static Fingerprint Compute(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena) {
        if (arena.Length % Line != 0 || arena.Length == 0) {
            throw new ArgumentException($"Invalid arena size `{arena.Length}`. Expected a positive multiple of {Line} bytes.");
        }
        var n = (arena.Length + BlockSize - 1) / BlockSize;
        var w = new ByteWriter().Bytes(Hash.Tag("puck.state.v2")).D(world).U64(tick).D(simPlan).U32(n);
        for (var i = 0; i < n; i++) {
            w.F(Xxh3.Of(arena[(i * BlockSize)..Math.Min((i + 1) * BlockSize, arena.Length)]));
        }
        return Xxh3.Of(w.ToArray());
    }
}

/// <summary>Validates restored block or snapshot bytes against a <see cref="LayoutDescriptor"/>.</summary>
public static class Restore {
    public static void Check(LayoutDescriptor d, ReadOnlySpan<byte> block) {
        if (block.Length != d.Size) {
            Fail(0, $"block size `{block.Length}` differs from layout size `{d.Size}` in bytes");
        }
        var covered = new bool[block.Length];
        Walk(d.Rule, d.Root, block, 0, covered);
        for (var i = 0; i < block.Length; i++) {
            if (!covered[i] && block[i] != 0) {
                Fail(i, "nonzero padding byte");
            }
        }
    }

    static void Fail(int at, string reason) =>
        throw new Refusal("LAY10", $"Layout mismatch at byte {at}, {reason}. Check the bytes against the layout.") { At = (at, reason) };

    /// <summary>Clears each name in an otherwise valid block whose place lies beyond its pool.</summary>
    public static void Forget(LayoutDescriptor d, Span<byte> block) {
        var beyond = new List<int>();
        Walk(d.Rule, d.Root, block, 0, new bool[block.Length], beyond);
        foreach (var at in beyond) block.Slice(at, Measure.Handle).Clear();
    }

    /// <summary>Returns whether <paramref name="bytes"/> are a value of <paramref name="type"/>.</summary>
    public static bool Fits(LayoutRule rule, LType type, ReadOnlySpan<byte> bytes) {
        try {
            Walk(rule, type, bytes, 0, new bool[bytes.Length]);
            return true;
        } catch (Refusal) {
            return false;
        }
    }

    static void Walk(LayoutRule rule, LType t, ReadOnlySpan<byte> b, int at, bool[] covered, List<int>? beyond = null) {
        switch (t) {
            case ScalarType s:
                Value(s.Kind, s.Limits, b, at);
                Cover(covered, at, s.Kind.Size);
                break;
            case VecType v:
                for (var i = 0; i < v.Count; i++) {
                    var size = v.Element.Size;
                    Value(v.Element, v.Limits, b, at + i * size);
                    Cover(covered, at + i * size, size);
                }
                break;
            case ArrayType a: {
                var (s, al) = Measure.Of(a.Element, rule);
                var stride = Measure.Round(s, al);
                for (var i = 0; i < a.Count; i++) {
                    Walk(rule, a.Element, b, at + i * stride, covered, beyond);
                }
                break;
            }
            case StructType st: {
                var (_, _, offsets) = Measure.Struct(st, rule);
                for (var i = 0; i < st.Fields.Count; i++) {
                    var field = st.Fields[i];
                    try {
                        Walk(rule, field.Type, b, at + offsets[i], covered, beyond);
                    } catch (Refusal r) when (r.Code == "LAY10") {
                        throw new Refusal(r.Code, $"Field `{field.Name}`: {r.Text}") { Path = r.Path is null ? field.Key : $"{field.Key}/{r.Path}", At = r.At };
                    }
                }
                foreach (var fact in st.Facts) {
                    if (!fact.Holds(b[at..])) Fail(at, $"`{st.Said(fact)}` does not hold in a struct that says so");
                }
                break;
            }
            case PoolType p: {
                var (words, gens, numbered, slots, stride, _) = Measure.Pool(p, rule);
                Cover(covered, at, 8 * words);
                Cover(covered, at + gens, 4 * p.Capacity);
                Cover(covered, at + numbered, 8);  // The number of the pool.
                // A pool whose members hold pools counts those it made, and each has the pool's number and its count, from 1 to that.
                var (makes, number) = (Measure.Makes(p, rule), BinaryPrimitives.ReadUInt64LittleEndian(b[(at + numbered)..]));
                var made = makes ? BinaryPrimitives.ReadUInt64LittleEndian(b[(at + Measure.Made(p, rule))..]) : 0;
                if (makes) Cover(covered, at + Measure.Made(p, rule), 8);
                for (var i = 0; i < p.Capacity; i++) {
                    var word = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8 * (i / 64))..]);
                    var slot = at + slots + i * stride;
                    if ((word >> (i % 64) & 1) != 0) {
                        var generation = at + gens + 4 * i;
                        if (BinaryPrimitives.ReadUInt32LittleEndian(b[generation..]) == 0) Fail(generation, $"occupied pool slot `{i}` has generation zero");
                        foreach (var (inner, within, _) in makes ? Measure.Pools(p.Element, rule) : []) {
                            var its = BinaryPrimitives.ReadUInt64LittleEndian(b[(slot + within + Measure.Number(inner, rule))..]);
                            if (its - number is var count && (count == 0 || count > made)) Fail(slot + within + Measure.Number(inner, rule), $"a pool in slot `{i}` has number `{its}`, which its pool `{number}` has not made: it made {made}");
                        }
                        Walk(rule, p.Element, b, slot, covered, beyond);
                    } else if (b.Slice(slot, stride).IndexOfAnyExcept((byte)0) >= 0) {
                        Fail(slot, $"free pool slot `{i}` contains nonzero bytes");
                    }
                    // Leave live slot padding uncovered for the final zero check.
                }
                for (var bit = p.Capacity; bit < 64 * words; bit++) {
                    var word = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8 * (bit / 64))..]);
                    if ((word >> (bit % 64) & 1) != 0) {
                        Fail(at + 8 * (bit / 64), $"pool occupancy bit `{bit}` is set beyond capacity `{p.Capacity}`");
                    }
                }
                break;
            }
            case EnumType e:
                Cover(covered, at, e.Whole.Size);
                // Validate the active variant's payload; unused payload bytes stay uncovered for the trailing zero check.
                if (e.Holds) {
                    var present = b[at];
                    if (e.Values.FirstOrDefault(v => v.Number == present) is not { } name) {
                        Fail(at, $"unknown variant tag `{present}` for `{e}`");
                    } else if (name.Of is { } of) {
                        Walk(rule, of, b, at + Measure.Named(e, rule).Room, covered, beyond);
                    }
                    break;
                }
                // Any bit pattern is valid in a flag set; numbered enums allow active and retired variant values.
                if (!e.Set) {
                    var number = Int.Read(e.Whole, b[at..]);
                    if (!e.Values.Concat(e.Retired).Any(v => v.Number == (Int128)number)) Fail(at, $"unknown variant value `{number}` for `{e}`");
                }
                break;
            case HandleType h:
                if (BinaryPrimitives.ReadUInt32LittleEndian(b[at..]) is var place && place >= h.Capacity) {
                    if (beyond is null) Fail(at, $"a name of place `{place}`, but `{h.Pool}` has {h.Capacity} places");
                    beyond!.Add(at);
                }
                Cover(covered, at, Measure.Handle);
                break;
        }
    }

    static void Cover(bool[] covered, int at, int n) => covered.AsSpan(at, n).Fill(true);

    static void Value(Kind k, Bounds? limits, ReadOnlySpan<byte> b, int at) {
        if (limits is { } range) {
            var value = Int.Read(k, b[at..]);
            if (value < range.Low || value > range.High) Fail(at, $"value outside the declared range of `{k.Name}{range.Text(k)}`");
        }
        switch (k) {
            case Kind.Bool when b[at] > 1:
                Fail(at, $"`bool` holds `{b[at]}`, expected `0` or `1`");
                break;
            case Kind.Fixed64 when BinaryPrimitives.ReadInt64LittleEndian(b[at..]) == long.MinValue:
                Fail(at, "`fixed64` holds the excluded minimum `i64`");
                break;
            case Kind.Fixed32 when BinaryPrimitives.ReadInt32LittleEndian(b[at..]) == int.MinValue:
                Fail(at, "`fixed32` holds the excluded minimum `i32`");
                break;
            case Kind.Snorm16 when BinaryPrimitives.ReadInt16LittleEndian(b[at..]) == short.MinValue:
                Fail(at, "`snorm16` holds the excluded value `-32768`");
                break;
            // Every other value of these kinds is valid.
            case Kind.Bool or Kind.U8 or Kind.I8 or Kind.U16 or Kind.I16 or Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64 or Kind.Fixed64 or Kind.Fixed32 or Kind.Snorm16
                or Kind.Float16 or Kind.Float32 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Unit64 or Kind.Open or Kind.Ptr:
                break;
            default:
                Fail(at, $"kind {(int)k} names no kind");
                break;
        }
    }
}

/// <summary>Represents a present slot: a 64-byte header followed by the previous state, padding to 8 bytes and the current state.</summary>
public sealed record PresentSlot(ulong Publication, ulong Tick, Digest Schema, uint Pins, uint Flags, byte[] Previous, byte[] Current) {
    public const uint PreviousValid = 1;
    public static int Size(int presentSize) => 64 + (presentSize + 7) / 8 * 8 + presentSize;

    /// <summary>Returns the slot stride in the present region: <see cref="Size"/> rounded up to a 64-byte boundary.</summary>
    public static int Stride(int presentSize) => (Size(presentSize) + 63) / 64 * 64;

    /// <summary>Returns the total present-region size in bytes: a 64-byte header holding the <c>latest</c> word followed by three slots.</summary>
    public static int Region(int presentSize) => 64 + 3 * Stride(presentSize);

    public byte[] Encode() {
        if (Previous.Length != Current.Length) {
            throw new ArgumentException("Previous and current present blocks differ in size");
        }
        var w = new ByteWriter().U64(Publication).U64(Tick).D(Schema).U32(Pins).U32(Flags).U64(0).Bytes(Previous);
        w.AlignTo(8);
        return w.Bytes(Current).ToArray();
    }

    public static PresentSlot Decode(ReadOnlySpan<byte> bytes, int presentSize) {
        Require.That(bytes.Length == Size(presentSize), "LAY10", $"Present slot for a {presentSize}-byte block must be {Size(presentSize)} bytes, found {bytes.Length} {(bytes.Length == 1 ? "byte" : "bytes")}. Fetch the snapshot again by content digest.");
        var r = new ByteReader(bytes, "LAY01", "present slot");
        var slot = new PresentSlot(r.U64("publication"), r.U64("tick"), r.D("schema"), r.U32("pins"), r.U32("flags"), [], []);
        Require.That(slot.Flags <= PreviousValid, "LAY10", $"Present slot flags {slot.Flags} at offset 52 set reserved bits (only bit 0 is valid). Fetch the snapshot again by content digest.");
        r.Zeros(8, "the slot header's reserved word", "LAY10");
        var previous = r.Bytes(presentSize, "previous half").ToArray();
        r.AlignTo(8, "padding between the halves", "LAY10");
        return slot with { Previous = previous, Current = r.Bytes(presentSize, "current half").ToArray() };
    }

    /// <summary>Packs the publication counter and slot index as <c>(publication &lt;&lt; 2) | slot</c>.</summary>
    public static ulong Latest(ulong publication, int slot) => (publication << 2) | (uint)slot;
}
