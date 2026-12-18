using System.Numerics;
using System.Runtime.InteropServices;
using Xunit;

namespace Puck.SdfVm.Tests;

// The pose table lays a header, the flow and one row a pose set (its overlay and its first place) past the per-row words
// (SdfWorldTables.LayPosedVertices). A staging that owes more rows' words than an eighth of the header writes every
// row's word again, the whole table at once; that write must leave the sets' rows as laid. The law stages a burst of
// skinned draws, so the rows they pose all owe their words in one staging, and reads the set row from the table's
// buffers after every frame.
public sealed class SdfMeshPoseTableLawTests : SdfWorldPassesTestBase {
    // The pose table's header words (SdfWorldTables.PoseHeaderWords): the job count and the word the jobs start at.
    private const int HeaderWords = 2;
    private const int Frames = 24;
    private const int SkinnedDraws = 48;

    [Fact]
    public void RewritingEveryRowWordLeavesTheSetRowsAsLaid() {
        using var rig = new TemporalRig(views: 1);
        var drawn = DrawnFrame().MeshDraws;

        rig.SourceFrame = rig.SourceFrame with { MeshDraws = drawn };
        rig.Produce();
        rig.SourceFrame = rig.SourceFrame with { MeshDraws = [.. drawn, .. Enumerable.Range(count: SkinnedDraws, start: 0).Select(selector: Skinned)] };

        // One view with no overlay lays one set row: no overlay slots and the first place, all zero.
        var header = SdfWorldTables.MinimumDrawCapacity;
        var setWord = ((header + HeaderWords) + SdfMeshPosed.FlowWords);
        var read = 0;

        for (var frame = 0; (frame < Frames); frame++) {
            rig.Produce();
            // The table the GPU reads: its device-local buffer, which every upload's copies bring current.
            foreach (var table in rig.Gpu.Buffers.Where(predicate: static buffer => (!buffer.HostVisible && (buffer.Part == "pose-table")))) {
                var words = MemoryMarshal.Cast<byte, uint>(span: rig.Gpu.Memory(bufferHandle: table.Handle).AsSpan());

                Assert.True(condition: (words.Length >= (setWord + 4)), userMessage: $"The pose table holds {words.Length} words, short of its set row at {setWord}.");
                Assert.True(condition: words.Slice(length: 4, start: setWord).SequenceEqual(other: [0u, 0u, 0u, 0u]),
                    userMessage: $"Frame {frame}: the set row reads {words[setWord]:x},{words[(setWord + 1)]:x},{words[(setWord + 2)]:x},{words[(setWord + 3)]:x}, not the overlay and first place laid.");
                read++;
            }
        }
        Assert.True(condition: (read == Frames), userMessage: $"The pose table's set row was read {read} times in {Frames} frames.");
    }

    // A small skinned quad, its one member riding the draw's root slot, so its row is posed.
    private static SdfMeshDraw Skinned(int index) {
        var positions = new Vector3[] { Vector3.Zero, Vector3.UnitX, (Vector3.UnitX + Vector3.UnitY), Vector3.UnitY };
        var mesh = new SdfMesh(positions: positions, indices: new uint[] { 0, 1, 2, 0, 2, 3 },
            members: new SdfMeshMember[] { new(0, Vector3.Zero, Quaternion.Identity) }, vertexMembers: new byte[] { 0, 0, 0, 0 });

        return new SdfMeshDraw(identity: $"skinned-{index}", material: 0, mesh: mesh,
            objectToWorld: Matrix4x4.CreateTranslation(xPosition: (0.1f * index), yPosition: 0f, zPosition: 2f));
    }
}
