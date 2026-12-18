using Xunit;

namespace Puck.SdfVm.Tests;

// A counted indirect draw executes a phase's compact list up to the count the GPU wrote, but a backend without counted
// draws executes every record up to the list's length (IGpuRecorder.DrawIndirectCount: rejected records must be empty).
// So every record a counted draw can reach starts each frame empty, and compaction then fills the first `count`: a record
// past it holding last frame's command, or a never-written buffer's bytes, would be drawn there. On RADV with counted draws
// disabled such records hung the GPU. The model device runs no compaction kernel, so here every reachable record must read
// empty; the law poisons the lists after a frame and reads them back at the next frame's draws, drawing nothing.
public sealed class SdfMeshCompactListLawTests : SdfWorldPassesTestBase {
    [Fact]
    public void EveryRecordACountedDrawCanReachStartsTheFrameEmpty() {
        using var rig = new TemporalRig(views: 1);

        rig.SourceFrame = rig.SourceFrame with { MeshCull = SdfMeshCullLevel.Occlusion, MeshDraws = DrawnFrame().MeshDraws };
        rig.Gpu.CountedDraws = [];

        rig.Produce();
        Assert.NotEmpty(collection: rig.Gpu.CountedDraws);

        // Last frame's commands, or bytes no one wrote, in every record the counted draws reach.
        foreach (var buffer in rig.Gpu.CountedDraws.Select(selector: static draw => draw.Buffer).Distinct()) {
            rig.Gpu.Memory(bufferHandle: buffer).AsSpan().Fill(value: 0xA5);
        }
        rig.Gpu.CountedDraws.Clear();
        rig.Produce();

        Assert.NotEmpty(collection: rig.Gpu.CountedDraws);
        Assert.All(collection: rig.Gpu.CountedDraws, action: static draw =>
            Assert.True(condition: (draw.Occupied == 0), userMessage: $"{draw.Occupied} of {draw.Records} records at byte {draw.Offset} hold a command no compaction wrote this frame"));
    }
}
