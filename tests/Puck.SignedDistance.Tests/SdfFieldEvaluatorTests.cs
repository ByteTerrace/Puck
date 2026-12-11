using static Puck.Testing.FixedTestValues;
using System.Numerics;

using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfFieldEvaluatorTests {
    private static SdfFieldEvaluator BuildRoundedRectangleEvaluator() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.RoundedRectangle(
            halfWidth: 1f,
            halfHeight: 0.5f,
            cornerRadius: 0.1f,
            lift: SdfLift.Extrude,
            liftAmount: 0.25f,
            material: material
        );

        return new SdfFieldEvaluator(program: builder.Build());
    }

    [Fact]
    public void RoundedRectangleSupportsTheRevolveLift() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.RoundedRectangle(
            halfWidth: 1f,
            halfHeight: 0.5f,
            cornerRadius: 0.1f,
            lift: SdfLift.Revolve,
            liftAmount: 2f,
            material: material
        );

        var evaluator = new SdfFieldEvaluator(program: builder.Build());
        var found = evaluator.TryDistance(
            position: Position(
                x: 3.0,
                y: 0.0,
                z: 0.0
            ),
            distance: out var distance,
            material: out _
        );

        Assert.True(condition: found);
        Assert.Equal(
            expected: FixedQ4816.Zero,
            actual: distance
        );
    }
    [InlineData(0.0, 0.0, 0.0, -0.25)]
    [InlineData(2.0, 0.0, 0.0, 1.0)]
    [Theory]
    public void RoundedRectangleUsesTheShaderExactDistanceBody(double x, double y, double z, double expectedDistance) {
        var evaluator = BuildRoundedRectangleEvaluator();

        var found = evaluator.TryDistance(
            position: Position(
                x: x,
                y: y,
                z: z
            ),
            distance: out var distance,
            material: out _
        );

        Assert.True(condition: found);
        Assert.Equal(
            expected: FixedQ4816.FromDouble(value: expectedDistance),
            actual: distance
        );
    }
}
