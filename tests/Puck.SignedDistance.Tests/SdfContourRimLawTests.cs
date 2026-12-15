using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfContourRimLawTests {
    [Fact]
    public void DistinctCornerTrialsAtOneFixedPointShareTheFieldReadButKeepTheirOwnAreas() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Sphere(1f, material).Build(), SdfFieldReading.Render);

        // This cut sliver on the sphere's +X wall can turn by a fraction of a micron.
        // Its corners and every trial centre round to (1,0,0) in the fixed field.
        Vector3[] vertices = [
            new(1, -2e-6f, -2e-6f), new(1, -2e-6f, 2e-6f), new(1, 2e-6f, 0), new(1, -1.8e-6f, 0),
        ];
        var contour = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan(0, 3)).ToArray(),
            new float[9], new[] { 0, 1, 2, 2 }, new[] { material });
        float Facing() => Vector3.Cross(vertices[1] - vertices[0], vertices[3] - vertices[0]).X;
        Assert.True(Facing() < 0f);

        var queries = SdfQueryWork.ProcessWork.ThreadShard;
        var points = SdfFieldEvaluator.PointWork.ThreadShard;
        var slopes = queries.Read(SdfQueryWork.GradientWalks);
        var distances = points.Read(SdfFieldEvaluator.PointEvaluations);
        using var pass = contour.BeginSettleCut(vertices, new uint[] { 0, 1, 3 }, new[] { 0, 1, 2, 3 }, field, 1e-6f, null, null);
        while (!pass.Advance(WorkBudget.Until(1))) { }

        Assert.True(Facing() > 0f);
        // At most the initial check, the recheck before correction, and one gradient for all trials.
        Assert.InRange(queries.Read(SdfQueryWork.GradientWalks) - slopes, 1L, 3L);
        Assert.Equal(1L, points.Read(SdfFieldEvaluator.PointEvaluations) - distances);
    }

    [Fact]
    public void ACreaseCanTurnWithoutLeavingTheAdjacentCurvedWall() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Box(new(0.32f), 0f, material)
            .ResetPoint().Translate(new(-0.22f, 0.22f, -0.16f)).Sphere(0.28f, material, SdfBlendOp.Xor).Build(),
            SdfFieldReading.Render);
        // The middle face spans the pinch between box and sphere. Its shortest
        // turn leaves the curved wall or reverses the neighbour on that wall.
        Vector3[] vertices = [
            new(-0.084f, 0.128f, -0.323f), new(-0.082f, 0.194f, -0.32f), new(-0.06f, 0.095f, -0.353f),
            new(-0.078f, 0.056f, -0.337f), new(-0.139f, 0.13f, -0.32f),
        ];
        uint[] triangles = [0, 2, 3, 0, 1, 2, 4, 2, 1];
        int[] sites = [0, 1, 2, 3, 4];
        var contour = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan()).ToArray(),
            new float[3 * vertices.Length], new[] { 0, 1, 2, 2 }, new[] { material });
        Assert.True(Outward(0));
        Assert.False(Outward(1));
        Assert.True(Outward(2));

        using var pass = contour.BeginSettleFans(vertices, triangles, sites, field, 0.06f, null, null, null);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        Assert.True(Outward(0));
        Assert.True(Outward(1));
        Assert.True(Outward(2));

        bool Outward(int face) {
            var a = vertices[triangles[3 * face]];
            var b = vertices[triangles[3 * face + 1]];
            var c = vertices[triangles[3 * face + 2]];
            var point = FixedPosition.FromLocal(FixedVector3.FromVector3((a + b + c) / 3f));
            Assert.True(field.TryGradient(point, out var slope, FixedQ4816.FromDouble(0.001)));
            return Vector3.Dot(Vector3.Cross(b - a, c - a), slope.ToVector3()) > 0f;
        }
    }
}
