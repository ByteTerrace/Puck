using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Xunit;

namespace Puck.SignedDistance.Tests;

public sealed class SdfLatticeRoundLawTests {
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
