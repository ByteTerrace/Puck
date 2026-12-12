using System.Diagnostics;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>One blocking wait on a GPU fence as its backend answers it, a slice at a time
/// (<see cref="GpuFenceWait.Until"/>).</summary>
public interface IGpuFenceSlices {
    /// <summary>Gets the fence's completed value now, or <see langword="null"/> for a fence that counts no values (a Vulkan
    /// binary fence).</summary>
    ulong? Completed { get; }

    /// <summary>Names the fence in a stall report: its backend, its native handle and, for a fence that counts values,
    /// the value waited for.</summary>
    /// <returns>The fence's name.</returns>
    string Describe();
    /// <summary>Blocks for at most <paramref name="slice"/> until the fence reaches what is waited for, then asks the
    /// device whether the operating system or the driver removed it. A slice that passes is never a loss on its own.</summary>
    /// <param name="slice">The longest the call may block.</param>
    /// <returns>Whether the wait ended: the fence reached its value, or the device was lost and the backend reports it
    /// (by throwing its loss, or by keeping the result its caller reads).</returns>
    bool WaitSlice(TimeSpan slice);
}

/// <summary>
/// The one rule every synchronous wait on a GPU fence follows, on every backend: only the operating system or the driver
/// declares a device lost, never the time a wait took. Windows' timeout detection removes a device whose work stops
/// making progress, and the device then reports it (a Direct3D fence reads <c>UINT64_MAX</c> and
/// <c>GetDeviceRemovedReason</c> names the cause; Vulkan answers <c>VK_ERROR_DEVICE_LOST</c>). A device that is merely
/// slow (WARP, GPU-based validation, a long bake) finishes its work, however long that takes.
/// <para>The wait blocks a slice (<see cref="Slice"/>) at a time and, after each, the backend reads the device's removed
/// state and the fence. While the device is not removed the wait goes on, and each <see cref="ReportEvery"/> it writes
/// one stall line naming the fence, the waiting thread, how long it has waited and, for a fence that counts values,
/// its completed value and how long that has stood still.</para>
/// <para>The fence alone cannot tell one long submission from a queue waiting on a value nothing will signal (a deadlock
/// in Puck's own synchronization): both leave it unmoved, and neither is a loss the operating system resets. So after
/// each stall line the waiting thread asks its witnesses (<see cref="Witness"/>), the owners of work it put on the queue,
/// to name what they still have in flight there and whether each piece has finished: a piece submitted ahead of the
/// waited value that has not finished is a long submission, and a queue whose earlier work has all finished while the
/// value stays unmoved is waiting on something else. The wait goes on either way.</para>
/// </summary>
public static class GpuFenceWait {
    // The witnesses of every thread, each with the thread that registered it, which alone asks it, or EveryThread for one
    // every thread's stalled wait asks (Witness).
    private static readonly List<(int Thread, Action Report)> Witnesses = [];
    private static readonly Lock WitnessGate = new();
    // The thread a witness every thread asks is registered under: no managed thread's id, which starts at one.
    private const int EveryThread = 0;

    /// <summary>The longest one slice blocks before the device's removed state is read again: one second, within the
    /// two seconds Windows' timeout detection allows a device before removing it.</summary>
    public static readonly TimeSpan Slice = TimeSpan.FromSeconds(seconds: 1);

    /// <summary>How often a wait still going writes its stall line: the synchronous budget
    /// (<see cref="WaitDeadline.SynchronousBudget"/>) every synchronous door reports a stall at.</summary>
    public static TimeSpan ReportEvery => WaitDeadline.SynchronousBudget;

    /// <summary>Blocks until <paramref name="fence"/>'s wait ends, slice by slice, writing a stall line to
    /// <paramref name="source"/>'s diagnostics each <see cref="ReportEvery"/> it goes on.</summary>
    /// <typeparam name="TFence">The backend's slices.</typeparam>
    /// <param name="fence">The wait; the backend may keep its result in it.</param>
    /// <param name="source">The diagnostics source the stall lines go to: the backend's library.</param>
    public static void Until<TFence>(ref TFence fence, string source) where TFence : struct, IGpuFenceSlices {
        var began = Stopwatch.GetTimestamp();

        if (fence.WaitSlice(slice: Slice)) {
            return;
        }

        var completed = fence.Completed;
        var movedAt = began;
        var reportedAt = began;

        while (!fence.WaitSlice(slice: Slice)) {
            var now = Stopwatch.GetTimestamp();
            var reading = fence.Completed;

            if (reading != completed) {
                completed = reading;
                movedAt = now;
            }
            if (Stopwatch.GetElapsedTime(startingTimestamp: reportedAt, endingTimestamp: now) >= ReportEvery) {
                reportedAt = now;
                EngineDiagnostics.For(source: source)?.WriteLine(value: StallLine(
                    completed: completed,
                    fence: fence.Describe(),
                    stillFor: Stopwatch.GetElapsedTime(startingTimestamp: movedAt, endingTimestamp: now),
                    waited: Stopwatch.GetElapsedTime(startingTimestamp: began, endingTimestamp: now)
                ));
                AskWitnesses();
            }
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

    private static string StallLine(string fence, ulong? completed, TimeSpan waited, TimeSpan stillFor) {
        var progress = ((completed is { } value)
            ? $"; it reads {value}, unmoved for {stillFor.TotalSeconds:0} s"
            : string.Empty);

        var owner = GpuFenceBlocking.Current is { } queued ? $" queued by {queued.Describe()}" : string.Empty;
        return $"[gpu: thread '{Thread.CurrentThread.Name ?? Environment.CurrentManagedThreadId.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}' has waited {waited.TotalSeconds:0} s on {fence}{owner}{progress}. The device reports no removal, so the wait goes on. Site {GpuFenceBlocking.SiteNow()}]";
    }
}
