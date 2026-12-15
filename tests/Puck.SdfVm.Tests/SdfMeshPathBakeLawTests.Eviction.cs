using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_MissingVisibleMeshes")]
    private static extern bool MissingVisibleMeshes(SdfMeshPathBake bake);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_Demand")]
    private static extern void SetGrantDemand(SdfResidencyGrant grant, SdfDisplayDemand demand);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EvictingVisibleDetailToAStandingFloorNeverHoldsTheCoveredFrame(bool unused) {
        var account = SdfTestMemory.Account();
        var clock = VirtualClock.ForDevice();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, time: clock);
        using var rig = new SdfWorldTablesUploadLawTests.Rig(slots: 1, selector: selector, clock: clock);
        using var pool = new JobPool(new JobWorkers(requested: 2));
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            Library = new SdfMeshLibrary { Jobs = pool },
            Residency = "visible-eviction",
        });
        var bake = run.Bake;
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.MeshDemand = bake.Demand;
        TestLiveness.Until(step: () => {
            Drive(bake, run.Dresser, frame, materials, shapes);
            return bake.DetailSettled && bake.DescribeFloors().Contains("trace-judging=0 ", StringComparison.Ordinal);
        }, reason: bake.DescribeFloors);

        var settled = run.Dresser.Dress(frame);
        var rows = settled.DressedDraws();
        Assert.True(rows.Count == 2 && rows.Count(row => row.Band.Role == SdfMeshBandRole.Fine) == 1 &&
            rows.Count(row => row.Band.IsFloor) == 1, $"Expected one fine mesh and one floor. {Roster(settled)}");
        var detail = rows.Single(row => row.Band.Role == SdfMeshBandRole.Fine);
        var floor = rows.Single(row => row.Band.IsFloor);
        Assert.True(detail.Tier < floor.Tier);
        Assert.NotSame(detail.Mesh, floor.Mesh);
        rig.Engine.UploadProgram(program);
        SdfWorldTablesUploadLawTests.LandRootCut(rig, settled);
        bake.ObserveResidency(rig.Engine);
        Assert.True(rig.Engine.MeshStands(detail.Mesh));
        Assert.True(rig.Engine.MeshStands(floor.Mesh));
        Assert.False(MissingVisibleMeshes(bake));
        var retiers = Retiers();
        if (unused) {
            SetGrantDemand(rig.Engine.Grant, SdfDisplayDemand.Capture(frame, 1080));
            SdfSelectionFeedbackLawTests.ObserveUnused(rig);
        }

        var memory = account.ReadAdmission(PhysicalMemory.Device);
        account.SetBudget(PhysicalMemory.Device, memory.Held + memory.Promised - 1);
        Assert.True(selector.Excess > 0);
        bake.ObserveResidency(rig.Engine);

        // Pack can observe the replacement before the next priority sweep runs. Hold the only
        // worker so that sweep cannot erase a transient hole before the covered-view decision.
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var fork = default(JobPool.ForkOperation);
        pool.Open(JobClass.Frame, 1, new DelegatedPartitions(_ => {
            entered.Set();
            Assert.True(release.Wait(TestLiveness.Bound));
        }), ref fork);
        try {
            Assert.True(entered.Wait(TestLiveness.Bound, TestContext.Current.CancellationToken));
            var evicted = run.Dresser.Dress(frame);
            // The dresser keeps its stride. An empty look still has a live row, but draws nothing.
            var replacement = evicted.DressedDraws().Where(row => row.Mesh is not null).ToArray();
            Assert.True(replacement is [{ Band.Role: SdfMeshBandRole.None } single] &&
                single.Tier == floor.Tier && ReferenceEquals(floor.Mesh, single.Mesh),
                $"Expected only the standing tier {floor.Tier} floor. {Roster(evicted)}");
            Assert.False(MissingVisibleMeshes(bake), Roster(evicted));
            SdfWorldTablesUploadLawTests.RenderRootCut(rig, evicted);
            bake.ObserveResidency(rig.Engine);
            Assert.False(MissingVisibleMeshes(bake), Roster(evicted));
            Assert.False(rig.Engine.DrawsAwaitMeshes, Roster(evicted));
            Assert.True(rig.Engine.MeshStands(floor.Mesh));
        } finally {
            release.Set();
            pool.Join(ref fork);
        }
        var report = bake.DescribeFloors();
        Assert.Contains(" evicted=1 ", report);
        Assert.Contains("holes=0 hole-frames=0 ", report);
        Assert.Equal(retiers, Retiers());
        if (unused) {
            Assert.Contains(" speculative-evictions=1 ", bake.DescribeResidency(100f));
            for (var i = 0; i < 2 * SdfMeshTier.BiasQuietFrames; i++) {
                var covered = run.Dresser.Dress(frame);
                SdfWorldTablesUploadLawTests.RenderRootCut(rig, covered);
                bake.ObserveResidency(rig.Engine);
                Assert.False(MissingVisibleMeshes(bake));
            }
            Assert.Equal(retiers, Retiers());
            Assert.Contains(" speculative-returns=0 ", bake.DescribeResidency(100f));
        }

        string Retiers() => bake.DescribeResidency(radius: 100f).Split(' ').Single(word => word.StartsWith("retiers=", StringComparison.Ordinal));

        static string Roster(SdfFrame dressed) {
            var rows = dressed.MeshRows!;
            var cells = Enumerable.Range(0, rows.Count).Select(index => rows[index] is { Mesh: { } mesh } row
                ? $"{index}={row.Band.Role} tier {row.Tier} ({mesh.TriangleCount} triangles)"
                : rows.Occupancy(index) == 0 ? $"{index}=free" : $"{index}=empty");
            return $"Held roster ({rows.LiveCount} live, {rows.AllocatedCount} allocated) [{string.Join(", ", cells)}]";
        }
    }
}
