using System.Diagnostics;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Machines;
using Puck.Abstractions.Waiting;

namespace Puck.Machines;

/// <summary>The work item a <see cref="QueuedWorkerLifecycle{TWorkItem}"/> can build for itself. The rest of an
/// item's case set — steps, barriers a caller builds, marshaled requests — belongs to the owning type; the lifecycle
/// only needs the two markers it enqueues on its own behalf and the handle it must release on every abandoned
/// item.</summary>
/// <typeparam name="TSelf">The implementing item type.</typeparam>
public interface IQueuedWorkItem<TSelf> where TSelf : IQueuedWorkItem<TSelf> {
    /// <summary>Gets the handle a producer waits on, or <see langword="null"/> for an item nobody waits for.</summary>
    ManualResetEventSlim? Completion { get; }

    /// <summary>Creates the ordered barrier item whose completion means every earlier item has run.</summary>
    /// <param name="generation">The drain generation to acknowledge once the item is reached.</param>
    /// <returns>The barrier item.</returns>
    static abstract TSelf Barrier(ulong generation);
    /// <summary>Creates the ordered stop item that ends the worker loop once every earlier item has run.</summary>
    /// <param name="completion">The handle to set once the item is reached.</param>
    /// <returns>The stop item.</returns>
    static abstract TSelf Stop(ManualResetEventSlim completion);
}
/// <summary>
/// The queued-worker lifecycle both the single-machine worker and the cable-link group run on: one owning thread, a
/// FIFO of work items behind a condition variable, a finite pending-step window with producer backpressure, and the
/// fault that closes the queue and releases every waiter rather than stranding one.
/// <para>
/// The ordering is the contract. A stop closes the queue and pulses every backpressured producer awake BEFORE it
/// appends its own ordered marker, so a producer waiting for capacity leaves through the closed-queue path instead of
/// waiting behind a queue nothing will drain; the marker is appended (not jumped ahead of), so the worker finishes
/// every already-accepted item before acknowledging shutdown and the thread is joined only after that acknowledgement.
/// A faulted worker sets the item it died on, then closes the queue and sets every abandoned item's handle under the
/// lock, so no producer waits on work that will never run. A queue that already faulted is never given a stop marker
/// to wait for, because no thread is left to reach it.
/// </para>
/// <para>
/// The thread runs in <see cref="HostThreadClass.Machine"/>, below the threads that wait on it. A caller that waits for
/// the worker (a drained step, a handed item, a capacity wait, a stop) lends the worker its own priority for the wait,
/// so the work it waits for never stands behind every thread between the two classes: where the processors are busy, a
/// worker left in its own class would not run at all while its waiter, which needs nothing but the worker, holds still.
/// </para>
/// </summary>
/// <typeparam name="TWorkItem">The owning type's work item.</typeparam>
public sealed class QueuedWorkerLifecycle<TWorkItem> where TWorkItem : IQueuedWorkItem<TWorkItem> {
    private const string DiagnosticsSource = "Puck.Machines";

    private static readonly WaitReason CapacityWait = new("machines", "worker queue capacity");
    private static readonly WaitReason DrainWait = new("machines", "worker drain");
    private static readonly WaitReason IdleWait = new("machines", "queued worker work");
    private static readonly WaitReason ItemWait = new("machines", "the worker to run a handed item");
    private static readonly WaitReason StopWait = new("machines", "the worker to reach its stop marker");
    private static readonly WaitReason ExitWait = new("machines", "the worker thread to exit");
    private const HostThreadClass WorkerClass = HostThreadClass.Machine;
    // The priority the worker's class runs at while no waiter lends it a higher one.
    private static readonly ThreadPriority ClassPriority = HostThreads.PriorityOf(threadClass: WorkerClass);

    internal static QueuedMachineSubmission RequireSettled(QueuedMachineSubmission outcome) => outcome switch {
        QueuedMachineSubmission.PendingCapacity => throw new TimeoutException(CapacityWait.ToString()),
        QueuedMachineSubmission.PendingDrain => throw new TimeoutException(DrainWait.ToString()),
        _ => outcome,
    };
    // The waiters lending the worker their priority, counted by priority, and the priority the worker runs at. The gate is
    // a leaf the worker never takes, so a loan never waits behind the thread it raises.
    private readonly Lock m_loanGate = new();
    private readonly int[] m_loans = new int[((int)ThreadPriority.Highest + 1)];
    private ThreadPriority m_loanedPriority = ClassPriority;
    private readonly int m_maximumPendingSteps;
    private readonly string m_role;
    private readonly Queue<TWorkItem> m_work;
    // Condition variable, not a plain gate: Monitor.Wait/Pulse require an object monitor, which System.Threading.Lock
    // refuses (CS9216).
    private readonly object m_workLock = new();
    private readonly string m_workerName;

    private bool m_acceptingWork;
    private long m_backpressureEvents;
    // The host clock position the last accepted segment ended at, in engine ticks. Producer thread only.
    private ulong m_clock;
    private long m_completedSteps;
    private long m_stepBusyTimestampTicks;
    private long m_submittedSteps;
    private ulong m_issuedBarrier;
    private ulong m_completedBarrier;
    private Thread? m_worker;
    private Exception? m_workerFault;
    // The fault's description, spelled once when the worker faults: a machine's presentation and state read it every
    // frame while it stays faulted.
    private string? m_workerFaultText;

    /// <summary>Creates a lifecycle for a worker that is not yet running.</summary>
    /// <param name="maximumPendingSteps">The finite number of accepted-but-incomplete step items before
    /// <see cref="Submit"/> applies producer backpressure.</param>
    /// <param name="workerName">The thread's diagnostic name, which also names it in fault text.</param>
    /// <param name="role">The noun naming the thread in fault text, such as <c>"worker"</c> or
    /// <c>"link thread"</c>.</param>
    public QueuedWorkerLifecycle(int maximumPendingSteps, string workerName, string role) {
        m_maximumPendingSteps = maximumPendingSteps;
        m_role = role;
        m_work = new Queue<TWorkItem>(capacity: (maximumPendingSteps + 1));
        m_workerName = workerName;
    }

    /// <summary>Gets the number of submissions that encountered a full pending window and waited for capacity.</summary>
    public long BackpressureEvents {
        get {
            lock (m_workLock) {
                return m_backpressureEvents;
            }
        }
    }
    /// <summary>Gets the number of accepted step items whose work has completed.</summary>
    public long CompletedSteps {
        get {
            lock (m_workLock) {
                return m_completedSteps;
            }
        }
    }
    /// <summary>Gets the host time the owning thread has spent running step items since the counters were last reset,
    /// measured from <see cref="TakeWork"/> returning each step to its <see cref="CompleteStep"/>. It is host
    /// diagnostics, never machine state: divided by the wall time it spans, it is the share of real time the machine
    /// needs to keep pace.</summary>
    public TimeSpan StepBusyTime {
        get {
            lock (m_workLock) {
                return Stopwatch.GetElapsedTime(startingTimestamp: 0L, endingTimestamp: m_stepBusyTimestampTicks);
            }
        }
    }
    /// <summary>Gets a fault description, or <see langword="null"/> while the queue is healthy.</summary>
    public string? Fault {
        get {
            lock (m_workLock) {
                return m_workerFaultText;
            }
        }
    }
    /// <summary>Gets the number of accepted step items not yet completed, including one currently executing.</summary>
    public long PendingSteps {
        get {
            lock (m_workLock) {
                return Math.Max(
                    val1: 0L,
                    val2: (m_submittedSteps - m_completedSteps)
                );
            }
        }
    }
    /// <summary>Gets the owning thread, or <see langword="null"/> while no worker is running.</summary>
    public Thread? Worker =>
        m_worker;

    private void ThrowIfFaultedLocked() {
        if (m_workerFault is { } fault) {
            throw new InvalidOperationException(
                innerException: fault,
                message: $"The {m_workerName} {m_role} faulted."
            );
        }
    }
    // Whether the pending window is full while the queue accepts work. Under m_workLock.
    private bool IsFullLocked =>
        m_acceptingWork &&
        (m_workerFault is null) &&
        ((m_submittedSteps - m_completedSteps) >= m_maximumPendingSteps);
    // Lends the calling thread's priority to the worker for a wait on work the worker runs for the caller; disposing the
    // loan takes it back. A wait takes its loan before the queue's lock, so the worker never stands below its waiter, not
    // even to take the lock. A caller at or below the worker's class lends nothing.
    private PriorityLoan Lend() {
        var priority = Thread.CurrentThread.Priority;

        if (priority > ClassPriority) {
            lock (m_loanGate) {
                ++m_loans[(int)priority];

                if (priority > m_loanedPriority) {
                    RunWorkerAtLocked(priority: priority);
                }
            }
        }

        return new(lifecycle: this, priority: priority);
    }
    // Takes back a loan, leaving the worker at the highest priority still lent, or at its class's once none is.
    private void Return(ThreadPriority priority) {
        if (priority <= ClassPriority) {
            return;
        }

        lock (m_loanGate) {
            --m_loans[(int)priority];

            var highest = ClassPriority;

            for (var level = ThreadPriority.Highest; (level > ClassPriority); --level) {
                if (m_loans[(int)level] > 0) {
                    highest = level;
                    break;
                }
            }
            if (highest != m_loanedPriority) {
                RunWorkerAtLocked(priority: highest);
            }
        }
    }
    // Under m_loanGate.
    private void RunWorkerAtLocked(ThreadPriority priority) {
        m_loanedPriority = priority;

        if (Volatile.Read(location: ref m_worker) is { } worker) {
            HostThreads.Reprioritize(priority: priority, thread: worker);
        }
    }

    // A waiter's loan of its priority to the worker (Lend), which its disposal takes back.
    private readonly ref struct PriorityLoan(QueuedWorkerLifecycle<TWorkItem> lifecycle, ThreadPriority priority) {
        public void Dispose() => lifecycle.Return(priority: priority);
    }

    /// <summary>Records one completed step item and wakes every producer waiting for pending-window capacity. Call
    /// from the thread that ran the item.</summary>
    /// <param name="startedTimestamp">The <see cref="Stopwatch"/> timestamp <see cref="TakeWork"/> gave for the item,
    /// which charges the time since to <see cref="StepBusyTime"/>; zero for a step this lifecycle's thread did not run,
    /// such as a lent core's step on its link's thread, which charges nothing.</param>
    public void CompleteStep(long startedTimestamp) {
        lock (m_workLock) {
            ++m_completedSteps;
            if (startedTimestamp != 0L) {
                m_stepBusyTimestampTicks += (Stopwatch.GetTimestamp() - startedTimestamp);
            }
            Monitor.PulseAll(obj: m_workLock);
        }
    }
    /// <summary>Appends one ordered barrier. After a timeout, pass the same generation back to finish the drain.</summary>
    public WaitOutcome Drain(ref ulong generation, WaitDeadline deadline) {
        using var loan = Lend();

        lock (m_workLock) {
            ThrowIfFaultedLocked();
            if (generation == 0) {
                if (!m_acceptingWork) {
                    return WaitOutcome.Completed;
                }
                generation = checked(++m_issuedBarrier);
                m_work.Enqueue(item: TWorkItem.Barrier(generation: generation));
                Monitor.PulseAll(obj: m_workLock);
            }
            while (m_completedBarrier < generation) {
                var outcome = HostWaits.OnCondition(monitor: m_workLock, reason: DrainWait, deadline: deadline);
                ThrowIfFaultedLocked();
                if ((outcome == WaitOutcome.DeadlinePassed) && (m_completedBarrier < generation)) {
                    return outcome;
                }
            }
            generation = 0;
            return WaitOutcome.Completed;
        }
    }

    /// <summary>Acknowledges the ordered barrier on the worker thread.</summary>
    public void CompleteBarrier(ulong generation) {
        lock (m_workLock) {
            m_completedBarrier = generation;
            Monitor.PulseAll(obj: m_workLock);
        }
    }

    /// <summary>Submits and drains a step, holding its place in queue order across wait slices.</summary>
    public QueuedMachineSubmission Step(in TWorkItem item, ref ulong generation, WaitDeadline deadline) {
        using var loan = Lend();

        lock (m_workLock) {
            var submission = QueuedMachineSubmission.Accepted;
            if (generation == 0) {
                submission = Submit(in item, deadline);
                if (submission == QueuedMachineSubmission.Rejected) {
                    ThrowIfFaultedLocked();
                    return submission;
                }
                if (submission == QueuedMachineSubmission.PendingCapacity) {
                    return submission;
                }
            }
            return Drain(ref generation, deadline) == WaitOutcome.Completed
                ? submission
                : QueuedMachineSubmission.PendingDrain;
        }
    }
    /// <summary>Returns the host clock position a segment about to be submitted ends at: the position its host states,
    /// or this queue's own running clock, the sum of the segments it accepted, moved on by the segment's ticks. A step
    /// item carries it so the frames the segment completes are stamped with it.</summary>
    /// <param name="deltaTicks">The segment's engine-tick budget.</param>
    /// <param name="endTicks">The position the host states for the segment's end, or <see langword="null"/>.</param>
    /// <returns>The clock position at the segment's end, in engine ticks.</returns>
    public ulong SegmentEnd(ulong deltaTicks, ulong? endTicks) =>
        (endTicks ?? unchecked(m_clock + deltaTicks));
    /// <summary>Submits one segment's step item, draining it when asked, and moves the running clock to the segment's
    /// end when this call accepted it. A call that resumes an accepted item's drain submits nothing and moves
    /// nothing.</summary>
    /// <param name="item">The step item, carrying <paramref name="clock"/>.</param>
    /// <param name="clock">The segment's end (<see cref="SegmentEnd"/>).</param>
    /// <param name="drain">Whether the call waits for the item to complete.</param>
    /// <param name="generation">The drain generation a resumed step hands back; zero for a fresh segment.</param>
    /// <param name="deadline">The last instant to wait.</param>
    /// <returns>The observable submission outcome.</returns>
    public QueuedMachineSubmission SubmitSegment(in TWorkItem item, ulong clock, bool drain, ref ulong generation, WaitDeadline deadline) {
        var fresh = (generation == 0UL);
        var submission = (drain
            ? Step(in item, ref generation, deadline)
            : Submit(in item, deadline));

        if (
            fresh &&
            submission.IsAccepted()
        ) {
            m_clock = clock;
        }

        return submission;
    }
    /// <summary>Submits one completion-bearing item and blocks until the worker has run it. A refused item (the queue
    /// is closed, or the worker already faulted) never ran, so each caller decides its own fallback. The caller owns
    /// the completion handle's lifetime.</summary>
    /// <param name="item">The item to run on the worker thread.</param>
    /// <returns><see langword="true"/> when the item was accepted and has now run.</returns>
    public bool EnqueueAndWait(in TWorkItem item) {
        using var loan = Lend();
        var queued = Enqueue(item: in item);

        // The worker runs the caller's own item, which nothing can take back once it is accepted: only the worker's
        // completion, or its fault (FaultWith sets every abandoned item's completion), ends the wait. It passes the door
        // as work that settles (HostWaits.Settle): it stands under its reason and each budget it outlasts is named.
        if (queued && (item.Completion is { } completion)) {
            HostWaits.Settle(reason: in ItemWait, signal: completion, source: DiagnosticsSource);
        }

        return queued;
    }
    /// <summary>Waits for an accepted item's completion however long the worker takes, lending the worker the caller's
    /// priority meanwhile: the wait of a caller that queued its item with <see cref="Enqueue"/> and reads its result
    /// later. Only the worker's completion, or its fault (which sets every abandoned item's completion), ends it; a stop
    /// runs every accepted item first.</summary>
    /// <param name="completion">The accepted item's completion handle.</param>
    /// <param name="reason">Why the caller waits.</param>
    public void Settle(ManualResetEventSlim completion, in WaitReason reason) {
        ArgumentNullException.ThrowIfNull(argument: completion);

        using var loan = Lend();

        HostWaits.Settle(reason: in reason, signal: completion, source: DiagnosticsSource);
    }
    /// <summary>Submits one completion-bearing item behind every item accepted before it and returns without waiting:
    /// the worker runs it in that order and sets its completion, which the item's owner waits on when it needs the
    /// result. A refused item (the queue is closed, or the worker already faulted) never runs; a queue that closes or
    /// faults after accepting it sets its completion all the same.</summary>
    /// <param name="item">The item to run on the worker thread.</param>
    /// <returns><see langword="true"/> when the item was accepted.</returns>
    public bool Enqueue(in TWorkItem item) {
        lock (m_workLock) {
            if (
                !m_acceptingWork ||
                (m_workerFault is not null)
            ) {
                return false;
            }
            m_work.Enqueue(item: item);
            Monitor.PulseAll(obj: m_workLock);
        }

        return true;
    }
    /// <summary>Records the exception that ended the worker loop: releases the item it died on, closes the queue,
    /// releases every abandoned item's waiter, and wakes every backpressured producer. Call from the worker thread's
    /// own catch.</summary>
    /// <param name="exception">The exception that ended the loop.</param>
    /// <param name="current">The item the loop was running.</param>
    public void FaultWith(Exception exception, in TWorkItem current) {
        lock (m_workLock) {
            m_workerFault = exception;
            m_workerFaultText = $"{exception.GetType().Name}: {exception.Message}";
            m_acceptingWork = false;
            current.Completion?.Set();

            while (m_work.TryDequeue(result: out var abandoned)) {
                abandoned.Completion?.Set();
            }

            Monitor.PulseAll(obj: m_workLock);
        }

        EngineDiagnostics.For(source: "Puck.Machines")?.WriteLine(value: $"[{m_workerName}] {m_role} stopped ({exception.GetType().Name}: {exception.Message})");
    }
    /// <summary>Opens an empty queue and starts the owning thread on <paramref name="body"/>.</summary>
    /// <param name="body">The worker loop.</param>
    /// <param name="resetCounters">When <see langword="true"/>, zeroes the step and backpressure counters; when
    /// <see langword="false"/>, keeps the completed count and reopens the pending window empty against it, so a count
    /// a consumer already reads survives a stop/start rather than appearing to restart.</param>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public void Start(ThreadStart body, bool resetCounters = true) {
        lock (m_workLock) {
            m_work.Clear();
            m_workerFault = null;
            m_workerFaultText = null;

            if (resetCounters) {
                m_submittedSteps = 0L;
                m_completedSteps = 0L;
                m_backpressureEvents = 0L;
                m_stepBusyTimestampTicks = 0L;
            } else {
                m_submittedSteps = m_completedSteps;
            }

            m_acceptingWork = true;
        }

        var worker = HostThreads.Start(start: body, name: m_workerName, threadClass: WorkerClass);

        lock (m_loanGate) {
            m_worker = worker;

            // A waiter that lent its priority before the thread existed (an item accepted as the queue opened) raises it.
            if (m_loanedPriority != ClassPriority) {
                HostThreads.Reprioritize(priority: m_loanedPriority, thread: worker);
            }
        }
    }
    /// <summary>Closes the queue, appends an ordered stop marker so the worker drains every already-accepted item
    /// before acknowledging shutdown, and joins the thread. A no-op when no worker is running.</summary>
    public void Stop() {
        var worker = m_worker;

        if (worker is null) {
            return;
        }

        using var completion = new ManualResetEventSlim(initialState: false);
        using var loan = Lend();
        var queued = false;

        lock (m_workLock) {
            m_acceptingWork = false;
            Monitor.PulseAll(obj: m_workLock);

            if (m_workerFault is null) {
                m_work.Enqueue(item: TWorkItem.Stop(completion: completion));
                Monitor.PulseAll(obj: m_workLock);
                queued = true;
            }
        }

        // The stop marker is reached once every accepted item has run, and the thread exits after it: neither can be
        // abandoned, so both settle through the door, named each budget they outlast.
        if (queued) {
            HostWaits.Settle(reason: in StopWait, signal: completion, source: DiagnosticsSource);
        }

        HostWaits.Settle(reason: in ExitWait, source: DiagnosticsSource, thread: worker);
        m_worker = null;
    }
    /// <summary>Accepts one step item for ordered execution, blocking the producer while the pending window is full
    /// rather than dropping or coalescing authoritative history.</summary>
    /// <param name="item">The step item to accept.</param>
    /// <param name="deadline">The last instant to wait for capacity.</param>
    /// <returns>The observable submission outcome.</returns>
    public QueuedMachineSubmission Submit(in TWorkItem item, WaitDeadline deadline) {
        var backpressured = false;

        lock (m_workLock) {
            if (IsFullLocked) {
                backpressured = true;

                if (m_backpressureEvents < long.MaxValue) {
                    ++m_backpressureEvents;
                }

                // A producer held for capacity waits on the worker's progress, so it lends the worker its priority.
                using var loan = Lend();

                while (IsFullLocked) {
                    var outcome = HostWaits.OnCondition(monitor: m_workLock, reason: CapacityWait, deadline: deadline);
                    if ((outcome == WaitOutcome.DeadlinePassed) && IsFullLocked) {
                        return QueuedMachineSubmission.PendingCapacity;
                    }
                }
            }

            if (
                !m_acceptingWork ||
                (m_workerFault is not null)
            ) {
                return QueuedMachineSubmission.Rejected;
            }

            m_work.Enqueue(item: item);
            ++m_submittedSteps;
            Monitor.PulseAll(obj: m_workLock);
        }

        return (backpressured
            ? QueuedMachineSubmission.AcceptedAfterBackpressure
            : QueuedMachineSubmission.Accepted
        );
    }
    /// <summary>Blocks the worker thread until an item is available and returns it.</summary>
    /// <param name="takenTimestamp">The <see cref="Stopwatch"/> timestamp at which the item was taken, which a step
    /// passes back to <see cref="CompleteStep"/>.</param>
    /// <returns>The next item in FIFO order.</returns>
    public TWorkItem TakeWork(out long takenTimestamp) {
        lock (m_workLock) {
            while (m_work.Count == 0) {
                HostWaits.IdleOnCondition(monitor: m_workLock, consumer: HostWaits.ClaimConsumer(reason: IdleWait));
            }

            takenTimestamp = Stopwatch.GetTimestamp();

            return m_work.Dequeue();
        }
    }
    /// <summary>Rethrows the worker's fault, wrapped, when there is one.</summary>
    /// <exception cref="InvalidOperationException">The worker faulted.</exception>
    public void ThrowIfFaulted() {
        lock (m_workLock) {
            ThrowIfFaultedLocked();
        }
    }
}
