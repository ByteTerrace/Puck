using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Xunit;

namespace Puck.SdfVm.Tests;

public sealed partial class SdfWorldTablesUploadLawTests {
    [Fact]
    public void PreviousTransformsFollowConsumedFramesAndSettleWithoutAnotherHostUpload() {
        using var rig = new Rig(slots: 4);

        rig.Warm();
        byte[] Current() => rig.Gpu.DeviceLocal(part: "dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        byte[] Previous() => rig.Gpu.DeviceLocal(part: "previous-dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        var first = Current();

        Assert.Equal(expected: first, actual: Previous());
        rig.Move(slot: 1);
        rig.Render(time: 0f);
        Assert.Equal(expected: first, actual: Previous());
        Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytes);
        var second = Current();

        rig.Move(slot: 2);
        rig.Render(time: 0f);
        Assert.Equal(expected: second, actual: Previous());
        Assert.Equal(expected: ((ulong)DynamicTransformBytes), actual: rig.Gpu.BufferCopyBytes);
        var third = Current();
        // The first still frame settles the last moved row; it sends no host bytes, and touches no other history row.
        rig.Render(time: 0f);
        Assert.Equal(expected: third, actual: Previous());
        Assert.Equal(expected: 0L, actual: rig.Gpu.HostBytes());
        Assert.Equal(expected: ((ulong)DynamicTransformBytes), actual: rig.Gpu.BufferCopyBytes);
        rig.Render(time: 0f);
        Assert.Equal(expected: third, actual: Previous());
        Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytes);
        rig.Move(slot: 3);
        rig.Rebuild();
        rig.Render(time: 0f);
        Assert.Equal(expected: Current(), actual: Previous());
    }
    // A frame held for a capture under the motion view keeps the motion it was presented with: its still uploads copy
    // nothing and move neither pose revision, a pose moved during the hold still advances them, and a still upload
    // settles once the hold ends or under any other view.
    [Fact]
    public void AHeldFrameUnderTheMotionViewKeepsItsMotionUntilTheHoldEnds() {
        using var rig = new Rig(slots: 4);

        rig.Warm();
        byte[] Current() => rig.Gpu.DeviceLocal(part: "dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        byte[] Previous() => rig.Gpu.DeviceLocal(part: "previous-dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        (long, long) Revisions() => (rig.Engine.PreviousPoseRevision, rig.Engine.PoseRevision);

        rig.Engine.DebugMode = DebugViewModes.Motion;
        var before = Current();

        rig.Move(slot: 1);
        rig.Render(time: 0f);
        var presented = Revisions();

        Assert.Equal(expected: before, actual: Previous());
        Assert.NotEqual(expected: Current(), actual: Previous());
        rig.Engine.HoldsFrame = true;
        for (var frame = 0; (frame < 3); frame++) {
            rig.Render(time: 0f);
            Assert.Equal(expected: before, actual: Previous());
            Assert.Equal(expected: presented, actual: Revisions());
            Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytes);
        }
        rig.Engine.HoldsFrame = false;
        rig.Render(time: 0f);
        Assert.Equal(expected: Current(), actual: Previous());
        Assert.Equal(expected: (presented.Item2, presented.Item2), actual: Revisions());

        var settled = Current();

        rig.Engine.HoldsFrame = true;
        rig.Move(slot: 2);
        rig.Render(time: 0f);
        Assert.Equal(expected: settled, actual: Previous());
        Assert.Equal(expected: (presented.Item2, (presented.Item2 + 1)), actual: Revisions());
        rig.Render(time: 0f);
        Assert.Equal(expected: settled, actual: Previous());
        rig.Engine.DebugMode = 0;
        rig.Render(time: 0f);
        Assert.Equal(expected: Current(), actual: Previous());
    }
    [Fact]
    public void PreviousMeshMatricesKeepTheLastConsumedDrawAndLeaveUnmovedDrawsUntouched() {
        using var rig = new Rig(slots: 1);
        var mesh = new SdfMesh(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
            indices: new uint[] { 0, 1, 2 });
        var first = Matrix4x4.CreateTranslation(xPosition: 1f, yPosition: 2f, zPosition: 3f);
        var second = Matrix4x4.CreateScale(xScale: 2f, yScale: 3f, zScale: 4f);

        SdfMeshDraw[] Draws(Matrix4x4 a, Matrix4x4 b) => [
            new(identity: "a", material: 0, mesh: mesh, objectToWorld: a), new(identity: "b", material: 0, mesh: mesh, objectToWorld: b),
        ];
        rig.Land(time: 0f, meshDraws: Draws(a: first, b: second));
        Assert.Equal(expected: new[] { first, second }, actual: PreviousMatrices(rig: rig, draws: 2));
        var movedFirst = (first * Matrix4x4.CreateRotationY(radians: 0.3f));

        rig.Render(time: 0f, meshDraws: Draws(a: movedFirst, b: second));
        Assert.Equal(expected: new[] { first, second }, actual: PreviousMatrices(rig: rig, draws: 2));
        var movedSecond = (second * Matrix4x4.CreateTranslation(xPosition: 4f, yPosition: 5f, zPosition: 6f));

        // The shared copy kernel gathers only the moved matrix into compact history, without a buffer-copy command. The
        // moved draws also owe the world's shadows rectangles, whose drawings read back what they measured; those copies
        // and writes are the shadows', so the history's are read by their own tables' names.
        rig.Render(time: 0f, meshDraws: Draws(a: movedFirst, b: movedSecond));
        Assert.Equal(expected: new[] { movedFirst, second }, actual: PreviousMatrices(rig: rig, draws: 2));
        Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytesInto(part: HistoryPart));
        rig.Render(time: 0f, meshDraws: Draws(a: movedFirst, b: movedSecond));
        Assert.Equal(expected: new[] { movedFirst, movedSecond }, actual: PreviousMatrices(rig: rig, draws: 2));
        Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytesInto(part: HistoryPart));
        // A matrix gather uploads its fixed header and one run entry, never a second matrix.
        Assert.Equal(expected: ((long)((GpuRegion.CopyHeaderWords + 2) * sizeof(uint))), actual: rig.Gpu.HostBytes(part: "mesh-history-copy"));
        rig.Render(time: 0f, meshDraws: Draws(a: movedFirst, b: movedSecond));
        Assert.Equal(expected: 0UL, actual: rig.Gpu.BufferCopyBytesInto(part: HistoryPart));
    }
    // A slot that changed owner has no previous pose of its own: changed program geometry in the same tables seeds the
    // previous rows of the slots the program reads, a reseated slot seeds its own, and an ordinary move beside them (a row
    // past the program's slots included, as a rigid copy's root is) keeps its motion. The pose revisions move only on an
    // upload that changes a pose.
    [Fact]
    public void AProgramUploadAndAReseatedSlotSeedTheirPreviousPosesWithoutARebuild() {
        using var rig = new Rig(slots: 4);

        rig.Warm();
        byte[] Current() => rig.Gpu.DeviceLocal(part: "dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        byte[] Previous() => rig.Gpu.DeviceLocal(part: "previous-dynamic-transforms", sizeBytes: (4 * DynamicTransformBytes)).ToArray();
        byte[] Row(byte[] table, int slot) => table.AsSpan(length: DynamicTransformBytes, start: (slot * DynamicTransformBytes)).ToArray();
        var still = rig.Engine.PoseRevision;

        rig.Render(time: 0f);
        Assert.Equal(expected: still, actual: rig.Engine.PoseRevision);
        Assert.Equal(expected: still, actual: rig.Engine.PreviousPoseRevision);

        var before = Current();

        rig.Move(slot: 3);
        rig.Reseat(slot: 2);
        rig.Render(time: 0f);
        Assert.Equal(expected: (still + 1), actual: rig.Engine.PoseRevision);
        Assert.Equal(expected: still, actual: rig.Engine.PreviousPoseRevision);
        Assert.Equal(expected: Row(table: Current(), slot: 2), actual: Row(table: Previous(), slot: 2));
        Assert.Equal(expected: Row(slot: 3, table: before), actual: Row(table: Previous(), slot: 3));
        Assert.NotEqual(expected: Row(slot: 3, table: before), actual: Row(table: Current(), slot: 3));

        before = Current();
        rig.Move(slot: 1);
        rig.UploadProgram();
        rig.Render(time: 0f);
        Assert.Equal(expected: before, actual: Previous());
        Assert.NotEqual(expected: before, actual: Current());

        rig.Move(slot: 1);
        rig.Move(slot: 3);
        rig.UploadProgram(changedGeometry: true, slots: 2);
        rig.Render(time: 0f);
        Assert.Equal(expected: Row(table: Current(), slot: 0), actual: Row(table: Previous(), slot: 0));
        Assert.Equal(expected: Row(table: Current(), slot: 1), actual: Row(table: Previous(), slot: 1));
        Assert.NotEqual(expected: Row(table: Current(), slot: 3), actual: Row(table: Previous(), slot: 3));
        Assert.Equal(expected: (still + 3), actual: rig.Engine.PoseRevision);
    }
    // A draw is continuous by identity, not by index: a list reordered at the same count, or a new draw at an index
    // another held, reads as still rather than as the other draw's motion.
    [Fact]
    public void AMeshDrawWhoseIdentityChangesAtItsIndexIsSeeded() {
        using var rig = new Rig(slots: 1);
        var mesh = new SdfMesh(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY },
            indices: new uint[] { 0, 1, 2 });
        var first = Matrix4x4.CreateTranslation(xPosition: 1f, yPosition: 2f, zPosition: 3f);
        var second = Matrix4x4.CreateScale(xScale: 2f, yScale: 3f, zScale: 4f);
        var third = Matrix4x4.CreateTranslation(xPosition: -4f, yPosition: 0f, zPosition: 1f);

        rig.Land(time: 0f, meshDraws: [
            new(identity: "a", material: 0, mesh: mesh, objectToWorld: first), new(identity: "b", material: 0, mesh: mesh, objectToWorld: second),
        ]);
        rig.Render(time: 0f, meshDraws: [
            new(identity: "b", material: 0, mesh: mesh, objectToWorld: second), new(identity: "a", material: 0, mesh: mesh, objectToWorld: first),
        ]);
        Assert.Equal(expected: new[] { second, first }, actual: PreviousMatrices(rig: rig, draws: 2));
        rig.Render(time: 0f, meshDraws: [
            new(identity: "b", material: 0, mesh: mesh, objectToWorld: second), new(identity: "c", material: 0, mesh: mesh, objectToWorld: third),
        ]);
        Assert.Equal(expected: new[] { second, third }, actual: PreviousMatrices(rig: rig, draws: 2));
    }
    // The previous mesh table holds a draw with no frame slot's affine rows at the compact pose stride.
    // The compact mesh-history table's object-name part.
    private const string HistoryPart = "previous-mesh-transforms";

    private static Matrix4x4[] PreviousMatrices(Rig rig, int draws) {
        var words = MemoryMarshal.Cast<byte, float>(span: rig.Gpu.DeviceLocal(part: HistoryPart, sizeBytes: ((ulong)(draws * SdfMeshRecord.PoseWords * sizeof(uint))))).ToArray();
        var matrices = new Matrix4x4[draws];

        for (var draw = 0; (draw < draws); draw++) {
            var r = words.AsSpan(length: SdfMeshRecord.PoseWords, start: (draw * SdfMeshRecord.PoseWords));

            matrices[draw] = new Matrix4x4(r[0], r[1], r[2], 0f, r[3], r[4], r[5], 0f, r[6], r[7], r[8], 0f, r[9], r[10], r[11], 1f);
        }

        return matrices;
    }
}
