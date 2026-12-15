using System.Diagnostics;
using Puck.Abstractions.Pacing;
using Puck.Maths;

namespace Puck.Abstractions.Waiting;

/// <summary>
/// The engine's one door for blocking a thread. A wait on another subsystem's progress takes a deadline and a reason and
/// answers a <see cref="WaitOutcome"/>; only a queue's consumer (<see cref="WaitConsumer"/>) waits without one, and only
/// for its own next work. <c>WAIT001</c> refuses a blocking runtime member anywhere else in a project held to it.
/// <para>
/// The host loop registers its pump thread at each control phase (<see cref="BeginPumpIteration"/>): a slice deadline
/// wait on that thread is clipped to what the iteration's allowance has left and the time it blocked is charged to it,
/// so sequential slice waits between two control phases block for at most one allowance in all. A synchronous deadline
/// (<see cref="WaitDeadline.IsSynchronous"/>) is charged and never clipped: its caller cannot resume the wait, so a clip
/// could only fail it. A pump thread cannot claim a consumer, and a consumer's thread cannot become a pump.
/// </para>
/// <para>
/// One deadline form is neither clipped nor charged (<see cref="OnDelegatedWork"/>): the wait of a thread for work it
/// handed to a consumer thread that exists to run it. That is the waiter's own work on another thread, not another
/// subsystem's progress, so the work's own deadline bounds it and the allowance is left for the waits on other
/// subsystems. It takes the worker's <see cref="WaitConsumer"/>, which only that thread can mint.
/// </para>
/// <para>
/// The pacer's wait is serviced (<see cref="Pace"/> on a timer's deadline, <see cref="PaceOn"/> on a swap chain's present
/// queue): the pump thread sleeps on its deadline and on one wake event together and runs the work registered for it
/// (<see cref="Serve"/>, a <see cref="WaitService"/>) each time the event is set, so work that completes between two
/// iterations is taken up then rather than at the next one. Only those forms service: a wait inside an iteration never re-enters a service, so a service runs only between a frame's present
/// and the next control phase.
/// </para>
/// <para>
/// A native wait whose own call takes a timeout (a Win32 handle wait, a GPU fence's or a swap chain's present wait) passes
/// the door as slices (<see cref="IWaitSlices"/>): the door hands each slice no more than the wait's deadline leaves. A
/// wait for a device to finish work submitted to it (<see cref="OnDevice{TSlices}"/>) is, like a delegated wait, neither
/// clipped nor charged, and the door counts the time it blocked apart (<see cref="DeviceBlocked"/>), so a host reading
/// its frame tells work from waiting on the device.
/// </para>
/// <para>
/// The door keeps each thread's standing deadline wait and the latest expired ones (<see cref="Standing"/>,
/// <see cref="Expired"/>). A wait whose object is already complete returns before any of that and allocates nothing.
/// Waits read the host's monotonic clock (<see cref="Stopwatch"/>); none of this is simulation state.
/// </para>
/// </summary>
public static class HostWaits {
    private const int ExpiredCapacity = 16;
    // A device wait at least this long records where it blocked (TakeLongestDeviceWait): rare, so the stack walk it costs
    // lands only on a stall. The frames kept are the nearest outside this assembly, innermost first.
    private const int DeviceSiteFrames = 4;
    private static readonly long DeviceSiteTicks = (Stopwatch.Frequency / 50L);

    private static readonly Lock RegistryGate = new();
    private static readonly Lock ExpiredGate = new();
    private static readonly WaitRecord[] ExpiredRing = new WaitRecord[ExpiredCapacity];
    private static ThreadSlot[] Slots = [];
    private static int ExpiredCount;
    private static int ExpiredNext;

    [ThreadStatic]
    private static ThreadSlot? CurrentSlot;

    // Every served thread, kept for the life of the process so that its wake event is never finalized: a native
    // completion registered on the event's handle (a Direct3D 12 fence's) may set it after its service is gone.
    private static ServedThread[] ServedThreads = [];

    /// <summary>The shortest delay a service may ask to run again by (<see cref="Serve"/>): half a millisecond, the
    /// platform's high-resolution timer's own granularity. A service that asks for less is run again no sooner, so a
    /// serviced wait sleeps between runs and never spins.</summary>
    public static readonly TimeSpan LeastServiceDelay = TimeSpan.FromMilliseconds(value: 0.5);
    /// <summary>The longest a serviced wait on slices (<see cref="PaceOn{TSlices}"/>) blocks on them before it reads the
    /// thread's wake: one millisecond. A slice ends the moment what it waits on completes, so the latency is only that of a
    /// service woken meanwhile. A default awaiting measurement: a longer slice wakes the pump less often while it waits
    /// for the display, a shorter one takes a completed fence's work up sooner.</summary>
    public static readonly TimeSpan SlicedWakeLatency = TimeSpan.FromMilliseconds(value: 1.0);

    /// <summary>Gets the pump allowance the calling thread has left, or <see langword="null"/> when it is not the
    /// registered pump.</summary>
    public static TimeSpan? PumpAllowance =>
        ((CurrentSlot is { IsPump: true } slot) ? Stopwatch.GetElapsedTime(startingTimestamp: 0L, endingTimestamp: slot.AllowanceTicks) : null);

    /// <summary>Registers the calling thread as the host loop's pump and opens a fresh allowance for the iteration whose
    /// control phase just ran.</summary>
    /// <param name="allowance">The total the iteration's deadline waits may block for; zero or less lets none block.</param>
    /// <exception cref="InvalidOperationException">The calling thread holds a <see cref="WaitConsumer"/>.</exception>
    public static void BeginPumpIteration(TimeSpan allowance) {
        var slot = Slot();

        if (slot.Consumer is not null) {
            throw new InvalidOperationException(message: $"Thread '{slot.Owner.Name}' is a queue's consumer ({slot.Consumer.Reason}) and cannot be the host loop's pump.");
        }

        slot.IsPump = true;
        slot.AllowanceTicks = WaitDeadline.TicksOf(budget: allowance);
    }
    /// <summary>Ends the calling thread's registration as the pump; a no-op on any other thread.</summary>
    public static void EndPump() {
        if (CurrentSlot is { } slot) {
            slot.IsPump = false;
            slot.AllowanceTicks = 0L;
        }
    }
    /// <summary>Mints the consumer role for the calling thread, or returns the one it already holds.</summary>
    /// <param name="reason">What the consumer waits for while idle.</param>
    /// <returns>The calling thread's consumer.</returns>
    /// <exception cref="InvalidOperationException">The calling thread is the registered pump.</exception>
    public static WaitConsumer ClaimConsumer(in WaitReason reason) {
        var slot = Slot();

        if (slot.IsPump) {
            throw new InvalidOperationException(message: $"The host loop's pump thread cannot wait as a queue's consumer ({reason}); it waits with a deadline.");
        }

        return (slot.Consumer ??= new WaitConsumer(reason: reason, threadId: Environment.CurrentManagedThreadId));
    }

    /// <summary>Waits for <paramref name="handle"/> to signal. A signal taken by the wait is consumed, as
    /// <see cref="WaitHandle.WaitOne()"/> consumes it.</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the handle signaled before the deadline.</returns>
    public static WaitOutcome Wait(WaitHandle handle, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: handle);

        var wait = new HandleWait(handle: handle);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for a signal from a consumer running the caller's own delegated work.
    /// As for <see cref="OnDelegatedWork"/>, the caller's deadline alone bounds this wait and
    /// the pump does not charge the work to its blocking allowance.</summary>
    /// <param name="handle">The handed work's completion signal.</param>
    /// <param name="worker">The consumer that runs the work.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">The handed work's stall deadline.</param>
    /// <returns>Whether the handle signaled before the deadline.</returns>
    /// <exception cref="InvalidOperationException">The worker is the caller itself.</exception>
    public static WaitOutcome Wait(WaitHandle handle, WaitConsumer worker, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: handle);
        ThrowIfOwnWork(worker, in reason);

        var wait = new HandleWait(handle: handle);
        return Run(charged: false, deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="signal"/> to be set.</summary>
    /// <param name="signal">The event.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the event was set before the deadline.</returns>
    public static WaitOutcome Wait(ManualResetEventSlim signal, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: signal);

        var wait = new SignalWait(signal: signal);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="task"/> to finish. A faulted or canceled task counts as finished; the caller
    /// reads its result or exception afterwards.</summary>
    /// <param name="task">The task.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the task finished before the deadline.</returns>
    public static WaitOutcome Wait(Task task, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: task);

        var wait = new TaskWait(task: task);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Takes a permit from <paramref name="semaphore"/>. A wait whose deadline passes took no permit and owes no
    /// release.</summary>
    /// <param name="semaphore">The semaphore.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns><see cref="WaitOutcome.Completed"/> when a permit was taken.</returns>
    public static WaitOutcome Acquire(SemaphoreSlim semaphore, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: semaphore);

        var wait = new PermitWait(semaphore: semaphore);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="monitor"/> to be pulsed. The caller holds the monitor, as
    /// <see cref="Monitor.Wait(object)"/> requires, and re-tests its condition after the wait, whichever way it ended.</summary>
    /// <param name="monitor">The monitor's object, held by the calling thread.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the monitor was pulsed before the deadline.</returns>
    /// <exception cref="SynchronizationLockException">The calling thread does not hold the monitor.</exception>
    public static WaitOutcome OnCondition(object monitor, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: monitor);

        var wait = new ConditionWait(monitor: monitor);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="monitor"/> to be pulsed by <paramref name="worker"/>'s thread, which is
    /// running work the calling thread handed to it: the caller's own work on another thread, not another subsystem's
    /// progress. On the pump thread the wait is neither clipped to the iteration's allowance nor charged to it, since
    /// the time is the work's, which the pump would otherwise have spent running it; <paramref name="deadline"/>, the
    /// work's own stall deadline, is its only bound. The caller holds the monitor and re-tests its condition after the
    /// wait, as for <see cref="OnCondition"/>.</summary>
    /// <param name="monitor">The hand-off's monitor object, held by the calling thread.</param>
    /// <param name="worker">The consumer role of the thread that runs the work.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up: the handed work's stall deadline.</param>
    /// <returns>Whether the monitor was pulsed before the deadline.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="worker"/> is the calling thread's own role: a
    /// thread cannot wait for work it runs itself.</exception>
    /// <exception cref="SynchronizationLockException">The calling thread does not hold the monitor.</exception>
    public static WaitOutcome OnDelegatedWork(object monitor, WaitConsumer worker, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: monitor);
        ThrowIfOwnWork(worker, in reason);

        var wait = new ConditionWait(monitor: monitor);

        return Run(charged: false, deadline: deadline, reason: in reason, wait: ref wait);
    }
    private static void ThrowIfOwnWork(WaitConsumer worker, in WaitReason reason) {
        ArgumentNullException.ThrowIfNull(argument: worker);
        if (worker.ThreadId == Environment.CurrentManagedThreadId) {
            throw new InvalidOperationException(message: $"Thread {worker.ThreadId} cannot wait for work it runs itself ({reason}).");
        }
    }
    /// <summary>Waits for <paramref name="thread"/> to exit.</summary>
    /// <param name="thread">The started thread.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the thread exited before the deadline.</returns>
    public static WaitOutcome Join(Thread thread, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: thread);

        var wait = new JoinWait(thread: thread);

        return Run(deadline: deadline, reason: in reason, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="slices"/> to end, a slice at a time: a native wait whose own call takes a
    /// timeout (<see cref="IWaitSlices"/>). It is held as every deadline wait is: on the pump thread a slice deadline is
    /// clipped to the iteration's allowance and the time it blocked is charged to it.</summary>
    /// <typeparam name="TSlices">The native wait's slices.</typeparam>
    /// <param name="slices">The wait; what it keeps (a native result) is written back to it, whichever way the wait
    /// ended.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>Whether the wait ended before the deadline.</returns>
    public static WaitOutcome Wait<TSlices>(ref TSlices slices, in WaitReason reason, WaitDeadline deadline) where TSlices : struct, IWaitSlices {
        var wait = new SlicesWait<TSlices>(slices: slices);

        try {
            return Run(deadline: deadline, reason: in reason, wait: ref wait);
        } finally {
            slices = wait.Slices;
        }
    }
    /// <summary>Waits for a device to finish work submitted to it, a slice at a time (<see cref="IWaitSlices"/>): a GPU
    /// fence's wait. A device runs the work its waiters submitted, so, like <see cref="OnDelegatedWork"/>, the wait is for
    /// the waiter's own work on another processor rather than another subsystem's progress: on the pump thread it is
    /// neither clipped to the iteration's allowance nor charged to it, and only the device, never the time the wait took,
    /// ends it early (its slices read the device's removal). The time it blocked is counted apart on the calling thread
    /// (<see cref="DeviceBlocked"/>, <see cref="TakeLongestDeviceWait"/>), so a reading of the thread's frame tells the work
    /// it did from the time it waited for the device.</summary>
    /// <typeparam name="TSlices">The device wait's slices.</typeparam>
    /// <param name="slices">The wait; what it keeps (a native result) is written back to it, whichever way the wait
    /// ended.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up: a stall report's interval, or a teardown's deadline.</param>
    /// <returns>Whether the wait ended before the deadline.</returns>
    public static WaitOutcome OnDevice<TSlices>(ref TSlices slices, in WaitReason reason, WaitDeadline deadline) where TSlices : struct, IWaitSlices {
        var wait = new SlicesWait<TSlices>(slices: slices);

        try {
            return Run(charged: false, deadline: deadline, device: true, reason: in reason, wait: ref wait);
        } finally {
            slices = wait.Slices;
        }
    }
    /// <summary>Waits for <paramref name="signal"/> to be set however long it takes: the end of work its waiter cannot
    /// abandon, such as an item a worker thread runs for the caller, which only the worker's completion or its fault
    /// ends. The wait passes the door in synchronous rounds (<see cref="WaitDeadline.Synchronous()"/>: charged, never
    /// clipped), so it stands in <c>world.wait</c> under its reason; each round it outlasts is recorded as expired and
    /// named on <paramref name="source"/>'s diagnostics, and the wait goes on.</summary>
    /// <param name="signal">The event the work sets when it settles.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    public static void Settle(ManualResetEventSlim signal, in WaitReason reason, string source) {
        ArgumentNullException.ThrowIfNull(argument: signal);

        var wait = new SignalWait(signal: signal);

        Settle(reason: in reason, source: source, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="task"/> to finish however long it takes, as
    /// <see cref="Settle(ManualResetEventSlim, in WaitReason, string)"/> does: a faulted or canceled task counts as
    /// finished, and the caller reads its result or exception afterwards.</summary>
    /// <param name="task">The task.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    public static void Settle(Task task, in WaitReason reason, string source) {
        ArgumentNullException.ThrowIfNull(argument: task);

        var wait = new TaskWait(task: task);

        Settle(reason: in reason, source: source, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="task"/> to finish however long it takes, as
    /// <see cref="Settle(Task, in WaitReason, string)"/> does, unless <paramref name="cancellationToken"/> is canceled
    /// first: a caller that needs work another thread runs for it and may stop needing it.</summary>
    /// <param name="task">The task.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled before the task
    /// finished.</exception>
    public static void Settle(Task task, in WaitReason reason, string source, CancellationToken cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: task);

        var wait = new CancelableTaskWait(cancellationToken: cancellationToken, task: task);

        Settle(reason: in reason, source: source, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="task"/> to finish however long it takes, as
    /// <see cref="Settle(Task, in WaitReason, string)"/> does, and answers its result, rethrowing its failure as
    /// <see cref="System.Runtime.CompilerServices.TaskAwaiter{TResult}.GetResult"/> does: a synchronous caller of its own
    /// work on the pool, which nothing can abandon once it runs.</summary>
    /// <typeparam name="T">The task's result.</typeparam>
    /// <param name="task">The task.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    /// <returns>The task's result.</returns>
    public static T SettleResult<T>(Task<T> task, in WaitReason reason, string source) {
        Settle(reason: in reason, source: source, task: task);

        return task.GetAwaiter().GetResult();
    }
    /// <summary>Waits for <paramref name="task"/> to finish however long it takes, as
    /// <see cref="Settle(Task, in WaitReason, string)"/> does, and rethrows its failure as
    /// <see cref="System.Runtime.CompilerServices.TaskAwaiter.GetResult"/> does: a synchronous caller of its own
    /// asynchronous work (a synchronous dispose of an asynchronous one, a synchronous seam over an asynchronous call),
    /// which nothing can abandon once it runs.</summary>
    /// <param name="task">The task.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    public static void SettleResult(Task task, in WaitReason reason, string source) {
        Settle(reason: in reason, source: source, task: task);
        task.GetAwaiter().GetResult();
    }
    /// <summary>Waits for <paramref name="handle"/> to signal however long it takes, as
    /// <see cref="Settle(ManualResetEventSlim, in WaitReason, string)"/> does. A signal taken is consumed, as
    /// <see cref="WaitHandle.WaitOne()"/> consumes it.</summary>
    /// <param name="handle">The handle the work signals when it settles.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    public static void Settle(WaitHandle handle, in WaitReason reason, string source) {
        ArgumentNullException.ThrowIfNull(argument: handle);

        var wait = new HandleWait(handle: handle);

        Settle(reason: in reason, source: source, wait: ref wait);
    }
    /// <summary>Waits for <paramref name="thread"/> to exit however long it takes, as
    /// <see cref="Settle(ManualResetEventSlim, in WaitReason, string)"/> does: the join of a thread already told to stop,
    /// which only its exit ends.</summary>
    /// <param name="thread">The started thread.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="source">The diagnostics source a stalled round is named on.</param>
    public static void Settle(Thread thread, in WaitReason reason, string source) {
        ArgumentNullException.ThrowIfNull(argument: thread);

        var wait = new JoinWait(thread: thread);

        Settle(reason: in reason, source: source, wait: ref wait);
    }
    /// <summary>Takes a lock another holder (another process) may have, polling <paramref name="open"/>, which answers
    /// <see langword="null"/> while another holder has it, with a backoff that doubles from one millisecond to fifty, until
    /// it answers a held lock or <paramref name="deadline"/> passes. An exception <paramref name="open"/> throws (a lock
    /// file that cannot be opened, a canceled caller) ends the wait at once.</summary>
    /// <param name="open">Tries the lock without waiting.</param>
    /// <param name="reason">Why the thread waits.</param>
    /// <param name="deadline">When the wait gives up.</param>
    /// <returns>The held lock, which the caller disposes to release; or <see langword="null"/> when the deadline passed
    /// first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="open"/> is <see langword="null"/>.</exception>
    public static FileStream? Lock(Func<FileStream?> open, in WaitReason reason, WaitDeadline deadline) {
        ArgumentNullException.ThrowIfNull(argument: open);

        var wait = new LockWait(open: open);

        return ((Run(deadline: deadline, reason: in reason, wait: ref wait) == WaitOutcome.Completed) ? wait.Held : null);
    }
    /// <summary>Sleeps until <paramref name="deadline"/>: a poll's backoff, for a condition nothing signals (a lost
    /// device's adapter returning), which the thread tests again afterwards. It is held as a deadline wait is (it stands
    /// while it sleeps; on the pump thread a slice deadline is clipped to the iteration's allowance and the sleep is
    /// charged to it), but its deadline passing is its purpose, so it records no expiry.</summary>
    /// <param name="reason">What the thread backs off from.</param>
    /// <param name="deadline">When the sleep ends.</param>
    public static void Backoff(in WaitReason reason, WaitDeadline deadline) {
        var wait = new SleepWait();

        // The sleep never completes, so its one answer is its deadline passing: what a backoff waits for.
        if (Run(deadline: deadline, reason: in reason, recordsExpiry: false, wait: ref wait) != WaitOutcome.DeadlinePassed) {
            throw new InvalidOperationException(message: $"A backoff's sleep ({reason}) completed before its deadline.");
        }
    }
    /// <summary>Gets the calling thread's total time blocked in device waits (<see cref="OnDevice{TSlices}"/>) so far, in
    /// <see cref="Stopwatch"/> timestamp ticks. Per thread: a reader takes two readings on the thread whose waits it
    /// attributes and differences them.</summary>
    public static long DeviceBlocked => (CurrentSlot?.DeviceBlockedTicks ?? 0L);
    /// <summary>Takes the calling thread's longest device wait (<see cref="OnDevice{TSlices}"/>) of at least 20 ms since the
    /// last take, and the methods it blocked under (the nearest frames outside the door's own assembly, innermost first),
    /// then forgets it.</summary>
    /// <returns>The wait in <see cref="Stopwatch"/> timestamp ticks and its site, or zero and <see langword="null"/> when no
    /// device wait reached 20 ms.</returns>
    public static (long Ticks, string? Site) TakeLongestDeviceWait() {
        if (CurrentSlot is not { } slot) {
            return (0L, null);
        }

        var taken = (slot.LongestDeviceTicks, slot.LongestDeviceSite);

        (slot.LongestDeviceTicks, slot.LongestDeviceSite) = (0L, null);
        return taken;
    }
    /// <summary>Sleeps until <paramref name="time"/> reads <paramref name="deadlineTimestamp"/>: the pacer's own wait, on
    /// the host loop's clock. It sleeps on the precision waiter for the whole remainder, or a millisecond at a time where
    /// the host offers none, and re-reads the clock after each sleep, so one that wakes early sleeps again and one that
    /// wakes late ends it. It never spins and never raises the timer resolution. It is not charged to the pump allowance:
    /// the pacer's deadline bounds it.</summary>
    /// <param name="deadlineTimestamp">The deadline, as a <paramref name="time"/> timestamp.</param>
    /// <param name="time">The host loop's clock.</param>
    /// <param name="precisionWaiter">The platform's high-resolution waiter, or <see langword="null"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> is <see langword="null"/>.</exception>
    public static void Until(long deadlineTimestamp, TimeProvider time, IPrecisionWaiter? precisionWaiter) {
        ArgumentNullException.ThrowIfNull(argument: time);

        var frequency = time.TimestampFrequency;

        while (true) {
            var remaining = (deadlineTimestamp - time.GetTimestamp());

            if (remaining <= 0L) {
                return;
            }
            if (
                (precisionWaiter is null) ||
                !precisionWaiter.TryWait(duration: TimeSpan.FromSeconds(value: (((double)remaining) / frequency)))
            ) {
                Thread.Sleep(millisecondsTimeout: 1);
            }
        }
    }
    /// <summary>Registers work the calling thread services while it sleeps in <see cref="Pace"/>. The thread need not be
    /// the pump yet, and a thread that never paces serves nothing: the registration then only gives its owner the
    /// thread's wake event.</summary>
    /// <param name="reason">The subsystem served and what the service does.</param>
    /// <param name="service">Runs on the calling thread inside its pacer wait, handed the time left before the pacer's
    /// deadline once the services before it in that turn have run (what they spent is gone from it, and a service whose
    /// turn comes after the deadline waits for the next wait, whose turn starts with it), each time the thread's wake is
    /// set or the time a service asked for has come. It returns how long from
    /// now it wants to run again whether or not it is woken (at least <see cref="LeastServiceDelay"/> is waited), or
    /// <see langword="null"/> to run only when woken. It must not throw, and must not finish past the time it was
    /// handed: it splits its work to fit it, or declines a unit the time cannot hold (<see cref="WaitServiceUnit"/>).
    /// <see cref="TakeServiceOverrun"/> reports a service that did.</param>
    /// <returns>The registration; disposing it ends it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="service"/> is <see langword="null"/>.</exception>
    public static WaitService Serve(in WaitReason reason, Func<TimeSpan, TimeSpan?> service) {
        ArgumentNullException.ThrowIfNull(argument: service);

        var slot = Slot();

        if (slot.Served is not { } served) {
            slot.Served = served = new ServedThread();
            lock (RegistryGate) { Volatile.Write(ref ServedThreads, [.. ServedThreads, served]); }
        }

        return served.Add(reason: in reason, service: service);
    }
    /// <summary>Sleeps until <paramref name="time"/> reads <paramref name="deadlineTimestamp"/>, servicing the calling
    /// thread's registered work (<see cref="Serve"/>) meanwhile: the pacer's wait between two iterations. Each service
    /// runs once as the wait begins, then again whenever the thread's wake is set (<see cref="WaitService.Wake"/>, a
    /// fence's completion) or the time a service asked for comes, and the thread sleeps between runs on the deadline
    /// and the wake together: on the precision waiter, or a millisecond at a time where the host offers none. With
    /// nothing registered it is <see cref="Until"/>. It never spins, and like <see cref="Until"/> it is bounded by the
    /// pacer's deadline rather than charged to the pump allowance.</summary>
    /// <param name="deadlineTimestamp">The deadline, as a <paramref name="time"/> timestamp.</param>
    /// <param name="time">The host loop's clock.</param>
    /// <param name="precisionWaiter">The platform's high-resolution waiter, or <see langword="null"/>.</param>
    /// <param name="ready">Whether the host should return early after a service ran. The service must wake this
    /// thread when its work is ready to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> is <see langword="null"/>.</exception>
    public static void Pace(long deadlineTimestamp, TimeProvider time, IPrecisionWaiter? precisionWaiter, Func<bool>? ready = null) {
        ArgumentNullException.ThrowIfNull(argument: time);

        if ((CurrentSlot?.Served is not { } served) || (served.Count == 0)) {
            Until(deadlineTimestamp: deadlineTimestamp, precisionWaiter: precisionWaiter, time: time);

            return;
        }
        _ = Serviced(deadlineTimestamp: deadlineTimestamp, handle: null, precisionWaiter: precisionWaiter, ready: ready, served: served, serviceDeadlineTimestamp: deadlineTimestamp, time: time);
    }
    /// <summary>Waits for <paramref name="handle"/> to signal, at most until <paramref name="time"/> reads
    /// <paramref name="deadlineTimestamp"/>, servicing the calling thread's registered work (<see cref="Serve"/>)
    /// meanwhile as <see cref="Pace"/> does: the pacer's wait on a swap chain's present queue, which ends when the display
    /// accepts the next frame rather than at a timer's deadline. The thread sleeps on the handle and the thread's wake
    /// together, so a fence's completion or a client's offer is taken up within the wait and the frame starts as soon as
    /// the handle signals. A signal taken is consumed, as <see cref="WaitHandle.WaitOne()"/> consumes it, and the handle is
    /// tried before each service run, so a frame the display has accepted never waits for one. With nothing registered it
    /// is one wait on the handle. It is not charged to the pump allowance: the deadline bounds it. Services run only until
    /// <paramref name="serviceDeadlineTimestamp"/>, when the host expects the swap chain to accept its next frame (its next
    /// refresh), so no service the wait runs holds the frame past it: each is handed the time left before the service
    /// deadline, the handle is tried between services as well as before each run, and past the service deadline the wait
    /// sleeps on the handle alone.</summary>
    /// <param name="handle">The handle the wait ends on.</param>
    /// <param name="deadlineTimestamp">The latest the wait lasts, as a <paramref name="time"/> timestamp.</param>
    /// <param name="serviceDeadlineTimestamp">The latest a service runs, on the same clock; no later than
    /// <paramref name="deadlineTimestamp"/> is meaningful.</param>
    /// <param name="time">The host loop's clock.</param>
    /// <returns><see langword="true"/> when the handle signaled before the deadline.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> or <paramref name="time"/> is
    /// <see langword="null"/>.</exception>
    public static bool PaceOn(WaitHandle handle, long deadlineTimestamp, long serviceDeadlineTimestamp, TimeProvider time) {
        ArgumentNullException.ThrowIfNull(argument: handle);
        ArgumentNullException.ThrowIfNull(argument: time);

        var frequency = time.TimestampFrequency;

        if ((CurrentSlot?.Served is not { } served) || (served.Count == 0)) {
            var left = (deadlineTimestamp - time.GetTimestamp());

            return handle.WaitOne(timeout: TimeSpan.FromSeconds(value: (Math.Max(val1: 0L, val2: left) / ((double)frequency))));
        }
        return Serviced(deadlineTimestamp: deadlineTimestamp, handle: handle, precisionWaiter: null, ready: null, served: served, serviceDeadlineTimestamp: Math.Min(val1: serviceDeadlineTimestamp, val2: deadlineTimestamp), time: time);
    }
    /// <summary>Waits for <paramref name="slices"/> to end, for at most <paramref name="budget"/>, servicing the calling
    /// thread's registered work (<see cref="Serve"/>) meanwhile: the pacer's wait on a swap chain's present queue where the
    /// queue offers no handle to sleep on beside the thread's wake (Vulkan's present wait). As
    /// <see cref="PaceOn(WaitHandle, long, long, TimeProvider)"/> does, it runs the services as the wait begins and again
    /// whenever the thread's wake is set or the time a service asked for comes, only within <paramref name="serviceFor"/>,
    /// and polls the wait before each run. Between runs it blocks on the wait itself, at most
    /// <see cref="SlicedWakeLatency"/> at a time, and reads the wake after each slice, so the wait ends the moment what it
    /// waits on completes and a service woken meanwhile runs within that latency. Past the service time it blocks on the
    /// wait alone, one slice for what the budget has left; with nothing registered, or no service time, the wait is one
    /// slice of the whole budget. It is not charged to the pump allowance: the budget bounds it.</summary>
    /// <typeparam name="TSlices">The present wait's slices.</typeparam>
    /// <param name="slices">The wait; what it keeps (a native result) is written back to it.</param>
    /// <param name="budget">The longest the wait lasts.</param>
    /// <param name="serviceFor">The time, from the call, within which the wait may run the calling thread's registered
    /// work: when the host expects the swap chain to accept its next frame. Zero or less runs none.</param>
    /// <param name="time">The host loop's clock.</param>
    /// <returns><see langword="true"/> when the wait ended within the budget.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="time"/> is <see langword="null"/>.</exception>
    public static bool PaceOn<TSlices>(ref TSlices slices, TimeSpan budget, TimeSpan serviceFor, TimeProvider time) where TSlices : struct, IWaitSlices {
        ArgumentNullException.ThrowIfNull(argument: time);

        var served = CurrentSlot?.Served;

        if ((served is null) || (served.Count == 0) || (serviceFor <= TimeSpan.Zero)) {
            return slices.WaitSlice(slice: ((budget > TimeSpan.Zero) ? budget : TimeSpan.Zero));
        }

        var frequency = (double)time.TimestampFrequency;
        var start = time.GetTimestamp();
        var deadlineTimestamp = start.AddSaturating(right: (long)(budget.TotalSeconds * frequency));
        var serviceEnd = Math.Min(val1: start.AddSaturating(right: (long)(serviceFor.TotalSeconds * frequency)), val2: deadlineTimestamp);
        // The Stopwatch timestamp a service asked to run again by, and whether the services are due: at once as the wait
        // begins, since only a run tells when a service next wants one.
        var due = long.MaxValue;
        var serve = true;

        while (true) {
            var now = time.GetTimestamp();
            var remaining = (deadlineTimestamp - now);

            if (remaining <= 0L) {
                return slices.WaitSlice(slice: TimeSpan.Zero);
            }
            // Past the service time the wait is the slices' alone.
            if (now >= serviceEnd) {
                return slices.WaitSlice(slice: TimeSpan.FromSeconds(value: (remaining / frequency)));
            }
            if (serve) {
                if (slices.WaitSlice(slice: TimeSpan.Zero)) { return true; }
                due = served.Run(deadlineTimestamp: serviceEnd, signaled: out _, time: time, until: null);
                serve = false;

                continue;
            }

            var sleep = TimeSpan.FromSeconds(value: (Math.Min(val1: remaining, val2: (serviceEnd - now)) / frequency));

            if (sleep > SlicedWakeLatency) {
                sleep = SlicedWakeLatency;
            }
            if (due != long.MaxValue) {
                var until = Stopwatch.GetElapsedTime(startingTimestamp: Stopwatch.GetTimestamp(), endingTimestamp: due);

                if (until <= TimeSpan.Zero) {
                    serve = true;

                    continue;
                }
                if (until < sleep) {
                    sleep = until;
                }
            }
            if (slices.WaitSlice(slice: sleep)) { return true; }

            serve = (served.Wake.WaitOne(millisecondsTimeout: 0) || ((due != long.MaxValue) && (Stopwatch.GetTimestamp() >= due)));
        }
    }
    /// <summary>Gets the time, in <see cref="Stopwatch"/> ticks, the calling thread has spent running its registered
    /// services inside its serviced waits (<see cref="Pace"/>, <see cref="PaceOn"/>),
    /// counted since the thread first served: a host that reads it each iteration splits its pacer's wait into the
    /// services' work and the sleep. Zero for a thread that serves nothing.</summary>
    public static long ServicedTicks => (CurrentSlot?.Served?.ServicedTicks ?? 0L);
    /// <summary>Gets how many services are registered on the calling thread (<see cref="Serve"/>): each one keeps what its
    /// owner captured alive until it is disposed, since the thread's registry lives as long as the process.</summary>
    public static int RegisteredServices => (CurrentSlot?.Served?.Count ?? 0);
    /// <summary>Takes the most any registered service has finished past the deadline its run was handed since the last
    /// take, over every serving thread, and clears it: a service must decline or split its work to fit the time it is
    /// handed (<see cref="Serve"/>), so a value above zero names a defect, and the reason says whose. A reader that
    /// reports a window takes once per iteration and keeps what it took with that iteration, so the figure it prints
    /// belongs to the window and not to the process.</summary>
    /// <param name="reason">The overrunning service's reason, or <see langword="null"/> when none has overrun.</param>
    /// <returns>The overrun since the last take, zero when no service has overrun.</returns>
    public static TimeSpan TakeServiceOverrun(out string? reason) {
        var served = Volatile.Read(ref ServedThreads);

        var most = TimeSpan.Zero;

        reason = null;
        foreach (var thread in served) {
            var overrun = thread.TakeOverrun(reason: out var why);

            if (overrun > most) {
                most = overrun;
                reason = why;
            }
        }
        return most;
    }
    // The serviced wait both pacer forms share (Pace, PaceOn): runs the thread's services as the wait begins, then
    // whenever its wake is set or the time a service asked for comes, until `serviceDeadlineTimestamp`, sleeping between
    // runs on the deadline and the wake together, and with `handle` on that too, which is tried before each run and
    // between its services and ends the wait when it signals. Without a handle it sleeps on the precision waiter, or a
    // millisecond at a time where the host offers none. Answers whether `handle` signaled; false without one, or when
    // `ready` ended the wait after a run.
    private static bool Serviced(ServedThread served, long deadlineTimestamp, long serviceDeadlineTimestamp, TimeProvider time, IPrecisionWaiter? precisionWaiter, Func<bool>? ready, WaitHandle? handle) {
        var frequency = time.TimestampFrequency;
        var wake = served.Wake;
        var handles = ((handle is null) ? null : served.PairedWith(handle: handle));
        // The Stopwatch timestamp a service asked to run again by, and whether the services are due: at once as the
        // wait begins, since only a run tells when a service next wants one.
        var due = long.MaxValue;
        var serve = true;

        while (true) {
            var now = time.GetTimestamp();
            var remaining = (deadlineTimestamp - now);

            if (remaining <= 0L) {
                return (handle?.WaitOne(millisecondsTimeout: 0) ?? false);
            }
            // Past the service deadline the wait is the handle's alone.
            if (now >= serviceDeadlineTimestamp) {
                if (handle is not null) {
                    return handle.WaitOne(timeout: TimeSpan.FromSeconds(value: (((double)remaining) / frequency)));
                }
                serve = false;
                due = long.MaxValue;
            }

            if (serve) {
                if (handle?.WaitOne(millisecondsTimeout: 0) == true) { return true; }
                due = served.Run(deadlineTimestamp: serviceDeadlineTimestamp, signaled: out var signaled, time: time, until: handle);
                if (signaled) { return true; }
                if (ready?.Invoke() == true) { return false; }
                serve = false;

                continue;
            }

            var sleep = TimeSpan.FromSeconds(value: (((double)remaining) / frequency));

            if (due != long.MaxValue) {
                var until = Stopwatch.GetElapsedTime(startingTimestamp: Stopwatch.GetTimestamp(), endingTimestamp: due);

                if (until <= TimeSpan.Zero) {
                    serve = true;

                    continue;
                }
                if (until < sleep) {
                    sleep = until;
                }
            }

            bool woken;

            if (handles is not null) {
                var signaled = WaitHandle.WaitAny(waitHandles: handles, timeout: sleep);

                if (signaled == 0) { return true; }
                woken = (signaled == 1);
            } else if ((precisionWaiter is null) || !precisionWaiter.TryWait(duration: sleep, wake: wake, woken: out woken)) {
                woken = wake.WaitOne(millisecondsTimeout: 1);
            }

            serve = (woken || ((due != long.MaxValue) && (Stopwatch.GetTimestamp() >= due)));
        }
    }
    /// <summary>Waits, with no deadline, for <paramref name="monitor"/> to be pulsed: a consumer idle on its own queue.
    /// The caller holds the monitor and re-tests its queue after the wait.</summary>
    /// <param name="monitor">The queue's monitor object, held by the calling thread.</param>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    /// <exception cref="SynchronizationLockException">The calling thread does not hold the monitor.</exception>
    public static void IdleOnCondition(object monitor, WaitConsumer consumer) {
        ArgumentNullException.ThrowIfNull(argument: monitor);
        ThrowUnlessOwned(consumer: consumer);
        _ = Monitor.Wait(obj: monitor);
    }
    /// <summary>Waits for <paramref name="handle"/> to signal: a consumer idle on its own queue. The timeout is no
    /// deadline on the work it waits for, which may never come; it bounds one stretch of idleness, after which the
    /// consumer tidies what it holds (<c>MemoryAccount.WaitIdle</c>) and waits again.</summary>
    /// <param name="handle">The handle that signals new work.</param>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <param name="timeout">The longest this wait lasts, or <see cref="Timeout.InfiniteTimeSpan"/> for none.</param>
    /// <returns><see langword="true"/> when the handle signalled; <see langword="false"/> when the timeout passed.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static bool Idle(WaitHandle handle, WaitConsumer consumer, TimeSpan timeout) {
        ArgumentNullException.ThrowIfNull(argument: handle);
        ThrowUnlessOwned(consumer: consumer);
        return handle.WaitOne(timeout: timeout);
    }
    /// <summary>Waits for <paramref name="signal"/> to be set, as <see cref="Idle(WaitHandle, WaitConsumer, TimeSpan)"/>
    /// does: a consumer idle on its own work, or on its own stop.</summary>
    /// <param name="signal">The event that signals new work, or the consumer's stop.</param>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <param name="timeout">The longest this wait lasts, or <see cref="Timeout.InfiniteTimeSpan"/> for none.</param>
    /// <returns><see langword="true"/> when the event was set; <see langword="false"/> when the timeout passed.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static bool Idle(ManualResetEventSlim signal, WaitConsumer consumer, TimeSpan timeout) {
        ArgumentNullException.ThrowIfNull(argument: signal);
        ThrowUnlessOwned(consumer: consumer);
        return signal.Wait(timeout: timeout);
    }
    /// <summary>Waits for any of <paramref name="handles"/> to signal: a consumer idle on several sources of its own work
    /// (its stop, a device's data, a producer's offer). A signal taken is consumed, as
    /// <see cref="WaitHandle.WaitAny(WaitHandle[])"/> consumes it. The timeout bounds one stretch of idleness, as
    /// <see cref="Idle(WaitHandle, WaitConsumer, TimeSpan)"/>'s does.</summary>
    /// <param name="handles">The handles, at most 64.</param>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <param name="timeout">The longest this wait lasts, or <see cref="Timeout.InfiniteTimeSpan"/> for none.</param>
    /// <returns>The index of the handle that signaled, or <see cref="WaitHandle.WaitTimeout"/> when the timeout passed.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static int IdleAny(WaitHandle[] handles, WaitConsumer consumer, TimeSpan timeout) {
        ArgumentNullException.ThrowIfNull(argument: handles);
        ThrowUnlessOwned(consumer: consumer);
        return WaitHandle.WaitAny(timeout: timeout, waitHandles: handles);
    }
    /// <summary>Waits a slice at a time on a native wait (<see cref="IWaitSlices"/>): a consumer whose work is the wait
    /// itself, a thread that exists to turn a native completion into work of its own (a GPU fence's watcher, an audio
    /// device's buffer event). The slice is no deadline on the completion, which may never come; it bounds how long the
    /// consumer goes before it reads its own stop, so one that passes is neither expired nor recorded, and the thread
    /// stands in no deadline wait.</summary>
    /// <typeparam name="TSlices">The native wait's slices.</typeparam>
    /// <param name="slices">The wait; what it keeps (a native result) stays in it.</param>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <param name="slice">The longest this wait lasts; zero or less polls.</param>
    /// <returns>Whether the wait ended (<see cref="IWaitSlices.WaitSlice"/>); <see langword="false"/> when the slice
    /// passed first.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static bool Idle<TSlices>(ref TSlices slices, WaitConsumer consumer, TimeSpan slice) where TSlices : struct, IWaitSlices {
        ThrowUnlessOwned(consumer: consumer);
        return slices.WaitSlice(slice: ((slice > TimeSpan.Zero) ? slice : TimeSpan.Zero));
    }
    /// <summary>Sleeps for <paramref name="period"/>: a consumer whose next work is due after a period and which nothing
    /// signals, such as a poll of a device that offers no event, or a periodic purge. Like the other idle forms it stands
    /// in no deadline wait and records no expiry.</summary>
    /// <param name="consumer">The calling thread's consumer role.</param>
    /// <param name="period">How long the consumer sleeps; zero or less yields nothing and returns.</param>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static void Idle(WaitConsumer consumer, TimeSpan period) {
        ThrowUnlessOwned(consumer: consumer);
        if (period > TimeSpan.Zero) {
            Thread.Sleep(timeout: period);
        }
    }
    /// <summary>Parks the calling thread for the rest of the process: a thread started only to own a resource whose
    /// lifetime is the process's.</summary>
    /// <param name="consumer">The calling thread's consumer role, naming what it owns.</param>
    /// <exception cref="InvalidOperationException"><paramref name="consumer"/> belongs to another thread.</exception>
    public static void Park(WaitConsumer consumer) {
        ThrowUnlessOwned(consumer: consumer);
        Thread.Sleep(timeout: Timeout.InfiniteTimeSpan);
    }

    /// <summary>Ends a synchronous door, which waits under <see cref="WaitDeadline.Synchronous()"/> and cannot resume a
    /// pending operation: returns when nothing is pending, and otherwise throws naming the dependency and the calling
    /// thread's latest expired wait.</summary>
    /// <param name="pending">The dependency the operation still waits for, or <see langword="null"/> when it
    /// completed.</param>
    /// <exception cref="TimeoutException"><paramref name="pending"/> is not <see langword="null"/>.</exception>
    public static void ThrowIfPending(WaitReason? pending) {
        if (pending is not { } reason) {
            return;
        }

        var records = new WaitRecord[ExpiredCapacity];
        var count = Expired(destination: records);
        var thread = Environment.CurrentManagedThreadId;

        for (var index = 0; (index < count); index++) {
            if (records[index].ThreadId == thread) {
                throw new TimeoutException(message: $"{reason} (expired: {records[index].Describe(nowTimestamp: Stopwatch.GetTimestamp())})");
            }
        }

        throw new TimeoutException(message: reason.ToString());
    }
    /// <summary>Copies the deadline waits standing now, one per waiting thread, into <paramref name="destination"/>.</summary>
    /// <param name="destination">The span to fill.</param>
    /// <returns>The number of records written, at most the span's length.</returns>
    public static int Standing(Span<WaitRecord> destination) {
        var slots = Volatile.Read(location: ref Slots);
        var count = 0;

        foreach (var slot in slots) {
            if (count == destination.Length) {
                break;
            }

            lock (slot.Gate) {
                if (slot.Standing) {
                    destination[count++] = slot.Record;
                }
            }
        }

        return count;
    }
    /// <summary>Returns the deadline waits standing now as one line of text, each as its reason, its thread, how long it
    /// has blocked and its budget (<see cref="WaitRecord.Describe"/>), joined by semicolons: what <c>world.wait</c> names
    /// when it releases before its condition holds. It allocates, so a caller reads it only to report.</summary>
    /// <returns>The standing waits, or <see langword="null"/> when no thread stands in one.</returns>
    public static string? DescribeStanding() {
        var records = new WaitRecord[Math.Max(val1: 1, val2: Volatile.Read(location: ref Slots).Length)];
        var count = Standing(destination: records);

        if (count == 0) {
            return null;
        }

        var now = Stopwatch.GetTimestamp();
        var text = new System.Text.StringBuilder();

        for (var index = 0; (index < count); index++) {
            if (index > 0) {
                _ = text.Append(value: "; ");
            }
            _ = text.Append(value: records[index].Describe(nowTimestamp: now));
        }

        return text.ToString();
    }
    /// <summary>Copies the latest deadline waits that expired, newest first, into <paramref name="destination"/>.</summary>
    /// <param name="destination">The span to fill.</param>
    /// <returns>The number of records written, at most the span's length and at most sixteen.</returns>
    public static int Expired(Span<WaitRecord> destination) {
        lock (ExpiredGate) {
            var count = Math.Min(val1: destination.Length, val2: ExpiredCount);

            for (var index = 0; (index < count); index++) {
                destination[index] = ExpiredRing[(((ExpiredNext - 1 - index) % ExpiredCapacity) + ExpiredCapacity) % ExpiredCapacity];
            }

            return count;
        }
    }

    private static void ThrowUnlessOwned(WaitConsumer consumer) {
        ArgumentNullException.ThrowIfNull(argument: consumer);

        if (consumer.ThreadId != Environment.CurrentManagedThreadId) {
            throw new InvalidOperationException(message: $"The consumer role for '{consumer.Reason}' belongs to thread {consumer.ThreadId}, not to thread {Environment.CurrentManagedThreadId}.");
        }
    }
    private static ThreadSlot Slot() {
        if (CurrentSlot is { } slot) {
            return slot;
        }

        slot = new ThreadSlot(owner: Thread.CurrentThread);
        lock (RegistryGate) {
            // One liveness read per entry, so the published array never holds a null: every reader of Slots
            // dereferences its entries.
            var current = Slots;
            var next = new ThreadSlot[current.Length + 1];
            var index = 0;

            foreach (var entry in current) {
                if (entry.Owner.IsAlive) {
                    next[index++] = entry;
                }
            }
            next[index++] = slot;

            if (index < next.Length) {
                Array.Resize(array: ref next, newSize: index);
            }
            Volatile.Write(location: ref Slots, value: next);
        }

        return (CurrentSlot = slot);
    }
    // A charged wait on the pump thread is clipped to the iteration's allowance (unless synchronous) and spends it; an
    // uncharged one (OnDelegatedWork, OnDevice) does neither. A device wait's blocked time is counted apart
    // (DeviceBlocked). A wait whose deadline passing is its purpose (Backoff) records no expiry.
    private static WaitOutcome Run<TWait>(ref TWait wait, in WaitReason reason, WaitDeadline deadline, bool charged = true, bool device = false, bool recordsExpiry = true) where TWait : struct, IBlockingWait {
        if (wait.TryNow()) {
            return WaitOutcome.Completed;
        }

        var slot = Slot();
        var start = Stopwatch.GetTimestamp();
        var end = deadline.Timestamp;

        if (charged && slot.IsPump && !deadline.IsSynchronous) {
            end = Math.Min(val1: end, val2: start.AddSaturating(right: slot.AllowanceTicks));
        }

        var record = new WaitRecord(
            BudgetTicks: Math.Max(val1: 0L, val2: (end - start)),
            OnPump: slot.IsPump,
            Reason: reason,
            StartTimestamp: start,
            ThreadId: Environment.CurrentManagedThreadId,
            ThreadName: slot.Owner.Name
        );

        lock (slot.Gate) {
            slot.Record = record;
            slot.Standing = true;
        }

        var outcome = WaitOutcome.DeadlinePassed;

        try {
            while (true) {
                var remaining = (end - Stopwatch.GetTimestamp());

                if (remaining <= 0L) {
                    break;
                }
                if (wait.Block(milliseconds: MillisecondsOf(ticks: remaining))) {
                    outcome = WaitOutcome.Completed;
                    break;
                }
            }
        } finally {
            lock (slot.Gate) {
                slot.Standing = false;
            }

            var blocked = (Stopwatch.GetTimestamp() - start);

            if (charged && slot.IsPump) {
                slot.AllowanceTicks = Math.Max(val1: 0L, val2: (slot.AllowanceTicks - blocked));
            }
            if (device) {
                NoteDeviceWait(slot: slot, ticks: blocked);
            }
        }

        if (recordsExpiry && (outcome == WaitOutcome.DeadlinePassed)) {
            lock (ExpiredGate) {
                ExpiredRing[ExpiredNext] = record;
                ExpiredNext = ((ExpiredNext + 1) % ExpiredCapacity);
                ExpiredCount = Math.Min(val1: ExpiredCapacity, val2: (ExpiredCount + 1));
            }
        }

        return outcome;
    }
    // Rounds up, so a wait never asks the OS to wake before the deadline; the loop re-reads the clock either way.
    private static int MillisecondsOf(long ticks) {
        var milliseconds = (((ticks * 1000.0) / Stopwatch.Frequency) + 0.999999);

        return ((milliseconds >= (int.MaxValue - 1)) ? (int.MaxValue - 1) : Math.Max(val1: 1, val2: (int)milliseconds));
    }
    // Waits in synchronous rounds until the wait completes, naming each round it outlasts.
    private static void Settle<TWait>(ref TWait wait, in WaitReason reason, string source) where TWait : struct, IBlockingWait {
        ArgumentNullException.ThrowIfNull(argument: source);

        var began = Stopwatch.GetTimestamp();

        while (Run(deadline: WaitDeadline.Synchronous(), reason: in reason, wait: ref wait) == WaitOutcome.DeadlinePassed) {
            EngineDiagnostics.For(source: source)?.WriteLine(value: $"[{reason.Subsystem}: a wait has stood {Stopwatch.GetElapsedTime(startingTimestamp: began).TotalSeconds:0} s for {reason.WaitsFor}; its work cannot be abandoned, so the wait goes on]");
        }
    }
    // Adds a device wait's blocked time to its thread's count, and keeps where the longest of at least DeviceSiteTicks
    // since the last take blocked. Only the slot's own thread reads or writes these.
    private static void NoteDeviceWait(ThreadSlot slot, long ticks) {
        slot.DeviceBlockedTicks += ticks;
        if ((ticks >= DeviceSiteTicks) && (ticks > slot.LongestDeviceTicks)) {
            (slot.LongestDeviceTicks, slot.LongestDeviceSite) = (ticks, SiteOutsideTheDoor(limit: DeviceSiteFrames));
        }
    }
    // The nearest methods on the calling thread's stack outside the door's own assembly (where the waits' wrappers, the
    // fence and the door itself live), innermost first, joined by " < ".
    private static string SiteOutsideTheDoor(int limit) {
        try {
            var door = typeof(HostWaits).Assembly;
            var names = new List<string>(capacity: limit);

            foreach (var frame in new StackTrace(fNeedFileInfo: false).GetFrames()) {
                if ((frame.GetMethod() is not { DeclaringType: { } type } method) || (type.Assembly == door)) { continue; }
                names.Add(item: $"{type.Name}.{method.Name}");
                if (names.Count == limit) { break; }
            }
            return string.Join(separator: " < ", values: names);
        } catch (Exception) {
            // Missing stack metadata must never interrupt a wait's accounting.
            return "unavailable";
        }
    }

    private sealed class ThreadSlot(Thread owner) {
        public readonly Lock Gate = new();
        public readonly Thread Owner = owner;

        public long AllowanceTicks;
        public WaitConsumer? Consumer;
        public long DeviceBlockedTicks;
        public bool IsPump;
        public long LongestDeviceTicks;
        public string? LongestDeviceSite;
        public WaitRecord Record;
        public ServedThread? Served;
        public bool Standing;
    }

    // What one thread services while it paces: its wake event and its registrations. A registration is added on the
    // thread and may be removed from any, so the list is replaced whole and read without the lock.
    internal sealed class ServedThread {
        private readonly Lock m_gate = new();
        private WaitService[] m_services = [];
        // The service the next run's turn starts at; read and written only on the serving thread.
        private int m_first;

        public readonly AutoResetEvent Wake = new(initialState: false);
        // The handles PaceOn waits on, the awaited handle first and the wake second, kept while the same handle is awaited;
        // read and written only on the serving thread.
        private WaitHandle[] m_paired = [];

        public int Count => Volatile.Read(location: ref m_services).Length;

        public WaitHandle[] PairedWith(WaitHandle handle) {
            if ((m_paired.Length != 2) || !ReferenceEquals(objA: m_paired[0], objB: handle)) { m_paired = [handle, Wake]; }
            return m_paired;
        }

        public WaitService Add(in WaitReason reason, Func<TimeSpan, TimeSpan?> service) {
            var added = new WaitService(reason: in reason, service: service, thread: this);

            lock (m_gate) { Volatile.Write(location: ref m_services, value: [.. m_services, added]); }

            return added;
        }
        public void Remove(WaitService service) {
            lock (m_gate) { Volatile.Write(location: ref m_services, value: [.. m_services.Where(predicate: other => !ReferenceEquals(objA: other, objB: service))]); }
        }
        // Runs each service once, in turn, and returns the Stopwatch timestamp the earliest asked to run again by, or
        // long.MaxValue when none asked. Each service is handed the time left before the pacer's deadline when its turn
        // comes, read from the clock then, so one service's work shortens what the next may spend and together they end
        // by the deadline; a service whose turn comes after it is not run. The next run's turn starts at the first
        // service a run left out, so a service that runs long cannot keep the ones after it from ever being served. With
        // `until`, the handle is tried before each service after the first, and a signal it takes ends the run
        // (`signaled`), the next run's turn starting at the service left out. The run's time adds to ServicedTicks.
        public long Run(long deadlineTimestamp, TimeProvider time, WaitHandle? until, out bool signaled) {
            var services = Volatile.Read(location: ref m_services);
            var count = services.Length;
            var first = ((m_first < count) ? m_first : 0);
            var frequency = (double)time.TimestampFrequency;
            var next = long.MaxValue;
            var began = Stopwatch.GetTimestamp();

            signaled = false;
            try {
                for (var turn = 0; (turn < count); turn++) {
                    var index = ((first + turn) % count);
                    var remaining = (deadlineTimestamp - time.GetTimestamp());

                    signaled = ((turn > 0) && (remaining > 0L) && (until?.WaitOne(millisecondsTimeout: 0) == true));
                    if ((remaining <= 0L) || signaled) {
                        m_first = index;

                        break;
                    }
                    var service = services[index];
                    var delay = service.Run(remaining: TimeSpan.FromSeconds(value: (remaining / frequency)));

                    NoteOverrun(service: service, deadlineTimestamp: deadlineTimestamp, time: time);
                    if (delay is { } asked) {
                        var budget = asked < LeastServiceDelay ? LeastServiceDelay : asked;
                        var due = Stopwatch.GetTimestamp().AddSaturating(WaitDeadline.TicksOf(budget));

                        next = Math.Min(next, due);
                    }
                }
            } finally {
                ServicedTicks += (Stopwatch.GetTimestamp() - began);
            }
            return next;
        }
        // The Stopwatch ticks this thread's runs took in all (HostWaits.ServicedTicks); read and written only on the
        // serving thread.
        public long ServicedTicks { get; private set; }

        // The most a service's run finished past the deadline it was handed, as TimeSpan ticks, and whose it was.
        // Written on the serving thread; taken and cleared on any (HostWaits.TakeServiceOverrun).
        private long m_mostOverrunTicks;
        private string? m_mostOverrunReason;

        public TimeSpan TakeOverrun(out string? reason) {
            var ticks = Interlocked.Exchange(location1: ref m_mostOverrunTicks, value: 0L);

            reason = Interlocked.Exchange(location1: ref m_mostOverrunReason, value: null);
            return TimeSpan.FromTicks(value: ticks);
        }

        // Records a run that finished past `deadlineTimestamp`, which no service may do: a service is handed the time left
        // and declines or splits its work to fit it.
        private void NoteOverrun(WaitService service, long deadlineTimestamp, TimeProvider time) {
            var over = time.GetElapsedTime(startingTimestamp: deadlineTimestamp).Ticks;

            if (over <= m_mostOverrunTicks) { return; }
            Volatile.Write(location: ref m_mostOverrunReason, value: ((service.Doing is { } doing) ? $"{service.Reason}: {doing}" : service.Reason.ToString()));
            Volatile.Write(location: ref m_mostOverrunTicks, value: over);
        }
    }

    private interface IBlockingWait {
        bool TryNow();
        bool Block(int milliseconds);
    }
    private readonly struct HandleWait(WaitHandle handle) : IBlockingWait {
        public bool TryNow() => handle.WaitOne(millisecondsTimeout: 0);
        public bool Block(int milliseconds) => handle.WaitOne(millisecondsTimeout: milliseconds);
    }
    private readonly struct SignalWait(ManualResetEventSlim signal) : IBlockingWait {
        public bool TryNow() => signal.IsSet;
        public bool Block(int milliseconds) => signal.Wait(millisecondsTimeout: milliseconds);
    }
    private readonly struct TaskWait(Task task) : IBlockingWait {
        public bool TryNow() => task.IsCompleted;
        public bool Block(int milliseconds) {
            try {
                return task.Wait(millisecondsTimeout: milliseconds);
            } catch (AggregateException) {
                return true;
            }
        }
    }
    // A task wait its caller's token ends: a cancellation throws out of the wait, from its first try on.
    private readonly struct CancelableTaskWait(Task task, CancellationToken cancellationToken) : IBlockingWait {
        public bool TryNow() {
            if (task.IsCompleted) { return true; }
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
        public bool Block(int milliseconds) {
            try {
                return task.Wait(cancellationToken: cancellationToken, millisecondsTimeout: milliseconds);
            } catch (AggregateException) {
                return true;
            }
        }
    }
    private readonly struct PermitWait(SemaphoreSlim semaphore) : IBlockingWait {
        public bool TryNow() => semaphore.Wait(millisecondsTimeout: 0);
        public bool Block(int milliseconds) => semaphore.Wait(millisecondsTimeout: milliseconds);
    }
    private readonly struct ConditionWait(object monitor) : IBlockingWait {
        public bool TryNow() => false;
        public bool Block(int milliseconds) => Monitor.Wait(obj: monitor, millisecondsTimeout: milliseconds);
    }
    private readonly struct JoinWait(Thread thread) : IBlockingWait {
        public bool TryNow() => thread.Join(millisecondsTimeout: 0);
        public bool Block(int milliseconds) => thread.Join(millisecondsTimeout: milliseconds);
    }
    // Holds the caller's slices by value for the wait; the caller copies them back, so what they keep reaches it.
    private struct SlicesWait<TSlices>(TSlices slices) : IBlockingWait where TSlices : struct, IWaitSlices {
        public TSlices Slices = slices;

        public bool TryNow() => Slices.WaitSlice(slice: TimeSpan.Zero);
        public bool Block(int milliseconds) => Slices.WaitSlice(slice: TimeSpan.FromMilliseconds(value: milliseconds));
    }
    // Polls a lock opener, sleeping a backoff that doubles from a millisecond to fifty (never past the time the door
    // allows) between tries.
    private struct LockWait(Func<FileStream?> open) : IBlockingWait {
        private const int MostDelayMilliseconds = 50;

        private int m_delay = 1;

        public FileStream? Held;

        public bool TryNow() => ((Held = open()) is not null);
        public bool Block(int milliseconds) {
            Thread.Sleep(millisecondsTimeout: Math.Min(val1: milliseconds, val2: m_delay));
            m_delay = Math.Min(val1: (m_delay * 2), val2: MostDelayMilliseconds);

            return TryNow();
        }
    }
    private readonly struct SleepWait : IBlockingWait {
        public bool TryNow() => false;
        public bool Block(int milliseconds) {
            Thread.Sleep(millisecondsTimeout: milliseconds);

            return false;
        }
    }
}
