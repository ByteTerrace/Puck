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

        account.SetHostBar((1L << 30), includeAuthoring: true);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;

        LandAhead(bake: bake, value: true);
        Shape[] shapes = [Shapes[2]];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        SdfMeshBakeBatch? surface = null;

        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) {
                if (Assert.Single(collection: batch.Lattices).Searches) {
                    surface = batch;
                    return true;
                }
                bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes));
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
            }
            return !bake.Pending;
        });
        Assert.NotNull(@object: surface);
        var owner = Assert.Single(collection: account.ReadOwners().Owners, predicate: o => (o.Name == "mesh-bake-group"));

        bake.Retire();
        bake.Abandon(surface);
        // A surface request still owns its input. Only the contour's larger peak can leave this room promised.
        Assert.True(condition: (owner.ReservationPeak > owner.Owned), userMessage: $"surface holds {owner.Owned} of {owner.ReservationPeak}");
        Assert.Equal(expected: 0L, actual: account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringPromised);
    }
    [Fact]
    public void ThreeSurfaceAnswersCanGrowOnTheirOwnSlotsUnderPressure() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null,
            installedPhysicalBytes: (64L << 30), lowMemorySignaled: static () => false);
        using var peer = account.CreateOwner("other producer", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        // The first two boxes form a union. The others have independent geometry.
        Shape[] shapes = [
            new(Vector3.Zero, new(value: 0.12f), Quaternion.Identity, 0),
            new(new(x: 0.1f, y: 0f, z: 0f), new(value: 0.06f), Quaternion.Identity, 1),
            new(Vector3.UnitX, new(x: 0.10f, y: 0.11f, z: 0.12f), Turn, 0),
            new(-Vector3.UnitX, new(x: 0.11f, y: 0.12f, z: 0.13f), Turn, 0),
        ];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var held = new List<SdfMeshBakeBatch>();
        var granted = 0L;

        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch, mostTaps: 1)) {
                granted += batch.Samples;
                if (Assert.Single(collection: batch.Lattices).Searches) { held.Add(item: batch); } else { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
            }
            return ((held.Count == 3) || !bake.Pending);
        });
        Assert.Equal(expected: 3, actual: held.Count);
        Assert.Equal(expected: granted, actual: bake.Library.Cache.Read(kind: SdfMeshCache.SamplesGranted));
        // The CPU oracle answered these field rows. None went to a GPU kernel.
        Assert.Equal(expected: 0L, actual: bake.Library.Cache.Read(kind: SdfMeshCache.FieldRows));
        var owners = account.ReadOwners().Owners.Where(predicate: o => ((o.Name == "mesh-bake-group") && (o.Owned > 0))).ToArray();

        Assert.Equal(expected: 3, actual: owners.Length);
        Assert.All(collection: owners, action: o => Assert.Equal(expected: o.Owned, actual: o.ReservationPeak));

        // Refuse every growth while a peer keeps its slot. The pending contours
        // retain their inputs and can use the pool's progress admission one by one.
        Assert.True(condition: peer.TryReserve(peak: 1));
        account.SetAuthoringOnPlayBar(onPlayBar: true);
        account.SetBudget(bytes: 0);
        var before = account.ReadAdmission(pool: PhysicalMemory.Host);

        foreach (var batch in held) { bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes)); }
        Drive(bake, run.Dresser, frame, materials, shapes);
        Assert.True(condition: bake.DrawsOwn);
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.True(condition: (after.AuthoringWaits >= (before.AuthoringWaits + held.Count)));
        Assert.True(condition: (after.Alone > before.Alone));
        peer.ReleaseReservation();
        var host = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Equal(expected: (0L, 0L), actual: (host.AuthoringHeld, host.AuthoringPromised));
    }
    // A crease request comes after extraction and before the split. Keep its ticket outstanding so no
    // worker can change the group's reservation while another producer attempts to start.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFinishedContourReopensTheStartWindowWhileItsGroupKeepsItsSlot(bool retire) {
        var account = new MemoryAccount(availablePhysicalBytes: static () => null, installedPhysicalBytes: (64L << 30), lowMemorySignaled: static () => false);
        using var other = account.CreateOwner("other producer", memoryClass: MemoryClass.Workspace, allowance: MemoryAllowance.Authoring);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier });
        var bake = run.Bake;
        Shape[] shapes = [Shapes[2]];

        var (program, materials) = Program(shapes);
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var extraction = 0L;
        SdfMeshBakeBatch? crease = null;

        MemoryOwnerReading Group() => Assert.Single(collection: account.ReadOwners().Owners, predicate: owner => (owner.Name == "mesh-bake-group"));

        TestLiveness.Until(reason: bake.Describe, step: () => {
            var seen = SdfMeshPathBake.Progress;

            _ = run.Dresser.Dress(frame);
            if (bake.TryTake(bake.Program, out var batch)) {
                var lattice = Assert.Single(collection: batch.Lattices);

                if (lattice.Searches) { extraction = Group().ReservationPeak; }
                if (lattice.Gradients && !lattice.Points.IsEmpty && !lattice.Searches) {
                    crease = batch;
                    return true;
                }
                bake.Complete(batch: batch, samples: Answer(batch: batch, materials: materials, shapes: shapes));
            } else if (bake.WorkingGroups > 0) {
                _ = SdfMeshPathBake.WaitForProgress(since: seen, timeout: TimeSpan.FromMilliseconds(milliseconds: 250));
            }
            return !bake.Pending;
        });
        Assert.NotNull(@object: crease);
        var held = Group();

        Assert.True(condition: (held.Owned > 0));
        Assert.Equal(expected: held.Owned, actual: held.ReservationPeak);
        Assert.True(condition: (extraction > held.Owned));
        var answers = Assert.Single(collection: account.ReadOwners().Owners, predicate: owner => (owner.Name == "mesh-bake-readback"));
        var window = (extraction + answers.Owned);

        Assert.True(condition: other.TryReserveWorkspace(peak: (extraction - held.Owned), windowBytes: window));
        Assert.Equal(expected: SdfMeshPathBake.ReadbackBytes, actual: answers.ReservationPeak);

        if (retire) {
            bake.Retire();
            bake.Abandon(crease);
        } else {
            // No growth fits while the peer holds a slot. The refused split goes through the pool's
            // continuation admission and can finish even if no producer returns a byte.
            account.SetAuthoringOnPlayBar(onPlayBar: true);
            account.SetBudget(bytes: 0);
            var before = account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringWaits;

            bake.Complete(batch: crease, samples: Answer(batch: crease, materials: materials, shapes: shapes));
            DriveWithoutTakingWhileWorking(bake: bake, dresser: run.Dresser, frame: frame, materials: materials, shapes: shapes);
            Assert.True(condition: bake.DrawsOwn);
            Assert.True(condition: (account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringWaits > before));
        }
        other.ReleaseReservation();
        var host = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Equal(expected: (0L, 0L), actual: (host.AuthoringHeld, host.AuthoringPromised));
    }
}
