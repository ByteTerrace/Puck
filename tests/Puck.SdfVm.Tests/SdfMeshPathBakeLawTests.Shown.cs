using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Testing;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    // A form shows whole once every group draws its own shape: a finer tier on its way over a standing floor of the same
    // shape refines a form already shown. The boot loop's 'shown' once waited for every group to draw a product of its
    // own tier (DrawsOwn), so a world whose character walked about stayed unshown for as long as an optional upgrade was
    // in flight: past 300 s on the desktop for gallery-tree's tier 3 over its standing tier 5, until the upgrade was
    // refused. ShowsWhole holds the form shown while the refinement waits; a group that draws nothing does not.
    [Fact]
    public void AFinerTierWaitingOverItsStandingFloorLeavesTheFormShown() {
        using var directory = new TemporaryDirectory(prefix: "puck-shown-floor-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();

        account.SetAuthoringOnPlayBar(onPlayBar: true);
        var store = new SdfMeshStore(directory.PathOf(name: "meshes"), time: clock) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var rig = new Rig(slots: 1, selector: new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock), clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Identity = new(value: 7),
            Residency = "shown-floor",
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()),
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        var (program, _) = Program([Shapes[2]]);
        var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, [], 100f, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var at = Shapes[2].Center;
        var mesh = new SdfMesh(new Vector3[] { at, (at + (Vector3.UnitX * 0.2f)), (at + (Vector3.UnitY * 0.2f)) }, new uint[] { 0, 1, 2 });

        // Only the floor is stored: every finer tier the view asks has to bake.
        Assert.True(condition: store.Write(7, group.SealedAt(tier: group.FloorTier)!.Value, mesh, group.MaterialOrder));
        // The floor is warm, so the first frame draws it.
        Assert.True(condition: bake.Library.TryLoad(7, group.SealedAt(tier: group.FloorTier)!.Value, group.MaterialOrder, out var cached, out var refusal, out _), userMessage: refusal);
        cached!.Release();
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        // Before anything of the group draws, the form is not shown.
        Assert.False(condition: bake.ShowsWhole);
        var first = run.Dresser.Dress(frame);
        var floor = first.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh;

        Assert.NotNull(@object: floor);
        LandRootCut(frame: first, rig: rig);
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor));

        // No room for the finer tier: it waits, owed, over the standing floor, for as long as the room stays short.
        account.SetHostBar(1);
        for (var step = 0; (step < MostAhead); step++) {
            var dressed = run.Dresser.Dress(frame);

            Assert.Same(expected: floor, actual: dressed.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh);
            bake.ObserveResidency(tables: rig.Engine);
        }

        Assert.True(condition: bake.Pending, userMessage: bake.DescribeUnsettled());
        // The group draws no product of its own tier, so DrawsOwn reads false; its floor is its own shape, so the form
        // shows.
        Assert.False(condition: bake.DrawsOwn);
        Assert.True(condition: bake.ShowsWhole, userMessage: $"{bake.DescribeUnsettled()} {bake.DescribeFloors()}");
    }
}
