using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed class SdfMeshShellLawTests {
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
