using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.SignedDistance;
using Puck.Testing;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "ProbeTier")]
    private static extern int ProbeTier(SdfResidencySelector? selector, SdfMeshIrradianceParameters windows,
        Vector3 center, Vector3 half, float reach, Vector3 initialSpacing, int finest, int floor);

    [Fact]
    public void TheFinestWindowThatCanReachTheShapeChoosesOneProbeRungEvenAcrossSeveralSteps() {
        var windows = new SdfMeshIrradianceParameters(true,
            new(Vector3.One, (8, 8, 8), (-4, -4, -4)),
            new(new Vector3(4, 2, 4), (16, 16, 16), (-8, -8, -8)),
            new(new Vector3(32), (32, 12, 32), (-16, -6, -16)));

        int Tier(float x, int floor = 12) => ProbeTier(null, windows, new Vector3(x, 0f, 0f),
            Vector3.One, 2f, Vector3.One, 2, floor);
        Assert.Equal(7, Tier(7f));
        Assert.Equal(8, Tier(7.01f));
        Assert.Equal(11, Tier(36f));
        Assert.Equal(3, Tier(1f, floor: 4));
        Assert.Equal(7, ProbeTier(null, default, Vector3.Zero, Vector3.One, 0f, Vector3.One, 2, 12));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADeclinedFloorOnlyYieldsToAnIndependentlyCheckedProbeProduct(bool admits) {
        using var rig = new Rig(slots: 1);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "probe-tier" });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.9f) }];
        var (program, _) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 22f))]) {
            FarDistance = 100f, IndirectTier = SdfIndirectTier.High,
        };
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, frame.FarDistance,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var probeTier = group.FloorTier - 1;
        Assert.True(probeTier > group.FinestTier + 1);
        var products = new Dictionary<int, SdfMesh>();
        for (var tier = group.FinestTier; tier <= group.FloorTier; tier++) {
            var distance = tier == group.FloorTier ? 0.9f : tier == probeTier ? (admits ? 0.08f : 0.4f) : 0f;
            var origin = new Vector3(8f, 0.5f, distance);
            var mesh = new SdfMesh(new Vector3[] { origin, origin + Vector3.UnitX, origin + Vector3.UnitY }, new uint[] { 0, 1, 2 });
            products[tier] = bake.Library.Store(group.SealedAt(tier)!.Value, mesh, group.MaterialOrder);
        }
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.MeshDemand = bake.Demand;
        rig.Engine.UploadProgram(program);
        var result = admits ? "trace-tier-b-admitted=1 " : "trace-tier-b-declined=1 ";
        TestLiveness.Until(reason: bake.DescribeFloors, step: () => {
            var dressed = run.Dresser.Dress(frame);
            LandRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
            var floors = bake.DescribeFloors();
            return bake.DetailSettled && floors.Contains(result, StringComparison.Ordinal) &&
                floors.Contains("trace-tier-b-pending=0 ", StringComparison.Ordinal);
        });
        var before = Assert.Single(run.Dresser.Dress(frame).DressedDraws());
        Assert.InRange(before.Tier, group.FinestTier + 1, probeTier - 1);
        Assert.Same(admits ? products[probeTier] : null, before.Trace);

        // The camera crosses another display rung. Its draw changes, and the probe product stays fixed throughout.
        frame = frame with { Views = [ViewAt(new Vector3(8f, 0.5f, 2f))] };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        TestLiveness.Until(reason: bake.DescribeFloors, step: () => {
            var dressed = run.Dresser.Dress(frame);
            LandRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
            var draw = Assert.Single(dressed.DressedDraws());
            Assert.Same(before.Trace, draw.Trace);
            return bake.DetailSettled && draw.Tier == group.FinestTier;
        });
        for (var index = 0; index < SdfMeshTier.SettleFrames * 2; index++) {
            var dressed = run.Dresser.Dress(frame);
            LandRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
            var draw = Assert.Single(dressed.DressedDraws());
            Assert.Same(products[group.FinestTier], draw.Mesh);
            Assert.Same(admits ? products[probeTier] : null, draw.Trace);
        }
        var report = bake.DescribeFloors();
        Assert.Contains("trace-declined=1 ", report);
        Assert.Contains(result, report);
        Assert.Contains("trace-tier-b-pending=0 ", report);
        Assert.Equal(admits, rig.Engine.MeshStands(products[probeTier]));
    }
}
