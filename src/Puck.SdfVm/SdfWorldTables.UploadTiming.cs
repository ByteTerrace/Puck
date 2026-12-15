using Puck.Abstractions.Gpu;

namespace Puck.SdfVm;

// The upload's GPU time: a timestamp at its start and at the end of each of its parts (the copies, the still kernel, the
// posing, the world's shadows), a run of UploadMarks a ring slot, read back once the slot's upload is known complete
// (OpenUpload, after the wait for the upload before it). Each reading is the frame's own submission: it goes to the
// queue's log beside the background jobs (SdfGpuJobLog), which world.gpu-timing reads, to the presentation's budget,
// which counts it in the frame's GPU time (SdfGpuWorkBudget.Uploaded), and its shadow part to the shadows' report.
//
// The shadows' part is stamped again inside: after each of the shadows' own steps a mark of the step's kind
// (SdfWorldShadows.StepSelect and its fellows), up to ShadowStepMarks a slot after the upload's own, so the shadows'
// report reads its time by kind. A slot that runs out stamps no more, and the rest of its shadows' time reads as unnamed.
public sealed partial class SdfWorldTables {
    // The marks an upload stamps: its start, then the end of its copies, of its still kernel, of its posing and of its
    // shadows, which is its end.
    private const int UploadMarks = 5;
    private const int CopiesMark = 1;
    private const int StillMark = 2;
    private const int PoseMark = 3;
    private const int ShadowsMark = 4;
    // The shadows' step marks a slot holds after the upload's own, and the marks of a slot in all.
    private const int ShadowStepMarks = 59;
    private const int SlotMarks = (UploadMarks + ShadowStepMarks);

    // The pool every ring slot's marks lie in, slot s at s·SlotMarks, or null on a queue without timestamps; and
    // whether each slot's latest upload stamped its marks.
    private IGpuTimestampPool? m_uploadTimestamps;
    private readonly bool[] m_uploadTimed = new bool[FrameRingSize];
    // The commands and their timestamp readback straddle frames. Pair each slot with the
    // payload and price from the same recording, before any later upload updates the fit.
    private readonly long[] m_bufferUploadBytes = new long[FrameRingSize];
    private readonly double[] m_bufferUploadPrices = new double[FrameRingSize];
    private readonly SdfGpuWork.EstimateErrors m_bufferUploadErrors = new();
    // The shadows' steps each slot's latest upload stamped, and the kind of each, in the order stamped.
    private readonly int[] m_shadowSteps = new int[FrameRingSize];
    private readonly byte[] m_shadowStepKinds = new byte[(FrameRingSize * ShadowStepMarks)];

    // Creates the marks' pool; the constructor calls it under its scope.
    private void CreateUploadTimestamps(GpuCreationScope scope) =>
        m_uploadTimestamps = ((m_gpu.TimestampFactory?.Create(count: (uint)(SlotMarks * FrameRingSize), name: NameOf(part: "upload-timestamps")) is { } pool) ? scope.Own(created: pool) : null);

    // Opens the slot's marks with the upload's start, first in its command buffer.
    private void StampUploadStart(nint commandBuffer, int slot) {
        if (m_uploadTimestamps is not { } pool) { return; }
        var first = (uint)(SlotMarks * slot);

        m_uploadTimed[slot] = false;
        m_shadowSteps[slot] = 0;
        pool.Reset(command: commandBuffer, count: SlotMarks, first: first);
        pool.Write(command: commandBuffer, index: first);
    }
    // Stamps the end of one of the upload's parts; the shadows' mark, the last, also makes the slot's marks readable:
    // the upload's own and the shadows' steps stamped, which lie one after the other.
    private void StampUpload(nint commandBuffer, int slot, int mark) {
        if (m_uploadTimestamps is not { } pool) { return; }
        var first = (uint)(SlotMarks * slot);

        pool.Write(command: commandBuffer, index: (first + (uint)mark));
        if (mark != ShadowsMark) { return; }
        pool.Resolve(command: commandBuffer, count: (uint)(UploadMarks + m_shadowSteps[slot]), first: first);
        m_uploadTimed[slot] = true;
    }
    /// <summary>Stamps the end of one of the shadows' steps in the slot's upload, between the posing's mark and the
    /// shadows' own; a slot whose step marks are spent stamps nothing.</summary>
    /// <param name="commandBuffer">The upload's command buffer.</param>
    /// <param name="slot">The ring slot the upload records.</param>
    /// <param name="kind">The step's kind, below <see cref="SdfWorldShadows.StepKinds"/>.</param>
    internal void StampShadowStep(nint commandBuffer, int slot, int kind) {
        if (m_uploadTimestamps is not { } pool) { return; }
        var at = m_shadowSteps[slot];

        if (at >= ShadowStepMarks) { return; }
        m_shadowStepKinds[((slot * ShadowStepMarks) + at)] = (byte)kind;
        m_shadowSteps[slot] = (at + 1);
        pool.Write(command: commandBuffer, index: (uint)(((SlotMarks * slot) + UploadMarks) + at));
    }
    // Reads the marks of the slot's latest upload, which the wait for the upload after it proved complete, and hands the
    // reading on: to the queue's log, to the budget and, its shadow part and that part's steps by kind, to the shadows.
    private void ReadUploadTiming(int slot) {
        if (!m_uploadTimed[slot] || (m_uploadTimestamps is not { } pool)) { return; }
        m_uploadTimed[slot] = false;

        var steps = m_shadowSteps[slot];
        Span<ulong> marks = stackalloc ulong[(UploadMarks + steps)];

        if (!pool.TryRead(destination: marks, first: (uint)(SlotMarks * slot))) { return; }

        var mask = ((pool.ValidBits >= 64) ? ulong.MaxValue : ((1UL << ((int)pool.ValidBits)) - 1UL));
        var scale = (pool.NanosecondsPerTick * 1e-6);
        var start = (marks[0] * scale);
        var copies = Part(marks: marks, mask: mask, scale: scale, to: CopiesMark);
        if (m_bufferUploadBytes[slot] > 0L) {
            var seconds = copies * 1e-3;
            m_bufferUploadErrors.Note(seconds, m_bufferUploadPrices[slot]);
            m_gpuWork.Budget.BufferUploads.Observe(m_bufferUploadBytes[slot], seconds);
        }
        var still = Part(marks: marks, mask: mask, scale: scale, to: StillMark);
        var pose = Part(marks: marks, mask: mask, scale: scale, to: PoseMark);
        var shadows = Part(marks: marks, mask: mask, scale: scale, to: ShadowsMark);
        var end = (start + copies + still + pose + shadows);
        // The shadows' time by kind: each step from the mark before it, the first from the posing's, and what follows
        // the last step under the kind past the last.
        Span<double> kinds = stackalloc double[(SdfWorldShadows.StepKinds + 1)];
        var before = marks[PoseMark];

        for (var step = 0; (step < steps); step++) {
            var at = marks[(UploadMarks + step)];

            kinds[m_shadowStepKinds[((slot * ShadowStepMarks) + step)]] += (((at - before) & mask) * scale);
            before = at;
        }
        kinds[SdfWorldShadows.StepKinds] = (((marks[ShadowsMark] - before) & mask) * scale);

        SdfGpuJobLog.RecordUpload(upload: new SdfUploadSpan(CopiesMilliseconds: copies, EndMilliseconds: end, PoseMilliseconds: pose, Residency: DebugLabel, ShadowsMilliseconds: shadows, StartMilliseconds: start, StillMilliseconds: still));
        m_gpuWork.Budget.Uploaded(endSeconds: (end * 1e-3), startSeconds: (start * 1e-3));
        m_shadows?.Measured(kinds: kinds, milliseconds: shadows, slot: slot);
    }
    // The time, in milliseconds, from the mark before `to` to it, the wrap of the counter's valid bits taken out.
    private static double Part(ReadOnlySpan<ulong> marks, int to, ulong mask, double scale) => (((marks[to] - marks[to - 1]) & mask) * scale);
}
