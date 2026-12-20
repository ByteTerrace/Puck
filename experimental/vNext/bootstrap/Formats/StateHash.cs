using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>The state hash over 4 KiB blocks (spec/layout.md §9): a fingerprint of what a world computed, never a name for it.</summary>
public static class StateHash {
    public const int BlockSize = 4096;

    /// <summary>state_t over the whole arena; its size must be a multiple of 4096.</summary>
    public static Fingerprint Compute(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena) {
        if (arena.Length % BlockSize != 0 || arena.Length == 0) {
            throw new ArgumentException($"an arena of {arena.Length} bytes is not a positive multiple of {BlockSize}");
        }
        var n = arena.Length / BlockSize;
        var w = new ByteWriter().Bytes(Hash.Tag("puck.state.v2")).D(world).U64(tick).D(simPlan).U32(n);
        for (var i = 0; i < n; i++) {
            w.F(Xxh3.Of(arena.Slice(i * BlockSize, BlockSize)));
        }
        return Xxh3.Of(w.ToArray());
    }
}

/// <summary>The restore checks of spec/layout.md §8: bytes from a snapshot or a peer, checked against a descriptor.</summary>
public static class Restore {
    public static void Check(LayoutDescriptor d, ReadOnlySpan<byte> block, bool defaults = false) {
        if (block.Length != d.Size) {
            Fail(0, $"the block is {block.Length} bytes, its layout {d.Size}");
        }
        var covered = new bool[block.Length];
        Walk(d.Rule, d.Root, block, 0, covered, defaults);
        for (var i = 0; i < block.Length; i++) {
            if (!covered[i] && block[i] != 0) {
                Fail(i, "a padding byte is not zero");
            }
        }
    }

    static void Fail(int at, string reason) =>
        throw new Refusal("LAY10", $"restored bytes break the layout at offset {at}: {reason}; the snapshot is corrupt or from another layout, so fetch it again by hash") { At = (at, reason) };

    static void Walk(LayoutRule rule, LType t, ReadOnlySpan<byte> b, int at, bool[] covered, bool defaults) {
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
                    Walk(rule, a.Element, b, at + i * stride, covered, defaults);
                }
                break;
            }
            case StructType st: {
                var (_, _, offsets) = Measure.Struct(st, rule);
                for (var i = 0; i < st.Fields.Count; i++) {
                    var field = st.Fields[i];
                    try {
                        Walk(rule, field.Type, b, at + offsets[i], covered, defaults);
                    } catch (Refusal r) when (r.Code == "LAY10") {
                        throw new Refusal(r.Code, $"field '{field.Name}': {r.Text}") { Path = r.Path is null ? field.Key : $"{field.Key}/{r.Path}", At = r.At };
                    }
                }
                break;
            }
            case PoolType p: {
                var (words, gens, slots, stride, _) = Measure.Pool(p, rule);
                Cover(covered, at, 8 * words);
                Cover(covered, at + gens, 4 * p.Capacity);
                for (var i = 0; i < p.Capacity; i++) {
                    var word = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8 * (i / 64))..]);
                    var slot = at + slots + i * stride;
                    if ((word >> (i % 64) & 1) != 0) {
                        var generation = at + gens + 4 * i;
                        if (BinaryPrimitives.ReadUInt32LittleEndian(b[generation..]) == 0) Fail(generation, $"occupied pool slot {i} has generation zero");
                        Walk(rule, p.Element, b, slot, covered, defaults);
                    } else if (b.Slice(slot, stride).IndexOfAnyExcept((byte)0) >= 0) {
                        Fail(slot, $"free pool slot {i} is not zeroed");
                    }
                    // Leave live slot padding uncovered for the final zero check.
                }
                for (var bit = p.Capacity; bit < 64 * words; bit++) {
                    var word = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8 * (bit / 64))..]);
                    if ((word >> (bit % 64) & 1) != 0) {
                        Fail(at + 8 * (bit / 64), $"pool occupancy bit {bit} is set past the capacity {p.Capacity}");
                    }
                }
                break;
            }
            case EnumType e:
                Cover(covered, at, e.Whole.Size);
                // What a present name holds is one of its values, and what it does not use of the room stays uncovered, so zero.
                if (e.Holds) {
                    var present = b[at];
                    if (e.Values.FirstOrDefault(v => v.Number == present) is not { } name) {
                        Fail(at, $"{present} is no name of {e}");
                    } else if (name.Of is { } of) {
                        Walk(rule, of, b, at + Measure.Named(e, rule).Room, covered, defaults);
                    }
                    break;
                }
                // Any bits are a set. An enum has only the names that it has, and an older one those that it had retired.
                if (!e.Set) {
                    var number = new System.Numerics.BigInteger(b.Slice(at, e.Whole.Size), !Int.Signed(e.Whole));
                    if (!e.Values.Concat(e.Retired).Any(v => v.Number == (Int128)number)) Fail(at, $"{number} is no name of {e}");
                }
                break;
            case HandleType:
                Cover(covered, at, 8);
                break;
            case StreamType: {
                var state = BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
                var inc = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8)..]);
                if (defaults ? state != 0 || inc != 0 : (inc & 1) == 0) {
                    Fail(at + 8, defaults ? "a stream default must be zero" : "a stream's inc is even");
                }
                Cover(covered, at, 16);
                break;
            }
        }
    }

    static void Cover(bool[] covered, int at, int n) => covered.AsSpan(at, n).Fill(true);

    static void Value(Kind k, Bounds? limits, ReadOnlySpan<byte> b, int at) {
        if (limits is { } range) {
            var value = new System.Numerics.BigInteger(b.Slice(at, k.Size), !Int.Signed(k));
            if (value < range.Low || value > range.High) Fail(at, $"outside {k.Name}{range.Text(k)}");
        }
        switch (k) {
            case Kind.Bool when b[at] > 1:
                Fail(at, $"a bool holds {b[at]}");
                break;
            case Kind.Fixed64 when BinaryPrimitives.ReadInt64LittleEndian(b[at..]) == long.MinValue:
                Fail(at, "a fixed64 holds MIN, which is not a value");
                break;
            case Kind.Fixed32 when BinaryPrimitives.ReadInt32LittleEndian(b[at..]) == int.MinValue:
                Fail(at, "a fixed32 holds MIN, which is not a value");
                break;
            case Kind.Snorm16 when BinaryPrimitives.ReadInt16LittleEndian(b[at..]) == short.MinValue:
                Fail(at, "a snorm16 holds -32768, which is not a value");
                break;
        }
    }
}

/// <summary>A present slot (spec/layout.md §10): the 64-byte header, then the previous and current halves.</summary>
public sealed record PresentSlot(ulong Publication, ulong Tick, Digest Schema, uint Pins, uint Flags, byte[] Previous, byte[] Current) {
    public const uint PreviousValid = 1;
    public static int Size(int presentSize) => 64 + (presentSize + 7) / 8 * 8 + presentSize;

    /// <summary>A slot's stride in the present region: its size rounded up to 64.</summary>
    public static int Stride(int presentSize) => (Size(presentSize) + 63) / 64 * 64;

    /// <summary>The present region: the u64 'latest' word padded to 64, then three slots (spec/layout.md §10).</summary>
    public static int Region(int presentSize) => 64 + 3 * Stride(presentSize);

    public byte[] Encode() {
        if (Previous.Length != Current.Length) {
            throw new ArgumentException("both halves have the present block's size");
        }
        var w = new ByteWriter().U64(Publication).U64(Tick).D(Schema).U32(Pins).U32(Flags).U64(0).Bytes(Previous);
        w.AlignTo(8);
        return w.Bytes(Current).ToArray();
    }

    public static PresentSlot Decode(ReadOnlySpan<byte> bytes, int presentSize) {
        Require.That(bytes.Length == Size(presentSize), "LAY10", $"restored bytes break the layout at offset 0: a present slot of a {presentSize}-byte block is {Size(presentSize)} bytes, not {bytes.Length}; the snapshot is corrupt or from another layout, so fetch it again by hash");
        var r = new ByteReader(bytes, "LAY01", "present slot");
        var slot = new PresentSlot(r.U64("publication"), r.U64("tick"), r.D("schema"), r.U32("pins"), r.U32("flags"), [], []);
        Require.That(slot.Flags <= PreviousValid, "LAY10", $"restored bytes break the layout at offset 52: flags {slot.Flags} set bits other than 0; the snapshot is corrupt or from another layout, so fetch it again by hash");
        r.Zeros(8, "the slot header's reserved word", "LAY10");
        var previous = r.Bytes(presentSize, "previous half").ToArray();
        r.AlignTo(8, "padding between the halves", "LAY10");
        return slot with { Previous = previous, Current = r.Bytes(presentSize, "current half").ToArray() };
    }

    /// <summary>The shared word: (publication &lt;&lt; 2) | slot.</summary>
    public static ulong Latest(ulong publication, int slot) => (publication << 2) | (uint)slot;
}
