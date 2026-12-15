using System.Diagnostics;

namespace Puck.Abstractions.Gpu;

/// <summary>Mapping operations that the submitter issues between submissions.</summary>
public abstract class GpuBufferMappings {
    private protected GpuBufferMappings() { }
    internal abstract bool Pending { get; }
    internal abstract void Issue();
}

/// <summary>
/// Workers publish complete buffer changes to one device generation. The submitter takes a finite prefix with one
/// exchange, never holding a producer lock during a queue call. Releases wait for the native bind's signal or a
/// checkpoint behind the updates. An unknown result keeps the resources until teardown.
/// </summary>
/// <typeparam name="T">One native binding.</typeparam>
/// <param name="timeline">The device completion timeline.</param>
/// <param name="bind">Issues prepared bindings and returns their completion point when the operation signals one.</param>
public sealed class GpuBufferMappings<T>(Func<GpuQueueTimeline> timeline, Func<ReadOnlySpan<(nint Buffer, T[] Bindings)>, GpuStage, ulong?> bind) : GpuBufferMappings {
    private sealed class Change(nint buffer, T[]? bindings, Action? release, Action<ulong?>? settled, GpuStage firstAccess = GpuStage.None) {
        public readonly GpuStage FirstAccess = firstAccess;
        public readonly nint Buffer = buffer;
        public readonly T[]? Bindings = bindings;
        public readonly Action? Release = release;
        public readonly Action<ulong?>? Settled = settled;
        public Change? Next;
    }

    private static readonly string[] IssueSteps = ["bind"];
    private static readonly Change Closed = new(0, null, null, null);
    private Change? m_head;
    private readonly List<(nint Buffer, T[] Bindings)> m_bindings = [];
    private readonly GpuRetirementQueue<Action> m_retired = new();
    private bool m_issuing;
    private bool m_failed;

    internal override bool Pending => Volatile.Read(ref m_head) is not null || m_failed;

    internal void Fail() => m_failed = true;

    /// <summary>Publishes a complete change before its pages become writable. May be called from any thread.</summary>
    /// <param name="buffer">The buffer handle, ignored for a checkpoint.</param>
    /// <param name="bindings">Prepared native ranges owned by the queue, or null for a checkpoint.</param>
    /// <param name="release">Returns the old backing after completion or at device teardown.</param>
    /// <param name="settled">Receives the queued signal value, or null when the change could not be certified.</param>
    /// <param name="firstAccess">The first consumer of newly bound bytes. A normal staged upload is a compute dispatch,
    /// while restoring a relocated page uses a transfer. An unbind has no new consumer.</param>
    public void Enqueue(nint buffer, T[]? bindings, Action? release = null, Action<ulong?>? settled = null, GpuStage firstAccess = GpuStage.ComputeShader) {
        if (bindings is { Length: 0 }) { throw new ArgumentException("A mapping needs at least one range.", nameof(bindings)); }
        if (bindings is not null) { ArgumentOutOfRangeException.ThrowIfZero(buffer); }
        if ((firstAccess & ~(GpuStage.ComputeShader | GpuStage.Transfer)) != 0) { throw new ArgumentOutOfRangeException(nameof(firstAccess)); }
        var change = new Change(buffer, bindings, release, settled, firstAccess);
        do {
            change.Next = Volatile.Read(ref m_head);
            if (ReferenceEquals(change.Next, Closed)) {
                settled?.Invoke(null);
                release?.Invoke();
                return;
            }
        } while (!ReferenceEquals(Interlocked.CompareExchange(ref m_head, change, change.Next), change.Next));
    }

    // A bind can itself checkpoint and read the queue. Never take changes that arrived during that call, or
    // issue a larger timeline value while a signal is outstanding.
    internal override void Issue() {
        if (m_issuing || (!Pending && m_retired.Count == 0)) { return; }
        if (ReferenceEquals(Volatile.Read(ref m_head), Closed)) { return; }
        var clock = timeline();
        if (clock.Signaling) { return; }
        m_issuing = true;
        try {
            if (Pending) { Issue(Take(closing: false), clock); }
            PollRetired();
        } finally {
            m_issuing = false;
        }
    }

    internal void PollRetired() {
        if (!m_failed && m_retired.Count != 0) { m_retired.Release(timeline().Completed, static release => release()); }
    }

    private void Issue(Change? first, GpuQueueTimeline clock) {
        ulong? after = null;
        try {
            if (m_failed) { throw new DeviceLostException("A previous buffer mapping failed on this device."); }
            var checkpoint = false;
            var firstAccess = GpuStage.None;
            for (var change = first; change is not null; change = change.Next) {
                if (change.Bindings is { } bindings) {
                    m_bindings.Add((change.Buffer, bindings));
                    firstAccess |= change.FirstAccess;
                }
                checkpoint |= change.Release is not null || change.Settled is not null;
            }
            if (m_bindings.Count != 0) {
                var start = Stopwatch.GetTimestamp();
                after = bind(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(m_bindings), firstAccess);
                LongSteps.Note([start, Stopwatch.GetTimestamp()], IssueSteps, "Puck.Gpu", "[gpu.mapped] long issue", "changes", m_bindings.Count);
            }
            if (checkpoint) { after ??= clock.Checkpoint(); }
        } catch {
            m_failed = true;
            throw;
        } finally {
            m_bindings.Clear();
            for (var change = first; change is not null; change = change.Next) {
                if (change.Release is { } release) {
                    if (after is { } value) { m_retired.Retire(value, release); }
                    else { m_retired.Hold(release); }
                }
                change.Settled?.Invoke(after);
            }
        }
    }

    // The detached chain belongs to this thread alone. Reverse it to recover publication order.
    private Change? Take(bool closing) {
        var head = Interlocked.Exchange(ref m_head, closing ? Closed : null);
        Change? first = null;
        while (head is not null && !ReferenceEquals(head, Closed)) {
            var next = head.Next;
            head.Next = first;
            first = head;
            head = next;
        }
        return first;
    }

    /// <summary>Ends the generation after drain or loss. Called on the submission thread before freeing the arena.</summary>
    public void Close() {
        var first = Take(closing: true);
        m_retired.Release(ulong.MaxValue, static release => release());
        for (var change = first; change is not null; change = change.Next) {
            change.Settled?.Invoke(null);
            change.Release?.Invoke();
        }
    }
}
