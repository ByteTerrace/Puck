using Puck.Abstractions.Gpu;

namespace Puck.Shaders;

/// <summary>A package recorder's copy of one range of a buffer its pass writes, a readback buffer a frame slot: the recorder
/// prepares a frame's copy as it decides the frame (<see cref="Prepare"/>), the node takes it after the pass through the
/// recorder's <see cref="IRenderGraphPackageReadback.TryReadback"/> (<see cref="Take"/>), and the copied bytes reach the
/// completion callback with the state the frame was prepared with once the node proves the slot complete
/// (<see cref="RenderGraphSlotResults{T}"/>), which precedes the next copy into that slot's buffer. A copy that never
/// reached a submission is never read. Single-threaded, on the frame thread.</summary>
/// <typeparam name="TState">What a frame's reading is read against: the band or extent it was recorded at.</typeparam>
public sealed class RenderGraphSlotReadback<TState> : IRenderGraphSlotObserver, IDisposable {
    private readonly RenderGraphPackageRecorderContext m_context;
    private readonly ulong m_sizeBytes;
    private readonly string m_detail;
    private readonly Action<ReadOnlySpan<byte>, TState> m_complete;
    private readonly Action<TState>? m_discard;
    private readonly Slot[] m_slots;
    private readonly RenderGraphSlotResults<Slot> m_results;
    private readonly byte[] m_bytes;
    private bool m_disposed;

    /// <summary>Initializes a new instance of the <see cref="RenderGraphSlotReadback{TState}"/> class, a slot for each of
    /// the recorder's frames in flight, whose buffers are created at their first copy.</summary>
    /// <param name="context">The recorder's context: its frames in flight, its buffer factory and the names its buffers
    /// carry.</param>
    /// <param name="sizeBytes">The bytes one copy reads; positive and at most <see cref="int.MaxValue"/>.</param>
    /// <param name="detail">The detail each slot's buffer is named by.</param>
    /// <param name="complete">Receives each completed copy's bytes, valid only during the call, with its frame's
    /// state.</param>
    /// <param name="discard">Receives the state of a copy that was never read: one prepared and never taken, replaced or
    /// withdrawn, recorded and never submitted, or submitted and abandoned; or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="context"/>, <paramref name="detail"/> or
    /// <paramref name="complete"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeBytes"/> is zero or past
    /// <see cref="int.MaxValue"/>.</exception>
    public RenderGraphSlotReadback(RenderGraphPackageRecorderContext context, ulong sizeBytes, string detail, Action<ReadOnlySpan<byte>, TState> complete, Action<TState>? discard = null) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: detail);
        ArgumentNullException.ThrowIfNull(argument: complete);
        ArgumentOutOfRangeException.ThrowIfZero(sizeBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sizeBytes, (ulong)int.MaxValue);
        m_context = context;
        m_sizeBytes = sizeBytes;
        m_detail = detail;
        m_complete = complete;
        m_discard = discard;
        m_bytes = new byte[(int)sizeBytes];
        m_slots = new Slot[context.InFlightFrames];
        for (var index = 0; (index < m_slots.Length); index++) { m_slots[index] = new Slot(); }
        m_results = new RenderGraphSlotResults<Slot>(slots: m_slots.Length, generation: context.Generation, complete: Read, discard: (discard is null) ? null : (slot => discard(slot.State)));
    }

    /// <summary>Gets the bytes of the readback buffers created so far, which the recorder owns until it disposes this.</summary>
    public ulong ReadbackBytes => m_slots.Aggregate(0UL, static (bytes, slot) => checked((bytes + (slot.Buffer?.SizeBytes ?? 0UL))));

    /// <summary>Drops the slot's prepared copy that the node never took, giving its state to the discard callback.</summary>
    /// <param name="slot">The frame slot.</param>
    public void Withdraw(int slot) {
        var target = m_slots[slot];

        if (!target.Prepared) { return; }
        target.Prepared = false;
        m_discard?.Invoke(target.State);
    }
    /// <summary>Prepares the frame's copy of a slot, withdrawing one prepared for it that the node never took
    /// (<see cref="Withdraw"/>).</summary>
    /// <param name="slot">The frame slot recorded into.</param>
    /// <param name="version">The version of the pass's output the copy reads.</param>
    /// <param name="sourceOffsetBytes">The first byte of the output the copy reads.</param>
    /// <param name="state">What the frame's reading is read against.</param>
    public void Prepare(int slot, string version, ulong sourceOffsetBytes, TState state) {
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);
        Withdraw(slot: slot);

        var target = m_slots[slot];

        target.Buffer ??= m_context.Services.BufferFactory.CreateReadback(sizeBytes: m_sizeBytes,
            name: new GpuObjectName(owner: m_context.Instance, part: m_context.Pass, detail: m_detail, index: slot));
        target.Version = version;
        target.Offset = sourceOffsetBytes;
        target.State = state;
        target.Prepared = true;
    }
    /// <summary>Takes the slot's prepared copy for the node to record, and captures it with the slot's recording.</summary>
    /// <param name="slot">The frame slot recorded into.</param>
    /// <param name="readback">The copy, when one was prepared; default otherwise.</param>
    /// <returns>Whether a copy was prepared.</returns>
    public bool Take(int slot, out RenderGraphBufferReadback readback) {
        var target = m_slots[slot];

        if (!target.Prepared) {
            readback = default;
            return false;
        }
        target.Prepared = false;
        m_results.Record(result: target, slot: slot);
        readback = new RenderGraphBufferReadback(Version: target.Version!, SourceOffsetBytes: target.Offset, SizeBytes: m_sizeBytes, Destination: target.Buffer!);
        return true;
    }
    /// <summary>Reports the slot's recording submitted.</summary>
    /// <param name="slot">The submitted frame slot.</param>
    public void Submitted(int slot) => m_results.Submitted(slot: slot);
    /// <summary>Reports the slot's previous submission complete, which reads its copy.</summary>
    /// <param name="slot">The completed frame slot.</param>
    public void Completed(int slot) => m_results.Completed(slot: slot);
    /// <summary>Reports the slot's previous submission abandoned, which drops its copy unread.</summary>
    /// <param name="slot">The abandoned frame slot.</param>
    public void Abandoned(int slot) => m_results.Abandoned(slot: slot);

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        foreach (var slot in m_slots) { slot.Buffer?.Dispose(); }
    }

    private void Read(Slot slot) {
        slot.Buffer!.Read(destination: m_bytes);
        m_complete(m_bytes, slot.State);
    }

    private sealed class Slot {
        public IGpuReadbackBuffer? Buffer;
        public string? Version;
        public ulong Offset;
        public TState State = default!;
        public bool Prepared;
    }
}
