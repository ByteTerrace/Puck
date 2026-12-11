using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// The upload's GPU time: a timestamp at its start and at the end of each of its parts (the copies, the still kernel, the
// posing, the world's shadows), a run of UploadMarks a ring slot, read back once the slot's upload is known complete
// (OpenUpload, after the wait for the upload before it). Each reading is the frame's own submission: it goes to the
// queue's log beside the background jobs (SdfGpuJobLog), which world.gpu-timing reads, to the presentation's budget,
// which counts it in the frame's GPU time (SdfGpuWorkBudget.Uploaded), and its shadow part to the shadows' report.
public sealed partial class SdfWorldTables {
    // The marks an upload stamps: its start, then the end of its copies, of its still kernel, of its posing and of its
    // shadows, which is its end.
    private const int UploadMarks = 5;
    private const int CopiesMark = 1;
    private const int StillMark = 2;
    private const int PoseMark = 3;
    private const int ShadowsMark = 4;

    // The pool every ring slot's marks lie in, slot s at s·UploadMarks, or null on a queue without timestamps; and
    // whether each slot's latest upload stamped its marks.
    private IGpuTimestampPool? m_uploadTimestamps;
    private readonly bool[] m_uploadTimed = new bool[FrameRingSize];

    // Creates the marks' pool; the constructor calls it under its scope.
    private void CreateUploadTimestamps(GpuCreationScope scope) =>
        m_uploadTimestamps = ((m_gpu.TimestampFactory?.Create(count: (uint)(UploadMarks * FrameRingSize), name: NameOf(part: "upload-timestamps")) is { } pool) ? scope.Own(created: pool) : null);

    // Opens the slot's marks with the upload's start, first in its command buffer.
    private void StampUploadStart(nint commandBuffer, int slot) {
        if (m_uploadTimestamps is not { } pool) { return; }
        var first = (uint)(UploadMarks * slot);

        m_uploadTimed[slot] = false;
        pool.Reset(command: commandBuffer, count: UploadMarks, first: first);
        pool.Write(command: commandBuffer, index: first);
    }
    // Stamps the end of one of the upload's parts; the shadows' mark, the last, also makes the slot's marks readable.
    private void StampUpload(nint commandBuffer, int slot, int mark) {
        if (m_uploadTimestamps is not { } pool) { return; }
        var first = (uint)(UploadMarks * slot);

        pool.Write(command: commandBuffer, index: (first + (uint)mark));
        if (mark != ShadowsMark) { return; }
        pool.Resolve(command: commandBuffer, count: UploadMarks, first: first);
        m_uploadTimed[slot] = true;
    }
    // Reads the marks of the slot's latest upload, which the wait for the upload after it proved complete, and hands the
    // reading on: to the queue's log, to the budget and, its shadow part, to the shadows.
    private void ReadUploadTiming(int slot) {
        if (!m_uploadTimed[slot] || (m_uploadTimestamps is not { } pool)) { return; }
        m_uploadTimed[slot] = false;

        Span<ulong> marks = stackalloc ulong[UploadMarks];

        if (!pool.TryRead(destination: marks, first: (uint)(UploadMarks * slot))) { return; }

        var mask = ((pool.ValidBits >= 64) ? ulong.MaxValue : ((1UL << ((int)pool.ValidBits)) - 1UL));
        var scale = (pool.NanosecondsPerTick * 1e-6);
        var start = (marks[0] * scale);
        var copies = Part(marks: marks, mask: mask, scale: scale, to: CopiesMark);
        var still = Part(marks: marks, mask: mask, scale: scale, to: StillMark);
        var pose = Part(marks: marks, mask: mask, scale: scale, to: PoseMark);
        var shadows = Part(marks: marks, mask: mask, scale: scale, to: ShadowsMark);
        var end = (start + copies + still + pose + shadows);

        SdfGpuJobLog.RecordUpload(upload: new SdfUploadSpan(CopiesMilliseconds: copies, EndMilliseconds: end, PoseMilliseconds: pose, Residency: DebugLabel, ShadowsMilliseconds: shadows, StartMilliseconds: start, StillMilliseconds: still));
        m_gpuWork.Budget.Uploaded(endSeconds: (end * 1e-3), startSeconds: (start * 1e-3));
        m_shadows?.Measured(milliseconds: shadows, slot: slot);
    }
    // The time, in milliseconds, from the mark before `to` to it, the wrap of the counter's valid bits taken out.
    private static double Part(ReadOnlySpan<ulong> marks, int to, ulong mask, double scale) => (((marks[to] - marks[to - 1]) & mask) * scale);
}
