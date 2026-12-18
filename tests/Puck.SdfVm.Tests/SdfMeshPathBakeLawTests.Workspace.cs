using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [Fact]
    public void AProfiledBakeSecuresExtractionBeforeIssuingTheFirstSurfaceWindow() {
        var account = ShortfallAccount();
        account.SetHostBar(1L << 30, includeAuthoring: true);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        LandAhead(bake, true);
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        SdfMeshBakeBatch? surface = null;
        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;
            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) {
                if (Assert.Single(batch.Lattices).Searches) {
                    surface = batch;
                    return true;
                }
                bake.Complete(batch, Answer(batch, materials, shapes));
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250));
            }
            return !bake.Pending;
        });
        Assert.NotNull(surface);
        var owner = Assert.Single(account.ReadOwners().Owners, o => o.Name == "mesh-bake-group");
        bake.Retire();
        bake.Abandon(surface);
        // A surface request still owns its input. Only the contour's larger peak can leave this room promised.
        Assert.True(owner.ReservationPeak > owner.Owned, $"surface holds {owner.Owned} of {owner.ReservationPeak}");
        Assert.Equal(0L, account.ReadAdmission(PhysicalMemory.Host).AuthoringPromised);
    }

    [Fact]
    public void ThreeSurfaceAnswersCanGrowOnTheirOwnSlotsUnderPressure() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null,
            installedPhysicalBytes: 64L << 30, lowMemorySignaled: static () => false);
        using var peer = account.CreateOwner("other producer", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        // The first two boxes form a union. The others have independent geometry.
        Shape[] shapes = [
            new(Vector3.Zero, new(0.12f), Quaternion.Identity, 0),
            new(new(0.1f, 0f, 0f), new(0.06f), Quaternion.Identity, 1),
            new(Vector3.UnitX, new(0.10f, 0.11f, 0.12f), Turn, 0),
            new(-Vector3.UnitX, new(0.11f, 0.12f, 0.13f), Turn, 0),
        ];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        var held = new List<SdfMeshBakeBatch>();
        long granted = 0;
        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;
            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch, mostTaps: 1)) {
                granted += batch.Samples;
                if (Assert.Single(batch.Lattices).Searches) { held.Add(batch); }
                else { bake.Complete(batch, Answer(batch, materials, shapes)); }
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250));
            }
            return held.Count == 3 || !bake.Pending;
        });
        Assert.Equal(3, held.Count);
        Assert.Equal(granted, bake.Library.Cache.Read(SdfMeshCache.SamplesGranted));
        // The CPU oracle answered these field rows. None went to a GPU kernel.
        Assert.Equal(0L, bake.Library.Cache.Read(SdfMeshCache.FieldRows));
        var owners = account.ReadOwners().Owners.Where(o => o.Name == "mesh-bake-group" && o.Owned > 0).ToArray();
        Assert.Equal(3, owners.Length);
        Assert.All(owners, o => Assert.Equal(o.Owned, o.ReservationPeak));

        // Refuse every growth while a peer keeps its slot. The pending contours
        // retain their inputs and can use the pool's progress admission one by one.
        Assert.True(peer.TryReserve(1));
        account.SetAuthoringOnPlayBar(true);
        account.SetBudget(0);
        var before = account.ReadAdmission(PhysicalMemory.Host);
        foreach (var batch in held) { bake.Complete(batch, Answer(batch, materials, shapes)); }
        Drive(bake, run.Dresser, frame, materials, shapes);
        Assert.True(bake.DrawsOwn);
        var after = account.ReadAdmission(PhysicalMemory.Host);
        Assert.True(after.AuthoringWaits >= before.AuthoringWaits + held.Count);
        Assert.True(after.Alone > before.Alone);
        peer.ReleaseReservation();
        var host = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal((0L, 0L), (host.AuthoringHeld, host.AuthoringPromised));
    }

    // A crease request comes after extraction and before the split. Keep its ticket outstanding so no
    // worker can change the group's reservation while another producer attempts to start.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFinishedContourReopensTheStartWindowWhileItsGroupKeepsItsSlot(bool retire) {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: 64L << 30, lowMemorySignaled: static () => false);
        using var other = account.CreateOwner("other producer", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        Shape[] shapes = [Shapes[2]];
        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(program, true, [], 0f) { FarDistance = 100f };
        var extraction = 0L;
        SdfMeshBakeBatch? crease = null;

        MemoryOwnerReading Group() => Assert.Single(account.ReadOwners().Owners, owner => owner.Name == "mesh-bake-group");

        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;
            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) {
                var lattice = Assert.Single(batch.Lattices);
                if (lattice.Searches) { extraction = Group().ReservationPeak; }
                if (lattice.Gradients && !lattice.Points.IsEmpty && !lattice.Searches) {
                    crease = batch;
                    return true;
                }
                bake.Complete(batch, Answer(batch, materials, shapes));
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(seen, TimeSpan.FromMilliseconds(250));
            }
            return !bake.Pending;
        });
        Assert.NotNull(crease);
        var held = Group();
        Assert.True(held.Owned > 0);
        Assert.Equal(held.Owned, held.ReservationPeak);
        Assert.True(extraction > held.Owned);
        var answers = Assert.Single(account.ReadOwners().Owners, owner => owner.Name == "mesh-bake-readback");
        var window = extraction + answers.Owned;
        Assert.True(other.TryReserveWorkspace(extraction - held.Owned, window));
        Assert.Equal(SdfMeshPathBake.ReadbackBytes, answers.ReservationPeak);

        if (retire) {
            bake.Retire();
            bake.Abandon(crease);
        } else {
            // No growth fits while the peer holds a slot. The refused split goes through the pool's
            // continuation admission and can finish even if no producer returns a byte.
            account.SetAuthoringOnPlayBar(true);
            account.SetBudget(0);
            var before = account.ReadAdmission(PhysicalMemory.Host).AuthoringWaits;
            bake.Complete(crease, Answer(crease, materials, shapes));
            DriveWithoutTakingWhileWorking(bake, run.Dresser, frame, materials, shapes);
            Assert.True(bake.DrawsOwn);
            Assert.True(account.ReadAdmission(PhysicalMemory.Host).AuthoringWaits > before);
        }
        other.ReleaseReservation();
        var host = account.ReadAdmission(PhysicalMemory.Host);
        Assert.Equal((0L, 0L), (host.AuthoringHeld, host.AuthoringPromised));
    }
}
