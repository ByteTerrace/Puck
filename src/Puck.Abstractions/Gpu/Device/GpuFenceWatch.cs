using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// Turns an armed fence's completion into a host event where the backend cannot register one: Vulkan has no call that
/// sets an event when a <c>VkFence</c> signals, and Direct3D 12's <c>SetEventOnCompletion</c> can refuse. Each watched
/// fence is waited in the driver by a watcher thread of its own (<see cref="GpuBatchedSubmissionFence.WaitNativeFor"/>,
/// a host wait), which sets every event asked of it once the fence completes, its device reports a loss, or it is
/// withdrawn. Fences are waited independently, so one queue's pending submission never hides another's completion,
/// whatever order the watches were asked in. A second watch of a fence already watched joins it rather than taking a
/// thread. Watcher threads are started as more fences are outstanding at once than threads are idle, and an idle one
/// parks on a monitor for the next watch.
/// <para>Invariant: no fence is reset or destroyed while a watcher is inside its native wait, which Vulkan requires of
/// <c>vkResetFences</c> and <c>vkDestroyFence</c> and Direct3D 12 of a fence's release. <see cref="Withdraw"/> is the one
/// door, and <see cref="GpuBatchedSubmissionFence"/> calls it before its drain and its disposal, the only places a
/// backend resets or releases its native fence; it returns only once no watcher is inside the wait for that fence. A
/// watcher waits in slices of <see cref="Slice"/>, so a withdrawn fence that never signals is given up within one.</para>
/// </summary>
internal static class GpuFenceWatch {
    /// <summary>The longest one native wait of a watcher blocks before it reads whether its fence was withdrawn: a tenth
    /// of a second.</summary>
    internal static readonly TimeSpan Slice = TimeSpan.FromMilliseconds(value: 100);

    // A withdrawal's round: the slice the watcher is inside, and as long again for it to leave.
    private static readonly TimeSpan WithdrawRound = (Slice + Slice);
    private static readonly WaitReason IdleReason = new(Subsystem: "gpu", WaitsFor: "a fence to watch");
    private static readonly WaitReason WithdrawReason = new(Subsystem: "gpu", WaitsFor: "a fence watcher to leave a withdrawn fence's native wait");
    private static readonly object Gate = new();
    // Watches no watcher has taken yet, and those a watcher is inside the native wait for. Under Gate.
    private static readonly Queue<Watch> Pending = new();
    private static readonly List<Watch> Waiting = [];
    // Watcher threads parked for the next watch. Under Gate.
    private static int Idle;

    /// <summary>Sets <paramref name="signal"/> once <paramref name="fence"/>'s armed submission completes, its device
    /// reports a loss, or the fence is withdrawn. Never blocks.</summary>
    /// <param name="fence">The armed fence.</param>
    /// <param name="signal">The event to set.</param>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    internal static void Begin(GpuBatchedSubmissionFence fence, EventWaitHandle signal) {
        lock (Gate) {
            if (Find(fence: fence) is { } watch) {
                watch.Signals.Add(item: signal);

                return;
            }

            Pending.Enqueue(item: new Watch(fence: fence, signal: signal));
            if (Pending.Count > Idle) {
                _ = HostThreads.Start(start: Work, name: "Puck GPU fence watch", threadClass: HostThreadClass.Normal);
            }
            Monitor.PulseAll(obj: Gate);
        }
    }
    /// <summary>Ends every watch of <paramref name="fence"/> and returns once no watcher is inside its native wait for
    /// it, so the caller may reset or release the native fence. A fence that has signaled, the usual case, releases its
    /// watcher at once.</summary>
    /// <param name="fence">The fence about to be reset or released.</param>
    internal static void Withdraw(GpuBatchedSubmissionFence fence) {
        lock (Gate) {
            // A watch no watcher has taken is ended here, its events set as a watcher sets them; a watcher skips it.
            foreach (var watch in Pending) {
                if (ReferenceEquals(objA: watch.Fence, objB: fence) && !watch.Withdrawn) {
                    watch.Withdrawn = true;
                    SetSignals(watch: watch);
                }
            }
            while (Waited(fence: fence) is { } waited) {
                waited.Withdrawn = true;
                // The watcher pulses as it leaves each watch, within one slice of the withdrawal at the latest. Each
                // round is synchronous: never clipped to a pump's allowance, since a round clipped to a spent allowance
                // would return at once and spin until the watcher left, but charged to it. A round the watcher outlasts
                // is the door's expired wait, and the withdrawal waits on.
                if (HostWaits.OnCondition(deadline: WaitDeadline.Synchronous(budget: WithdrawRound), monitor: Gate, reason: in WithdrawReason) == WaitOutcome.DeadlinePassed) {
                    EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"[gpu: a fence watcher stayed in its native wait {WithdrawRound.TotalMilliseconds:0} ms after the fence was withdrawn; the withdrawal waits on]");
                }
            }
        }
    }

    // A watch of the fence that will still set its events, pending or waited.
    private static Watch? Find(GpuBatchedSubmissionFence fence) {
        foreach (var watch in Pending) {
            if (ReferenceEquals(objA: watch.Fence, objB: fence) && !watch.Withdrawn) { return watch; }
        }

        return ((Waited(fence: fence) is { Withdrawn: false } waited) ? waited : null);
    }
    private static Watch? Waited(GpuBatchedSubmissionFence fence) {
        foreach (var watch in Waiting) {
            if (ReferenceEquals(objA: watch.Fence, objB: fence)) { return watch; }
        }

        return null;
    }
    // Sets every event asked of a watch, on completion, on a reported loss and on withdrawal alike: whoever wakes reads
    // the fence. Under Gate, so no signal joins the watch after it was set.
    private static void SetSignals(Watch watch) {
        foreach (var signal in watch.Signals) {
            try {
                _ = signal.Set();
            } catch (ObjectDisposedException) {
                // Its waiter closed it and waits no more; the watcher thread outlives every waiter.
            }
        }
    }
    private static void Work() {
        var consumer = HostWaits.ClaimConsumer(reason: IdleReason);
        Watch? done = null;

        while (true) {
            Watch watch;

            lock (Gate) {
                if (done is not null) {
                    _ = Waiting.Remove(item: done);
                    SetSignals(watch: done);
                    done = null;
                    Monitor.PulseAll(obj: Gate);
                }
                while (!Pending.TryDequeue(result: out watch!)) {
                    Idle++;
                    try {
                        HostWaits.IdleOnCondition(consumer: consumer, monitor: Gate);
                    } finally {
                        Idle--;
                    }
                }
                if (watch.Withdrawn) { continue; }
                Waiting.Add(item: watch);
            }

            // The watcher is the fence's consumer: its wait is its work, so a slice that passes before the fence signals
            // is no expiry (HostWaits.Idle over the fence's slices); between slices it reads the withdrawal.
            var native = new NativeSlices(fence: watch.Fence);

            while (true) {
                bool reached;

                try {
                    reached = HostWaits.Idle(consumer: consumer, slice: Slice, slices: ref native);
                } catch (Exception failure) {
                    // A failed wait ends the watch: the woken waiter reads the fence and meets a lost device itself. Any
                    // other failure (a wait the operating system refused) would otherwise vanish here, so it is named.
                    if (failure is not DeviceLostException) {
                        EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"[gpu: the fence watch ended on a failed wait, and its waiter is woken unproven: {failure.GetType().Name}: {failure.Message}]");
                    }
                    reached = true;
                }
                if (reached || Volatile.Read(location: ref watch.Withdrawn)) { break; }
            }
            done = watch;
        }
    }

    // One watched fence's native wait for the door, a slice at a time (GpuBatchedSubmissionFence.WaitNativeFor).
    private readonly struct NativeSlices(GpuBatchedSubmissionFence fence) : IWaitSlices {
        public bool WaitSlice(TimeSpan slice) => fence.WaitNativeFor(slice: slice);
    }
    private sealed class Watch(GpuBatchedSubmissionFence fence, EventWaitHandle signal) {
        public readonly GpuBatchedSubmissionFence Fence = fence;
        public readonly List<EventWaitHandle> Signals = [signal];
        public bool Withdrawn;
    }
}
