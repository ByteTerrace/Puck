using Puck.Abstractions.Memory;
using System.Numerics;

namespace Puck.SignedDistance.Baking;

public sealed partial class SdfSampledLattice {
    /// <summary>Gets or sets the geometry queue for stepped work. Set it before a run, answer each pending
    /// packet before resuming, and leave it unset for synchronous CPU extraction.</summary>
    public SdfGeometryPackets? Geometry { get; set; }

    /// <summary>Gets the host bytes for crossing candidates and their keys after planning. The queue prices
    /// its own input and output separately. Only one batch lives at a time.</summary>
    public long CrossingWorkspaceBytes => (long)CrossingCapacity * (sizeof(long) + sizeof(uint));

    private void RequireSynchronousGeometry(string operation) {
        if (Geometry is not null) {
            throw new InvalidOperationException($"A geometry queue requires stepped extraction. Use {operation} and answer pending packets.");
        }
    }

    // A short tail is cheaper to resolve here than to send through a device round trip.
    private const int LeastCrossingRows = 256;
    private const uint AnsweredCell = 0x80000000u;

    private int CrossingCapacity {
        get {
            if (Geometry is null) { return 0; }
            var split = SdfLatticeAxes.MaxOf(m_planFactors, m_factors);
            // Bound by the entire refined volume, reserving enough to pack a complete X row.
            var plane = (long)split.X * split.Y;
            if (plane > SdfGeometryPackets.MaxRows) { return 0; }
            var cells = Math.Min(m_band.CellCapacity, (m_samplesX - 1) * (m_samplesY - 1) * (m_samplesZ - 1));
            var bound = Math.Min(SdfGeometryPackets.MaxRows, cells * plane) * split.Z;
            return bound < LeastCrossingRows ? 0 : (int)Math.Min(SdfGeometryPackets.MaxRows, bound);
        }
    }

    // The two faces use bits 0, 2, 4 and 6 of each byte. Keep the float4 transport's words normal and finite.
    private static uint CrossingInput(int left, int right, int high) => 0x3f800000u | (uint)(left | (right << 8) | (high << 16));

    /// <summary>Computes a crossing packet's answer on the CPU, for replay and small batches.
    /// Inside a coarse cell an edge belongs to the cell on its high side along both transverse axes.
    /// The last cell also retains the outer face, where neighbouring cells can have different spacing.</summary>
    /// <param name="input">Two X face sign bytes in the low 16 bits and the outer X, Y, Z flags in bits 16 to 18.</param>
    /// <returns>Bit 31 set, the mixed corner mask in the low byte, and the starting corners of the X, Y and Z edges
    /// in the next three bytes. A uniform cell has only bit 31 set.</returns>
    public static uint CrossingsOf(uint input) {
        var mask = (input & 0x55u) | ((input >> 7) & 0xaau);
        if (mask is 0 or 255) { return AnsweredCell; }
        var starts = ((input & 0x10000u) == 0 ? 0x55u : 0xffu)
            & ((input & 0x20000u) == 0 ? 0x33u : 0xffu)
            & ((input & 0x40000u) == 0 ? 0x0fu : 0xffu);
        var x = (mask ^ (mask >> 1)) & 0x55u & starts;
        var y = (mask ^ (mask >> 2)) & 0x33u & starts;
        var z = (mask ^ (mask >> 4)) & 0x0fu & starts;
        return AnsweredCell | mask | (x << 8) | (y << 16) | (z << 24);
    }

    // Only the signs travel. A nonnegative key is a fine corner. The complement of a whole cell's
    // index identifies a coarse cell and recovers its stride. Neither depends on device append order.
    private sealed class CrossingBatch(SdfGeometryPackets queue, OwnedBuffer<long> keys, OwnedBuffer<uint> signs) {
        public int Count { get; private set; }
        public int Available => keys.Length - Count;

        public void Append(long key, uint input) {
            keys[Count] = key;
            signs[Count++] = input;
        }

        public IEnumerable<bool> Flush(SdfSampledLattice lattice) {
            if (Count >= LeastCrossingRows) {
                using var packet = queue.Begin(SdfGeometryKind.Crossings, Count);
                signs.GetSpan()[..Count].CopyTo(packet.Input.Span);
                packet.Submit();
                yield return false;
                for (var first = 0; first < Count; first += CrossingWorkPerStep) {
                    var stop = Math.Min(first + CrossingWorkPerStep, Count);
                    Accept(lattice, packet.Output.Span, keys.GetSpan(), first, stop);
                    if (stop - first == CrossingWorkPerStep) { yield return false; }
                }
            } else {
                for (var i = 0; i < Count; i++) {
                    var answer = CrossingsOf(signs[i]);
                    if (answer != AnsweredCell) { lattice.AcceptCrossing(keys[i], answer); }
                    if ((i + 1) % CrossingWorkPerStep == 0) { yield return false; }
                }
            }
            Count = 0;
        }

        // A compacted packet contains only mixed cells. A uniform answer would silently
        // erase a crossing, even if none of its edges were owned by this particular cell.
        private static void Accept(SdfSampledLattice lattice, ReadOnlySpan<uint> output, ReadOnlySpan<long> keys, int first, int stop) {
            for (var i = first; i < stop; i++) {
                var answer = output[i];
                if ((answer & 0xf0ccaa00u) != AnsweredCell || (answer & 255u) is 0 or 255) {
                    throw new InvalidOperationException($"Invalid crossing answer 0x{answer:x8} at row {i}.");
                }
                lattice.AcceptCrossing(keys[i], answer);
            }
        }
    }

    private void AcceptCrossing(long key, uint answer) {
        if (key >= 0) {
            AddFineCrossing(key, answer);
            return;
        }
        var cell = (int)~key;
        var row = cell / (m_samplesX - 1);
        var x = cell - (m_samplesX - 1) * row;
        var y = row % (m_samplesY - 1);
        var z = row / (m_samplesY - 1);
        AddCoarseCrossing(cell, FineKey(x * m_factors.X, y * m_factors.Y, z * m_factors.Z), answer);
    }

    private void AddFineCrossing(long origin, uint answer) {
        m_crossedFineCells.Add(new SdfCrossedCell(origin, (byte)(answer & 255u)));
        AddCrossings(origin, SdfLatticeAxes.One, answer);
    }

    private void AddCoarseCrossing(int cell, long origin, uint answer) {
        m_crossedCoarseCells.Add((cell, (byte)(answer & 255u)));
        AddCrossings(origin, m_factors, answer);
    }

    // The shader selects the starts. Expand only those bits to full-width keys, retaining crossed
    // cells even when all their crossed edges are owned by neighbours.
    private void AddCrossings(long origin, SdfLatticeAxes stride, uint answer) {
        var dy = (long)m_fineRowLength * stride.Y;
        var dz = (long)m_fineRowLength * m_fineColumnLength * stride.Z;
        var edges = (answer & ~AnsweredCell) >> 8;
        for (var axis = 0; edges != 0; axis++, edges >>= 8) {
            for (var changes = edges & 255u; changes != 0; changes &= changes - 1) {
                var corner = BitOperations.TrailingZeroCount(changes);
                var start = origin + ((corner & 1) != 0 ? stride.X : 0) + ((corner & 2) != 0 ? dy : 0) + ((corner & 4) != 0 ? dz : 0);
                m_crossingKeys.Add(CrossingKey(start, axis, stride[axis]));
            }
        }
    }
}
