using Puck.Abstractions.Memory;

namespace Puck.SignedDistance.Baking;

internal static partial class SdfDualContouring {
    // Every piece belongs to one block. Even a piece with every edge of every fine cell
    // crossed can contribute at most twelve planes per cell, shared among its patches.
    // Each partition can briefly hold its previous scratch while growing the next one.
    internal static long PieceScratchBytes(SdfLatticeAxes block) => checked(
        2L * ((PieceChunk + LeastPieceRun - 1) / LeastPieceRun) * block.Product *
        CellEdges.Length * (PlaneStride + 4) * sizeof(double));

    // Every incident cell reads the same edge from its low endpoint and takes the
    // same world normal and point. Keep one copy per indexed crossing. The references
    // retain patch order and multiplicity, including when a crease splits a piece.
    private sealed class CrossingPlanes {
        private readonly OwnedBuffer<int> m_offsets;
        private readonly OwnedBuffer<int> m_references;
        private readonly OwnedBuffer<double> m_planes;

        public CrossingPlanes(RentedScope scope, int crossings, int uses) {
            m_offsets = scope.Buffer<int>(uses == 0 ? 0 : crossings, clear: true);
            m_references = scope.RentList<int>(uses);
            m_planes = scope.RentList<double>(checked(PlaneStride * Math.Min(crossings, uses)));
        }

        public int Length => m_references.Length;
        public ReadOnlySpan<double> this[int index] => m_planes.AsSpan(m_references[index], PlaneStride);

        public void Add(int crossing, ReadOnlySpan<double> plane) {
            var offset = crossing < 0 ? -1 : m_offsets[crossing] - 1;
            if (offset < 0) {
                offset = m_planes.Length;
                m_planes.AddRange(plane);
                if (crossing >= 0) { m_offsets[crossing] = offset + 1; }
            }
            m_references.Add(offset);
        }

        public void EndPlacement() => m_offsets.Free();
    }
}
