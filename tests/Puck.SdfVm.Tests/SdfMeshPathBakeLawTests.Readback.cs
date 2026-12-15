using System.Numerics;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    // The bake's readback window: held while a group's admission holds it or an answer is in flight, and let go exactly
    // when neither remains (SdfMeshPathBake.Readback.cs, GroupTally). Each law gives the bake an account of its own, so
    // its owners' reservations read the window and the admissions directly.

    [Fact]
    public void AReplannedShapeCannotResumeItsPredecessorsWindows() {
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { PlannedTier = MeshBakeTestRun.PlannedTier });
        var (first, _) = Program([Shapes[2]]);
        var frame = new SdfFrame(first, true, [], 0f) { FarDistance = 100f };
        var ticket = run.TakeOffered(frame);
        var (changed, _) = Program([Shapes[2] with { Half = Shapes[2].Half * 0.75f }]);
        _ = run.Dresser.Dress(frame with { Program = changed });
        TestLiveness.Until(reason: run.Bake.Describe, step: () => {
            var resumes = CanResumeLattice(run.Bake, ticket, changed, changed.GlyphAtlas, out _, out _, out var deferred);
            Assert.False(resumes);
            return !deferred;
        });
    }

    // A restart takes every group out of the list before it puts the kept ones back. An answer given back in that gap
    // (a reader thread's ReleaseReadback; here the plan's tier function, which runs in it) must not read the gap as "no
    // group admitted": the kept group is still admitted once the restart ends, and still needs its window.
    [Fact]
    public void AnAnswerGivenBackWhileARestartPlansLeavesTheKeptGroupItsWindow() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30));
        // The second shape bakes with the first (Program); the second program adds a third, a group of its own, and keeps
        // the first group.
        Shape[] before = [
            new(Center: new Vector3(x: 8f, y: 0.5f, z: 0f), Half: new Vector3(value: 0.5f), Rotation: Quaternion.Identity, Material: 0),
            new(Center: new Vector3(x: 8.4f, y: 1.1f, z: 0f), Half: new Vector3(value: 0.1f), Rotation: Quaternion.Identity, Material: 1),
        ];
        Shape[] after = [before[0], before[1], new(Center: new Vector3(x: -8f, y: 0.5f, z: 0f), Half: new Vector3(value: 0.25f), Rotation: Quaternion.Identity, Material: 0)];
        SdfMeshBakeBatch? inFlight = null;
        SdfMeshPathBake? bake = null;
        var armed = false;
        var gaveBack = false;

        using var run = new MeshBakeTestRun(new SdfMeshPathBake {
            HostAccount = account,
            Residency = "readback-restart",
            PlannedTier = _ => {
                // The first plan of the second program gives the held batch back from inside the restart.
                if (armed && !gaveBack && (inFlight is { } batch)) {
                    gaveBack = true;
                    bake!.Abandon(batch: batch);
                }
                return 0;
            },
        });
        bake = run.Bake;

        var (first, firstMaterials) = Program(shapes: before);
        var firstFrame = new SdfFrame(Program: first, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        inFlight = TakeAdmittingBatch(bake: bake, dresser: run.Dresser, frame: firstFrame, materials: firstMaterials, shapes: before);
        Assert.Equal(expected: SdfMeshPathBake.ReadbackBytes, actual: ReadbackReserved(account: account));

        var (second, secondMaterials) = Program(shapes: after);
        var secondFrame = new SdfFrame(Program: second, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        armed = true;
        _ = run.Dresser.Dress(frame: secondFrame);
        armed = false;
        Assert.True(condition: gaveBack, userMessage: "the restart planned no group");
        // The kept group still holds its admission, so the bake still holds its window, though no answer is in flight.
        Assert.Contains(collection: account.ReadOwners().Owners, filter: static owner => ((owner.Name == "mesh-bake-group") && (owner.ReservationPeak > 0L)));
        Assert.Equal(expected: SdfMeshPathBake.ReadbackBytes, actual: ReadbackReserved(account: account));

        DriveWithoutTakingWhileWorking(bake: bake, dresser: run.Dresser, frame: secondFrame, materials: secondMaterials, shapes: after);
        Assert.Equal(expected: 0L, actual: ReadbackReserved(account: account));
    }
    // Two worlds need an answer at once. The first keeps its batch throughout. The only
    // signal for the second is a later sample of the machine's free memory.
    [Fact]
    public void ARefusedWindowResumesWhenTheMachineAloneReturnsRoom() {
        var now = 1L;
        var available = 1L << 30;
        var account = new MemoryAccount(availablePhysicalBytes: () => available, installedPhysicalBytes: 16L << 30,
            clock: () => now, lowMemorySignaled: static () => false, reclaim: static () => { });
        using var first = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        using var second = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var (program, _) = Program([Shapes[0]]);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        _ = first.TakeOffered(frame);
        _ = second.Dresser.Dress(frame);
        Assert.False(second.Bake.TryTake(program, out _));
        Assert.Equal(SdfMeshPathBake.ReadbackBytes, ReadbackReserved(account));
        available = 12L << 30;
        now += MemoryAccount.AvailableInterval;
        _ = second.TakeOffered(frame);
        Assert.Equal(2L * SdfMeshPathBake.ReadbackBytes, ReadbackReserved(account));
    }

    [Fact]
    public void InspectingABatchWithoutDispatchingItReturnsTheReadbackOnDisposal() {
        var account = SdfTestMemory.Account();
        var (program, _) = Program([Shapes[0]]);
        using (var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "inspection" })) {
            _ = run.TakeOffered(new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f });
            Assert.Equal(SdfMeshPathBake.ReadbackBytes, ReadbackReserved(account));
        }
        Assert.Equal(0L, ReadbackReserved(account));
    }

    // The last group to land lets the window go as it lands, with no take after it: a bake that settles holds nothing
    // for answers it will never ask.
    [Fact]
    public void TheWindowGoesWithTheLastGroupToLandWithoutAnotherTake() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30));
        Shape[] shapes = [new(Center: new Vector3(x: 2f, y: 0.5f, z: 0f), Half: new Vector3(value: 0.5f), Rotation: Quaternion.Identity, Material: 0)];
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "readback-landing" });
        var (program, materials) = Program(shapes: shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        DriveWithoutTakingWhileWorking(bake: run.Bake, dresser: run.Dresser, frame: frame, materials: materials, shapes: shapes);
        Assert.Equal(expected: 0L, actual: ReadbackReserved(account: account));
        Assert.DoesNotContain(collection: account.ReadOwners().Owners, filter: static owner => ((owner.Name == "mesh-bake-group") && (owner.ReservationPeak > 0L)));
    }

    [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = "ParkWorkspace")]
    private static extern void ParkWorkspace(SdfMeshPathBake bake);

    [Fact]
    public void ParkingReturnsTheLatticeAfterItsLastTicketAndReplansOnWake() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: 64L << 30);
        Shape[] shapes = [new(new Vector3(2f, 0.5f, 0f), new Vector3(0.5f), Quaternion.Identity, 0)];
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "parked" });
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        var batch = TakeAdmittingBatch(run.Bake, run.Dresser, frame, materials, shapes);
        ParkWorkspace(run.Bake);
        Assert.Equal(SdfMeshPathBake.ReadbackBytes, ReadbackReserved(account));
        run.Bake.Abandon(batch);
        Assert.Equal(0L, ReadbackReserved(account));
        Assert.DoesNotContain(account.ReadOwners().Owners, static owner => owner.Name == "mesh-bake-group" && owner.ReservationPeak > 0);
        DriveWithoutTakingWhileWorking(run.Bake, run.Dresser, frame, materials, shapes);
        Assert.True(run.Bake.DrawsOwn);
        var complete = Assert.Single(run.Dresser.Dress(frame).DressedDraws()).Mesh;
        ParkWorkspace(run.Bake);
        Assert.Same(complete, Assert.Single(run.Dresser.Dress(frame).DressedDraws()).Mesh);
        Assert.Equal(0L, ReadbackReserved(account));
    }

    // The windows the bakes in this account reserve now.
    private static long ReadbackReserved(MemoryAccount account) {
        var total = 0L;
        foreach (var owner in account.ReadOwners().Owners) {
            if (owner.Name == "mesh-bake-readback") { total += owner.ReservationPeak; }
        }
        return total;
    }
    // Answers the bake's batches until a take admits a group (a batch holding a slab of a final lattice), and returns that
    // batch unanswered.
    private static SdfMeshBakeBatch TakeAdmittingBatch(SdfMeshPathBake bake, SdfMeshDresser dresser, SdfFrame frame, int[] materials, Shape[] shapes) {
        SdfMeshBakeBatch? admitting = null;

        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            _ = dresser.Dress(frame: frame);
            if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
                return false;
            }
            if (!bake.TryTake(batch: out var batch, field: bake.Program)) { return false; }
            if (batch.Lattices.Any(predicate: static lattice => (lattice.Slab >= 0))) {
                admitting = batch;
                return true;
            }
            bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes));
            return false;
        });

        return admitting!;
    }
    // Answers the bake until it owes nothing, taking nothing while a group's stage runs on the pool, so the last group's
    // landing (a stage) is what settles the bake, with no take after it.
    private static void DriveWithoutTakingWhileWorking(SdfMeshPathBake bake, SdfMeshDresser dresser, SdfFrame frame, int[] materials, Shape[] shapes) =>
        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            _ = dresser.Dress(frame: frame);
            if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
                return !bake.Pending;
            }
            if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes));
            }
            return !bake.Pending;
        });
}
