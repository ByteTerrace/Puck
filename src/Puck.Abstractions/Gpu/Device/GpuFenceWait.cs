using System.Diagnostics;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>One blocking wait on a GPU fence as its backend answers it, a slice at a time, through the wait door
/// (<see cref="GpuFenceWait.Until"/>). Each slice (<see cref="IWaitSlices.WaitSlice"/>) blocks for at most the time it is
/// handed until the fence reaches what is waited for, then asks the device whether the operating system or the driver
/// removed it; a slice that passes is never a loss on its own.</summary>
public interface IGpuFenceSlices : IWaitSlices {
    /// <summary>Gets the fence's completed value now, or <see langword="null"/> for a fence that counts no values (a Vulkan
    /// binary fence).</summary>
    ulong? Completed { get; }

    /// <summary>Names the fence in a stall report: its backend, its native handle and, for a fence that counts values,
    /// the value waited for.</summary>
    /// <returns>The fence's name.</returns>
    string Describe();
}

/// <summary>
/// The one rule every synchronous wait on a GPU fence follows, on every backend: only the operating system or the driver
/// declares a device lost, never the time a wait took. Windows' timeout detection removes a device whose work stops
/// making progress, and the device then reports it (a Direct3D fence reads <c>UINT64_MAX</c> and
/// <c>GetDeviceRemovedReason</c> names the cause; Vulkan answers <c>VK_ERROR_DEVICE_LOST</c>). A device that is merely
/// slow (WARP, GPU-based validation, a long bake) finishes its work, however long that takes.
/// <para>The wait passes the wait door as a device wait (<see cref="HostWaits.OnDevice{TSlices}"/>), so it stands in
/// <c>world.wait</c> under its reason and the time it blocks is the door's to count (<see cref="HostWaits.DeviceBlocked"/>).
/// It blocks a slice (<see cref="Slice"/>) at a time and, after each, the backend reads the device's removed state and the
/// fence. While the device is not removed the wait goes on, and each <see cref="ReportEvery"/> it writes one stall line
/// naming the fence, the waiting thread, how long it has waited and, for a fence that counts values, its completed value
/// and how long that has stood still.</para>
/// <para>The fence alone cannot tell one long submission from a queue waiting on a value nothing will signal (a deadlock
/// in Puck's own synchronization): both leave it unmoved, and neither is a loss the operating system resets. So after
/// each stall line the waiting thread asks its witnesses (<see cref="Witness"/>), the owners of work it put on the queue,
/// to name what they still have in flight there and whether each piece has finished: a piece submitted ahead of the
/// waited value that has not finished is a long submission, and a queue whose earlier work has all finished while the
/// value stays unmoved is waiting on something else. The wait goes on either way.</para>
/// <para>One wait does not go on: a teardown's (<see cref="GpuTeardown"/>), which bounds its own thread's fence waits by
/// its deadline, since it cannot wait forever for a device hung without being removed. A fence wait that reaches that
/// bound ends by throwing, and the teardown keeps what the device's work may still read.</para>
/// </summary>
public static class GpuFenceWait {
    // The witnesses of every thread, each with the thread that registered it, which alone asks it, or EveryThread for one
    // every thread's stalled wait asks (Witness).
    private static readonly List<(int Thread, Action Report)> Witnesses = [];
    private static readonly Lock WitnessGate = new();
    // The thread a witness every thread asks is registered under: no managed thread's id, which starts at one.
    private const int EveryThread = 0;
    private static readonly WaitReason FenceReason = new(Subsystem: "gpu", WaitsFor: "a fence the device signals");

    // The submission fence whose wait the calling thread is in, which a stall line names as the work's owner; set by
    // GpuBatchedSubmissionFence around its backend's wait.
    [ThreadStatic] internal static GpuBatchedSubmissionFence? Queuing;
    // The teardown deadline bounding the calling thread's fence waits (BoundBy), or null.
    [ThreadStatic] private static WaitDeadline? Bound;
    // Whether a fence wait on the calling thread reached the teardown deadline since its bound was set.
    [ThreadStatic] private static bool BoundReached;

    /// <summary>The longest one slice blocks before the device's removed state is read again: one second, within the
    /// two seconds Windows' timeout detection allows a device before removing it.</summary>
    public static readonly TimeSpan Slice = TimeSpan.FromSeconds(seconds: 1);

    /// <summary>How often a wait still going writes its stall line: the synchronous budget
    /// (<see cref="WaitDeadline.SynchronousBudget"/>) every synchronous door reports a stall at.</summary>
    public static TimeSpan ReportEvery => WaitDeadline.SynchronousBudget;

    /// <summary>Blocks until <paramref name="fence"/>'s wait ends, slice by slice through the wait door, writing a stall
    /// line to <paramref name="source"/>'s diagnostics each <see cref="ReportEvery"/> it goes on.</summary>
    /// <typeparam name="TFence">The backend's slices.</typeparam>
    /// <param name="fence">The wait; the backend may keep its result in it.</param>
    /// <param name="source">The diagnostics source the stall lines go to: the backend's library.</param>
    /// <exception cref="GpuTeardownDeadlineException">The calling thread is a teardown's (<see cref="GpuTeardown"/>) and
    /// its deadline passed with the device neither finished nor removed.</exception>
    public static void Until<TFence>(ref TFence fence, string source) where TFence : struct, IGpuFenceSlices {
        var began = Stopwatch.GetTimestamp();
        var watched = new Watched<TFence>(began: began, fence: fence);
        var bound = Bound;

        try {
            while (true) {
                var round = WaitDeadline.Synchronous(budget: ReportEvery);

                if (bound is { } teardown) {
                    round = round.Earliest(other: teardown);
                }
                if (HostWaits.OnDevice(deadline: round, reason: in FenceReason, slices: ref watched) == WaitOutcome.Completed) {
                    return;
                }

                var now = Stopwatch.GetTimestamp();

                if (bound is { HasPassed: true }) {
                    BoundReached = true;

                    throw new GpuTeardownDeadlineException(fence: watched.Fence.Describe(), waited: Stopwatch.GetElapsedTime(startingTimestamp: began, endingTimestamp: now));
                }
                EngineDiagnostics.For(source: source)?.WriteLine(value: StallLine(
                    completed: watched.Reading,
                    fence: watched.Fence.Describe(),
                    stillFor: Stopwatch.GetElapsedTime(startingTimestamp: watched.MovedAt, endingTimestamp: now),
                    waited: Stopwatch.GetElapsedTime(startingTimestamp: began, endingTimestamp: now)
                ));
                AskWitnesses();
            }
        } finally {
            fence = watched.Fence;
        }
    }
    /// <summary>Registers a report a stalled wait runs after each of its stall lines: the work the reporter has in flight
    /// on the device's queue and how far it has got. By default the report is the calling thread's: it runs on that
    /// thread alone, inside its wait, so it may read what only that thread writes. A report every thread's stalled wait
    /// runs (<paramref name="everyThread"/>), such as a device's queue breadcrumbs (<see cref="GpuQueueBreadcrumbs"/>),
    /// runs on whichever thread waits, so it reads only what any thread may read. A report that throws is
    /// skipped.</summary>
    /// <param name="report">Writes the reporter's lines to the engine's diagnostics.</param>
    /// <param name="everyThread">Whether every thread's stalled wait runs the report, rather than only the calling
    /// thread's.</param>
    /// <returns>The registration, which disposing withdraws; any thread may dispose it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="report"/> is <see langword="null"/>.</exception>
    public static IDisposable Witness(Action report, bool everyThread = false) {
        ArgumentNullException.ThrowIfNull(argument: report);

        var entry = (Thread: (everyThread ? EveryThread : Environment.CurrentManagedThreadId), Report: report);

        lock (WitnessGate) { Witnesses.Add(item: entry); }

        return new Withdrawal(entry: entry);
    }

    // Bounds every fence wait the calling thread makes, until the scope is disposed, by `deadline`: a teardown's drain
    // (GpuTeardown). The scope restores the bound it replaced and reports whether a wait reached this one.
    internal static TeardownBound BoundBy(WaitDeadline deadline) {
        var scope = new TeardownBound(previous: Bound, previousReached: BoundReached);

        Bound = deadline;
        BoundReached = false;
        return scope;
    }

    internal readonly struct TeardownBound(WaitDeadline? previous, bool previousReached) : IDisposable {
        // Whether a fence wait on this thread reached the bound since the scope began.
        public bool Reached => BoundReached;

        public void Dispose() {
            Bound = previous;
            BoundReached = previousReached;
        }
    }

    // Runs the witnesses every thread asks and the calling thread's own, in the order they registered, from a copy taken
    // under the gate, so one may withdraw itself as it reports.
    private static void AskWitnesses() {
        var thread = Environment.CurrentManagedThreadId;
        Action[] reports;

        lock (WitnessGate) { reports = [.. Witnesses.Where(predicate: entry => ((entry.Thread == thread) || (entry.Thread == EveryThread))).Select(selector: entry => entry.Report)]; }
        foreach (var report in reports) {
            try { report(); } catch (Exception) {
                // A witness only describes; the wait it reports on goes on whatever it met.
            }
        }
    }

    private sealed class Withdrawal((int Thread, Action Report) entry) : IDisposable {
        private int m_withdrawn;

        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_withdrawn, value: 1) != 0) { return; }
            lock (WitnessGate) { _ = Witnesses.Remove(item: entry); }
        }
    }

    // The backend's slices as the door drives them: no slice longer than Slice, so the device's removed state is read at
    // least once a slice, and after each slice that passes the fence's completed value is read, so a stall line can say
    // how long it has stood still.
    private struct Watched<TFence>(TFence fence, long began) : IWaitSlices where TFence : struct, IGpuFenceSlices {
        public TFence Fence = fence;
        // The fence's completed value at the last slice that passed, and when it last moved.
        public ulong? Reading;
        public long MovedAt = began;
        private bool m_read;

        public bool WaitSlice(TimeSpan slice) {
            if (Fence.WaitSlice(slice: ((slice > GpuFenceWait.Slice) ? GpuFenceWait.Slice : slice))) {
                return true;
            }

            var reading = Fence.Completed;

            if (!m_read) {
                m_read = true;
                Reading = reading;
            } else if (reading != Reading) {
                Reading = reading;
                MovedAt = Stopwatch.GetTimestamp();
            }

            return false;
        }
    }

    private static string StallLine(string fence, ulong? completed, TimeSpan waited, TimeSpan stillFor) {
        var progress = ((completed is { } value)
            ? $"; it reads {value}, unmoved for {stillFor.TotalSeconds:0} s"
            : string.Empty);

        var owner = Queuing is { } queued ? $" queued by {queued.Describe()}" : string.Empty;
        return $"[gpu: thread '{Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}' has waited {waited.TotalSeconds:0} s on {fence}{owner}{progress}. The device reports no removal, so the wait goes on. Site {SiteNow()}]";
    }
    // The methods the stalled wait blocked under, outside the fence's and the door's own types, innermost first.
    private static string SiteNow(int limit = 10) {
        try {
            var names = new List<string>(capacity: limit);
            foreach (var frame in new StackTrace(fNeedFileInfo: false).GetFrames()) {
                if ((frame.GetMethod() is not { DeclaringType: { } type } method) || (type.Namespace == typeof(GpuFenceWait).Namespace) || (type.Namespace == typeof(HostWaits).Namespace)) { continue; }
                names.Add(item: $"{type.Name}.{method.Name}");
                if (names.Count == limit) { break; }
            }
            return string.Join(separator: " < ", values: names);
        } catch (Exception) {
            // Missing stack metadata must never interrupt a live wait.
            return "unavailable";
        }
    }
}

/// <summary>A fence wait a teardown bounded (<see cref="GpuTeardown"/>) reached the teardown's deadline with the device
/// neither finished nor removed: what the device's queued work may still read must not be released.</summary>
public sealed class GpuTeardownDeadlineException : Exception {
    /// <summary>Initializes a new instance of the <see cref="GpuTeardownDeadlineException"/> class.</summary>
    /// <param name="fence">The fence the wait was on.</param>
    /// <param name="waited">How long the wait had blocked.</param>
    public GpuTeardownDeadlineException(string fence, TimeSpan waited) : base(message: $"A teardown's wait on {fence} reached its deadline after {waited.TotalSeconds:0.#} s with the device neither finished nor removed.") { }
    /// <summary>Initializes a new instance of the <see cref="GpuTeardownDeadlineException"/> class.</summary>
    public GpuTeardownDeadlineException() { }
    /// <summary>Initializes a new instance of the <see cref="GpuTeardownDeadlineException"/> class.</summary>
    /// <param name="message">The message.</param>
    public GpuTeardownDeadlineException(string message) : base(message: message) { }
    /// <summary>Initializes a new instance of the <see cref="GpuTeardownDeadlineException"/> class.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public GpuTeardownDeadlineException(string message, Exception innerException) : base(message: message, innerException: innerException) { }
}
