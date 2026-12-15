using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [Theory]
    [InlineData(1f)]
    [InlineData(3f)]
    [InlineData(4f)]
    public void CoarseAnswersLeaveEverySlabCrossingAndItsNeighboursMeasured(float scale) {
        var coarse = new SdfMeshBakeRequest(new(-0.83f, -0.48f, -0.71f), new(0.08f, 0.06f, 0.09f), (21, 17, 17), -1, false);
        var final = new SdfMeshBakeRequest(new(-0.6f, -0.4f, -0.54f), new(0.02f, 0.018f, 0.016f), (61, 46, 67), -1, false);
        var certificate = new SdfFieldCertificate(1f / scale, 0.0001f);
        var answers = new float[coarse.Samples];
        float Value(Vector3 point) => (point.Length() - 0.265f) * scale;
        for (var i = 0; i < answers.Length; i++) { answers[i] = Value(coarse.SampleAt(i)); }

        var skipped = 0;
        var measured = 0;
        // The three-diagonal band can cover the neighbours at moderate slopes.
        // At steeper slopes the enclosure itself must extend one cell in every direction.
        var incident = final.Cell * 2.5f;
        var radius = scale <= 3f ? final.Cell * 1.5f : incident;
        for (var z = 0; z < final.Dims.Z; z += 4) {
            for (var y = 0; y < final.Dims.Y; y += 4) {
                for (var x = 0; x < final.Dims.X; x += 4) {
                    var first = new Vector3(Math.Min(x, final.Dims.X - 4), Math.Min(y, final.Dims.Y - 4), Math.Min(z, final.Dims.Z - 4));
                    var center = final.Origin + (first + new Vector3(1.5f)) * final.Cell;
                    var band = 3f * final.Cell.Length();
                    if (!coarse.TryEnclose(answers, certificate, center, radius, out var bound, band)) {
                        measured++;
                        continue;
                    }
                    Assert.True(MathF.Abs(bound) > band);
                    skipped++;
                    var nearest = Vector3.Max(Vector3.Abs(center) - radius, Vector3.Zero);
                    Assert.True(bound > 0f ? bound <= Value(nearest) : bound >= Value(Vector3.Abs(center) + radius));
                    var closest = Vector3.Max(Vector3.Abs(center) - incident, Vector3.Zero);
                    Assert.True(bound > 0f ? Value(closest) > 0f : Value(Vector3.Abs(center) + incident) < 0f);
                }
            }
        }
        Assert.True(skipped > measured / 3 && measured > 0);
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(-1f)]
    public void ASecondCornerCanClearTheBandWhenTheNearestReadingCannot(float sign) {
        var coarse = new SdfMeshBakeRequest(Vector3.Zero, Vector3.One, (2, 2, 2), -1, false);
        var samples = Enumerable.Range(0, 8).Select(i => sign * (1.66f - coarse.SampleAt(i).X)).ToArray();
        var center = new Vector3(0.54f, 0f, 0f);
        var half = new Vector3(0.1f, 0.02f, 0.02f);
        var certificate = new SdfFieldCertificate(1f, 0.001f);
        // X=1 is closest. Its lower bound clears zero but not the band.
        Assert.True(coarse.TryEnclose(samples, certificate, center, half, out var nearest));
        Assert.InRange(sign * nearest, 0f, 0.2f);
        Assert.True(coarse.TryEnclose(samples, certificate, center, half, out var stronger, 0.2f));
        Assert.InRange(sign * stronger, 1f, 1.66f - center.X - half.X);
        Assert.False(coarse.TryEnclose(samples, certificate, center, half, out _, 1.02f));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PricingOutDuringALevelSamplesItsPendingChildren(bool sliced) {
        // The entire grid straddles the top face. Every first split at the end of
        // the trial leaves two children for the following level. Neither a child
        // nor the rest of the current level has a sign certificate.
        var (program, _) = Program([Shapes[2] with { Center = Vector3.Zero }]);
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [], 100f,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        using var field = new SdfFieldEvaluator(SdfMeshAudit.Field(program, group), SdfFieldReading.Render);
        var lattice = new SdfMeshBakeRequest(new Vector3(-0.016f, 0.4985f, -0.032f),
            new Vector3(0.001f), (33, 4, 65), -1, false);
        var nested = typeof(SdfMeshPathBake).GetNestedType("BoundsDescent", System.Reflection.BindingFlags.NonPublic)!;
        var descent = (IResumableWork)Assert.Single(nested.GetConstructors()).Invoke(
            [field, lattice, (0L, 0L), 1L, (Func<bool>)(() => !sliced)]);
        while (!descent.Advance(sliced ? WorkBudget.Until(1) : WorkBudget.Unbounded)) { }
        Assert.True((bool)nested.GetProperty("PricedOut")!.GetValue(descent)!);
        var blocks = nested.GetProperty("Blocks")!.GetValue(descent)!;
        var fills = (float[])blocks.GetType().GetProperty("Fill")!.GetValue(blocks)!;
        Assert.Equal(fills.Length, (int)blocks.GetType().GetProperty("Sampled")!.GetValue(blocks)!);
        Assert.All(fills, value => Assert.True(float.IsNaN(value)));
    }

    [Fact]
    public void AnInconclusiveCoarseCertificateKeepsTheBlock() {
        var coarse = new SdfMeshBakeRequest(Vector3.Zero, Vector3.One, (2, 2, 2), -1, false);
        float[] samples = [float.NaN, 4f, 4f, 4f, 4f, 4f, 4f, 4f];
        Assert.False(coarse.TryEnclose(samples, new(1f), Vector3.Zero, Vector3.One, out _));
        Assert.False(coarse.TryEnclose(samples[..7], new(1f), Vector3.One, Vector3.One, out _));
        Assert.False(coarse.TryEnclose(samples, default, Vector3.One, Vector3.One, out _));
        Assert.False(coarse.TryEnclose(samples, new(1f), Vector3.One, new(3f), out _));
    }
}
