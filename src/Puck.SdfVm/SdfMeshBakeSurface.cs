using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Maths;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

// Report-only attribution from the rigid operands of an instance. At a cut's edge, the nearest surface identifies
// the face. A concentric shell supplies a chart for its outer and inner surfaces. General CSG has no such attribution.
internal sealed class SdfMeshBakeSurface {
    private (Vector3 Center, float Radius) m_outer;
    private (Vector3 Center, float Radius) m_inner;

    public List<(Vector3 Center, Vector3 Half, Quaternion Inverse)> Cuts { get; } = [];
    private bool Shell => (m_inner.Radius > 0f) && (m_outer.Radius > m_inner.Radius) && (m_inner.Center == m_outer.Center);
    public bool HasClasses => Shell || (Cuts.Count > 0);

    public int ChartAxis(Vector3 middle) {
        if (!Shell) { return 1; }
        var up = Vector3.Abs(middle - m_outer.Center);
        return (up.Y >= up.X) && (up.Y >= up.Z) ? 1 : (up.X >= up.Z) ? 0 : 2;
    }

    public void AddSphere(Vector3 center, float radius, bool subtracts) {
        ref var sphere = ref (subtracts ? ref m_inner : ref m_outer);
        if (radius > sphere.Radius) { sphere = (center, radius); }
    }

    private int ClassOf(Vector3 point, float reach) {
        var radial = Shell ? (point - m_outer.Center).Length() : 0f;
        var hollow = Shell && (radial < (m_inner.Radius + (0.5f * (m_outer.Radius - m_inner.Radius))));
        var nearest = (Shell ? MathF.Abs(radial - (hollow ? m_inner.Radius : m_outer.Radius)) : float.PositiveInfinity);

        foreach (var (center, half, inverse) in Cuts) {
            var local = point - center;
            if (inverse != Quaternion.Identity) { local = Vector3.Transform(local, inverse); }
            var face = MathF.Abs(VectorFunctions.MaxComponent(Vector3.Abs(local) - half));
            if ((face <= reach) && (face <= nearest)) { return 2; }
        }
        return Shell ? (hollow ? 1 : 0) : 3;
    }

    // The report uses each producer's own elements as weights. The timers remain the enclosing stage timers.
    public Counts Crossings(ReadOnlySpan<Vector4> points, float reach) {
        var counts = new Counts();
        foreach (var p in points) {
            counts.Add(ClassOf(new Vector3(p.X, p.Y, p.Z), reach));
        }
        return counts;
    }

    public Counts Quads(SdfContour contour, float reach) {
        var counts = new Counts();
        var p = MemoryMarshal.Cast<float, Vector3>(contour.Positions.Span);
        var indices = contour.Quads.Span;
        for (var at = 0; (at < indices.Length); at += 4) {
            counts.Add(ClassOf(0.25f * (p[indices[at]] + p[indices[at + 1]] + p[indices[at + 2]] + p[indices[at + 3]]), reach));
        }
        return counts;
    }

    public Counts Triangles(SdfMesh mesh, float reach) {
        var counts = new Counts();
        if (mesh.Chunks.Count == 0) { Count(mesh); } else {
            foreach (var piece in mesh.Chunks) { Count(piece); }
        }
        return counts;

        void Count(SdfMesh piece) {
            using var held = piece.Hold();
            var p = held.Positions.Span;
            var indices = held.Indices.Span;
            for (var at = 0; (at < indices.Length); at += 3) {
                counts.Add(ClassOf((p[(int)indices[at]] + p[(int)indices[at + 1]] + p[(int)indices[at + 2]]) / 3f, reach));
            }
        }
    }

    internal struct Counts {
        private int m_ground, m_hollow, m_cuts, m_other;
        public readonly int Total => (m_ground + m_hollow + m_cuts + m_other);

        public void Add(int surface) {
            switch (surface) {
                case 0: m_ground++; break;
                case 1: m_hollow++; break;
                case 2: m_cuts++; break;
                default: m_other++; break;
            }
        }

        public readonly int At(int surface) => surface switch { 0 => m_ground, 1 => m_hollow, 2 => m_cuts, _ => m_other };
    }

}

internal enum SdfBakeBoxSign { Unknown, MixedOrUndecided, Empty, Solid, SolidWithCaps }
