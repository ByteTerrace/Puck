using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfMeshShellLawTests {
    [Fact]
    public void WeldSitesKeepTheFirstVertexForEachPositionIncludingSignedZeroAndNaNs() {
        var positions = new Vector3[2048];
        for (var i = 0; i < positions.Length / 2; i++) {
            positions[i] = new Vector3(i, -0f, float.NaN);
            positions[^(i + 1)] = new Vector3(i, 0f, BitConverter.UInt32BitsToSingle(0x7FC00001));
        }

        var sites = SdfMesh.WeldSites(positions);
        for (var i = 0; i < positions.Length / 2; i++) {
            Assert.Equal(i, sites[i]);
            Assert.Equal(i, sites[^(i + 1)]);
        }
    }

    [Fact]
    public void TwoCreasedSolidsTouchingOnOneEdgeKeepEveryExteriorSideAndBothMaterials() {
        Vector3[] vertices = [-Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY,
            -Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitY];
        uint[] indices = [0, 1, 2, 1, 0, 3, 0, 2, 3, 1, 3, 2, 4, 5, 6, 5, 4, 7, 4, 6, 7, 5, 7, 6];
        Assert.Equal(1, SdfMeshAudit.EdgeCounts(new SdfMesh(vertices, indices)).NonManifold);
        var mesh = Close(vertices, indices, [0, 0, 0, 0, 1, 1, 1, 1]);
        var (open, shared, _) = SdfMeshAudit.EdgeCounts(mesh);
        Assert.Equal(0, open);
        Assert.Equal(0, shared);
        Assert.Equal(10, mesh.TriangleCount);
        using var held = mesh.Hold();
        Assert.Equal(vertices, held.Positions.Span[..vertices.Length].ToArray());
        Assert.All(held.Positions.Span[vertices.Length..].ToArray(), p => Assert.InRange(p.Length(), 0.000001f, 0.0001f));
        foreach (var material in new uint[] { 0, 1 }) {
            Assert.True(held.TriangleMaterials.ToArray().Count(m => m == material) >= 4);
        }
    }

    [Fact]
    public void ACreaseLessThanAStorageStepFromItsNeighbourStaysSeparateWhenCoded() {
        var offset = Vector3.UnitX * 0.0000001f;
        Vector3[] vertices = [-Vector3.UnitZ, Vector3.UnitZ, -Vector3.UnitX, -Vector3.UnitY,
            -Vector3.UnitZ + offset, Vector3.UnitZ + offset, Vector3.UnitX, Vector3.UnitY,
            -Vector3.UnitZ + offset, Vector3.UnitZ + offset];
        uint[] indices = [0, 1, 2, 1, 0, 3, 0, 2, 3, 1, 3, 2, 4, 5, 6, 9, 8, 7, 8, 6, 7, 9, 7, 6];
        var raw = new SdfMesh(vertices, indices);
        Assert.Equal(0, SdfMeshAudit.EdgeCounts(raw).NonManifold);
        Assert.Equal(1, SdfMeshAudit.EdgeCounts(Coded(raw)).NonManifold);
        var mesh = Close(vertices, indices, [0, 0, 0, 0, 1, 1, 1, 1]);
        Assert.Equal(8, mesh.TriangleCount);
        var (open, shared, _) = SdfMeshAudit.EdgeCounts(Coded(mesh));
        Assert.Equal(0, open);
        Assert.Equal(0, shared);
        using var held = mesh.Hold();
        Assert.Equal(held.Positions.Span[4], held.Positions.Span[8]);
        Assert.Equal(held.Positions.Span[5], held.Positions.Span[9]);
        Assert.InRange(Vector3.Distance(held.Positions.Span[4], vertices[4]), 0.0000001f, 0.00008f);

        static SdfMesh Coded(SdfMesh source) {
            using var hold = source.Hold();
            var points = hold.Positions.ToArray();
            source.VertexGrid.Conform(points, points);
            return new SdfMesh(points, hold.Indices.ToArray());
        }
    }

    [Fact]
    public void ThreeDistinctSitesOnTheSameCodeSurviveASecondOccupiedStep() {
        var offset = Vector3.UnitX * 0.0000001f;
        Vector3[] vertices = [Vector3.Zero, offset, Vector3.UnitY, Vector3.UnitZ,
            2 * offset, Vector3.UnitX, -Vector3.UnitY, -Vector3.UnitX - Vector3.UnitZ];
        uint[] indices = [0, 1, 2, 1, 0, 3, 0, 2, 3, 1, 3, 2, 4, 5, 6, 5, 4, 7, 4, 6, 7, 5, 7, 6];
        var mesh = Close(vertices, indices, [0, 0, 0, 0, 1, 1, 1, 1]);
        using var held = mesh.Hold();
        var coded = held.Positions.ToArray();
        mesh.VertexGrid.Conform(coded, coded);
        Assert.Equal(8, coded.Distinct().Count());
        Assert.True(coded[0].X < coded[1].X && coded[1].X < coded[4].X);
        Assert.InRange(Vector3.Distance(vertices[4], coded[4]), 0f, 0.00008f);
        var (open, shared, _) = SdfMeshAudit.EdgeCounts(new SdfMesh(coded, indices));
        Assert.Equal(0, open);
        Assert.Equal(0, shared);
    }

    [Fact]
    public void AStraightJunctionSplitsAtItsExistingVertexAndAnOpenPatchStaysOpen() {
        Vector3[] vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, 0.3f * Vector3.UnitX];
        uint[] indices = [0, 1, 2, 1, 4, 3, 4, 0, 3, 0, 2, 3, 1, 3, 2];
        Assert.Equal(3, SdfMeshAudit.EdgeCounts(new SdfMesh(vertices, indices)).Open);
        var mesh = Close(vertices, indices, [1, 2, 2, 1, 2]);
        var (open, shared, _) = SdfMeshAudit.EdgeCounts(mesh);
        Assert.Equal(0, open);
        Assert.Equal(0, shared);
        Assert.Equal(6, mesh.TriangleCount);
        Assert.Equal(vertices.Length, mesh.VertexCount);
        Assert.Equal(3, SdfMeshAudit.EdgeCounts(Close(vertices, [0, 1, 2], [1])).Open);
    }

    // The top has small material islands at quarter centres, clear of every lattice corner.
    // Adjacent islands share edges. Their neighbours must take the same middles, even though
    // no pair of endpoints calls for a material search.
    [Fact]
    public void QuarterCentresCanDivideAFaceWithoutAnyEdgeSearch() {
        var field = new PaintedPlate();
        var half = new Vector3(6, 2, 6);
        var mesh = SdfMeshPathBake.ContourLevel(field, -half, half, cell: 1, offset: 0, preserveFeatures: true,
            localAim: false, coarser: null, mostSamples: 10000, flatten: 0, out _);
        Assert.NotNull(mesh);
        Assert.Equal(1, field.MaterialRounds);
        using var held = mesh.Hold();
        Assert.Contains(1u, held.TriangleMaterials.Span.ToArray());
        var (open, shared, _) = SdfMeshAudit.EdgeCounts(mesh);
        Assert.Equal(0, open);
        Assert.Equal(0, shared);
    }

    private sealed class PaintedPlate : ISdfMeshLevelField {
        private bool m_crossed;
        public int MaterialRounds { get; private set; }
        public float StepScale => 1f;

        public void Values(ReadOnlySpan<Vector3> points, Span<float> values, Span<int> materials, SdfMeshLevelWork work) {
            if (m_crossed) { MaterialRounds++; }
            for (var i = 0; i < points.Length; i++) {
                var point = points[i];
                values[i] = Distance(point, out _);
                materials[i] = point.Y > 1f && Painted(point.X) && Painted(point.Z) ? 1 : 0;
            }

            static bool Painted(float x) => MathF.Abs(x) < 3.5f && MathF.Abs(x - MathF.Floor(x) - 0.25f) < 0.05f;
        }

        public int Gradients(ReadOnlySpan<Vector3> points, float spacing, Span<float> values, Span<Vector3> gradients, SdfMeshLevelWork work) {
            m_crossed = true;
            for (var i = 0; i < points.Length; i++) { values[i] = Distance(points[i], out gradients[i]); }
            return 0;
        }

        private static float Distance(Vector3 point, out Vector3 gradient) {
            var d = Vector3.Abs(point) - new Vector3(5.75f, 1.6f, 5.75f);
            var axis = d.X >= d.Y && d.X >= d.Z ? 0 : d.Y >= d.Z ? 1 : 2;
            gradient = default;
            gradient[axis] = MathF.CopySign(1, point[axis]);
            return d[axis];
        }
    }

    private static SdfMesh Close(Vector3[] vertices, uint[] corners, uint[] surfaces) {
        using var scope = new RentedScope();
        var points = scope.RentList<Vector3>(vertices.Length);
        var sites = scope.RentList<int>(vertices.Length);
        var normals = scope.RentList<Vector3>(vertices.Length);
        var indices = scope.RentList<uint>(corners.Length);
        var materials = scope.RentList<uint>(surfaces.Length);
        foreach (var v in vertices) { points.Add(v); normals.Add(Vector3.UnitY); }
        foreach (var site in SdfMesh.WeldSites(vertices)) { sites.Add(site); }
        foreach (var c in corners) { indices.Add(c); }
        foreach (var m in surfaces) { materials.Add(m); }
        using var close = SdfMeshShell.Begin(points, sites, indices, materials, normals, 16, 16, null, null);
        Assert.True(close.Advance(WorkBudget.Unbounded));
        return new SdfMesh(points.GetSpan().ToArray(), indices.GetSpan().ToArray(), normals.GetSpan().ToArray(), materials.GetSpan().ToArray());
    }
}
