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
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 3, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = static group => group.FloorTier });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        var program = FormsProgram();
        var owner = new object();
        var previous = new SdfMeshForm(Owner: owner) { Drawn = true };
        var next = new SdfMeshForm(Owner: owner);
        var frame = FormsFrame(drew: previous, named: next, program: program) with { Views = [ViewAt(new Vector3(x: 0f, y: 0f, z: 3f))] };
        var meshes = new SdfMesh[3];

        foreach (var group in SdfMeshBakeGroup.Plan(program, FormPoses, frame.FarDistance,
            static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), tier: static group => group.FloorTier)) {
            var vertices = new Vector3[((group.Slot == 0) ? 64 : 3)];

            vertices[1] = Vector3.UnitX;
            vertices[2] = Vector3.UnitY;
            var mesh = new SdfMesh(vertices, new uint[] { 0, 1, 2 });

            meshes[group.Slot] = bake.Library.Store(group.Sealed, mesh, group.MaterialOrder);
        }
        rig.Engine.UploadProgram(program);
        rig.Engine.ForceMeshLimit(bytes: ((ulong)SdfMeshRegion.PlacedBytesOf(mesh: meshes[0])));
        LandRootCut(rig: rig, frame: run.Dresser.Dress(frame));
        rig.Engine.GpuWork.Pump(rig.Engine);
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: meshes[0]));
        Assert.True(condition: rig.Engine.RefusesAhead(mesh: meshes[1]));
        Assert.True(condition: rig.Engine.RefusesAhead(mesh: meshes[2]));
        var baseline = account.ReadAdmission(pool: PhysicalMemory.Host);

        account.SetBudget(bytes: ((account.Headroom + baseline.Held) + baseline.Promised));
        Assert.False(condition: Exchange(bake: bake, tables: rig.Engine, dresser: run.Dresser));
        Assert.Contains(expectedSubstring: "exchange-refusals=1 ", actualString: rig.Engine.DescribeLanding());
        Assert.True(condition: rig.Engine.MeshStands(mesh: meshes[0]));
        Assert.Equal(expected: baseline.Promised, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Promised);

        var upload = (SdfMeshRegion.PlacedBytesOf(mesh: meshes[1]) + SdfMeshRegion.PlacedBytesOf(mesh: meshes[2]));

        account.SetBudget(bytes: (((account.Headroom + baseline.Held) + baseline.Promised) + upload));
        Assert.False(condition: Exchange(bake: bake, tables: rig.Engine, dresser: run.Dresser));
        TestLiveness.Until(reason: rig.Engine.DescribeLanding,
            step: () => rig.Engine.DescribeLanding().Contains(comparisonType: StringComparison.Ordinal, value: "exchange-packed=1 "));
        // Keep the pack waiting longer than the refusal interval. The old rows and all staged
        // bytes still belong to this exchange until the frame queue accepts its whole copy.
        for (var at = 0; (at < (5 * SdfMeshTier.HandFrames)); at++) {
            bake.ObserveResidency(tables: rig.Engine);
            Assert.True(condition: previous.Drawn);
            Assert.False(condition: next.Drawn);
            Assert.True(condition: rig.Engine.MeshStands(mesh: meshes[0]));
            Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        }
        Assert.True(condition: Exchange(bake: bake, tables: rig.Engine, dresser: run.Dresser), userMessage: rig.Engine.DescribeLanding());
        Assert.False(condition: previous.Drawn);
        Assert.True(condition: next.Drawn);
        Assert.Equal(expected: upload, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Retired);
        RenderRootCut(rig: rig, frame: run.Dresser.Dress(frame));
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: meshes[1]));
        Assert.True(condition: rig.Engine.MeshStands(mesh: meshes[2]));
        Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        _ = ServiceRetirements(tables: rig.Engine);
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Equal(expected: (baseline.Promised, 0L), actual: (after.Promised, after.Retired));
    }
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [Theory]
    public void ARefusedStoredArrivalRetriesOnlyWithRoomOrOnACheaperStoredTier(bool scratch, bool recover, bool warm) {
        using var directory = new TemporaryDirectory(prefix: "puck-stored-arrival-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();

        account.SetAuthoringOnPlayBar(onPlayBar: true);
        var store = new SdfMeshStore(directory.PathOf(name: "meshes"), time: clock) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var rig = new Rig(slots: 1, selector: new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock), clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Identity = new(value: 7),
            Residency = "stored-arrival",
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Stored },
            PlannedTier = static group => group.FloorTier,
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        var (program, _) = Program([Shapes[2]]);
        var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, [], 100f, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var mesh = HostDraw(identity: "stored", x: 0f).Mesh;

        Assert.True(condition: (group.CoarsestTier >= (group.FloorTier + 2)));
        var floor = group.SealedAt(tier: group.FloorTier)!.Value;
        var cheaper = group.SealedAt(tier: (group.FloorTier + 2))!.Value;

        Assert.True(condition: store.Write(7, floor, mesh, group.MaterialOrder));
        Assert.True(condition: store.Write(7, cheaper, mesh, group.MaterialOrder));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        // A different residency can already hold the cheaper mesh through a cache trim.
        SdfMesh? shared = null;

        if (warm) {
            Assert.True(condition: bake.Library.TryLoad(7, cheaper, group.MaterialOrder, out shared, out var refusal, out _), userMessage: refusal);
            Assert.NotNull(@object: shared);
        }
        try { Exercise(); } finally { shared?.Release(); }

        void Exercise() {
            account.SetHostBar(1);
            using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace);

            if (scratch) {
                Assert.True(condition: other.TryReserveWithin(peak: 1, patience: TimeSpan.Zero, reason: new Puck.Abstractions.Waiting.WaitReason(Subsystem: "law", WaitsFor: "room")));
            }
            TestLiveness.Until(reason: bake.Describe, step: () => {
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(tables: rig.Engine);
                return bake.Describe().Contains(comparisonType: StringComparison.Ordinal, value: "reloads-held=1 ");
            });

            // Unrelated changes to RoomEpoch leave the blocked plane just as unaffordable.
            using var noise = account.CreateOwner("noise");

            for (var i = 0; (i < 20); i++) {
                noise.Change(backing: MemoryBacking.Managed, bytes: 1);
                noise.Change(backing: MemoryBacking.Managed, bytes: -1);
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(tables: rig.Engine);
            }
            Assert.Contains(expectedSubstring: "loads-declined=1 ", actualString: bake.Describe());
            Assert.True(condition: store.Contains(geometry: floor, identity: 7));
            if (recover) {
                other.ReleaseReservation();
                account.SetHostBar(null);
            } else if (!warm) {
                // The cheaper stored rung's read is refused too, and nothing cheaper is stored: the arrival waits for the
                // room its read needed, pending, and says so, rather than settling with nothing drawn.
                TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(tables: rig.Engine);
                    return (bake.Describe().Contains(comparisonType: StringComparison.Ordinal, value: "loads-declined=2 ") && bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "room-wait-arrivals=1 "));
                });
                for (var at = 0; (at < (2 * SdfMeshTier.HandFrames)); at++) {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(tables: rig.Engine);
                    Assert.True(condition: bake.Pending, userMessage: bake.DescribeUnsettled());
                }
                Assert.Contains(expectedSubstring: "loaded=0 ", actualString: bake.Describe());
                // A lone read can use the headroom. There is still no space for a normal play
                // reservation, but the scratch and the decoded planes now fit together.
                other.ReleaseReservation();
                account.SetHostBar((64L << 20));
                Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Room);
                for (var at = 0; ((at < MostAhead) && bake.Pending); at++) {
                    _ = run.Dresser.Dress(frame);
                    bake.ObserveResidency(tables: rig.Engine);
                }
                Assert.Contains(expectedSubstring: "room-wait-arrivals=0 ", actualString: bake.DescribeResidency(radius: 100f));
            }

            TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
                _ = run.Dresser.Dress(frame);
                bake.ObserveResidency(tables: rig.Engine);
                return !bake.Pending;
            });
            var report = bake.Describe();

            Assert.Contains(actualString: report, expectedSubstring: "reloads-held=0 ");
            Assert.Contains(actualString: report, expectedSubstring: "dispatches=0 ");
            Assert.Contains(actualString: report, expectedSubstring: ((recover || warm) ? "loads-declined=1 " : "loads-declined=2 "));
            Assert.Contains(actualString: report, expectedSubstring: (warm ? "loaded=0 " : "loaded=1 "));
            if (warm) { Assert.Same(expected: shared, actual: run.Dresser.Dress(frame).DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh); }
            Assert.Equal(expected: 2, actual: store.EntryPaths().Count);
            Assert.Equal(expected: 0L, actual: run.Bake.Library.LostRevision);
        }
    }
    [Fact]
    public void FirstLandingHidesAbsentGeometryUntilItsFloorStands() {
        using var rig = new Rig(slots: 1);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = group => group.CoarsestTier, Residency = "first-floor" });
        var bake = run.Bake;
        Shape[] shapes = [Shapes[2]];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt((shapes[0].Center + (2f * Vector3.UnitZ)))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        _ = run.Dresser.Dress(frame);
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: MissingVisibleMeshes(bake: bake));
        var landing = rig.Engine.PassValues.LandingReach;

        Assert.NotNull(value: landing);
        Assert.InRange(actual: landing.Value, low: 0f, high: 2f);
        Assert.Equal(expected: float.PositiveInfinity, actual: rig.Engine.Grant.ResidentReach);
        ObserveCoverage(bake, null, withheld: true);
        ObserveCoverage(bake, landing, withheld: false);
        Assert.Contains(expectedSubstring: "haze-frames=1 holes=0 hole-frames=0", actualString: bake.DescribeFloors());

        Drive(bake, run.Dresser, frame, materials, shapes);
        LandRootCut(rig: rig, frame: run.Dresser.Dress(frame));
        bake.ObserveResidency(tables: rig.Engine);
        Assert.Null(value: rig.Engine.PassValues.LandingReach);
        Assert.False(condition: MissingVisibleMeshes(bake: bake));
        Assert.Contains(expectedSubstring: "holes=0 hole-frames=0", actualString: bake.DescribeFloors());
    }
    [Fact]
    public void ARefusedStoredDetailLeavesItsStandingFloorAndEndsTheHandoff() {
        using var directory = new TemporaryDirectory(prefix: "puck-stored-detail-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();

        account.SetAuthoringOnPlayBar(onPlayBar: true);
        var store = new SdfMeshStore(directory.PathOf(name: "meshes"), time: clock) { Account = account, WorkspacePatience = TimeSpan.Zero };
        using var rig = new Rig(slots: 1, selector: new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock), clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Identity = new(value: 7),
            Residency = "stored-detail",
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Stored },
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        var (program, _) = Program([Shapes[2]]);
        var group = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, [], 100f, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)));
        var at = Shapes[2].Center;
        var mesh = new SdfMesh(new Vector3[] { at, (at + (Vector3.UnitX * 0.2f)), (at + (Vector3.UnitY * 0.2f)) }, new uint[] { 0, 1, 2 });

        for (var tier = group.FinestTier; (tier <= group.FloorTier); tier++) {
            Assert.True(condition: store.Write(7, group.SealedAt(tier: tier)!.Value, mesh, group.MaterialOrder));
        }

        // Only the floor is warm. Its first detail still has to take the finer entry from disk.
        Assert.True(condition: bake.Library.TryLoad(7, group.SealedAt(tier: group.FloorTier)!.Value, group.MaterialOrder, out var cached, out var refusal, out var declined), userMessage: refusal);
        Assert.False(condition: declined);
        Assert.NotNull(@object: cached);
        cached.Release();
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        var first = run.Dresser.Dress(frame);
        var floor = first.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh;

        Assert.NotNull(@object: floor);
        LandRootCut(frame: first, rig: rig);
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor));

        account.SetHostBar(1);
        TestLiveness.Within(512, building: () => ((bake.WorkingGroups > 0) && !bake.Describe().Contains(comparisonType: StringComparison.Ordinal, value: "reloads-held=1 ")),
            reason: () => $"{bake.Describe()} {bake.DescribeFloors()} {bake.DescribeResidency(radius: 100f)}", step: () => {
                var dressed = run.Dresser.Dress(frame);

                Assert.Same(expected: floor, actual: dressed.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh);
                bake.ObserveResidency(tables: rig.Engine);
                return (!bake.Pending && !bake.IrradiancePending && bake.DetailSettled &&
                    bake.Describe().Contains(comparisonType: StringComparison.Ordinal, value: "loads-declined=1 "));
            });
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor));
        Assert.Contains(expectedSubstring: "reloads-held=0 ", actualString: bake.Describe());
        Assert.Contains(expectedSubstring: "dispatches=0 ", actualString: bake.Describe());
        Assert.Contains(expectedSubstring: "holes=0 hole-frames=0 ", actualString: bake.DescribeFloors());
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ARefusedColdBakeReturnsItsStandingFloorAndUnblocksLighting(bool includeAuthoring) {
        using var scratch = new TemporaryDirectory(prefix: "puck-refused-copy-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        var store = new SdfMeshStore(scratch.PathOf(name: "meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(AvailableBytes: (14L << 30), TotalBytes: (256L << 30))) { Account = account };
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()),
            Identity = new(value: 7),
            Residency = "refused-copy",
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        SdfMesh? floor = null;

        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);

            if (dressed.DressedDraws().FirstOrDefault().Mesh is { } surface) {
                floor = surface;
                LandRootCut(frame: dressed, rig: rig);
                bake.ObserveResidency(tables: rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            return false;
        });
        Assert.NotNull(@object: floor);
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor));
        // Offline authoring can finish and meet refusal at publication. The same
        // run under a profile has to give up the workspace itself.
        account.SetHostBar(1, includeAuthoring: includeAuthoring);
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);

            Assert.Same(expected: floor, actual: dressed.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh);
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            bake.ObserveResidency(tables: rig.Engine);
            return (!bake.Pending && !bake.IrradiancePending && bake.DetailSettled);
        });
        var report = bake.DescribeResidency(radius: 100f);

        Assert.Contains(actualString: report, expectedSubstring: (includeAuthoring ? "workspace-refusals=1 parked-stages=0" : "copy-refusals=1 parked-copies=0 "));
        Assert.Contains(expectedSubstring: "holes=0 hole-frames=0 ", actualString: bake.DescribeFloors());
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor));
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringPromised);
    }

    // No process sample or low-memory signal from the test runner changes the profile under test.
    private static MemoryAccount ShortfallAccount() => new(availablePhysicalBytes: static () => (8L << 30),
        installedPhysicalBytes: (16L << 30), lowMemorySignaled: static () => false, processUsage: static () => (0L, 0L));

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AnArrivalRefusedRoomAtItsCoarsestRungLandsOnceTheRoomReturns(bool exceedsCapacity) {
        var clock = VirtualClock.ForDevice();
        var account = ShortfallAccount();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Identity = new(value: 7),
            Residency = "room-wait",
            PlannedTier = static group => group.CoarsestTier,
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        // With one byte even an empty pool cannot admit the window. The other bar
        // has room once the one competing authoring job returns its slot.
        account.SetHostBar((exceedsCapacity ? 1 : (1L << 30)), includeAuthoring: true);
        using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);

        if (!exceedsCapacity) { Assert.True(condition: other.TryReserve(peak: (480L << 20))); }
        TestLiveness.Until(reason: () => bake.DescribeResidency(radius: 100f), step: () => {
            Step();
            return bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "workspace-refusals=1 ");
        });
        for (var at = 0; (at < MostAhead); at++) { Step(); }
        Assert.False(condition: bake.DrawsOwn);
        // While the room is short the arrival reads pending, never a finished bake with a hole in it.
        Assert.True(condition: bake.Pending);
        var report = bake.DescribeResidency(radius: 100f);

        if (exceedsCapacity) {
            Assert.Contains(actualString: report, expectedSubstring: "capacity-refused=1 ");
            Assert.Contains(actualString: report, expectedSubstring: $"tier=8 request=Readback allowance=Authoring need={SdfMeshPathBake.ReadbackBytes}B capacity=1B");
            Assert.Contains(expectedSubstring: "exceeds host capacity", actualString: bake.DescribeUnsettled());
        } else {
            Assert.Contains(actualString: report, expectedSubstring: "capacity-refused=0 ");
            Assert.Contains(expectedSubstring: "wait for host room", actualString: bake.DescribeUnsettled());
        }

        // The room returns. Nothing else changes: no demand, program or camera moves.
        // Even a bar below the usual 512 MiB headroom admits this pair alone.
        if (exceedsCapacity) { account.SetHostBar((256L << 20), includeAuthoring: true); } else { other.ReleaseReservation(); }
        var staged = !exceedsCapacity;
        var frames = 0;

        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;

            Step();
            if (!staged && bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "request=Landing")) {
                Assert.Contains(expectedSubstring: "allowance=Play need=4B capacity=0B", actualString: bake.DescribeResidency(radius: 100f));
                Assert.True(condition: bake.Pending);
                account.SetHostBar(null);
                staged = true;
            }
            if (staged && bake.DrawsOwn && !bake.Pending) { return true; }
            Assert.True(condition: (++frames < (8 * MostAhead)), userMessage: $"No mesh within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}");
            // A stage on the pool publishes at a later frame: wait for it rather than count frames past it.
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250)); }
            return false;
        });
        var landed = run.Dresser.Dress(frame);

        LandRootCut(frame: landed, rig: rig);
        bake.ObserveResidency(tables: rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: landed.DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh));
        Assert.Contains(expectedSubstring: $"room-waits=0 room-resumed={(exceedsCapacity ? 2 : 1)} ", actualString: bake.DescribeResidency(radius: 100f));
        Assert.Contains(expectedSubstring: "capacity-refused=0 ", actualString: bake.DescribeResidency(radius: 100f));

        void Step() {
            var dressed = run.Dresser.Dress(frame);

            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            RenderRootCut(frame: dressed, rig: rig);
            bake.ObserveResidency(tables: rig.Engine);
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
        var store = new SdfMeshStore(scratch.PathOf(name: "meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(AvailableBytes: (14L << 30), TotalBytes: (256L << 30))) { Account = account };
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()),
            Identity = new(value: 7),
            Residency = "room-detail",
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        SdfMesh? floor = null;

        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);

            if (dressed.DressedDraws().FirstOrDefault().Mesh is { } surface) {
                floor = surface;
                LandRootCut(frame: dressed, rig: rig);
                bake.ObserveResidency(tables: rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            return false;
        });
        Assert.NotNull(@object: floor);
        account.SetHostBar(1, includeAuthoring: includeAuthoring);
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            Step();
            return (!bake.Pending && !bake.IrradiancePending && bake.DetailSettled);
        });
        Assert.Same(expected: floor, actual: run.Dresser.Dress(frame).DressedDraws().Single(predicate: draw => (draw.Mesh is not null)).Mesh);
        var refused = bake.DescribeResidency(radius: 100f);

        // The room returns. Nothing else changes: no demand, program or camera moves.
        account.SetHostBar((256L << 20), includeAuthoring: includeAuthoring);
        var frames = 0;
        var stagingRefused = false;

        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;

            Step();
            if (!stagingRefused && bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: "request=Landing")) {
                Assert.True(condition: rig.Engine.MeshStands(mesh: floor));
                Assert.Contains(expectedSubstring: "allowance=Play need=4B capacity=0B", actualString: bake.DescribeResidency(radius: 100f));
                account.SetHostBar(null);
                stagingRefused = true;
            }
            // The detail draws beside the floor it keeps, so some dressed mesh is not the floor.
            var detail = run.Dresser.Dress(frame).DressedDraws().Any(predicate: draw => ((draw.Mesh is { } mesh) && !ReferenceEquals(objA: mesh, objB: floor)));

            if (detail && !bake.Pending && bake.DetailSettled) { return true; }
            Assert.True(condition: (++frames < (16 * MostAhead)), userMessage: $"No detail within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}");
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250)); }
            return false;
        });
        Assert.Contains(actualString: refused, expectedSubstring: (includeAuthoring ? "request=Readback" : "request=Publication"));
        Assert.Contains(actualString: refused, expectedSubstring: "capacity-refused=1 ");
        Assert.True(condition: stagingRefused);
        Assert.Contains(expectedSubstring: "room-waits=0 room-resumed=2 ", actualString: bake.DescribeResidency(radius: 100f));

        void Step() {
            var dressed = run.Dresser.Dress(frame);

            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            RenderRootCut(frame: dressed, rig: rig);
            bake.ObserveResidency(tables: rig.Engine);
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
        var store = new SdfMeshStore(scratch.PathOf(name: "meshes"), time: clock,
            readVolume: static _ => new HostVolumeReading(AvailableBytes: (64L << 30), TotalBytes: (256L << 30))) { Account = account };
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Library = new SdfMeshLibrary(store, allocator: new SystemAllocator()) { Policy = SdfMeshCachePolicy.Ladder },
            Identity = new(value: 7),
            Residency = "room-ladder",
            PlannedTier = static group => group.CoarsestTier,
        });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        TestLiveness.Until(reason: bake.DescribeUnsettled, step: () => {
            var dressed = run.Dresser.Dress(frame);

            if (dressed.DressedDraws().FirstOrDefault().Mesh is not null) {
                RenderRootCut(frame: dressed, rig: rig);
                bake.ObserveResidency(tables: rig.Engine);
                return true;
            }
            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            return false;
        });
        // The first mesh is already staged. Deny the next readback window.
        account.SetHostBar((exceedsCapacity ? (SdfMeshPathBake.ReadbackBytes / 2) : (1L << 30)), includeAuthoring: true);
        using var other = account.CreateOwner("other", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);

        if (!exceedsCapacity) { Assert.True(condition: other.TryReserve(peak: (480L << 20))); }
        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}", step: () => {
            Step();
            return !bake.DescribeResidency(radius: 100f).Contains(comparisonType: StringComparison.Ordinal, value: " workspace-refusals=0 ");
        });
        for (var at = 0; (at < (2 * MostAhead)); at++) {
            Step();
            if (!exceedsCapacity) { Assert.False(condition: bake.DetailSettled, userMessage: bake.DescribeUnsettled()); }
        }
        Assert.True(condition: (bake.DetailSettled == exceedsCapacity), userMessage: bake.DescribeUnsettled());
        Assert.True(condition: bake.DrawsOwn);
        var whileShort = bake.DescribeResidency(radius: 100f);

        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TestLiveness.Bound));
        var storedWhileShort = store.EntryPaths().Count;

        // The room returns. Nothing else changes: no demand, program or camera moves.
        if (exceedsCapacity) { account.SetHostBar(null); } else { other.ReleaseReservation(); }
        var frames = 0;

        TestLiveness.Until(reason: () => $"{bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}", step: () => {
            var seen = SdfMeshPathBake.Progress;

            Step();
            if (!bake.Pending && bake.DetailSettled && !bake.Filling) { return true; }
            Assert.True(condition: (++frames < (64 * MostAhead)), userMessage: $"The ladder did not fill within {frames} frames of the room's return: {bake.DescribeUnsettled()} {bake.DescribeResidency(radius: 100f)}");
            if (bake.WorkingGroups > 0) { _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250)); }
            return false;
        });
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TestLiveness.Bound));
        // The rung refused while the room was short, and those below it, stand in the store now.
        Assert.True(condition: (store.EntryPaths().Count > storedWhileShort), userMessage: $"{store.EntryPaths().Count} entries against {storedWhileShort} while short");
        Assert.Contains(actualString: whileShort, expectedSubstring: " room-refusals=");
        Assert.DoesNotContain(actualString: whileShort, expectedSubstring: " room-refusals=0 ");
        // The same group can also owe a finer draw. The ladder request survives
        // while that replacement temporarily takes the group's place.
        if (exceedsCapacity) { Assert.Contains(actualString: whileShort, expectedSubstring: "exceeds host capacity group=-1 tier=7 request=Readback"); } else { Assert.Contains(actualString: whileShort, expectedSubstring: "capacity-refused=0 "); }
        Assert.Contains(expectedSubstring: "capacity-refused=0 ", actualString: bake.DescribeResidency(radius: 100f));
        Assert.DoesNotContain(expectedSubstring: "ladder incomplete", actualString: bake.DescribeUnsettled());

        void Step() {
            var dressed = run.Dresser.Dress(frame);

            if (bake.TryTake(bake.Program, out var batch)) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            RenderRootCut(frame: dressed, rig: rig);
            bake.ObserveResidency(tables: rig.Engine);
        }
    }

    // The frames a refused product waits in its exchange window before it gives its work up (SdfMeshPathBake.MostAheadFrames).
    private const int MostAhead = (4 * SdfMeshTier.HandFrames);

    [Fact]
    public void AOneBufferHostCapLandsEverySliceAndReturnsTheReservation() {
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        var vertices = Enumerable.Range(count: 4096, start: 0).Select(selector: i => new Vector3(x: i, y: (i % 2), z: (i % 3))).ToArray();
        var mesh = new SdfMesh(vertices, new uint[] { 0, 1, 2, 2, 3, 0 }, triangleMaterials: new uint[] { 0, 1 },
            normals: Enumerable.Repeat(element: Vector3.UnitY, count: vertices.Length).ToArray(),
            members: new[] { new SdfMeshMember(SlotOffset: 0, Position: Vector3.Zero, Orientation: Quaternion.Identity) },
            vertexMembers: new byte[vertices.Length]) {
            Levels = [new SdfMeshLevel(Error: 0.25f, Indices: new uint[] { 2, 3, 0 }, TriangleMaterials: new uint[] { 1 })],
            Clusters = new SdfMeshClusters(low: [vertices[0], vertices[2]], high: [vertices[2], vertices[3]], triangles: [1, 1]),
        };
        var draw = HostDraw(identity: "sliced", x: 0) with { Mesh = mesh, FrameSlot = 0 };
        var baseline = account.ReadAdmission(pool: PhysicalMemory.Host);
        // An odd word count cuts through packed vertices and four-word skin records.
        const int SliceBytes = (4093 * sizeof(uint));

        account.SetBudget(bytes: (((account.Headroom + baseline.Held) + baseline.Promised) + SliceBytes));
        var total = SdfMeshRegion.WordsOf(mesh: mesh);
        var bytes = (total * sizeof(uint));

        Assert.True(condition: (bytes > (2 * SliceBytes)));
        rig.Land(meshDraws: [draw], time: 0f);
        rig.Engine.GpuWork.Pump(rig.Engine);

        var report = rig.Engine.DescribeLanding();

        Assert.Contains(actualString: report, expectedSubstring: $"landing-jobs={(((bytes + SliceBytes) - 1) / SliceBytes)} ");
        Assert.Contains(actualString: report, expectedSubstring: $"landing-most={SliceBytes}B ");
        Assert.Contains(actualString: report, expectedSubstring: $"landing-bytes={bytes}B ");
        Assert.Contains(actualString: report, expectedSubstring: "landing-stale=0 ");
        Assert.Contains(actualString: report, expectedSubstring: "owed=0B ");
        Assert.True(condition: rig.Engine.MeshStands(mesh: mesh));
        Assert.True(condition: Placement(store: rig.Engine.MeshStore, mesh: mesh, placement: out var layout));
        var actual = MemoryMarshal.Cast<byte, uint>(span: rig.Gpu.DeviceLocalOf(part: "mesh-region").AsSpan()).Slice(start: layout.VertexWord, length: total);
        var expected = new uint[total];
        using var held = mesh.Hold();

        SdfMeshRegion.WriteMesh(held: in held, placement: layout with {
            VertexWord = 0,
            MaterialWord = (layout.MaterialWord - layout.VertexWord),
            IndexWord = (layout.IndexWord - layout.VertexWord),
            SkinWord = (layout.SkinWord - layout.VertexWord),
        }, destination: expected);
        Assert.Equal(expected: expected, actual: actual.ToArray());
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Equal(expected: (baseline.Held, baseline.Promised, 0L), actual: (after.Held, after.Promised, after.OverLimit));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void AColdBakeLandsUnderAHostCapWithoutWaitingForStoreSpace(bool writable) {
        using var scratch = new TemporaryDirectory(prefix: "puck-cold-landing-", bestEffortDelete: true);
        var clock = VirtualClock.ForDevice();
        var account = SdfTestMemory.Account();

        account.SetBudget(bytes: (account.Headroom + (4L << 20)));
        var space = new HostVolumeReading(AvailableBytes: ((writable ? 17L : 14L) << 30), TotalBytes: (256L << 30));
        var store = new SdfMeshStore(scratch.PathOf(name: "meshes"), readVolume: _ => space, time: clock) { Account = account };
        var allocator = new SystemAllocator();
        var selector = new SdfResidencySelector(account: account, pool: PhysicalMemory.Device, time: clock);
        using var rig = new Rig(slots: 1, selector: selector, clock: clock);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Library = new SdfMeshLibrary(store, allocator: allocator),
            Identity = new(value: 7),
            Residency = "cold-landing",
        });
        Shape[] shapes = [Shapes[2] with { Half = new Vector3(value: 0.125f) }];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: [ViewAt(new Vector3(x: 8f, y: 0.5f, z: 2f))]) { FarDistance = 100f };
        var bake = run.Bake;

        bake.Demand.Observe(SdfDisplayDemand.Capture(frame, 1080));
        rig.Engine.UploadProgram(program);
        rig.Engine.MeshDemand = bake.Demand;
        Assert.Empty(collection: store.EntryPaths());
        TestLiveness.Until(step: () => {
            Drive(bake, run.Dresser, frame, materials, shapes);
            return (bake.DetailSettled && bake.DescribeFloors().Contains(comparisonType: StringComparison.Ordinal, value: "trace-judging=0 "));
        }, reason: bake.DescribeFloors);

        var settled = run.Dresser.Dress(frame);
        var rows = settled.DressedDraws();
        var detail = rows.Single(predicate: row => (row.Band.Role == SdfMeshBandRole.Fine));
        var floor = rows.Single(predicate: row => row.Band.IsFloor);

        Assert.True(condition: (detail.Tier < floor.Tier));
        LandRootCut(frame: settled, rig: rig);
        bake.ObserveResidency(tables: rig.Engine);
        rig.Engine.GpuWork.Pump(rig.Engine);
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor.Mesh));
        Assert.True(condition: rig.Engine.MeshStands(mesh: detail.Mesh));
        Assert.Contains(expectedSubstring: "owed=0B ", actualString: rig.Engine.DescribeLanding());
        Assert.True(condition: SdfMeshStore.WaitForWrites(timeout: TestLiveness.Bound));
        if (writable) {
            Assert.Contains(expectedSubstring: "store-finished-skipped=0 ", actualString: store.DescribeReads());
            var plan = Assert.Single(collection: SdfMeshBakeGroup.Plan(program, frame.DynamicTransforms, frame.FarDistance,
                static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector), tier: _ => detail.Tier));
            using var fresh = new SdfMeshLibrary(store, allocator: allocator);

            Assert.True(condition: fresh.TryLoad(7, plan.Sealed, plan.MaterialOrder, out var reused, out var refusal, out _), userMessage: refusal);
            try { Assert.Equal(expected: detail.Mesh.TriangleCount, actual: reused!.TriangleCount); } finally { reused?.Release(); }
            return;
        }

        Assert.Empty(collection: store.EntryPaths());
        Assert.Contains(expectedSubstring: "store-volume-shortfall=2147483648B", actualString: store.DescribeReads());
        Assert.Contains(expectedSubstring: "store-finished-written=0 ", actualString: store.DescribeReads());
        Assert.DoesNotContain(expectedSubstring: "store-finished-skipped=0 ", actualString: store.DescribeReads());
        // Keep the whole admitted roster but leave no room even for the next staging word. No
        // disk read, larger cap, device pressure or camera movement can bail this handoff out.
        var held = account.ReadAdmission(pool: PhysicalMemory.Host);

        account.SetBudget(bytes: ((account.Headroom + held.Held) + held.Promised));
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).Room);
        Assert.Equal(expected: 0L, actual: selector.Excess);
        var extra = HostDraw(identity: "arrival", x: 8f);
        var arrived = frame with { MeshDraws = [extra], MeshDrawsRevision = 1 };

        RenderRootCut(rig: rig, frame: run.Dresser.Dress(arrived));
        Assert.True(condition: rig.Engine.RefusesMesh(mesh: extra.Mesh), userMessage: rig.Engine.DescribeLanding());
        Assert.True(condition: rig.Engine.MeshStands(mesh: detail.Mesh));
        Assert.True(condition: rig.Engine.MeshStands(mesh: floor.Mesh));
        Assert.True(condition: (account.ReadAdmission(pool: PhysicalMemory.Host).Refusals > held.Refusals));
        bake.ObserveResidency(tables: rig.Engine);

        TestLiveness.Within(frames: 64, building: () => rig.Engine.MeshesPacking,
            reason: () => $"{rig.Engine.MeshResidencyPending()} {rig.Engine.DescribeLanding()} {bake.DescribeUnsettled()} lighting pending={bake.IrradiancePending}", step: () => {
                clock.Advance(by: VirtualClock.Frame);
                RenderRootCut(rig: rig, frame: run.Dresser.Dress(arrived));
                _ = ServiceRetirements(tables: rig.Engine);
                bake.ObserveResidency(tables: rig.Engine);
                Assert.True(condition: rig.Engine.MeshStands(mesh: floor.Mesh));
                Assert.False(condition: MissingVisibleMeshes(bake: bake));
                return (rig.Engine.MeshesResident && !bake.IrradiancePending && !bake.Pending);
            });
        Assert.True(condition: rig.Engine.MeshStands(mesh: extra.Mesh));
        Assert.False(condition: rig.Engine.DrawsAwaitMeshes);
        Assert.Contains(expectedSubstring: " evicted=1 ", actualString: bake.DescribeFloors());
        Assert.Contains(expectedSubstring: "holes=0 hole-frames=0 ", actualString: bake.DescribeFloors());
        Assert.Contains(expectedSubstring: "owed=0B ", actualString: rig.Engine.DescribeLanding());
        Assert.Contains(expectedSubstring: "landing-blocked=0B ", actualString: rig.Engine.DescribeLanding());
        Assert.Empty(collection: store.EntryPaths());
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.True(condition: (after.Held < held.Held));
        Assert.Equal(expected: 0L, actual: after.OverLimit);
        Assert.Equal(expected: 0L, actual: after.AuthoringPromised);
    }
}
