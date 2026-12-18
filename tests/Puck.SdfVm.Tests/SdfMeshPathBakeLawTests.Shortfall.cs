using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;
using static Puck.SdfVm.Tests.SdfWorldTablesUploadLawTests;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_LandsAhead")]
    private static extern void LandAhead(SdfMeshPathBake bake, bool value);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ObserveCoverage")]
    private static extern void ObserveCoverage(SdfMeshPathBake bake, float? landingReach, bool withheld);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ExchangeAhead")]
    private static extern bool Exchange(SdfMeshPathBake bake, SdfWorldTables tables, SdfMeshDresser dresser);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ServiceMemoryTrim")]
    private static extern bool ServiceRetirements(SdfWorldTables tables);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "TryPlacement")]
    private static extern bool Placement(SdfMeshRegionStore store, SdfMesh mesh, out SdfMeshRegionMesh placement);

    [Fact]
    public void AFinishedExchangePackKeepsTheOldSurfaceUntilItsSubmissionAndRetiresOnTheFence() {
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 3, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = static group => group.FloorTier });
        var bake = run.Bake;
        LandAhead(bake, true);
        var program = FormsProgram();
        var owner = new object();
        var previous = new SdfMeshForm(owner) { Drawn = true };
        var next = new SdfMeshForm(owner);
        var frame = FormsFrame(program, previous, next) with { Views = [ViewAt(new Vector3(0f, 0f, 3f))] };
        var meshes = new SdfMesh[3];
        foreach (var group in SdfMeshBakeGroup.Plan(program, FormPoses, frame.FarDistance,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), tier: static group => group.FloorTier)) {
            var vertices = new Vector3[group.Slot == 0 ? 64 : 3];
            vertices[1] = Vector3.UnitX;
            vertices[2] = Vector3.UnitY;
            var mesh = new SdfMesh(vertices, new uint[] { 0, 1, 2 });
            meshes[group.Slot] = bake.Library.Store(group.Sealed, mesh, group.MaterialOrder);
        }
        rig.Engine.UploadProgram(program);
        rig.Engine.ForceMeshLimit((ulong)SdfMeshRegion.PlacedBytesOf(meshes[0]));
        LandRootCut(rig, run.Dresser.Dress(frame));
        rig.Engine.GpuWork.Pump(rig.Engine);
        bake.ObserveResidency(rig.Engine);
        Assert.True(rig.Engine.MeshStands(meshes[0]));
        Assert.True(rig.Engine.RefusesAhead(meshes[1]));
        Assert.True(rig.Engine.RefusesAhead(meshes[2]));
        var baseline = account.ReadAdmission(PhysicalMemory.Host);
        account.SetBudget(account.Headroom + baseline.Held + baseline.Promised);
        Assert.False(Exchange(bake, rig.Engine, run.Dresser));
        Assert.Contains("exchange-refusals=1 ", rig.Engine.DescribeLanding());
        Assert.True(rig.Engine.MeshStands(meshes[0]));
        Assert.Equal(baseline.Promised, account.ReadAdmission(PhysicalMemory.Host).Promised);

        var upload = SdfMeshRegion.PlacedBytesOf(meshes[1]) + SdfMeshRegion.PlacedBytesOf(meshes[2]);
        account.SetBudget(account.Headroom + baseline.Held + baseline.Promised + upload);
        Assert.False(Exchange(bake, rig.Engine, run.Dresser));
        TestLiveness.Until(reason: rig.Engine.DescribeLanding,
            step: () => rig.Engine.DescribeLanding().Contains("exchange-packed=1 ", StringComparison.Ordinal));
        // Keep the pack waiting longer than the refusal interval. The old rows and all staged
        // bytes still belong to this exchange until the frame queue accepts its whole copy.
        for (var at = 0; at < 5 * SdfMeshTier.HandFrames; at++) {
            bake.ObserveResidency(rig.Engine);
            Assert.True(previous.Drawn);
            Assert.False(next.Drawn);
            Assert.True(rig.Engine.MeshStands(meshes[0]));
            Assert.False(rig.Engine.DrawsAwaitMeshes);
        }
        Assert.True(Exchange(bake, rig.Engine, run.Dresser), rig.Engine.DescribeLanding());
        Assert.False(previous.Drawn);
        Assert.True(next.Drawn);
        Assert.Equal(upload, account.ReadAdmission(PhysicalMemory.Host).Retired);
        RenderRootCut(rig, run.Dresser.Dress(frame));
        bake.ObserveResidency(rig.Engine);
        Assert.True(rig.Engine.MeshStands(meshes[1]));
        Assert.True(rig.Engine.MeshStands(meshes[2]));
        Assert.False(rig.Engine.DrawsAwaitMeshes);
        _ = ServiceRetirements(rig.Engine);
        var after = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal((baseline.Promised, 0L), (after.Promised, after.Retired));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    public void ARefusedStoredArrivalRetriesOnlyWithRoomOrOnACheaperStoredTier(bool scratch, bool recover, bool warm) {
        using var directory = new TemporaryDirectory(prefix: "puck-stored-arrival-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        account.SetAuthoringOnPlayBar(true);
        var store = new SdfMeshStore(directory.PathOf("meshes"), time: clock) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var rig = new Rig(slots: 1, selector: new SdfResidencySelector(account, PhysicalMemory.Device, clock), clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Identity = new(7), Residency = "stored-arrival",
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Stored },
            PlannedTier = static group => group.FloorTier,
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        var (program, _) = Program([Shapes[2]]);
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [], 100f, static (selector, dynamic) => new SdfMeshBakeGroup(selector, dynamic)));
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var mesh = HostDraw("stored", 0f).Mesh;
        Assert.True(group.CoarsestTier >= group.FloorTier + 2);
        var floor = group.SealedAt(group.FloorTier)!.Value;
        var cheaper = group.SealedAt(group.FloorTier + 2)!.Value;
        Assert.True(store.Write(7, floor, mesh, group.MaterialOrder));
        Assert.True(store.Write(7, cheaper, mesh, group.MaterialOrder));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        // A different residency can already hold the cheaper mesh through a cache trim.
        SdfMesh? shared = null;
        if (warm) {
            Assert.True(bake.Library.TryLoad(7, cheaper, group.MaterialOrder, out shared, out var refusal, out _), refusal);
            Assert.NotNull(shared);
        }
        try { Exercise(); }
        finally { shared?.Release(); }

        void Exercise() {
            account.SetHostBar(1);
            using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace);
            if (scratch) {
                Assert.True(other.TryReserveWithin(1, TimeSpan.Zero, new Puck.Abstractions.Waiting.WaitReason("law", "room")));
            }
            TestLiveness.Until(reason: bake.Describe, step: () => {
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(rig.Engine);
                return bake.Describe().Contains("reloads-held=1 ", StringComparison.Ordinal);
            });

            // Unrelated changes to RoomEpoch leave the blocked plane just as unaffordable.
            using var noise = account.CreateOwner("noise");
            for (var i = 0; i < 20; i++) {
                noise.Change(1, MemoryBacking.Managed);
                noise.Change(-1, MemoryBacking.Managed);
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(rig.Engine);
            }
            Assert.Contains("loads-declined=1 ", bake.Describe());
            Assert.True(store.Contains(7, floor));
            if (recover) {
                other.ReleaseReservation();
                account.SetHostBar(null);
            } else if (!warm) {
                // The cheaper stored rung's read is refused too, and nothing cheaper is stored: the arrival waits for the
                // room its read needed, pending, and says so, rather than settling with nothing drawn.
                TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(rig.Engine);
                    return bake.Describe().Contains("loads-declined=2 ", StringComparison.Ordinal) && bake.DescribeResidency(100f).Contains("room-wait-arrivals=1 ", StringComparison.Ordinal);
                });
                for (var at = 0; at < 2 * SdfMeshTier.HandFrames; at++) {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(rig.Engine);
                    Assert.True(bake.Pending, bake.DescribeUnsettled());
                }
                Assert.Contains("loaded=0 ", bake.Describe());
                // A lone read can use the headroom. There is still no space for a normal play
                // reservation, but the scratch and the decoded planes now fit together.
                other.ReleaseReservation();
                account.SetHostBar(64L << 20);
                Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).Room);
                for (var at = 0; at < MostAhead && bake.Pending; at++) {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(rig.Engine);
                }
                Assert.Contains("room-wait-arrivals=0 ", bake.DescribeResidency(100f));
            }

            TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(rig.Engine);
                return !bake.Pending;
            });
            var report = bake.Describe();
            Assert.Contains("reloads-held=0 ", report);
            Assert.Contains("dispatches=0 ", report);
            Assert.Contains(recover || warm ? "loads-declined=1 " : "loads-declined=2 ", report);
            Assert.Contains(warm ? "loaded=0 " : "loaded=1 ", report);
            if (warm) { Assert.Same(shared, run.Dresser.Dress(frame).DressedDraws().Single(draw => draw.Mesh is not null).Mesh); }
            Assert.Equal(2, store.EntryPaths().Count);
            Assert.Equal(0L, run.Bake.Library.LostRevision);
        }
    }

    [Fact]
    public void FirstLandingHidesAbsentGeometryUntilItsFloorStands() {
        using var rig = new Rig(slots: 1);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { Residency = "first-floor", PlannedTier = group => group.CoarsestTier });
        var bake = run.Bake;
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(shapes[0].Center + 2f * Vector3.UnitZ)]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        _ = run.Dresser.Dress(frame);
        bake.ObserveResidency(rig.Engine);
        Assert.True(MissingVisibleMeshes(bake));
        var landing = rig.Engine.PassValues.LandingReach;
        Assert.NotNull(landing);
        Assert.InRange(landing.Value, 0f, 2f);
        Assert.Equal(float.PositiveInfinity, rig.Engine.Grant.ResidentReach);
        ObserveCoverage(bake, null, withheld: true);
        ObserveCoverage(bake, landing, withheld: false);
        Assert.Contains("haze-frames=1 holes=0 hole-frames=0", bake.DescribeFloors());

        Drive(bake, run.Dresser, frame, materials, shapes);
        LandRootCut(rig, run.Dresser.Dress(frame));
        bake.ObserveResidency(rig.Engine);
        Assert.Null(rig.Engine.PassValues.LandingReach);
        Assert.False(MissingVisibleMeshes(bake));
        Assert.Contains("holes=0 hole-frames=0", bake.DescribeFloors());
    }

    [Fact]
    public void ARefusedStoredDetailLeavesItsStandingFloorAndEndsTheHandoff() {
        using var directory = new TemporaryDirectory(prefix: "puck-stored-detail-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        account.SetAuthoringOnPlayBar(true);
        var store = new SdfMeshStore(directory.PathOf("meshes"), time: clock) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var rig = new Rig(slots: 1, selector: new SdfResidencySelector(account, PhysicalMemory.Device, clock), clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Identity = new(7), Residency = "stored-detail",
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Stored },
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        var (program, _) = Program([Shapes[2]]);
        var group = Assert.Single(SdfMeshBakeGroup.Plan(program, [], 100f, static (selector, dynamic) => new SdfMeshBakeGroup(selector, dynamic)));
        var at = Shapes[2].Center;
        var mesh = new SdfMesh(new Vector3[] { at, at + Vector3.UnitX * 0.2f, at + Vector3.UnitY * 0.2f }, new uint[] { 0, 1, 2 });
        for (var tier = group.FinestTier; tier <= group.FloorTier; tier++) {
            Assert.True(store.Write(7, group.SealedAt(tier)!.Value, mesh, group.MaterialOrder));
        }

        // Only the floor is warm. Its first detail still has to take the finer entry from disk.
        Assert.True(bake.Library.TryLoad(7, group.SealedAt(group.FloorTier)!.Value, group.MaterialOrder, out var cached, out var refusal, out var declined), refusal);
        Assert.False(declined);
        Assert.NotNull(cached);
        cached.Release();
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        var first = run.Dresser.Dress(frame);
        var floor = first.DressedDraws().Single(draw => draw.Mesh is not null).Mesh;
        Assert.NotNull(floor);
        LandRootCut(rig, first);
        bake.ObserveResidency(rig.Engine);
        Assert.True(rig.Engine.MeshStands(floor));

        account.SetHostBar(1);
        TestLiveness.Within(512, building: () => bake.WorkingGroups > 0 && !bake.Describe().Contains("reloads-held=1 ", StringComparison.Ordinal),
            reason: () => $"{bake.Describe()} {bake.DescribeFloors()} {bake.DescribeResidency(100f)}", step: () => {
            var dressed = run.Dresser.Dress(frame);
            Assert.Same(floor, dressed.DressedDraws().Single(draw => draw.Mesh is not null).Mesh);
            bake.ObserveResidency(rig.Engine);
            return !bake.Pending && !bake.IrradiancePending && bake.DetailSettled &&
                bake.Describe().Contains("loads-declined=1 ", StringComparison.Ordinal);
        });
        Assert.True(rig.Engine.MeshStands(floor));
        Assert.Contains("reloads-held=0 ", bake.Describe());
        Assert.Contains("dispatches=0 ", bake.Describe());
        Assert.Contains("holes=0 hole-frames=0 ", bake.DescribeFloors());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARefusedColdBakeReturnsItsStandingFloorAndUnblocksLighting(bool includeAuthoring) {
        using var scratch = new TemporaryDirectory(prefix: "puck-refused-copy-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        var store = new SdfMeshStore(scratch.PathOf("meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(TotalBytes: 256L << 30, AvailableBytes: 14L << 30)) { Account = account };
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()),
            Identity = new(7), Residency = "refused-copy",
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        SdfMesh? floor = null;
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);
            if (dressed.DressedDraws().FirstOrDefault().Mesh is { } surface) {
                floor = surface;
                LandRootCut(rig, dressed);
                bake.ObserveResidency(rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            return false;
        });
        Assert.NotNull(floor);
        Assert.True(rig.Engine.MeshStands(floor));
        // Offline authoring can finish and meet refusal at publication. The same
        // run under a profile has to give up the workspace itself.
        account.SetHostBar(1, includeAuthoring: includeAuthoring);
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);
            Assert.Same(floor, dressed.DressedDraws().Single(draw => draw.Mesh is not null).Mesh);
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            bake.ObserveResidency(rig.Engine);
            return !bake.Pending && !bake.IrradiancePending && bake.DetailSettled;
        });
        var report = bake.DescribeResidency(100f);
        Assert.Contains(includeAuthoring ? "workspace-refusals=1 parked-stages=0" : "copy-refusals=1 parked-copies=0 ", report);
        Assert.Contains("holes=0 hole-frames=0 ", bake.DescribeFloors());
        Assert.True(rig.Engine.MeshStands(floor));
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
    }

    // No process sample or low-memory signal from the test runner changes the profile under test.
    private static MemoryAccount ShortfallAccount() => new(availablePhysicalBytes: static () => 8L << 30,
        installedPhysicalBytes: 16L << 30, lowMemorySignaled: static () => false, processUsage: static () => (0L, 0L));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnArrivalRefusedRoomAtItsCoarsestRungLandsOnceTheRoomReturns(bool exceedsCapacity) {
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Identity = new(7), Residency = "room-wait", PlannedTier = static group => group.CoarsestTier,
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        // With one byte even an empty pool cannot admit the window. The other bar
        // has room once the one competing authoring job returns its slot.
        account.SetHostBar(exceedsCapacity ? 1 : 1L << 30, includeAuthoring: true);
        using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        if (!exceedsCapacity) { Assert.True(other.TryReserve(480L << 20)); }
        TestLiveness.Until(reason: () => bake.DescribeResidency(100f), step: () => {
            Step();
            return bake.DescribeResidency(100f).Contains("workspace-refusals=1 ", StringComparison.Ordinal);
        });
        for (var at = 0; at < MostAhead; at++) { Step(); }
        Assert.False(bake.DrawsOwn);
        // While the room is short the arrival reads pending, never a finished bake with a hole in it.
        Assert.True(bake.Pending);
        var report = bake.DescribeResidency(100f);
        if (exceedsCapacity) {
            Assert.Contains("capacity-refused=1 ", report);
            Assert.Contains($"tier=8 request=Readback allowance=Authoring need={SdfMeshPathBake.ReadbackBytes}B capacity=1B", report);
            Assert.Contains("exceeds host capacity", bake.DescribeUnsettled());
        } else {
            Assert.Contains("capacity-refused=0 ", report);
            Assert.Contains("wait for host room", bake.DescribeUnsettled());
        }

        // The room returns. Nothing else changes: no demand, program or camera moves.
        // Even a bar below the usual 512 MiB headroom admits this pair alone.
        if (exceedsCapacity) { account.SetHostBar(256L << 20, includeAuthoring: true); }
        else { other.ReleaseReservation(); }
        var staged = !exceedsCapacity;
        var frames = 0;
        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;
            Step();
            if (!staged && bake.DescribeResidency(100f).Contains("request=Landing", StringComparison.Ordinal)) {
                Assert.Contains("allowance=Play need=4B capacity=0B", bake.DescribeResidency(100f));
                Assert.True(bake.Pending);
                account.SetHostBar(null);
                staged = true;
            }
            if (staged && bake.DrawsOwn && !bake.Pending) { return true; }
            Assert.True(++frames < 8 * MostAhead, $"No mesh within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}");
            // A stage on the pool publishes at a later frame: wait for it rather than count frames past it.
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250)); }
            return false;
        });
        var landed = run.Dresser.Dress(frame);
        LandRootCut(rig, landed);
        bake.ObserveResidency(rig.Engine);
        Assert.True(rig.Engine.MeshStands(landed.DressedDraws().Single(draw => draw.Mesh is not null).Mesh));
        Assert.Contains($"room-waits=0 room-resumed={(exceedsCapacity ? 2 : 1)} ", bake.DescribeResidency(100f));
        Assert.Contains("capacity-refused=0 ", bake.DescribeResidency(100f));

        void Step() {
            var dressed = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            RenderRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
        }
    }
    // A detail the host refused room for leaves its floor drawing and is asked again once the room returns, though no
    // demand moves: the refusal declines the rung until the room holds its peak, not until the camera asks another.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADetailRefusedRoomIsAskedAgainOnceTheRoomReturns(bool includeAuthoring) {
        using var scratch = new TemporaryDirectory(prefix: "puck-room-detail-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        var store = new SdfMeshStore(scratch.PathOf("meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(TotalBytes: 256L << 30, AvailableBytes: 14L << 30)) { Account = account };
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()),
            Identity = new(7), Residency = "room-detail",
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        SdfMesh? floor = null;
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);
            if (dressed.DressedDraws().FirstOrDefault().Mesh is { } surface) {
                floor = surface;
                LandRootCut(rig, dressed);
                bake.ObserveResidency(rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            return false;
        });
        Assert.NotNull(floor);
        account.SetHostBar(1, includeAuthoring: includeAuthoring);
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            Step();
            return !bake.Pending && !bake.IrradiancePending && bake.DetailSettled;
        });
        Assert.Same(floor, run.Dresser.Dress(frame).DressedDraws().Single(draw => draw.Mesh is not null).Mesh);
        var refused = bake.DescribeResidency(100f);

        // The room returns. Nothing else changes: no demand, program or camera moves.
        account.SetHostBar(256L << 20, includeAuthoring: includeAuthoring);
        var frames = 0;
        var stagingRefused = false;
        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;
            Step();
            if (!stagingRefused && bake.DescribeResidency(100f).Contains("request=Landing", StringComparison.Ordinal)) {
                Assert.True(rig.Engine.MeshStands(floor));
                Assert.Contains("allowance=Play need=4B capacity=0B", bake.DescribeResidency(100f));
                account.SetHostBar(null);
                stagingRefused = true;
            }
            // The detail draws beside the floor it keeps, so some dressed mesh is not the floor.
            var detail = run.Dresser.Dress(frame).DressedDraws().Any(draw => (draw.Mesh is { } mesh) && !ReferenceEquals(mesh, floor));
            if (detail && !bake.Pending && bake.DetailSettled) { return true; }
            Assert.True(++frames < 16 * MostAhead, $"No detail within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}");
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250)); }
            return false;
        });
        Assert.Contains(includeAuthoring ? "request=Readback" : "request=Publication", refused);
        Assert.Contains("capacity-refused=1 ", refused);
        Assert.True(stagingRefused);
        Assert.Contains("room-waits=0 room-resumed=2 ", bake.DescribeResidency(100f));

        void Step() {
            var dressed = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            RenderRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
        }
    }
    // Only a permanent capacity limit lets a covered ladder settle. Both waits survive until room returns.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALadderRungRefusedRoomIsFilledOnceTheRoomReturns(bool exceedsCapacity) {
        using var scratch = new TemporaryDirectory(prefix: "puck-room-ladder-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        var store = new SdfMeshStore(scratch.PathOf("meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(TotalBytes: 256L << 30, AvailableBytes: 64L << 30)) { Account = account };
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Ladder },
            Identity = new(7), Residency = "room-ladder", PlannedTier = static group => group.CoarsestTier,
        });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);
            if (dressed.DressedDraws().FirstOrDefault().Mesh is not null) {
                RenderRootCut(rig, dressed);
                bake.ObserveResidency(rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            return false;
        });
        // The first mesh is already staged. Deny the next readback window.
        account.SetHostBar(exceedsCapacity ? SdfMeshPathBake.ReadbackBytes / 2 : 1L << 30, includeAuthoring: true);
        using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        if (!exceedsCapacity) { Assert.True(other.TryReserve(480L << 20)); }
        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}", step: () => {
            Step();
            return !bake.DescribeResidency(100f).Contains(" workspace-refusals=0 ", StringComparison.Ordinal);
        });
        for (var at = 0; at < 2 * MostAhead; at++) {
            Step();
            if (!exceedsCapacity) { Assert.False(bake.DetailSettled, bake.DescribeUnsettled()); }
        }
        Assert.True(bake.DetailSettled == exceedsCapacity, bake.DescribeUnsettled());
        Assert.True(bake.DrawsOwn);
        var whileShort = bake.DescribeResidency(100f);
        Assert.True(SdfMeshStore.WaitForWrites(TestLiveness.Bound));
        var storedWhileShort = store.EntryPaths().Count;

        // The room returns. Nothing else changes: no demand, program or camera moves.
        if (exceedsCapacity) { account.SetHostBar(null); }
        else { other.ReleaseReservation(); }
        var frames = 0;
        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;
            Step();
            if (!bake.Pending && bake.DetailSettled && !bake.Filling) { return true; }
            Assert.True(++frames < 64 * MostAhead, $"The ladder did not fill within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(100f)}");
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250)); }
            return false;
        });
        Assert.True(SdfMeshStore.WaitForWrites(TestLiveness.Bound));
        // The rung refused while the room was short, and those below it, stand in the store now.
        Assert.True(store.EntryPaths().Count > storedWhileShort, $"{store.EntryPaths().Count} entries against {storedWhileShort} while short");
        Assert.Contains(" room-refusals=", whileShort);
        Assert.DoesNotContain(" room-refusals=0 ", whileShort);
        // The same group can also owe a finer draw. The ladder request survives
        // while that replacement temporarily takes the group's place.
        if (exceedsCapacity) { Assert.Contains("exceeds host capacity group=-1 tier=7 request=Readback", whileShort); }
        else { Assert.Contains("capacity-refused=0 ", whileShort); }
        Assert.Contains("capacity-refused=0 ", bake.DescribeResidency(100f));
        Assert.DoesNotContain("ladder incomplete", bake.DescribeUnsettled());

        void Step() {
            var dressed = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch, Answer(batch, materials, shapes)); }
            RenderRootCut(rig, dressed);
            bake.ObserveResidency(rig.Engine);
        }
    }
    // The frames a refused product waits in its exchange window before it gives its work up (SdfMeshPathBake.MostAheadFrames).
    private const int MostAhead = 4 * SdfMeshTier.HandFrames;

    [Fact]
    public void AOneBufferHostCapLandsEverySliceAndReturnsTheReservation() {
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        var vertices = Enumerable.Range(0, 4096).Select(i => new Vector3(i, i % 2, i % 3)).ToArray();
        var mesh = new SdfMesh(vertices, new uint[] { 0, 1, 2, 2, 3, 0 }, triangleMaterials: new uint[] { 0, 1 },
            normals: Enumerable.Repeat(Vector3.UnitY, vertices.Length).ToArray(),
            members: new[] { new SdfMeshMember(0, Vector3.Zero, Quaternion.Identity) },
            vertexMembers: new byte[vertices.Length]) {
            Levels = [new SdfMeshLevel(new uint[] { 2, 3, 0 }, new uint[] { 1 }, 0.25f)],
            Clusters = new SdfMeshClusters([vertices[0], vertices[2]], [vertices[2], vertices[3]], [1, 1]),
        };
        var draw = HostDraw("sliced", 0) with { Mesh = mesh, FrameSlot = 0 };
        var baseline = account.ReadAdmission(PhysicalMemory.Host);
        // An odd word count cuts through packed vertices and four-word skin records.
        const int SliceBytes = 4093 * sizeof(uint);
        account.SetBudget(account.Headroom + baseline.Held + baseline.Promised + SliceBytes);
        var total = SdfMeshRegion.WordsOf(mesh);
        var bytes = total * sizeof(uint);
        Assert.True(bytes > 2 * SliceBytes);
        rig.Land(0f, [draw]);
        rig.Engine.GpuWork.Pump(rig.Engine);

        var report = rig.Engine.DescribeLanding();
        Assert.Contains($"landing-jobs={(bytes + SliceBytes - 1) / SliceBytes} ", report);
        Assert.Contains($"landing-most={SliceBytes}B ", report);
        Assert.Contains($"landing-bytes={bytes}B ", report);
        Assert.Contains("landing-stale=0 ", report);
        Assert.Contains("owed=0B ", report);
        Assert.True(rig.Engine.MeshStands(mesh));
        Assert.True(Placement(rig.Engine.MeshStore, mesh, out var layout));
        var actual = MemoryMarshal.Cast<byte, uint>(rig.Gpu.DeviceLocalOf(part: "mesh-region").AsSpan()).Slice(layout.VertexWord, total);
        var expected = new uint[total];
        using var held = mesh.Hold();
        SdfMeshRegion.WriteMesh(in held, layout with {
            VertexWord = 0, MaterialWord = layout.MaterialWord - layout.VertexWord,
            IndexWord = layout.IndexWord - layout.VertexWord, SkinWord = layout.SkinWord - layout.VertexWord,
        }, expected);
        Assert.Equal(expected, actual.ToArray());
        var after = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal((baseline.Held, baseline.Promised, 0L), (after.Held, after.Promised, after.OverLimit));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AColdBakeLandsUnderAHostCapWithoutWaitingForStoreSpace(bool writable) {
        using var scratch = new TemporaryDirectory(prefix: "puck-cold-landing-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        account.SetBudget(account.Headroom + (4L << 20));
        var space = new HostVolumeReading(TotalBytes: 256L << 30, AvailableBytes: (writable ? 17L : 14L) << 30);
        var store = new SdfMeshStore(scratch.PathOf("meshes"), readVolume: _ => space, time: clock) { Account = account };
        var allocator = new SystemAllocator();
        var selector = new SdfResidencySelector(account, PhysicalMemory.Device, clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account, Library = new SdfMeshLibrary(store, allocator: allocator),
            Identity = new(7), Residency = "cold-landing",
        });
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(0.125f) }];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(8f, 0.5f, 2f))]) { FarDistance = 100f };
        var bake = run.Bake;
        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        Assert.Empty(store.EntryPaths());
        TestLiveness.Until(step: () => {
            Drive(bake, run.Dresser, frame, materials, shapes);
            return bake.DetailSettled && bake.DescribeFloors().Contains("trace-judging=0 ", StringComparison.Ordinal);
        }, reason: bake.DescribeFloors);

        var settled = run.Dresser.Dress(frame);
        var rows = settled.DressedDraws();
        var detail = rows.Single(row => row.Band.Role == SdfMeshBandRole.Fine);
        var floor = rows.Single(row => row.Band.IsFloor);
        Assert.True(detail.Tier < floor.Tier);
        LandRootCut(rig, settled);
        bake.ObserveResidency(rig.Engine);
        rig.Engine.GpuWork.Pump(rig.Engine);
        Assert.True(rig.Engine.MeshStands(floor.Mesh));
        Assert.True(rig.Engine.MeshStands(detail.Mesh));
        Assert.Contains("owed=0B ", rig.Engine.DescribeLanding());
        Assert.True(SdfMeshStore.WaitForWrites(TestLiveness.Bound));
        if (writable) {
            Assert.Contains("store-finished-skipped=0 ", store.DescribeReads());
            var plan = Assert.Single(SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, frame.FarDistance,
                static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), tier: _ => detail.Tier));
            using var fresh = new SdfMeshLibrary(store, allocator: allocator);
            Assert.True(fresh.TryLoad(7, plan.Sealed, plan.MaterialOrder, out var reused, out var refusal, out _), refusal);
            try { Assert.Equal(detail.Mesh.TriangleCount, reused!.TriangleCount); }
            finally { reused?.Release(); }
            return;
        }

        Assert.Empty(store.EntryPaths());
        Assert.Contains("store-volume-shortfall=2147483648B", store.DescribeReads());
        Assert.Contains("store-finished-written=0 ", store.DescribeReads());
        Assert.DoesNotContain("store-finished-skipped=0 ", store.DescribeReads());
        // Keep the whole admitted roster but leave no room even for the next staging word. No
        // disk read, larger cap, device pressure or camera movement can bail this handoff out.
        var held = account.ReadAdmission(PhysicalMemory.Host);
        account.SetBudget(account.Headroom + held.Held + held.Promised);
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).Room);
        Assert.Equal(0L, selector.Excess);
        var extra = HostDraw("arrival", 8f);
        var arrived = frame with { MeshDraws = [extra], MeshDrawsRevision = 1 };
        RenderRootCut(rig, run.Dresser.Dress(arrived));
        Assert.True(rig.Engine.RefusesMesh(extra.Mesh), rig.Engine.DescribeLanding());
        Assert.True(rig.Engine.MeshStands(detail.Mesh));
        Assert.True(rig.Engine.MeshStands(floor.Mesh));
        Assert.True(account.ReadAdmission(PhysicalMemory.Host).Refusals > held.Refusals);
        bake.ObserveResidency(rig.Engine);

        TestLiveness.Within(frames: 64, building: () => rig.Engine.MeshesPacking,
            reason: () => $"{rig.Engine.MeshResidencyPending()} {rig.Engine.DescribeLanding()} {bake.DescribeUnsettled()} lighting pending={bake.IrradiancePending}", step: () => {
            clock.Advance(VirtualClock.Frame);
            RenderRootCut(rig, run.Dresser.Dress(arrived));
            _ = ServiceRetirements(rig.Engine);
            bake.ObserveResidency(rig.Engine);
            Assert.True(rig.Engine.MeshStands(floor.Mesh));
            Assert.False(MissingVisibleMeshes(bake));
            return rig.Engine.MeshesResident && !bake.IrradiancePending && !bake.Pending;
        });
        Assert.True(rig.Engine.MeshStands(extra.Mesh));
        Assert.False(rig.Engine.DrawsAwaitMeshes);
        Assert.Contains(" evicted=1 ", bake.DescribeFloors());
        Assert.Contains("holes=0 hole-frames=0 ", bake.DescribeFloors());
        Assert.Contains("owed=0B ", rig.Engine.DescribeLanding());
        Assert.Contains("landing-blocked=0B ", rig.Engine.DescribeLanding());
        Assert.Empty(store.EntryPaths());
        var after = account.ReadAdmission(PhysicalMemory.Host);
        Assert.True(after.Held < held.Held);
        Assert.Equal(0L, after.OverLimit);
        Assert.Equal(0L, after.AuthoringPromised);
    }
}
