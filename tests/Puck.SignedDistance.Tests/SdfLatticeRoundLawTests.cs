using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeRoundLawTests {
    // An off-centre ball, its complement and a scaled field. A bound region forces the oracle to
    // sample every candidate densely, including the cells where a tangency misses all coarse corners.
    [Theory]
    [InlineData(1f, 2)]
    [InlineData(-1f, 3)]
    [InlineData(0.125f, 4)]
    public void PlanningDropsNoDenseCrossing(float scale, int factor) {
        const int Side = 15;
        var origin = new Vector3(-0.875f);
        var cell = new Vector3(0.125f);
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell);
        }

        using var dense = Make();
        using var planned = Make();
        var expected = Crossings(dense, bound: true);
        var actual = Crossings(planned, bound: false);
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actual);
        Assert.True(planned.PlannedSamples < dense.PlannedSamples);
        Assert.True(planned.MostFineSamples < dense.MostFineSamples);
        Assert.Equal(0, planned.NearCells.Missed);

        float Field(Vector3 p) => scale * (Vector3.Distance(p, new Vector3(0.023f, -0.035f, 0.057f)) - 0.481f);
        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);

        (Vector4 Start, uint Axis, float Length, bool Inside)[] Crossings(SdfSampledLattice lattice, bool bound) {
            _ = lattice.Plan(factor, 0, [new SdfLatticeRegion(origin, -origin, Bound: bound)]);
            for (var points = lattice.RefinePlanned(); !points.IsEmpty; points = lattice.RefineNear()) {
                var samples = new float[points.Length];
                for (var i = 0; i < points.Length; i++) {
                    var p = points.Span[i];
                    samples[i] = Field(new Vector3(p.X, p.Y, p.Z));
                }
                lattice.AnswerRefinement(0, samples, new int[samples.Length]);
            }
            Assert.Equal(factor, lattice.Refinement);
            var (starts, edges) = lattice.SurfaceRows();
            var crossings = new List<(Vector4, uint, float, bool)>();
            for (var i = 0; i < edges.Length; i++) {
                var edge = edges.Span[i];
                if (edge == Vector4.Zero) { continue; }
                crossings.Add((starts.Span[i], (uint)edge.W & SdfEdgeRoot.AxisMask, edge.Z, edge.X < 0f));
            }
            Assert.Equal(lattice.CrossingEdgeCount, crossings.Count);
            return [.. crossings];
        }
    }

    [Fact]
    public void ACurvedCellInsideTheBandSkipsOnlyWhenClearAndUnbound() {
        const int Side = 7;
        var origin = new Vector3(-0.375f);
        var cell = new Vector3(0.125f);
        var values = new float[Side * Side * Side];
        for (var i = 0; i < values.Length; i++) {
            var p = origin + new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell;
            values[i] = p.Z + 0.03125f + 0.5f * (p.X * p.X + p.Y * p.Y);
        }
        // The closest of the eight corners is 1/32 from zero, inside half a cell's diagonal and
        // the curvature stencil's surface band. Half the sum of the second differences is 1/64.
        var clear = new SdfLatticeRegion(new Vector3(0.01f), new Vector3(0.11f));
        using var skipped = Make();
        Assert.Equal(0L, skipped.Plan(4, 0, [clear]));
        Assert.True(skipped.RefinePlanned().IsEmpty);

        using var glyph = Make();
        var dense = glyph.Refine(4, [clear, clear with { Bound = true }]);
        Assert.Equal(5 * 5 * 5 - 8, dense.Length);
        Assert.False(glyph.NearPending);

        using var gap = Make();
        var support = (cell * 0.5f, new Vector3(0.05f), Quaternion.Identity, Vector3.UnitZ);
        Assert.False(gap.Refine(4, [clear with { Factor = 4, Gap = support }]).IsEmpty);
        Assert.Equal(1, gap.RefinementMap().GapPlans);

        using var crossed = Make();
        var below = clear with { Low = clear.Low - Vector3.UnitZ * cell.Z, High = clear.High - Vector3.UnitZ * cell.Z };
        Assert.False(crossed.Refine(4, [below]).IsEmpty);

        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);
    }

    [Fact]
    public void ThinAndMultiPatchCellsKeepTheirFullFirstRound() {
        // Two opposite corners inside give two disconnected patches, despite a flat stencil on each axis.
        using var patches = new SdfSampledLattice(cell: Vector3.One, origin: Vector3.Zero,
            samplesX: 2, samplesY: 2, samplesZ: 2, materials: new int[8],
            values: new float[] { -0.2f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, 0.4f, -0.2f });
        Assert.Equal(5 * 5 * 5 - 8, patches.Refine(4, [new(Vector3.Zero, Vector3.One)]).Length);
        Assert.Equal(5 * 5 * 5 - 8, patches.FineCauses.Patches);
        Assert.False(patches.NearPending);

        // A sheet spans all nine cells of one layer, between two outside rows. Even the cells at the
        // edge of the region must measure the interior of the sheet in the first round.
        var values = new float[4 * 4 * 4];
        for (var i = 0; i < values.Length; i++) { values[i] = MathF.Abs(i / 16 - 1.5f) - 0.2f; }
        using var sheet = new SdfSampledLattice(cell: Vector3.One, origin: Vector3.Zero,
            samplesX: 4, samplesY: 4, samplesZ: 4, materials: new int[values.Length], values: values);
        var layer = new SdfLatticeRegion(new Vector3(0, 0, 1.1f), new Vector3(3, 3, 1.9f));
        Assert.Equal(13 * 13 * 5 - 4 * 4 * 2, sheet.Refine(4, [layer]).Length);
        Assert.Equal(9, sheet.RefinementMap().Thin);
        Assert.False(sheet.NearPending);
    }

    [Fact]
    public void SuspendingAtEveryBoundaryKeepsBothRoundsAndTheFinishedContour() {
        const int Side = 13;
        var cell = new Vector3(0.125f);
        var origin = new Vector3(-0.75f);
        var values = new float[Side * Side * Side];
        var regions = new SdfLatticeRegion[] { new(new Vector3(-0.6f), new Vector3(0.6f)) };
        for (var i = 0; i < values.Length; i++) {
            values[i] = Field(origin + (new Vector3(i % Side, i / Side % Side, i / (Side * Side)) * cell));
        }

        using var direct = Make();
        using var sliced = Make();
        var plan = direct.Plan(8, 0, regions);
        Run(sliced.BeginPlan(8, 0, regions, null, null));
        Assert.Equal(plan, sliced.PlannedSamples);
        var points = direct.RefinePlanned();
        Run(sliced.BeginRefinePlanned());
        Assert.False(points.IsEmpty);
        while (!points.IsEmpty) {
            Same<Vector4>(points.Span, sliced.RefinedPoints.Span);
            var distance = new float[points.Length];
            var materials = new int[points.Length];
            for (var i = 0; i < points.Length; i++) {
                var p = points.Span[i];
                distance[i] = Field(new Vector3(p.X, p.Y, p.Z));
                materials[i] = p.X < 0 ? 1 : 2;
            }
            direct.AnswerRefinement(0, distance, materials);
            sliced.AnswerRefinement(0, distance, materials);
            points = direct.RefineNear();
            Run(sliced.BeginRefineNear());
            Assert.Equal(points.Length, sliced.RefinedPoints.Length);
        }

        var (rows, edges) = direct.SurfaceRows();
        Run(sliced.BeginSurfaceRowsPlan());
        Run(sliced.BeginSurfaceRows());
        Same<Vector4>(rows.Span, sliced.ListedSurfaceRows.Points.Span);
        Same<Vector4>(edges.Span, sliced.ListedSurfaceRows.Edges.Span);
        var roots = new float[rows.Length];
        var answers = new float[rows.Length * (int)SdfEdgeRoot.AnswerWords];
        _ = SdfEdgeRoot.Search(answers: answers, edges: edges.Span, points: rows.Span, values: roots, probe: (samples, probed, gradients, _) => {
            for (var i = 0; i < samples.Length; i++) {
                probed[i] = Field(samples[i]);
                gradients[i] = 2 * samples[i];
            }
        });
        direct.AnswerSurface(0, roots, answers);
        sliced.AnswerSurface(0, roots, answers);
        var expected = direct.Contour().Finished(direct.ContourCell);
        using var extraction = sliced.BeginContour();
        var spent = WorkBudget.Until(1);
        while (!extraction.Advance(spent)) { }
        using var finish = extraction.Take().BeginFinish(sliced.ContourCell);
        while (!finish.Advance(spent)) { Assert.False(finish.Ended); }
        var actual = finish.Take();
        Assert.True(actual.QuadCount > 0);
        Same<float>(expected.Positions.Span, actual.Positions.Span);
        Same<float>(expected.Normals.Span, actual.Normals.Span);
        Same<int>(expected.Quads.Span, actual.Quads.Span);
        Same<int>(expected.QuadMaterials.Span, actual.QuadMaterials.Span);
        Same<float>(expected.Patches.Span, actual.Patches.Span);
        Same<bool>(expected.Features.Span, actual.Features.Span);
        Same<bool>(expected.Solved.Span, actual.Solved.Span);
        Same<sbyte>(expected.Beside.Span, actual.Beside.Span);
        Same<sbyte>(expected.QuadAxes.Span, actual.QuadAxes.Span);

        SdfSampledLattice Make() => new(cell: cell, origin: origin, samplesX: Side, samplesY: Side, samplesZ: Side,
            values: values, materials: new int[values.Length]);
        static float Field(Vector3 p) => p.LengthSquared() - 0.18f;
        static void Run(SdfLatticeSteps operation) {
            using (operation) { while (!operation.Advance(WorkBudget.Until(1))) { } }
        }
        static void Same<T>(ReadOnlySpan<T> left, ReadOnlySpan<T> right) where T : unmanaged =>
            Assert.True(MemoryMarshal.AsBytes(left).SequenceEqual(MemoryMarshal.AsBytes(right)));
    }
}
