using System.Numerics;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class CurvatureAndJitterContactTests {
    [Fact]
    public void TryMeanCurvatureMatchesAnalyticConvexPlaneAndCavity() {
        var step = FixedQ4816.FromDouble(value: 0.05);

        // Convex sphere of radius 2 -> +1 / 2 = +0.5.
        var sphereBuilder = new SdfProgramBuilder();
        var mat = sphereBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = sphereBuilder.Sphere(radius: 2f, material: mat);
        var sphereEval = new SdfFieldEvaluator(program: sphereBuilder.Build(), reading: SdfFieldReading.Contact);

        Assert.True(condition: sphereEval.TryMeanCurvature(
            point: FixedPosition.FromLocal(local: new FixedVector3(X: FixedQ4816.FromInteger(value: 2L), Y: FixedQ4816.Zero, Z: FixedQ4816.Zero)),
            unitNormal: FixedVector3.UnitX,
            step: step,
            meanCurvature: out var sphereKappa
        ));
        Assert.InRange(actual: ((double)sphereKappa), high: 0.51, low: 0.49);

        // Flat plane -> 0 curvature.
        var planeBuilder = new SdfProgramBuilder();
        var planeMat = planeBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = planeBuilder.Plane(normal: Vector3.UnitY, offset: 0f, material: planeMat);
        var planeEval = new SdfFieldEvaluator(program: planeBuilder.Build(), reading: SdfFieldReading.Contact);

        Assert.True(condition: planeEval.TryMeanCurvature(
            point: FixedPosition.FromLocal(local: new FixedVector3(X: FixedQ4816.One, Y: FixedQ4816.Zero, Z: FixedQ4816.FromInteger(value: -2L))),
            unitNormal: FixedVector3.UnitY,
            step: step,
            meanCurvature: out var planeKappa
        ));
        Assert.InRange(actual: ((double)planeKappa), high: 0.001, low: -0.001);

        // Concave spherical cavity (radius 2 subtracted from big block) -> -1 / 2 = -0.5.
        var cavityBuilder = new SdfProgramBuilder();
        var cavityMat = cavityBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = cavityBuilder
            .Translate(offset: new Vector3(x: 0f, y: -5f, z: 0f))
            .Box(halfExtents: new Vector3(x: 5f, y: 5f, z: 5f), round: 0f, material: cavityMat)
            .ResetPoint()
            .Sphere(radius: 2f, material: cavityMat, blend: SdfBlendOp.Subtraction);
        var cavityEval = new SdfFieldEvaluator(program: cavityBuilder.Build(), reading: SdfFieldReading.Contact);

        Assert.True(condition: cavityEval.TryMeanCurvature(
            point: FixedPosition.FromLocal(local: new FixedVector3(X: FixedQ4816.Zero, Y: FixedQ4816.FromInteger(value: -2L), Z: FixedQ4816.Zero)),
            unitNormal: FixedVector3.UnitY,
            step: step,
            meanCurvature: out var cavityKappa
        ));
        Assert.InRange(actual: ((double)cavityKappa), high: -0.49, low: -0.51);

        // Refusals: zero step or degenerate normal.
        Assert.False(condition: sphereEval.TryMeanCurvature(point: FixedPosition.Zero, unitNormal: FixedVector3.UnitX, step: FixedQ4816.Zero, meanCurvature: out _));
        Assert.False(condition: sphereEval.TryMeanCurvature(point: FixedPosition.Zero, unitNormal: FixedVector3.Zero, step: step, meanCurvature: out _));
    }
    [Fact]
    public void BoundedJitterExpandsToExactHashedRigidFrames() {
        var spacing = new Vector3(x: 8f, y: 100f, z: 8f);
        var origin = new Vector3(x: 0.6f, y: 0f, z: -0.5f);
        var domain = new SdfDomainOp[] {
            new SdfDomainOp.Jitter(
                Spacing: spacing,
                Amount: 1.4f,
                Seed: 31u,
                Tumble: 0.55f,
                MaterialVariants: 0,
                Flavor: SdfNoiseFlavor.Blue,
                Origin: origin,
                Limit: new Vector3(x: 1f, y: 0f, z: 1f)
            ),
        };

        Assert.True(condition: SdfDomainExpansion.TryExpand(domain: domain, frames: out var frames, refusal: out var refusal), userMessage: refusal);
        Assert.Equal(expected: 9, actual: frames.Length);

        var renderBuilder = new SdfProgramBuilder();
        var mat = renderBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = SdfDomainOps.Apply(chain: renderBuilder.ResetPoint(), domain: domain).Box(halfExtents: new Vector3(x: 0.5f, y: 0.4f, z: 0.6f), round: 0.05f, material: mat);
        var renderProgram = renderBuilder.Build();
        var renderEval = new SdfFieldEvaluator(program: renderProgram, reading: SdfFieldReading.Render);
        var shapeIndex = Enumerable.Range(start: 0, count: renderProgram.Instructions.Count).Single(predicate: i => (renderProgram.Instructions[i].Op == SdfOp.ShapeBlend));
        var shapeStepScale = FixedQ4816.FromDouble(value: renderProgram.ShapeStepScaleAt(instructionIndex: shapeIndex));

        Assert.True(condition: (shapeStepScale > FixedQ4816.Zero));

        var expandedBuilder = new SdfProgramBuilder();
        var expMat = expandedBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        foreach (var frame in frames) {
            _ = expandedBuilder
                .ResetPoint()
                .Translate(offset: frame.Position.ToVector3())
                .Rotate(rotation: frame.Rotation.ToQuaternion())
                .Box(halfExtents: new Vector3(x: 0.5f, y: 0.4f, z: 0.6f), round: 0.05f, material: expMat);
        }

        var expandedEval = new SdfFieldEvaluator(program: expandedBuilder.Build(), reading: SdfFieldReading.Contact);

        // Compare inside cells (-1..1) across rotated copy neighborhoods.
        for (var cx = -1; (cx <= 1); cx++) {
            for (var cz = -1; (cz <= 1); cz++) {
                var probe = FixedPosition.FromLocal(local: new FixedVector3(
                    X: FixedQ4816.FromDouble(value: ((origin.X + (cx * spacing.X)) + 0.35)),
                    Y: FixedQ4816.FromDouble(value: (origin.Y + 0.35)),
                    Z: FixedQ4816.FromDouble(value: ((origin.Z + (cz * spacing.Z)) - 0.25))
                ));

                Assert.True(condition: renderEval.TryDistance(distance: out var expectedScaled, material: out _, position: probe));
                Assert.True(condition: expandedEval.TryDistance(distance: out var actual, material: out _, position: probe));

                var expected = (expectedScaled / shapeStepScale);

                Assert.True(condition: (Math.Abs(value: ((double)(actual - expected))) < 0.002), userMessage: $"Cell ({cx},{cz}): actual={actual} expected={expected} (rawRender={expectedScaled}, shapeStepScale={shapeStepScale})");
            }
        }
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void SdfJitterContactFieldMatchesRenderAndCertifiesBounds(bool boundedLargeLimit) {
        var spacing = new Vector3(x: 8f, y: 100f, z: 8f);
        const float Amount = 1.6f;
        const uint Seed = 73u;
        const float Tumble = 0.6f;
        var flavor = SdfNoiseFlavor.Blue;
        var jitterOrigin = new Vector3(x: 0.5f, y: 0f, z: -0.5f);
        var stampOrigin = new FixedVector3(X: FixedQ4816.FromInteger(value: 3L), Y: FixedQ4816.FromInteger(value: 1L), Z: FixedQ4816.FromInteger(value: -2L));
        var stampRotation = FixedQuaternion.FromAxisAngle(axis: FixedVector3.UnitY, angle: FixedQ4816.FromDouble(value: 0.4));
        var stampScale = FixedQ4816.FromDouble(value: 1.5);
        var limit = (boundedLargeLimit ? ((int X, int Y, int Z)?)(8, 0, 8) : null);

        var renderBuilder = new SdfProgramBuilder();
        var mat = renderBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = renderBuilder
            .ResetPoint()
            .Translate(offset: stampOrigin.ToVector3())
            .Rotate(rotation: stampRotation.ToQuaternion())
            .Scale(scale: new Vector3(value: ((float)stampScale)))
            .Translate(offset: jitterOrigin)
            .CellJitter(flavor: flavor, jitter: Amount, materialVariants: 0, seed: Seed, spacing: spacing, tumble: Tumble)
            .Translate(offset: -jitterOrigin)
            .Box(halfExtents: new Vector3(x: 0.55f, y: 0.4f, z: 0.45f), round: 0.05f, material: mat);

        var renderProgram = renderBuilder.Build();
        var renderEval = new SdfFieldEvaluator(program: renderProgram, reading: SdfFieldReading.Render);
        var shapeIndex = Enumerable.Range(start: 0, count: renderProgram.Instructions.Count).Single(predicate: i => (renderProgram.Instructions[i].Op == SdfOp.ShapeBlend));
        var shapeStepScale = FixedQ4816.FromDouble(value: renderProgram.ShapeStepScaleAt(instructionIndex: shapeIndex));

        Assert.True(condition: (shapeStepScale > FixedQ4816.Zero));

        var innerBuilder = new SdfProgramBuilder();
        var innerMat = innerBuilder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = innerBuilder.ResetPoint().Box(halfExtents: new Vector3(x: 0.55f, y: 0.4f, z: 0.45f), round: 0.05f, material: innerMat);
        var innerEval = new SdfFieldEvaluator(program: innerBuilder.Build(), reading: SdfFieldReading.Contact);

        var contactField = new SdfJitterContactField(
            innerEvaluator: innerEval,
            stampOrigin: stampOrigin,
            stampRotation: stampRotation,
            stampScale: stampScale,
            reflectionNormal: null,
            outerFrame: SdfRigidFrame.Identity,
            jitterOrigin: FixedVector3.FromVector3(value: jitterOrigin),
            spacing: spacing,
            amount: FixedQ4816.FromDouble(value: Amount),
            seed: Seed,
            tumble: FixedQ4816.FromDouble(value: Tumble),
            flavor: flavor,
            limit: limit,
            innerLocalCenter: FixedVector3.Zero,
            innerLocalRadius: FixedQ4816.FromDouble(value: 0.85),
            materialId: 11,
            canPruneBySphere: true
        );

        // Interior points across negative and positive cells match render evaluator accurately.
        foreach (var (cx, cz) in new[] { (-3, -2), (0, 0), (4, -3), (6, 5) }) {
            SdfCellJitterMath.CellTransform(
                cellX: cx,
                cellY: 0,
                cellZ: cz,
                amount: FixedQ4816.FromDouble(value: Amount),
                seed: Seed,
                tumble: FixedQ4816.FromDouble(value: Tumble),
                materialVariants: 0,
                flavor: flavor,
                centerOffset: out var offset,
                rotation: out _,
                materialDelta: out _
            );

            var jitterPoint = ((new FixedVector3(
                X: FixedQ4816.FromDouble(value: ((cx * spacing.X) + 0.25)),
                Y: FixedQ4816.FromDouble(value: 0.35),
                Z: FixedQ4816.FromDouble(value: ((cz * spacing.Z) - 0.15))
            ) + offset) + FixedVector3.FromVector3(value: jitterOrigin));
            var worldPoint = (stampOrigin + stampRotation.Rotate(vector: (jitterPoint * stampScale)));
            var pos = FixedPosition.FromLocal(local: worldPoint);

            Assert.True(condition: renderEval.TryDistance(distance: out var expectedScaled, material: out _, position: pos));
            Assert.True(condition: contactField.TryDistance(distance: out var actual, material: out var material, position: pos));
            Assert.Equal(actual: material, expected: 11);

            var expected = (expectedScaled / shapeStepScale);

            Assert.True(condition: (Math.Abs(value: ((double)(actual - expected))) < 0.002), userMessage: $"Cell ({cx},{cz}): actual={actual} expected={expected} (rawRender={expectedScaled}, shapeStepScale={shapeStepScale})");

            Assert.True(condition: contactField.TryFieldGradient(gradient: out var gradient, position: pos));
            Assert.InRange(actual: ((double)gradient.Length), low: 0.99, high: 1.01);
        }

        // Certified bounds check for both small box (<= 27 cells) and wide box (> 27 cells).
        var rng = Pcg32XshRr.Create(state: 0x11223344UL, stream: 5UL);

        foreach (var halfExtentWidth in new[] { 2.0, 28.0 }) {
            var center = FixedPosition.FromLocal(local: new FixedVector3(X: FixedQ4816.FromInteger(value: 15L), Y: FixedQ4816.FromInteger(value: 1L), Z: FixedQ4816.FromInteger(value: -10L)));
            var half = new FixedVector3(X: FixedQ4816.FromDouble(value: halfExtentWidth), Y: FixedQ4816.FromDouble(value: 1.5), Z: FixedQ4816.FromDouble(value: halfExtentWidth));
            var lower = (center + (-half));
            var upper = (center + half);

            Assert.True(condition: contactField.TryDistanceBounds(distance: out var interval, lower: lower, upper: upper));

            for (var sample = 0; (sample < 32); sample++) {
                var fx = ((sample < 8) ? (((sample & 1) == 0) ? -1.0 : 1.0) : ((2.0 * (rng.NextUInt32() / 4294967296.0)) - 1.0));
                var fy = ((sample < 8) ? (((sample & 2) == 0) ? -1.0 : 1.0) : ((2.0 * (rng.NextUInt32() / 4294967296.0)) - 1.0));
                var fz = ((sample < 8) ? (((sample & 4) == 0) ? -1.0 : 1.0) : ((2.0 * (rng.NextUInt32() / 4294967296.0)) - 1.0));
                var pt = (center + new FixedVector3(
                    X: FixedQ4816.FromDouble(value: (fx * halfExtentWidth)),
                    Y: FixedQ4816.FromDouble(value: (fy * 1.5)),
                    Z: FixedQ4816.FromDouble(value: (fz * halfExtentWidth))
                ));

                Assert.True(condition: contactField.TryDistance(distance: out var d, material: out _, position: pt));
                Assert.True(condition: interval.Contains(value: d), userMessage: $"Width={halfExtentWidth} sample {pt}: d={d} outside {interval}");
            }
        }
    }
}
