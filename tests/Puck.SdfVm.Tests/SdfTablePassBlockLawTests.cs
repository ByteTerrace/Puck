using System.Buffers.Binary;
using System.Numerics;
using Puck.Shaders;
using Puck.Testing;
using Xunit;

namespace Puck.SdfVm.Tests;

// The table kernels (the pose kernel, the still kernel) read the tables through a pass block of their own, not a view's.
// Every look-entry word they read is bounded by its staged-entry count (sdfMeshEntryWord answers zero for an entry past
// passGroup.meshEntries), and a draw by its draw count. A block left at zero names no entry, so the pose kernel read
// every posed draw's vertex section as zero and posed it from the region's first mesh: on the Steam Machine a displaced
// net was drawn with the floor's vertices, in the floor's plane, where it fought the floor for depth. Each ring slot's
// table pass block carries the counts its upload staged, as the views' blocks do.
public sealed class SdfTablePassBlockLawTests : SdfWorldPassesTestBase {
    private const int Frames = 6;

    [Fact]
    public void EveryTablePassBlockCarriesTheStagedEntriesAndDraws() {
        using var rig = new TemporalRig(views: 1);
        var tables = rig.Selected.Tables!;
        var skinned = Enumerable.Range(count: 4, start: 0).Select(selector: Skinned).ToArray();

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [.. DrawnFrame().MeshDraws, .. skinned] };
        rig.Selected.Until(step: () => {
            rig.Produce();
            return skinned.All(predicate: draw => tables.MeshStands(mesh: draw.Mesh));
        }, reason: () => $"entries={tables.MeshEntryCount} draws={tables.MeshDrawCount}");
        for (var frame = 0; (frame < Frames); frame++) { rig.Produce(); }

        var entriesOffset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.MeshEntryCount));
        var drawsOffset = ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: SdfWorldPackage.MeshDraws));
        var blocks = rig.Gpu.Buffers.Where(predicate: static buffer => (buffer.Part?.StartsWith(comparisonType: StringComparison.Ordinal, value: "table-pass-block") ?? false)).ToArray();

        Assert.NotEmpty(collection: blocks);
        Assert.True(condition: (tables.MeshEntryCount > 0), userMessage: "The frame staged no look entry, so the law tells nothing apart.");
        Assert.All(collection: blocks, action: block => {
            var bytes = rig.Gpu.Memory(bufferHandle: block.Handle);

            Assert.Equal(expected: ((uint)tables.MeshEntryCount), actual: BinaryPrimitives.ReadUInt32LittleEndian(source: bytes.AsSpan(start: entriesOffset)));
            Assert.Equal(expected: tables.MeshDrawCount, actual: BinaryPrimitives.ReadUInt32LittleEndian(source: bytes.AsSpan(start: drawsOffset)));
        });
    }

    // A small skinned quad, its one member riding the draw's root slot, so the pose kernel poses its row.
    private static SdfMeshDraw Skinned(int index) {
        var positions = new Vector3[] { Vector3.Zero, Vector3.UnitX, (Vector3.UnitX + Vector3.UnitY), Vector3.UnitY };
        var mesh = new SdfMesh(positions: positions, indices: new uint[] { 0, 1, 2, 0, 2, 3 },
            members: new SdfMeshMember[] { new(0, Vector3.Zero, Quaternion.Identity) }, vertexMembers: new byte[] { 0, 0, 0, 0 });

        return new SdfMeshDraw(identity: $"skinned-{index}", material: 0, mesh: mesh,
            objectToWorld: Matrix4x4.CreateTranslation(xPosition: (0.1f * index), yPosition: 0f, zPosition: 2f));
    }
}
