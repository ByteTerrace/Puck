using System.Buffers.Binary;

namespace Puck.Formats;

/// <summary>The state hash over 4 KiB blocks (spec/layout.md §9).</summary>
public static class StateHash {
    public const int BlockSize = 4096;

    public static Digest BlockHash(ReadOnlySpan<byte> block) => Digest.Of(block);

    /// <summary>state_t over the whole arena; its size must be a multiple of 4096.</summary>
    public static Digest Compute(Digest world, ulong tick, Digest simPlan, ReadOnlySpan<byte> arena) {
        if (arena.Length % BlockSize != 0 || arena.Length == 0) {
            throw new ArgumentException($"an arena of {arena.Length} bytes is not a positive multiple of {BlockSize}");
        }
        var n = arena.Length / BlockSize;
        var blocks = new Digest[n];
        for (var i = 0; i < n; i++) {
            blocks[i] = BlockHash(arena.Slice(i * BlockSize, BlockSize));
        }
        return FromBlocks(world, tick, simPlan, blocks);
    }

    public static Digest FromBlocks(Digest world, ulong tick, Digest simPlan, IReadOnlyList<Digest> blocks) {
        var w = new ByteWriter().D(world).U64(tick).D(simPlan).U32(blocks.Count);
        foreach (var b in blocks) {
            w.D(b);
        }
        return Hash.Tagged("puck.state.v1", w.ToArray());
    }
}

/// <summary>The restore checks of spec/layout.md §8: bytes from a snapshot or a peer, checked against a descriptor.</summary>
public static class Restore {
    public static void Check(LayoutDescriptor d, ReadOnlySpan<byte> block) {
        if (block.Length != d.Size) {
            Fail(0, $"the block is {block.Length} bytes, its layout {d.Size}");
        }
        var covered = new bool[block.Length];
        Walk(d.Rule, d.Root, block, 0, covered, d);
        for (var i = 0; i < block.Length; i++) {
            if (!covered[i] && block[i] != 0) {
                Fail(i, "a padding byte is not zero");
            }
        }
    }

    static void Fail(int at, string reason) =>
        throw new Refusal("LAY10", $"restored bytes break the layout at offset {at}: {reason}; the snapshot is corrupt or from another layout, so fetch it again by hash");

    static void Walk(LayoutRule rule, LType t, ReadOnlySpan<byte> b, int at, bool[] covered, LayoutDescriptor d) {
        switch (t) {
            case ScalarType s:
                Scalar(s.Kind, b, at);
                Cover(covered, at, Measure.ScalarSize(s.Kind));
                break;
            case VecType v:
                for (var i = 0; i < v.Count; i++) {
                    var size = Measure.ScalarSize(v.Element);
                    Scalar(v.Element, b, at + i * size);
                    Cover(covered, at + i * size, size);
                }
                break;
            case ArrayType a: {
                var (s, al) = Measure.Of(a.Element, rule);
                var stride = Measure.Round(s, al);
                for (var i = 0; i < a.Count; i++) {
                    Walk(rule, a.Element, b, at + i * stride, covered, d);
                }
                break;
            }
            case StructType st: {
                var (_, _, offsets) = Measure.Struct(st, rule);
                for (var i = 0; i < st.Fields.Count; i++) {
                    Walk(rule, st.Fields[i].Type, b, at + offsets[i], covered, d);
                }
                break;
            }
            case PoolType p: {
                var (words, gens, slots, stride, _) = Measure.Pool(p, rule);
                Cover(covered, at, 8 * words);
                Cover(covered, at + gens, 4 * p.Capacity);
                for (var i = 0; i < p.Capacity; i++) {
                    var word = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8 * (i / 64))..]);
                    var live = (word >> (i % 64) & 1) != 0;
                    var slot = at + slots + i * stride;
                    if (live) {
                        Walk(rule, p.Element, b, slot, covered, d);
                    } else if (b.Slice(slot, stride).IndexOfAnyExcept((byte)0) >= 0) {
                        Fail(slot, $"free pool slot {i} is not zeroed");
                    }
                    // A live value marks only its fields. Leave its internal and trailing
                    // padding uncovered for the final zero check. Free slots are all zero.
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
                Cover(covered, at, Measure.ScalarSize(e.Whole));  // any number: one without a name is a value too
                break;
            case HandleType:
                Cover(covered, at, 8);
                break;
            case StreamType: {
                var state = BinaryPrimitives.ReadUInt64LittleEndian(b[at..]);
                var inc = BinaryPrimitives.ReadUInt64LittleEndian(b[(at + 8)..]);
                if ((inc & 1) == 0 && (state != 0 || inc != 0)) {
                    Fail(at + 8, "a stream's inc is even");
                }
                Cover(covered, at, 16);
                break;
            }
        }
    }

    static void Cover(bool[] covered, int at, int n) => covered.AsSpan(at, n).Fill(true);

    static void Scalar(Scalar s, ReadOnlySpan<byte> b, int at) {
        switch (s) {
            case Formats.Scalar.Bool when b[at] > 1:
                Fail(at, $"a bool holds {b[at]}");
                break;
            case Formats.Scalar.Fixed when BinaryPrimitives.ReadInt64LittleEndian(b[at..]) == long.MinValue:
                Fail(at, "a fixed holds MIN, which is not a value");
                break;
            case Formats.Scalar.Fixed32 when BinaryPrimitives.ReadInt32LittleEndian(b[at..]) == int.MinValue:
                Fail(at, "a fixed32 holds MIN, which is not a value");
                break;
            case Formats.Scalar.Snorm16 when BinaryPrimitives.ReadInt16LittleEndian(b[at..]) == short.MinValue:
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
