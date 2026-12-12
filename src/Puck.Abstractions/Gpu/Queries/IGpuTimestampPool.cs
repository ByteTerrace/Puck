namespace Puck.Abstractions.Gpu;

/// <summary>Creates optional device timestamp pools for observational pass timing. Nothing is created until called.</summary>
public interface IGpuTimestampFactory {
    /// <summary>Creates a pool, or returns null when the recording queue does not support timestamps.</summary>
    /// <param name="count">The positive number of query slots.</param>
    /// <param name="name">The debug object name.</param>
    /// <returns>The owned pool, or null for an unsupported queue.</returns>
    IGpuTimestampPool? Create(uint count, in GpuObjectName name);
}
/// <summary>A device-bound timestamp pool. Commands are recorded outside render passes, and each range is reset,
/// written, then resolved before it is reused. The caller waits its submission fence before reading
/// (<see cref="TryRead"/>) or disposing it. Timestamps describe observed GPU time only; they never judge work or affect
/// simulation.
/// <para>Invariant: reading a timestamp never makes the queue wait for it. The host reads the values after the
/// submission's fence (<see cref="TryRead"/>), so no command recorded on the queue waits for a timestamp to land; a copy
/// of query results that waits for them (Vulkan's <c>VK_QUERY_RESULT_WAIT_BIT</c>) is a wait-for-idle on the queue's
/// front end at every copy. Enforced here, the one door every timing reads through: Vulkan reads the pool on the host
/// (<c>vkGetQueryPoolResults</c> after the fence), and Direct3D 12, which has no host read of a query heap, resolves into
/// the pool's own readback memory (<see cref="Resolve"/>), so no caller holds a readback buffer of its own.</para></summary>
public interface IGpuTimestampPool : IDisposable {
    /// <summary>Gets nanoseconds per timestamp tick on this queue.</summary>
    double NanosecondsPerTick { get; }
    /// <summary>Gets the number of valid low bits, from 1 through 64. Subtraction masks to this width to handle wrap.</summary>
    uint ValidBits { get; }

    /// <summary>Resets a consecutive range before its next writes. Direct3D 12 needs no reset command.</summary>
    /// <param name="command">The recording command buffer.</param>
    /// <param name="first">The first query index.</param>
    /// <param name="count">The number of queries.</param>
    void Reset(nint command, uint first, uint count);
    /// <summary>Writes the queue timestamp after commands preceding this point have completed.</summary>
    /// <param name="command">The recording command buffer.</param>
    /// <param name="index">The query index.</param>
    void Write(nint command, uint index);
    /// <summary>Makes a range of written queries readable by <see cref="TryRead"/> once the submission's fence signals,
    /// after the last command that writes one: Vulkan records nothing, since the host reads the pool itself; Direct3D 12
    /// resolves them into the pool's own readback memory, at their own indices.</summary>
    /// <param name="command">The recording command buffer.</param>
    /// <param name="first">The first written query.</param>
    /// <param name="count">The number of written queries.</param>
    void Resolve(nint command, uint first, uint count);
    /// <summary>Reads a range of queries as 64-bit unsigned values, on the host, once the submission that wrote and
    /// resolved them has signaled its fence. Waits for nothing.</summary>
    /// <param name="first">The first query.</param>
    /// <param name="destination">The values, one a query from <paramref name="first"/> on.</param>
    /// <returns><see langword="false"/> when a value in the range is not available (a query the submission did not
    /// write), with <paramref name="destination"/> then unspecified.</returns>
    bool TryRead(uint first, Span<ulong> destination);
}
/// <summary>One pass's observed GPU time over a window of the render graph's latest frames.</summary>
/// <param name="Pass">The pass's ledger name.</param>
/// <param name="Milliseconds">The mean duration of the samples in the window: what one render of the pass costs.</param>
/// <param name="Samples">The number of completed samples in the window: the frames of it the pass rendered in.</param>
/// <param name="PerFrameMs">The window's sampled milliseconds over its frames, a frame the pass did not render counting as
/// zero: what the pass costs a frame on average.</param>
/// <param name="LastSubmission">Newest submission that timed the pass, or zero if it has never been timed in this graph.</param>
/// <param name="MaxMilliseconds">The longest sample in the window: the render that cost the most, zero with no samples.</param>
/// <param name="MaxFrame">The render graph frame the longest sample was rendered in, or -1 with no samples.</param>
/// <param name="MedianMilliseconds">The middle of the window's samples (the mean of the two middle ones when they are even in
/// number), zero with no samples: a window that holds two GPU states reads its mean between them and its median at one.</param>
public readonly record struct GpuPassTiming(string Pass, double Milliseconds, int Samples, double PerFrameMs = 0, long LastSubmission = 0, double MaxMilliseconds = 0, long MaxFrame = -1, double MedianMilliseconds = 0) {
    /// <summary>Whether this pass has timed work, all of it outside the current window.</summary>
    public bool Stale => (Samples == 0) && (LastSubmission != 0);
}
/// <summary>One timed submission of a node, as the node's timestamps read it back: the frame it rendered in, its passes'
/// span on the recording queue's clock and the host's clock when it was handed to the queue.</summary>
/// <param name="Frame">The render graph frame the submission rendered in.</param>
/// <param name="Submission">The submission's identity, as the node's work ledger numbers it.</param>
/// <param name="StartMilliseconds">When the first timed pass began, in milliseconds on the queue's timestamp clock, which
/// every node and background job on that queue shares.</param>
/// <param name="EndMilliseconds">When the last timed pass ended, on the same clock.</param>
/// <param name="PassMilliseconds">The summed time of the timed passes: what the GPU spent on the frame's work, apart from
/// the idle between them.</param>
/// <param name="SubmittedAt">The host's <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> when the submission was
/// handed to the queue.</param>
public readonly record struct GpuFrameTiming(long Frame, long Submission, double StartMilliseconds, double EndMilliseconds, double PassMilliseconds, long SubmittedAt);
