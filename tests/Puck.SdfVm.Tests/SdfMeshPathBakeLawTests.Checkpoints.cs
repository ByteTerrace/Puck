using System.Numerics;

using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfMeshPathBakeLawTests {
    [Fact]
    public void ASecondBootLoadsTheFinishedSetWithoutBakingOrReplayingAnyCheckpoint() {
        // Native restores pin a lease file until process exit.
        using var scratch = new TemporaryDirectory(prefix: "puck-mesh-boots-", bestEffortDelete: true);
        var path = scratch.PathOf("meshes");
        var kernels = SdfKernelSet.Kernels.Select(kernel => new ReadOnlyMemory<byte>([(byte)kernel])).ToArray();
        var identity = SdfMeshStore.IdentityOf(new SdfKernelSet(kernels));
        Shape[] shapes = [Shapes[0]];
        int Boot(bool cold) {
            var allocator = new SystemAllocator();
            var disk = new SdfMeshStore(path, allocator: allocator);
            var (program, materials) = Program(shapes);
            var bake = new SdfMeshPathBake {
                Identity = identity, Library = new SdfMeshLibrary(store: disk, allocator: allocator),
                PlannedTier = MeshBakeTestRun.PlannedTier,
            };
            using var run = new MeshBakeTestRun(bake);
            var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
            var dispatches = 0;
            TestLiveness.Until(reason: bake.Describe, step: () => {
                _ = run.Dresser.Dress(frame);
                if (bake.TryTake(bake.Program, out var batch)) {
                    dispatches += batch.Lattices.Length;
                    bake.Complete(batch, Answer(batch, materials, shapes));
                }
                return !bake.Pending;
            });
            Assert.True(bake.TryLandedMesh(-1, out var mesh), bake.Describe());
            Assert.NotNull(mesh);
            Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
            Assert.True(Directory.Exists(disk.SetDirectoryOf(identity.Value)));
            Assert.Single(disk.EntryPaths());
            Assert.True(File.Exists(disk.SetDirectoryOf(identity.Value) + ".lease"));
            if (cold) { Assert.Contains("store-finished-written=1 ", disk.DescribeReads()); }
            else {
                Assert.Contains("store-reads=1 ", disk.DescribeReads());
                Assert.Contains("store-finished-written=0 ", disk.DescribeReads());
            }
            return dispatches;
        }
        Assert.True(Boot(cold: true) > 0);
        // Only the published entry can supply the second boot.
        var checkpoints = new SdfMeshStore(path).IntermediateDirectory;
        if (Directory.Exists(checkpoints)) {
            foreach (var entry in Directory.EnumerateFiles(checkpoints, "*", SearchOption.AllDirectories)) {
                File.Delete(entry);
            }
        }
        Assert.Equal(0, Boot(cold: false));
    }

    [Fact]
    public void StoredStagesResumeWithoutChangingTheLandedMesh() {
        using var scratch = new TemporaryDirectory(prefix: "puck-bake-checkpoints-");
        var account = new MemoryAccount(availablePhysicalBytes: static () => 8L << 30, installedPhysicalBytes: 16L << 30, reclaim: static () => { });
        var store = new SdfMeshStore(directory: scratch.PathOf(name: "meshes")) { Account = account };
        var kernels = SdfKernelSet.Kernels.Select(kernel => new ReadOnlyMemory<byte>([((byte)kernel)])).ToArray();
        var identity = SdfMeshStore.IdentityOf(new SdfKernelSet(kernels));
        Shape[] shapes = [
            new(Center: new Vector3(0.13f, 0.29f, -0.43f), Half: new Vector3(0.37f, 0.22f, 0.31f), Rotation: Turn, Material: 1),
        ];
        var (program, materials) = Program(shapes);

        (int Dispatches, string Report) Bake() {
            var bake = new SdfMeshPathBake { Identity = identity, Library = new SdfMeshLibrary(store), PlannedTier = MeshBakeTestRun.PlannedTier };
            using var run = new MeshBakeTestRun(bake);
            var frame = new SdfFrame(Program: program, ProgramChanged: true, Time: 0f, Views: []) { FarDistance = 100f };
            var dispatches = 0;
            TestLiveness.Until(reason: bake.Describe, step: () => {
                _ = run.Dresser.Dress(frame);
                if (bake.TryTake(batch: out var batch, field: bake.Program)) {
                    dispatches += batch.Lattices.Length;
                    bake.Complete(batch, Answer(batch, materials, shapes));
                }
                return !bake.Pending;
            });
            Assert.True(bake.TryLandedMesh(selector: -1, out _), bake.Describe());
            // A stage's checkpoints and samples are written beside the bake, on the store's writer.
            Assert.True(SdfMeshStore.WaitForWrites(TimeSpan.FromSeconds(30)));
            var host = account.ReadAdmission(PhysicalMemory.Host);
            Assert.Equal((0L, 0L), (host.AuthoringHeld, host.AuthoringPromised));
            return (dispatches, bake.Describe());
        }

        // A finished mesh's set stands under the store's directory, a stage's intermediates under its intermediates'.
        string SetOf(UInt128 stage) => (stage == identity.Value)
            ? store.SetDirectoryOf(stage)
            : Path.Combine(store.IntermediateDirectory, stage.ToString("x32", provider: null));
        void Drop(UInt128 stage) {
            foreach (var path in Directory.EnumerateFiles(SetOf(stage))) { File.Delete(path); }
        }

        var cold = Bake();
        var entry = Assert.Single(store.EntryPaths());
        var original = File.ReadAllBytes(entry);
        Assert.True(cold.Dispatches > 0);
        Assert.Equal(0, Bake().Dispatches);

        Drop(identity.Value);
        var landing = Bake();
        Assert.Equal(0, landing.Dispatches);
        Assert.Contains("simplification:1/0", landing.Report);
        Assert.Equal(original, File.ReadAllBytes(entry));

        Drop(identity.Value);
        Drop(identity.Simplification);
        var simplify = Bake();
        Assert.Equal(0, simplify.Dispatches);
        Assert.Contains("contouring:1/0", simplify.Report);
        Assert.Equal(original, File.ReadAllBytes(entry));

        Drop(identity.Value);
        Drop(identity.Simplification);
        Drop(identity.Contouring);
        var contour = Bake();
        Assert.Equal(0, contour.Dispatches);
        Assert.Contains($"sampling:{cold.Dispatches}/0", contour.Report);
        Assert.Equal(original, File.ReadAllBytes(entry));

        Drop(identity.Value);
        Drop(identity.Simplification);
        Drop(identity.Contouring);
        File.WriteAllBytes(Directory.EnumerateFiles(SetOf(identity.Sampling)).First(), [0]);
        Assert.Equal(1, Bake().Dispatches);
        Assert.Equal(original, File.ReadAllBytes(entry));
    }
}
