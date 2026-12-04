using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SeamBlendLawTests {
    [InlineData(SdfBlendOp.GrooveUnion)]
    [InlineData(SdfBlendOp.PipeUnion)]
    [InlineData(SdfBlendOp.GrooveSubtraction)]
    [InlineData(SdfBlendOp.PipeSubtraction)]
    [Theory]
    public void FixedFieldMatchesTheRoundTubeFormulaInsideOutsideAndOnTheSeam(SdfBlendOp blend) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new(Vector3.One));

        builder.Plane(
            Vector3.UnitX,
            0f,
            material
        );
        builder.ResetPoint().Plane(
            Vector3.UnitY,
            0f,
            material,
            blend,
            0.25f
        );
        var program = builder.Build();
        var field = new SdfFieldEvaluator(program: program);

        Assert.InRange(
            program.StepScale,
            0.70710f,
            0.70711f
        );
        foreach (var (x, y) in new (double, double)[] { (0, 0), (.25, 0), (-.1, -.1), (.1, .1), (-2, .01), (.01, -2), (3, 4), (-3, -4) }) {
            var point = FixedPosition.FromLocal(local: new(
                X: FixedQ4816.FromDouble(value: x),
                Y: FixedQ4816.FromDouble(value: y),
                Z: FixedQ4816.Zero
            ));

            Assert.True(condition: field.TryDistance(
                distance: out var distance,
                material: out _,
                position: point
            ));
            var tube = (Math.Sqrt(d: ((x * x) + (y * y))) - .25);
            var expected = blend switch {
                SdfBlendOp.GrooveUnion => Math.Max(
                val1: Math.Min(
                    val1: x,
                    val2: y
                ),
                val2: -tube
            ),
                SdfBlendOp.PipeUnion => Math.Min(
                val1: Math.Min(
                    val1: x,
                    val2: y
                ),
                val2: tube
            ),
                SdfBlendOp.GrooveSubtraction => Math.Max(
                val1: Math.Max(
                    val1: x,
                    val2: -y
                ),
                val2: -tube
            ),
                SdfBlendOp.PipeSubtraction => Math.Min(
                val1: Math.Max(
                    val1: x,
                    val2: -y
                ),
                val2: tube
            ),
                _ => throw new ArgumentOutOfRangeException(paramName: nameof(blend))
            };

            Assert.InRange(
                actual: ((double)distance),
                high: (expected + 0.00005),
                low: (expected - 0.00005)
            );
        }
    }
    [Fact]
    public void MorphFieldMatchesLinearInterpolationAndPreservesUnitStepScale() {
        var builder = new SdfProgramBuilder();
        var materialA = builder.AddMaterial(material: new(Vector3.One));
        var materialB = builder.AddMaterial(material: new(Vector3.Zero));

        // Field evaluator has no dynamic transforms, so lane 0 reads as 0.
        // from = -1, to = 1 -> t = (0 - (-1)) / (1 - (-1)) = 0.5.
        builder.Sphere(
            1f,
            materialA
        );
        builder.PushFieldMorph(
            from: -1f,
            laneIndex: 0,
            to: 1f
        );
        builder.Sphere(
            3f,
            materialB
        );
        builder.PopField();

        var program = builder.Build();

        Assert.Equal(
            1f,
            program.StepScale
        );

        var field = new SdfFieldEvaluator(program: program);
        var origin = FixedPosition.FromLocal(local: FixedVector3.Zero);

        Assert.True(condition: field.TryDistance(
            distance: out var distance,
            material: out var material,
            position: origin
        ));

        // Sphere(1) distance at origin is -1, Sphere(3) distance is -3. Lerp with t=0.5 gives -2.
        Assert.InRange(
            actual: ((double)distance),
            high: -1.9999,
            low: -2.0001
        );
        // At t = 0.5, tie-break gives candidate (materialB).
        Assert.Equal(
            actual: material,
            expected: materialB
        );
    }
    // A groove or pipe keeps its own operator at a zero radius (SdfFieldBlends.ZeroRadiusFormOf): its seam still combines
    // its operands' slopes as a round seam does, which a scope's pop scales its field by, so the field graph never
    // hardens it, while a zero-radius smooth blend admits as its hard operator.
    [InlineData(SdfBlendOp.GrooveUnion, SdfBlendOp.GrooveUnion)]
    [InlineData(SdfBlendOp.PipeUnion, SdfBlendOp.PipeUnion)]
    [InlineData(SdfBlendOp.GrooveSubtraction, SdfBlendOp.GrooveSubtraction)]
    [InlineData(SdfBlendOp.PipeSubtraction, SdfBlendOp.PipeSubtraction)]
    [InlineData(SdfBlendOp.SmoothUnion, SdfBlendOp.Union)]
    [Theory]
    public void AZeroRadiusGrooveOrPipeStaysUnhardened(SdfBlendOp blend, SdfBlendOp admitted) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new(Vector3.One));

        builder.Plane(Vector3.UnitX, 0f, material);
        builder.ResetPoint().Plane(Vector3.UnitY, 0f, material, blend, 0f);

        var blends = builder.Build().Instructions.Where(predicate: static instruction => (instruction.Op == SdfOp.ShapeBlend)).Select(selector: static instruction => (SdfBlendOp)instruction.Blend).ToArray();

        Assert.Equal(expected: admitted, actual: SdfFieldBlends.ZeroRadiusFormOf(value: blend));
        Assert.Contains(expected: admitted, collection: blends);
        if (admitted != blend) { Assert.DoesNotContain(expected: blend, collection: blends); }
    }
    [InlineData(SdfBlendOp.GrooveUnion)]
    [InlineData(SdfBlendOp.PipeUnion)]
    [InlineData(SdfBlendOp.GrooveSubtraction)]
    [InlineData(SdfBlendOp.PipeSubtraction)]
    [Theory]
    public void RepeatedSeamsFoldTheUnequalOperandBounds(SdfBlendOp blend) {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new(Vector3.One));

        for (var i = 0; (i < 5); i++) {
            builder.ResetPoint().Sphere(
            1f,
            material,
            blend,
            0.2f
        );
        }
        Assert.InRange(
            builder.Build().StepScale,
            ((1f / MathF.Sqrt(x: 5f)) - 0.000001f),
            ((1f / MathF.Sqrt(x: 5f)) + 0.000001f)
        );
    }
    /// <summary>Every stairs role reads as that role's polarity of the stairs union (Mercury's <c>fOpUnionStairs</c>, with
    /// <c>fOpDifferenceStairs(a, b) = −fOpUnionStairs(−a, b)</c>) at every point, and the interval reader holds the point
    /// reader over every box, in both readings. The operands are two planes, so the subject reads x and the cutter y. The
    /// radii run from ordinary steps to steps under the carrier's grain (a radius that rounds to no raw, and one whose
    /// step r/n does), where the point reader is the hard seam and the contact reading's radius encloses only zero.</summary>
    /// <param name="subtraction">Whether the stairs subtract rather than unite.</param>
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void EveryStairsRoleReadsItsPolarityAndItsBoundsHoldIt(bool subtraction) {
        const double Raw = (1.0 / 65536.0);

        foreach (var (radius, steps) in ((float Radius, int Steps)[])[(1f, 4), (0.4f, 3), (0.25f, 2), (0.0004f, 64), (0.000001f, 2)]) {
            var builder = new SdfProgramBuilder();
            var material = builder.AddMaterial(material: new(Vector3.One));

            _ = builder.Plane(normal: Vector3.UnitX, offset: 0f, material: material)
                .PushFieldStairs(radius: radius, steps: steps, subtraction: subtraction)
                .ResetPoint().Plane(normal: Vector3.UnitY, offset: 0f, material: material)
                .PopField();

            var program = builder.Build();

            Assert.Equal(expected: 1f, actual: program.StepScale);

            // A step the carrier cannot hold reads as the hard seam, at most the radius off the exact stairs; otherwise
            // the step's and the period's roundings drift the phase by about a raw a period.
            var tolerance = ((((double)radius / steps) < Raw) ? (radius + (4.0 * Raw)) : ((2.0 * steps) + 8.0) * Raw);

            foreach (var reading in Enum.GetValues<SdfFieldReading>()) {
                var field = new SdfFieldEvaluator(program: program, reading: reading);

                foreach (var (x, y) in ((double X, double Y)[])[(-10, 10), (0, 0), (0.25, 0), (-0.1, -0.1), (0.1, 0.1), (-2, 0.01), (0.01, -2), (3, 4), (-3, -4), (1, -2), (-0.3, 0.45), (0.6, -0.2)]) {
                    Assert.True(condition: field.TryDistance(distance: out var distance, material: out _, position: At(x: x, y: y)), userMessage: $"{reading} r={radius} n={steps} ({x}, {y})");
                    var expected = (subtraction ? -StairsUnion(a: -x, b: y, radius: radius, steps: steps) : StairsUnion(a: x, b: y, radius: radius, steps: steps));

                    Assert.True(
                        condition: (Math.Abs(value: (((double)distance) - expected)) <= tolerance),
                        userMessage: $"{reading} stairs {(subtraction ? "subtraction" : "union")} r={radius} n={steps} at ({x}, {y}) reads {distance}, where the role's polarity of the union is {expected}"
                    );

                    foreach (var half in (ReadOnlySpan<double>)[0.0, (16.0 * Raw), 0.05, 0.5]) {
                        Assert.True(condition: field.TryDistanceBounds(distance: out var bounds, lower: At(x: (x - half), y: (y - half)), upper: At(x: (x + half), y: (y + half))));

                        foreach (var (dx, dy) in ((double X, double Y)[])[(-1, -1), (1, -1), (-1, 1), (1, 1), (0, 0), (0.3, -0.7), (-0.55, 0.2)]) {
                            Assert.True(condition: field.TryDistance(distance: out var inside, material: out _, position: At(x: (x + (dx * half)), y: (y + (dy * half)))));
                            Assert.True(
                                condition: bounds.Contains(value: inside),
                                userMessage: $"{reading} stairs {(subtraction ? "subtraction" : "union")} r={radius} n={steps}: the point answer {inside} at ({x + (dx * half)}, {y + (dy * half)}) lies outside {bounds}, the bounds of the box of half size {half} about ({x}, {y})"
                            );
                        }
                    }
                }
            }
        }

        static FixedPosition At(double x, double y) => FixedPosition.FromLocal(local: new(X: FixedQ4816.FromDouble(value: x), Y: FixedQ4816.FromDouble(value: y), Z: FixedQ4816.Zero));
        // min(a, b, ½((b − r) + a + |((b − r − a + s) mod 2s) − s|)), s = r/n, the remainder floored.
        static double StairsUnion(double a, double b, double radius, int steps) {
            var s = (radius / steps);
            var u = (b - radius);
            var argument = ((u - a) + s);
            var phase = (argument - ((2.0 * s) * Math.Floor(d: (argument / (2.0 * s)))));

            return Math.Min(val1: Math.Min(val1: a, val2: b), val2: (0.5 * ((u + a) + Math.Abs(value: (phase - s)))));
        }
    }
    [InlineData(0f)]
    [InlineData(-0.25f)]
    [InlineData(float.NaN)]
    [Theory]
    public void StairsRefusesANonPositiveRadiusAtEveryDoor(float radius) {
        foreach (var subtraction in new[] { false, true }) {
            Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new SdfProgramBuilder().PushFieldStairs(
                radius: radius,
                steps: 2,
                subtraction: subtraction
            ));
        }

        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new SdfProgramBuilder().PushField().PopFieldStairsUnion(
            radius: radius,
            steps: 2
        ));
        Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new SdfProgramBuilder().PushField().PopFieldStairsSubtraction(
            radius: radius,
            steps: 2
        ));

        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new(Vector3.One));

        builder.Sphere(
            1f,
            material
        );
        builder.PushFieldStairs(
            radius: 0.5f,
            steps: 2,
            subtraction: true
        );
        builder.Sphere(
            0.5f,
            material
        );
        builder.PopField();

        var packed = builder.Build().Instructions
            .Select(selector: instruction => ((instruction.Op == SdfOp.PopField)
                ? (instruction with { Data1 = instruction.Data1 with { X = radius } })
                : instruction
            ))
            .ToArray();

        Assert.ThrowsAny<ArgumentException>(testCode: () => TestPrograms.Of(
            packed,
            [new SdfMaterial(Albedo: Vector3.One)]
        ));
    }
    [Fact]
    public void StairsSubtractionResolvesItsMaterialByTheSubtractionRule() {
        var builder = new SdfProgramBuilder();
        var subject = builder.AddMaterial(material: new(Vector3.One));
        var carve = builder.AddMaterial(material: new(Vector3.Zero));

        builder.Sphere(
            1f,
            subject
        );
        builder.PushFieldStairs(
            radius: 0.2f,
            steps: 2,
            subtraction: true
        );
        builder.Sphere(
            0.5f,
            carve
        );
        builder.PopField();

        var field = new SdfFieldEvaluator(program: builder.Build());

        // Inside the carve (-b > a) the carved surface shows, so the carve's material wins; near the subject's rim the
        // carve is farther than the subject's own face and the subject keeps its material.
        foreach (var (x, expected) in new (double, int)[] { (0, carve), (0.9, subject) }) {
            Assert.True(condition: field.TryDistance(
                distance: out _,
                material: out var material,
                position: FixedPosition.FromLocal(local: new(
                    X: FixedQ4816.FromDouble(value: x),
                    Y: FixedQ4816.Zero,
                    Z: FixedQ4816.Zero
                ))
            ));
            Assert.Equal(
                actual: material,
                expected: expected
            );
        }
    }
}
