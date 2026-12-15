using System.Numerics;
using System.Runtime.CompilerServices;
using Puck.Maths;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

[Collection(ProcessWorkCollection.Name)]
public sealed class SdfTraceCasterLawTests : SdfMeshIrradianceTestBase {
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "AwaitScene")]
    private static extern bool AwaitScene(SdfMeshIrradiance volume, SdfFrame frame);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_writeTables")]
    private static extern ref SdfWorldTables? Tables(SdfMeshIrradiance volume);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StaticKey")]
    private static extern (MultisetDigest Key, int Draws) StaticKey(SdfMeshIrradiance volume, SdfFrame frame);

    private sealed class ReadingIndices(uint[] indices) : System.Buffers.MemoryManager<uint> {
        public Action? OnRead;
        public override Span<uint> GetSpan() {
            Interlocked.Exchange(ref OnRead, null)?.Invoke();
            return indices;
        }
        public override System.Buffers.MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    [Fact]
    public void ANewLightingKeyDuringABuildKeepsBothSnapshotsAndTheirRowExtents() {
        var volume = Volume();
        var source = Frame();
        var first = source with { MeshDraws = [source.MeshDraws[0], source.MeshDraws[1]], MeshDrawsRevision = 1 };
        Assert.True(AwaitScene(volume, first));
        var box = Box(Vector3.One, Vector3.One * 2f);
        using var indices = new ReadingIndices(box.Indices.ToArray());
        var change = Draw(mesh: new SdfMesh(indices: indices.Memory, positions: box.Positions));
        var second = first with { MeshDraws = [first.MeshDraws[0], change], MeshDrawsRevision = 2 };
        var third = second with { MeshDraws = [], MeshDrawsRevision = 3 };

        // Replay the interleaving deterministically. A new frame asks for the key after
        // the build captured its draws and before the worker compares its changed boxes.
        indices.OnRead = () => _ = StaticKey(volume, third);
        Assert.True(AwaitScene(volume, second));
        Assert.Null(indices.OnRead);
        Assert.Equal(2L, volume.Counters.Read(SdfMeshIrradiance.CasterBoxes));
        Assert.True(AwaitScene(volume, third));
        Assert.Equal(4L, volume.Counters.Read(SdfMeshIrradiance.CasterBoxes));
        Assert.Equal(3L, volume.Counters.Read(SdfMeshIrradiance.Scenes));
    }

    [Fact]
    public void EntryEditsMoveEveryCopyButRepackingAndChangingDetailUnderItsFloorMoveNone() {
        var volume = Volume();
        var source = Frame();
        var (rows, writer) = SdfMeshRows.Create();
        var frame = source with { MeshRows = rows };
        var floor = source.MeshDraws[0];
        var slab = source.MeshDraws[1];
        var ceiling = source.MeshDraws[2];
        var traced = slab with { Trace = floor.Mesh };
        var shared = writer.AllocateEntries(1);
        var run = writer.Allocate(4);
        var copy = traced.WithoutLook with { Entry = shared.Start };
        var saved = SdfRowChecks.Enabled;
        SdfRowChecks.Enabled = true;
        try {
            Assert.True(writer.SetEntry(shared, 0, traced.OwnLook));
            writer.Set(run, 0, ceiling, new(Host: 0));
            writer.Set(run, 1, copy, new(Host: 1));
            writer.Set(run, 2, copy, new(Host: 2));
            writer.Set(run, 3, floor, new(Host: 3));
            Publish(scenes: 1, boxes: 0);
            var serial = rows.Serial;

            // Only the entry changes. Two copies draw a different detail under the same trace.
            Assert.True(writer.SetEntry(shared, 0, (ceiling with { Trace = floor.Mesh }).OwnLook));
            Publish(scenes: 1, boxes: 0);
            Assert.Equal(serial, rows.Serial);
            Assert.True(writer.SetEntry(shared, 0, slab.OwnLook));
            Publish(scenes: 2, boxes: 4);
            Assert.Equal(serial, rows.Serial);
            Assert.True(volume.Counters.Read(SdfMeshIrradiance.ReusedPlacements) >= 2);

            writer.StartOver();
            run = writer.Allocate(4);
            writer.Set(run, 0, floor, new(Host: 0));
            writer.Set(run, 1, ceiling, new(Host: 1));
            writer.Set(run, 2, slab, new(Host: 2));
            writer.Set(run, 3, slab, new(Host: 3));
            Publish(scenes: 2, boxes: 4);

            // Only one of the duplicate slabs moves. Compare against the installed scene even
            // though the row order changed in a prior publication that needed no scene build.
            writer.Set(run, 2, slab.PlacedAt(Matrix4x4.CreateTranslation(1f, 0f, 0f)), new(Host: 2));
            Publish(scenes: 3, boxes: 6);
            writer.Free(run);
            Publish(scenes: 4, boxes: 10);
            Assert.Equal(3L, volume.Counters.Read(SdfMeshIrradiance.ChangesCompared));
            Assert.Equal(0L, volume.Counters.Read(SdfMeshIrradiance.ChangesMismatched));
        } finally {
            SdfRowChecks.Enabled = saved;
            writer.StartOver();
        }

        void Publish(long scenes, long boxes) {
            writer.Publish();
            Assert.True(AwaitScene(volume, frame));
            Assert.Equal(scenes, volume.Counters.Read(SdfMeshIrradiance.Scenes));
            Assert.Equal(boxes, volume.Counters.Read(SdfMeshIrradiance.CasterBoxes));
        }
    }

    [Fact]
    public void ALandingFloorChangesTheTraceEvenWhenItsSourceRowIsUnchanged() {
        var volume = Volume();
        var source = Frame();
        var floor = source.MeshDraws[0].Mesh;
        var frame = source with { MeshDraws = [source.MeshDraws[1] with { Trace = floor }], MeshDrawsRevision = 1 };
        using var rig = new SdfWorldTablesUploadLawTests.Rig(slots: 1);
        rig.Engine.UploadProgram(frame.Program);
        Tables(volume) = rig.Engine;
        try {
            SdfWorldTablesUploadLawTests.LandRootCut(rig, frame);
            Assert.False(rig.Engine.MeshStands(floor));
            Assert.True(AwaitScene(volume, frame));
            Assert.Equal(1L, volume.Counters.Read(SdfMeshIrradiance.Scenes));

            rig.Engine.NameMeshesAhead([floor]);
            TestLiveness.Within(frames: 64, reason: rig.Engine.DescribeLanding, building: () => rig.Engine.MeshesPacking, step: () => {
                SdfWorldTablesUploadLawTests.RenderRootCut(rig, frame);
                return rig.Engine.MeshStands(floor);
            });
            Assert.True(AwaitScene(volume, frame));
            Assert.Equal(2L, volume.Counters.Read(SdfMeshIrradiance.Scenes));
            Assert.Equal(2L, volume.Counters.Read(SdfMeshIrradiance.CasterBoxes));
            Assert.True(AwaitScene(volume, frame));
            Assert.Equal(2L, volume.Counters.Read(SdfMeshIrradiance.Scenes));
        } finally { Tables(volume) = null; }
    }
}
