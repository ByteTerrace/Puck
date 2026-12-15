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
    public void AReversedFaceCanTurnWithoutOvershootingItsThinNeighbour() {
        CheckFan([
            new(-0.08635642f, 1.2184403f, -0.32713377f), new(-0.13951823f, 1.2646844f, -0.37909785f),
            new(-0.07883345f, 1.2580214f, -0.33617812f), new(-0.14801328f, 1.2031718f, -0.31818083f),
            new(-0.14889209f, 1.1968085f, -0.3118793f), new(-0.1474045f, 1.2073116f, -0.31314793f),
            new(-0.13937306f, 1.2640281f, -0.3200001f), new(-0.14533626f, 1.213287f, -0.2980315f),
            new(-0.14941657f, 1.1785692f, -0.2830007f), new(-0.074881144f, 1.2649198f, -0.3200001f),
        ], [
            0, 1, 2, 1, 0, 3, 0, 4, 3, 4, 5, 3, 5, 6, 1, 5, 1, 3,
            6, 5, 7, 5, 4, 8, 5, 8, 7, 1, 6, 9, 1, 9, 2,
        ], reversed: 5);
    }

    [Fact]
    public void ATangentTurnCanFollowTheSurfaceWithoutLeavingItsIncidentFan() {
        CheckFan([
            new(-0.053585585f, 1.2432721f, -0.3200106f), new(-0.09514609f, 1.2874128f, -0.3737885f),
            new(-0.059937842f, 1.2949703f, -0.35273695f), new(-0.081822656f, 1.335421f, -0.38837126f),
            new(-0.13850206f, 1.3297452f, -0.3200001f), new(0.0051944596f, 1.3331548f, -0.3200023f),
            new(-0.03437311f, 1.2818092f, -0.3200001f), new(-0.07883345f, 1.2580214f, -0.33617812f),
            new(-0.08201348f, 1.3942237f, -0.31999975f), new(-0.13850206f, 1.3902284f, -0.3200001f),
            new(-0.078018636f, 1.4507118f, -0.3200001f), new(-0.13850206f, 1.4507118f, -0.3200001f),
            new(0.012706108f, 1.4627768f, -0.3200001f), new(0.0094382735f, 1.442741f, -0.3226555f),
            new(0.0010872281f, 1.3915399f, -0.32944193f), new(-0.08214577f, 1.3256304f, -0.32475045f),
            new(-0.074881144f, 1.2649198f, -0.3200001f), new(-0.040185668f, 1.2911338f, -0.29984248f),
            new(-0.023976836f, 1.3225948f, -0.3029517f), new(-0.05539901f, 1.2677194f, -0.30858582f),
            new(0.007746602f, 1.3901706f, -0.3198339f), new(0.0034610324f, 1.3897015f, -0.31389192f),
            new(0.0034485448f, 1.383271f, -0.31433743f),
        ], [
            0, 1, 2, 2, 1, 3, 0, 2, 4, 5, 2, 3, 2, 5, 6, 6, 7, 2,
            4, 2, 8, 4, 8, 9, 8, 10, 11, 8, 11, 9, 12, 8, 13, 8, 14, 13,
            12, 10, 8, 15, 2, 7, 15, 7, 16, 15, 17, 18, 17, 15, 19, 15, 16, 19,
            15, 8, 2, 20, 14, 8, 20, 8, 21, 15, 18, 22, 21, 8, 22, 8, 15, 22,
        ], reversed: 18);
    }

    // Complete welded neighbourhoods at two pinches between the same box and sphere.
    // Other faces can block a trial even when the trial turns the target face outward.
    private static void CheckFan(Vector3[] vertices, uint[] triangles, int reversed) {
        const float Cell = 0.060483277f;
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        using var field = new SdfFieldEvaluator(builder.Translate(new(0, 1.2f, 0)).Box(new(0.32f), 0f, material)
            .ResetPoint().Translate(new(-0.22f, 1.42f, -0.16f)).Sphere(0.28f, material, SdfBlendOp.Xor).Build(),
            SdfFieldReading.Render);
        var sites = Enumerable.Range(0, vertices.Length).ToArray();
        var before = vertices.ToArray();
        var contour = new SdfContour(MemoryMarshal.Cast<Vector3, float>(vertices.AsSpan()).ToArray(),
            new float[3 * vertices.Length], new[] { 0, 1, 2, 2 }, new[] { material });
        for (var i = 0; i < triangles.Length / 3; i++) { Assert.Equal(i != reversed, Outward(i)); }

        using var pass = contour.BeginSettleFans(vertices, triangles, sites, field, Cell, null, null);
        while (!pass.Advance(WorkBudget.Until(1))) { }
        for (var i = 0; i < triangles.Length / 3; i++) { Assert.True(Outward(i), $"face {i}"); }
        for (var i = 0; i < vertices.Length; i++) {
            if (before[i] == vertices[i]) { continue; }
            Assert.True(field.TryDistance(FixedPosition.FromLocal(FixedVector3.FromVector3(vertices[i])), out var value, out _));
            Assert.True(Math.Abs((double)value) <= 0.15 * Cell);
        }

        bool Outward(int face) {
            var a = vertices[triangles[3 * face]];
            var b = vertices[triangles[3 * face + 1]];
            var c = vertices[triangles[3 * face + 2]];
            var point = FixedPosition.FromLocal(FixedVector3.FromVector3((a + b + c) / 3f));
            Assert.True(field.TryGradient(point, out var slope, FixedQ4816.FromDouble(0.001)));
            return Vector3.Dot(Vector3.Cross(b - a, c - a), slope.ToVector3()) > 0f;
        }
    }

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
