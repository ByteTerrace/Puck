using System.Numerics;
using Puck.Abstractions.Counting;
using Puck.Maths;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SignedDistance.Tests;

/// <summary>A cache is an exact reading of its immutable field, including at eviction and frame boundaries.</summary>
public sealed class SdfBoundsCacheLawTests {
    [Fact]
    public void ABoxCrossingThreeRegionFacesResumesWithTheSameHullAndVisitCounts() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        for (var i = 0; i < 48; i++) { _ = builder.Box(Vector3.One, material: material, round: 0); }
        var field = new SdfFieldEvaluator(builder.Build(), SdfFieldReading.Render, regional: true);
        var walk = new SdfFieldEvaluator.DistanceWalk(field);
        var half = new FixedVector3(FixedQ4816.One, FixedQ4816.One, FixedQ4816.One);
        var lower = FixedPosition.FromLocal(-half);
        var upper = FixedPosition.FromLocal(half);
        foreach (var reading in new[] { SdfBoundsReading.Interval, SdfBoundsReading.Affine }) {
            Assert.True(field.TryDistanceBounds(lower, upper, reading, out var expected, out var visits));
            walk.Begin(lower, upper, reading);
            var steps = 1;
            while (!walk.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1))) { steps++; }
            Assert.True(steps >= 8);
            Assert.True(walk.Answered);
            Assert.Equal(expected, walk.Distance);
            Assert.Equal(visits, walk.InstructionsWalked);
        }
    }

    [Fact]
    public void AnInterruptedInstructionStreamKeepsItsAffineAndIntervalAccumulators() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        for (var i = 0; i < 48; i++) { _ = builder.Box(new Vector3(0.15f + i * 0.01f), material: material, round: 0); }
        var projection = builder.Build().Project();
        var direct = new SdfFieldEvaluator(projection, SdfFieldReading.Render);
        var build = new SdfFieldEvaluator.ProjectionBuild(projection, SdfFieldReading.Render, regional: false);
        Assert.False(build.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1)));
        while (!build.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1))) { Assert.Null(build.Result); }
        var field = Assert.IsType<SdfFieldEvaluator>(build.Result);
        Assert.Equal(direct.Frame, field.Frame);
        var walk = new SdfFieldEvaluator.DistanceWalk(field);
        var lower = FixedPosition.Zero;
        var upper = FixedPosition.FromLocal(new FixedVector3(FixedQ4816.One, FixedQ4816.One, FixedQ4816.One));
        var slope = new SdfFieldEvaluator.ChartSlopeWalk(field, Vector3.Zero, Vector3.One, null, beforeClosingBox: false);
        Assert.False(slope.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1)));
        while (!slope.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1))) { }
        Assert.Equal(field.ChartSlopeBounds(Vector3.Zero, Vector3.One, null, beforeClosingBox: false), slope.Slope);
        foreach (var reading in new[] { SdfBoundsReading.Interval, SdfBoundsReading.Affine }) {
            Assert.True(field.TryDistanceBounds(lower, upper, reading, out var expected, out var visits));
            walk.Begin(lower, upper, reading);
            Assert.False(walk.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1)));
            while (!walk.Advance(Puck.Abstractions.Jobs.WorkBudget.Until(1))) { }
            Assert.Equal(expected, walk.Distance);
            Assert.Equal(visits, walk.InstructionsWalked);
        }
    }

    [Fact]
    public void ReuseEvictionAndSeparateRevisionsKeepTheExactBoundsAndRefusals() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.Box(halfExtents: Vector3.One, material: material, round: 0);
        var evaluator = new SdfFieldEvaluator(program: builder.Build());
        var cached = new SdfBoundsCache(field: evaluator);

        // More distinct boxes than the cache holds, revisited in both directions, with different upper and lower
        // corners. Equality of both interval endpoints is required, not just containment of the point answer.
        for (var pass = 0; (pass < 3); pass++) {
            for (var index = 0; (index < 600); index++) {
                var x = FixedQ4816.FromRawBits(value: (((pass == 1) ? (599 - index) : index) * 127L));
                var lower = FixedPosition.FromLocal(local: new FixedVector3(X: x, Y: -x, Z: FixedQ4816.Zero));
                var upper = (lower + new FixedVector3(X: FixedQ4816.One, Y: x, Z: FixedQ4816.One));

                Assert.Equal(expected: evaluator.TryDistanceBounds(distance: out var expected, lower: lower, upper: upper),
                    actual: cached.TryDistanceBounds(distance: out var actual, lower: lower, upper: upper));
                Assert.Equal(actual: actual, expected: expected);
                var evaluations = cached.FieldEvaluations;

                Assert.True(condition: cached.TryDistanceBounds(distance: out var repeated, lower: lower, upper: upper));
                Assert.Equal(actual: repeated, expected: expected);
                Assert.Equal(expected: evaluations, actual: cached.FieldEvaluations);
            }
        }

        var outside = new FixedPosition(cellX: long.MaxValue, cellY: 0, cellZ: 0, local: FixedVector3.Zero);

        Assert.False(condition: cached.TryDistanceBounds(distance: out _, lower: outside, upper: outside));
        var one = FixedPosition.FromLocal(local: FixedVector3.UnitX);

        Assert.Throws<ArgumentException>(testCode: () => cached.TryDistanceBounds(distance: out _, lower: one, upper: FixedPosition.Zero));

        _ = builder.Dilate(radius: 2);
        var rebuilt = new SdfBoundsCache(field: new SdfFieldEvaluator(program: builder.Build()));

        Assert.True(condition: cached.TryDistanceBounds(distance: out var original, lower: one, upper: one));
        Assert.True(condition: rebuilt.TryDistanceBounds(distance: out var changed, lower: one, upper: one));
        Assert.NotEqual(actual: changed, expected: original);
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: () => {
            for (var query = 0; (query < 128); query++) {
                _ = cached.TryDistanceBounds(distance: out _, lower: one, upper: one);
            }
        }));
    }
    [Fact]
    public void AClearanceReadingOfAMovingBoxDecidesAsItsOwnIntervalAndReusesItsEnclosure() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Albedo: Vector3.One));

        _ = builder.Plane(material: material, normal: Vector3.UnitY, offset: 0);
        _ = builder.ResetPoint().Translate(offset: new Vector3(x: 6, y: 1, z: 0)).Sphere(material: material, radius: 1);
        var evaluator = new SdfFieldEvaluator(program: builder.Build());
        var cached = new SdfBoundsCache(field: evaluator);
        var half = FixedQ4816.FromDouble(value: 0.4);

        // A body-sized box drifting a centimetre a step past a sphere, high above the plane and then down against it:
        // each reading decides clear exactly where the box's own interval does.
        for (var step = 0; (step < 800); step++) {
            var centre = new FixedVector3(X: FixedQ4816.FromDouble(value: (step * 0.01)), Y: FixedQ4816.FromDouble(value: ((step < 400) ? 3.0 : 0.3)), Z: FixedQ4816.Zero);
            var lower = FixedPosition.FromLocal(local: (centre - new FixedVector3(X: half, Y: half, Z: half)));
            var upper = FixedPosition.FromLocal(local: (centre + new FixedVector3(X: half, Y: half, Z: half)));
            var exact = evaluator.TryDistanceBounds(distance: out var own, lower: lower, upper: upper);

            Assert.Equal(expected: exact, actual: cached.TryClearanceBounds(distance: out var read, lower: lower, upper: upper));
            Assert.Equal(expected: (!own.IsUnbounded && (own.Lower > FixedQ4816.Zero)), actual: (!read.IsUnbounded && (read.Lower > FixedQ4816.Zero)));
            if (!(own.Lower > FixedQ4816.Zero)) {
                Assert.Equal(expected: own, actual: read);
            }
        }

        Assert.True(condition: (cached.EnclosureAnswers > 0L));
    }
}
