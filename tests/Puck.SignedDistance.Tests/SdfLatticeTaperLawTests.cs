using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeTaperLawTests {
    [Theory]
    [InlineData(1.75f, false, true)]
    [InlineData(1.60f, true, true)]
    [InlineData(1.05f, false, false)]
    public void AnApproachBesideAThickCellRequiresAnInteriorWitness(float top, bool masked, bool crosses) {
        // The wedge against a horizontal cut is several rows thick on the
        // left. At x=4 the nearest corners are both outside, even when the
        // wedge extends past that line.
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new(Vector3.One));
        _ = builder.Translate(new(0f, 1.25f, 0f)).Plane(-Vector3.UnitY, 0f, material)
            .ResetPoint().Translate(new(4f, top, 0f)).Plane(new(1.5f, 1f, 0f), 0f, material, SdfBlendOp.Intersection);
        // A separate surface can flatten the outer slope without touching this line.
        if (masked) { _ = builder.ResetPoint().Translate(new(4.32f, 2.50f, 2f)).Sphere(0.30f, material); }
        using var field = new SdfFieldEvaluator(builder.Build(), SdfFieldReading.Render);
        const int Width = 7, Height = 6, Depth = 5;
        var values = new float[Width * Height * Depth];
        for (var i = 0; i < values.Length; i++) {
            var p = new Vector3(i % Width, i / Width % Height, i / (Width * Height));
            Assert.True(field.TryDistance(FixedPosition.FromLocal(FixedVector3.FromVector3(p)), out var value, out _));
            values[i] = (float)(double)value;
        }
        using var grid = new SdfSampledLattice(Vector3.Zero, Vector3.One, Width, Height, Depth, values, new int[values.Length]) {
            ContactField = field,
        };
        var points = grid.Refine(4);
        Assert.Equal(crosses, points.Span.Contains(new Vector4(4f, 1.5f, 2f, 1f)));
    }
}
