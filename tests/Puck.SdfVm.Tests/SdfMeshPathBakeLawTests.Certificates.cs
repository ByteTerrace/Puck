using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Puck.Testing;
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

    [Fact]
    public void ACompactCurveKeepsItsDeclaredDetailAlongTheBend() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        const float Detail = 0.002f;
        var program = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 0.09f, detail: Detail)
            .ResetPoint().Sweep(new Vector3(-0.038f, 0f, 0f), new Vector3(0f, -0.0512f, -0.020f),
                new Vector3(0.038f, 0.0032f, 0f), 0.00144f, 0.00144f, 0f, 1, 0f, 0f, material)
            .EndInstance().Build();
        var cell = CompactCell(program);
        Assert.InRange(cell.X, 0.0001f, MathF.Max(Detail, 1.5f * cell.Z));
        Assert.InRange(cell.Y, 0.0001f, MathF.Max(Detail, 1.5f * cell.Z));
    }

    [Fact]
    public void ACompactTurnedShapeSamplesTheBandAroundItsStemAtTheFloor() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(new SdfMaterial(Albedo: Vector3.One));
        var program = builder.BeginInstance(boundCenter: Vector3.Zero, boundRadius: 0.08f, detail: 0.004f)
            .ResetPoint().Cylinder(radius: 0.009f, halfHeight: 0.05f, material: material)
            .ResetPoint().Translate(new Vector3(0f, -0.044f, 0f)).Cylinder(radius: 0.03f, halfHeight: 0.006f, material: material)
            .ResetPoint().Translate(new Vector3(0f, 0.018f, 0f)).Cylinder(radius: 0.02f, halfHeight: 0.0025f, material: material)
            .EndInstance().Build();

        var cell = CompactCell(program, mesh => Assert.Contains(mesh.Positions.ToArray(), point =>
            MathF.Abs(point.Y - 0.018f) < 0.004f && new Vector2(point.X, point.Z).Length() > 0.017f));
        Assert.InRange(cell.Y, 0.0001f, 2f * 0.005f);
    }

    private static Vector3 CompactCell(SdfProgram program, Action<SdfMesh>? inspect = null) {
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [], 100f,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var cell = Vector3.Zero;
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            PlannedTier = static group => group.FloorTier,
            RefinementObserver = (_, map) => cell = map.Cell,
        });
        var field = new SdfMeshCpuField(SdfMeshAudit.Field(program, group));
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        TestLiveness.Until(reason: run.Bake.Describe, step: () => {
            _ = run.Dresser.Dress(frame);
            if (run.Bake.TryTake(run.Bake.Program, out var batch)) {
                var bytes = new byte[batch.OutputBytes];
                var offset = 0;
                foreach (var lattice in batch.Lattices) {
                    _ = field.Answer(lattice, bytes, offset);
                    offset += lattice.OutputBytes;
                }
                run.Bake.Complete(batch, bytes);
            }
            return !run.Bake.Pending;
        });
        var mesh = Assert.Single(run.Dresser.Dress(frame).DressedDraws()).Mesh;
        var (open, nonManifold, _) = SdfMeshAudit.EdgeCounts(mesh);
        Assert.Equal(0, open);
        Assert.Equal(0, nonManifold);
        inspect?.Invoke(mesh);
        return cell;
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
