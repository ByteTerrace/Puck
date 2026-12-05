using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Xunit;
using static Puck.SdfVm.Tests.SdfMeshPathBakeLawTests;

namespace Puck.SdfVm.Tests;

// Bakes on the authoring pool's slots (MemoryAccount.TakeSlotLocked): every sampling job, readback window and finishing
// job holds a slot or waits, and nothing a bake admitted is refused a charge. The account half (slot classes, the progress
// slot, overrun) is MemoryAdmissionLawTests'. The refinement queue is one for the process, so the laws run alone.
[Collection(name: ProcessWorkCollection.Name)]
public sealed class SdfMeshPathBakeRoomLawTests {
    // A machine at its authoring margin leaves the pool no budget: its least carving, one slot of each class and the
    // progress slot, still meshes every group, and done gives every slot back.
    [Fact]
    public void ABakeOnTheLeastCarvingMeshesEveryGroupAndGivesEverySlotBack() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => (2L << 30), clock: static () => 1L, installedPhysicalBytes: (16L << 30), reclaim: static () => { });
        var (program, materials) = Program(shapes: Shapes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "least" });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };

        var budgets = new HashSet<long?>();

        Assert.Equal(expected: (2L << 30), actual: account.AuthoringMargin);
        _ = run.Dresser.Dress(frame: frame);
        Drive(bake: run.Bake, dresser: run.Dresser, frame: frame, materials: materials, shapes: Shapes, afterStep: () => budgets.Add(item: account.ReadAdmission(pool: PhysicalMemory.Host).AuthoringBudget));

        var description = run.Bake.Describe();
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Contains(expectedSubstring: "groups=2 meshes=2", actualString: description);
        Assert.Contains(expected: 0L, collection: budgets);
        Assert.DoesNotContain(collection: budgets, filter: static budget => (budget > 0L));
        // Every slot came back, so the pool stands uncarved, and nothing authoring asked for was refused.
        Assert.Equal(expected: (null, 0L, 0L), actual: (after.AuthoringBudget, after.AuthoringPromised, after.Refusals));
    }
    // Seven lone boxes, six groups, with four gibibytes of authoring budget: each refinement takes the slot its plan's
    // peak needs, so several run side by side, and none needs the progress slot.
    [Fact]
    public void RefinementsTakingTheSlotsTheirPlansNeedRunSideBySide() {
        var account = new MemoryAccount(availablePhysicalBytes: static () => (6L << 30), clock: static () => 1L, installedPhysicalBytes: (16L << 30), reclaim: static () => { });
        Shape[] boxes = [.. Enumerable.Range(count: 7, start: 0).Select(selector: static index => new Shape(Center: new System.Numerics.Vector3(x: (index * 6f), y: 0.6f, z: 0f), Half: new System.Numerics.Vector3(x: 0.6f, y: 0.5f, z: 0.4f), Rotation: System.Numerics.Quaternion.CreateFromAxisAngle(angle: (0.3f * index), axis: System.Numerics.Vector3.UnitY), Material: (index % 2)))];
        var (program, materials) = Program(shapes: boxes);
        using var run = new MeshBakeTestRun(new SdfMeshPathBake { HostAccount = account, PlannedTier = MeshBakeTestRun.PlannedTier, Residency = "roomy" });
        var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
        var mostHeld = 0;

        _ = run.Dresser.Dress(frame: frame);
        Drive(bake: run.Bake, dresser: run.Dresser, frame: frame, materials: materials, shapes: boxes, afterStep: () => mostHeld = Math.Max(val1: mostHeld, val2: SdfMeshPathBake.RefinementsHeld));

        var description = run.Bake.Describe();
        var after = account.ReadAdmission(pool: PhysicalMemory.Host);

        Assert.Contains(expectedSubstring: "groups=6 meshes=6", actualString: description);
        Assert.True(condition: (mostHeld > 1), userMessage: $"at most {mostHeld} refinement held at once: {description}");
        Assert.Equal(expected: (0L, 0L, 0), actual: (after.Alone, after.AuthoringPromised, SdfMeshPathBake.RefinementsHeld));
    }
}
