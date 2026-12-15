namespace Puck.Abstractions.Gpu;

/// <summary>The result of servicing physical page packing on the queue submitter.</summary>
public enum GpuPagePacking {
    /// <summary>No partially filled blocks remain.</summary>
    Packed,
    /// <summary>Holes are reserved for a complete victim.</summary>
    Reserved,
    /// <summary>Copy-back was submitted. The old range is still pinned.</summary>
    Submitted,
    /// <summary>The scratch page or a reader is still in use.</summary>
    Waiting,
    /// <summary>The device had no admitted page workspace when pressure arrived.</summary>
    NoWorkspace,
    /// <summary>Live pages or unreleased readers prevent an entire block from fitting elsewhere.</summary>
    LiveTails,
}

/// <summary>A page at a fixed virtual index and its exclusively reserved hole.</summary>
public readonly record struct GpuPageMove<T>(int Index, T Source, T Destination) where T : struct;

/// <summary>Preallocated scratch for one page in flight. The queue submitter alone
/// records and submits each move, in between readers. The two command lists and
/// scratch survive until the copy-back checkpoint has passed.</summary>
public sealed class GpuPageWorkspace : IDisposable {
    private readonly GpuDeviceServices m_gpu;
    private readonly IGpuBuffer m_scratch;
    private readonly IGpuCommandPool m_out;
    private readonly IGpuCommandPool m_back;
    private ulong m_until;
    private bool m_disposed;

    /// <summary>Allocates the page and both command lists while the owner has room.</summary>
    public GpuPageWorkspace(GpuDeviceServices gpu, ulong pageBytes, string owner) {
        ArgumentNullException.ThrowIfNull(gpu);
        ArgumentOutOfRangeException.ThrowIfZero(pageBytes);
        m_gpu = gpu;
        m_scratch = gpu.BufferFactory.CreateDeviceLocal(pageBytes, GpuBufferUsage.Storage, new GpuObjectName(owner, "page"));
        try {
            m_out = gpu.CommandPoolFactory.Create(new GpuObjectName(owner, "copy-out"));
            try { m_back = gpu.CommandPoolFactory.Create(new GpuObjectName(owner, "copy-back")); }
            catch { m_out.Dispose(); throw; }
        } catch { m_scratch.Dispose(); throw; }
    }

    internal bool Ready => m_until == 0 || m_gpu.QueueSubmitter.Timeline.Completed >= m_until;
    internal ulong Bytes => m_scratch.SizeBytes;
    internal void Seal() => _ = m_gpu.QueueSubmitter.Timeline.Checkpoint();

    // The checkpoint ahead of the bind flushes the copy-out even inside an open
    // submission batch. A queue door then hands off the rebind before copy-back.
    // Nothing on this path waits for a GPU fence on the CPU.
    internal void Move(nint buffer, ulong offset, ulong bytes, Action rebind) {
        ObjectDisposedException.ThrowIf(m_disposed, this);
        var recorder = m_gpu.Recorder;
        var queue = m_gpu.QueueSubmitter;
        var timeline = queue.Timeline;
        var scratch = m_scratch.BufferHandle;
        var first = m_out.CommandBufferHandle;
        var second = m_back.CommandBufferHandle;
        const GpuStage Readers = GpuStage.ComputeShader | GpuStage.VertexShader | GpuStage.FragmentShader | GpuStage.VertexInput;
        var access = GpuRegion.ReaderAccess(Readers);

        var reused = m_until != 0;
        // An earlier deferred reader reaches the graphics queue before either
        // copy. An unknown result never certifies recycling this workspace.
        m_until = ulong.MaxValue;
        Seal();
        recorder.BeginCommandBuffer(first);
        recorder.TransitionBuffer(first, buffer, access, GpuAccess.TransferRead, Readers, GpuStage.Transfer);
        recorder.TransitionBuffer(first, scratch, reused ? GpuAccess.TransferRead : GpuAccess.None, GpuAccess.CopyWrite,
            reused ? GpuStage.Transfer : GpuStage.TopOfPipe, GpuStage.Transfer);
        recorder.CopyBuffer(first, buffer, scratch, bytes, sourceOffsetBytes: offset);
        recorder.TransitionBuffer(first, scratch, GpuAccess.CopyWrite, GpuAccess.TransferRead, GpuStage.Transfer, GpuStage.Transfer);
        recorder.EndCommandBuffer(first);
        queue.Submit([first]);
        _ = timeline.Checkpoint();
        rebind();

        recorder.BeginCommandBuffer(second);
        recorder.TransitionBuffer(second, buffer, GpuAccess.TransferRead, GpuAccess.CopyWrite, GpuStage.Transfer, GpuStage.Transfer);
        recorder.CopyBuffer(second, scratch, buffer, bytes, destinationOffsetBytes: offset);
        recorder.TransitionBuffer(second, buffer, GpuAccess.CopyWrite, access, GpuStage.Transfer, Readers);
        recorder.EndCommandBuffer(second);

        queue.Submit([second]);
        m_until = timeline.Checkpoint();
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        if (m_until == ulong.MaxValue) {
            m_gpu.Retirement.UntilDrain(m_out);
            m_gpu.Retirement.UntilDrain(m_back);
            m_gpu.Retirement.UntilDrain(m_scratch, checked((long)Bytes));
        } else if (m_until != 0) {
            m_gpu.Retirement.Retire(m_out);
            m_gpu.Retirement.Retire(m_back);
            m_gpu.Retirement.Retire(m_scratch, checked((long)Bytes));
        } else {
            m_back.Dispose();
            m_out.Dispose();
            m_scratch.Dispose();
        }
    }
}
