using System.Runtime.ExceptionServices;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;

namespace Puck.Hosting.Jobs;

/// <summary>The work a <see cref="JobLane"/> runs: one unit, on the lane's thread, while the thread that posted it
/// either waits for it or goes on with work that touches nothing the unit does.</summary>
public interface IJobLaneUnit {
    /// <summary>Runs the unit on the lane's thread. What it throws is rethrown to the posting thread when that thread
    /// collects the unit.</summary>
    [Replaces(root: typeof(object))]
    void Run();
}

/// <summary>
/// A thread that runs one unit at a time for one owner: the owner posts a unit (<see cref="Post"/>), the lane's thread
/// runs it, and the owner collects it (<see cref="Collect(in WaitReason, WaitDeadline)"/>, or
/// <see cref="Collect(in WaitReason)"/> when it cannot go on without it) before it posts the next. Nothing queues: a lane holds
/// at most one unit, so what the unit reads and writes is the owner's to arrange around that one hand-off.
/// <para>A lane is a dedicated thread's: the simulation step's (<c>WorldStepThread</c>), which works beside the pool rather
/// than on it. Work the frame offloads and joins later runs on the pool instead, as a fork of one partition at the frame's
/// class (<see cref="JobPool.Open"/>).</para>
/// <para>
/// The unit runs in the execution context its owner posted it from, so every ambient value that flows with a logical
/// call (an <see cref="AsyncLocal{T}"/>) reads on the lane's thread as it did on the owner's. State bound to the
/// thread itself (a thread-static, the wait door's pump registration) does not cross, and is the unit's to carry.
/// </para>
/// <para>
/// The lane's thread starts with the first unit posted, idles between units as a queue's consumer
/// (<see cref="HostWaits.ClaimConsumer"/>), and never spins. The owner's wait for its unit is the wait door's
/// delegated form (<see cref="HostWaits.Wait(WaitHandle, WaitConsumer, in WaitReason, WaitDeadline)"/>): the unit is the owner's own work, so the wait is not
/// charged to a pump's allowance and the deadline the owner passes, the unit's own stall deadline, is its only bound.
/// </para>
/// </summary>
/// <remarks>Post and collect are one owner's, in turn. The gate orders them with stop. Once the consumer
/// has started, the worker and its owner hand the unit and result across the two signals alone.</remarks>
[CodeIdentityBoundary]
public sealed class JobLane : IDisposable {
    private static readonly WaitReason IdleWait = new(Subsystem: "jobs", WaitsFor: "a lane's next unit");
    private static readonly WaitReason StartWait = new(Subsystem: "jobs", WaitsFor: "a lane's thread to start");
    private static readonly WaitReason StopWait = new(Subsystem: "jobs", WaitsFor: "a lane's thread to end");

    // The consumer enters this monitor only to register itself. An owner waking and having to
    // reacquire a monitor the worker is parking on can allocate on that contention path.
    private readonly object m_gate = new();
    private readonly string m_name;
    private readonly HostThreadClass m_threadClass;

    private WaitConsumer? m_consumer;
    private AutoResetEvent? m_posted;
    private ManualResetEvent? m_completed;
    private bool m_collecting;
    private ExecutionContext? m_context;
    private ExceptionDispatchInfo? m_fault;
    private bool m_inFlight;
    private volatile bool m_stopping;
    private Thread? m_thread;
    private IJobLaneUnit? m_unit;

    /// <summary>Initializes a new instance of the <see cref="JobLane"/> class. No thread starts until a unit is
    /// posted.</summary>
    /// <param name="name">The lane thread's diagnostic name.</param>
    /// <param name="threadClass">The lane thread's scheduling class: <see cref="JobPool.WorkerClass"/> for a unit the
    /// frame or a tick would otherwise run itself, so the work offloaded keeps its standing among the host's
    /// threads.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    public JobLane(string name, HostThreadClass threadClass = HostThreadClass.Normal) {
        ArgumentException.ThrowIfNullOrEmpty(argument: name);

        m_name = name;
        m_threadClass = threadClass;
    }

    /// <summary>Gets whether the lane holds a unit its owner has not collected: posted, running, or finished and
    /// waiting for <see cref="Collect(in WaitReason, WaitDeadline)"/>.</summary>
    public bool InFlight {
        get {
            lock (m_gate) {
                return m_inFlight;
            }
        }
    }
    /// <summary>Gets whether the unit in flight has finished and waits to be collected, so a <see cref="Collect(in WaitReason, WaitDeadline)"/> made
    /// now returns without blocking.</summary>
    public bool Ready {
        get {
            lock (m_gate) {
                // A stopped lane releases its signals only after the worker has joined.
                return m_inFlight && (m_completed is null || m_completed.WaitOne(millisecondsTimeout: 0));
            }
        }
    }
    /// <summary>Gets or sets what the lane's thread calls each time a unit finishes, after the unit is ready to
    /// collect: the wake of an owner that went on with other work instead of waiting. It runs on the lane's thread,
    /// outside the lane's gate, and must not throw.</summary>
    public Action? Finished {
        get => Volatile.Read(location: ref m_finished);
        set => Volatile.Write(location: ref m_finished, value: value);
    }

    private Action? m_finished;

    /// <summary>Hands <paramref name="unit"/> to the lane's thread and returns at once. The unit is in flight until
    /// <see cref="Collect(in WaitReason, WaitDeadline)"/> answers <see cref="WaitOutcome.Completed"/> or rethrows what the unit threw.</summary>
    /// <param name="unit">The unit to run.</param>
    /// <exception cref="ArgumentNullException"><paramref name="unit"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The lane already holds a unit.</exception>
    /// <exception cref="ObjectDisposedException">The lane has been stopped.</exception>
    /// <exception cref="TimeoutException">The lane's thread did not start within the synchronous budget.</exception>
    /// <remarks>Carries no replacement mark of its own: what a unit replaces (<see cref="IJobLaneUnit.Run"/>) its owner's
    /// post and collect carry, so a lane whose unit replaces nothing makes its owner no replacer.</remarks>
    public void Post(IJobLaneUnit unit) {
        ArgumentNullException.ThrowIfNull(argument: unit);

        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);

            if (m_inFlight) {
                throw new InvalidOperationException(message: $"The lane '{m_name}' already holds a unit; collect it before posting the next.");
            }
            if (m_thread is null) {
                m_posted ??= new AutoResetEvent(initialState: false);
                m_completed ??= new ManualResetEvent(initialState: false);
                m_thread = HostThreads.Start(start: Work, name: m_name, threadClass: m_threadClass);
            }

            // The first post waits for the lane's thread to publish its consumer role, once in the lane's life, so
            // every wait for a unit is the delegated form.
            var started = WaitDeadline.Synchronous();

            while (m_consumer is null) {
                if (HostWaits.OnCondition(deadline: started, monitor: m_gate, reason: in StartWait) == WaitOutcome.DeadlinePassed) {
                    HostWaits.ThrowIfPending(pending: ((m_consumer is null) ? StartWait : null));
                }
            }

            ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);
            _ = m_completed!.Reset();
            m_context = ExecutionContext.Capture();
            m_unit = unit;
            m_inFlight = true;
            _ = m_posted!.Set();
        }
    }
    /// <summary>Waits for the unit in flight to finish and takes it from the lane, which is then free for the next.
    /// The wait is the owner's own work on the lane's thread, so it is not charged to a pump's allowance.</summary>
    /// <param name="reason">Why the owner waits.</param>
    /// <param name="deadline">When the wait gives up: the unit's own stall deadline. A deadline already passed
    /// polls.</param>
    /// <returns><see cref="WaitOutcome.Completed"/> once the unit has run; <see cref="WaitOutcome.DeadlinePassed"/>
    /// while it is still in flight, when the owner calls again later.</returns>
    /// <exception cref="InvalidOperationException">The lane holds no unit.</exception>
    /// <remarks>What the unit threw is rethrown here, on the owner's thread, with its original stack; the lane is free
    /// for the next unit either way.</remarks>
    public WaitOutcome Collect(in WaitReason reason, WaitDeadline deadline) {
        ManualResetEvent? signal;
        lock (m_gate) {
            if (!m_inFlight || m_collecting) {
                throw new InvalidOperationException(message: $"The lane '{m_name}' holds no unit to collect.");
            }
            signal = m_completed;
            m_collecting = true;
        }

        // The completion stays set across polls and expired waits until the next post. A stop
        // that already joined the worker left its result here and released the signal.
        ExceptionDispatchInfo? fault = null;
        var outcome = WaitOutcome.DeadlinePassed;
        try {
            outcome = signal is null ? WaitOutcome.Completed
                : HostWaits.Wait(handle: signal, worker: m_consumer!, reason: in reason, deadline: deadline);
        } finally {
            lock (m_gate) {
                m_collecting = false;
                if (outcome == WaitOutcome.Completed) {
                    fault = m_fault;
                    m_fault = null;
                    m_inFlight = false;
                }
                if (m_posted is null) { ReleaseCompletion(); }
            }
        }
        fault?.Throw();
        return outcome;
    }
    /// <summary>Waits for the unit in flight to finish, however long it runs, and takes it from the lane: the synchronous
    /// door of an owner whose unit works on the owner's own state, which a unit cannot be stopped from, so an owner that
    /// went on would change that state under it. Each <see cref="WaitDeadline.SynchronousBudget"/> the wait outlasts is
    /// written to the diagnostics, naming the lane and the reason, and the wait goes on.</summary>
    /// <param name="reason">Why the owner waits.</param>
    /// <exception cref="InvalidOperationException">The lane holds no unit.</exception>
    /// <remarks>What the unit threw is rethrown here, on the owner's thread, with its original stack; the lane is free
    /// for the next unit either way.</remarks>
    public void Collect(in WaitReason reason) {
        while (Collect(reason: in reason, deadline: WaitDeadline.Synchronous()) == WaitOutcome.DeadlinePassed) {
            EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: the lane '{m_name}' has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more for its unit ({reason}); waiting on]");
        }
    }
    /// <summary>Stops the lane: it accepts no further unit, its thread finishes the unit it holds and ends, and the
    /// call waits for that.</summary>
    /// <param name="deadline">How long to wait for the lane's thread to end.</param>
    /// <returns><see langword="true"/> when the lane's thread has ended or never started;
    /// <see langword="false"/> when a unit is still running at the deadline, in which case whatever the unit uses must
    /// outlive it.</returns>
    public bool Stop(WaitDeadline deadline) {
        Thread? thread;

        lock (m_gate) {
            m_stopping = true;
            thread = m_thread;
            _ = m_posted?.Set();
        }

        if (thread is not null && HostWaits.Join(deadline: deadline, reason: in StopWait, thread: thread) != WaitOutcome.Completed) { return false; }
        lock (m_gate) {
            m_posted?.Dispose();
            m_posted = null;
            // A concurrent collect owns the completion signal until its wait returns.
            if (!m_collecting) { ReleaseCompletion(); }
        }
        return true;
    }
    private void ReleaseCompletion() {
        m_completed?.Dispose();
        m_completed = null;
    }
    /// <summary>Stops the lane (<see cref="Stop"/>) under the synchronous budget. A unit still running then is left
    /// with its thread.</summary>
    public void Dispose() => _ = Stop(deadline: WaitDeadline.Synchronous());

    private void Work() {
        var consumer = HostWaits.ClaimConsumer(reason: in IdleWait);

        lock (m_gate) {
            m_consumer = consumer;
            Monitor.PulseAll(obj: m_gate);
        }

        while (true) {
            _ = HostWaits.Idle(handle: m_posted!, consumer: consumer, timeout: Timeout.InfiniteTimeSpan);
            if (m_unit is not { } unit) { return; } // A stop woke the idle thread.
            var context = m_context;
            m_context = null;
            m_unit = null;

            ExceptionDispatchInfo? fault = null;

            try {
                if (context is null) {
                    unit.Run();
                } else {
                    ExecutionContext.Run(callback: static state => ((IJobLaneUnit)state!).Run(), executionContext: context, state: unit);
                }
            } catch (Exception exception) {
                fault = ExceptionDispatchInfo.Capture(source: exception);
            }

            m_fault = fault;
            _ = m_completed!.Set();
            Volatile.Read(location: ref m_finished)?.Invoke();
            // Stop and Post may have signaled together. A unit posted before Stop must
            // run even if this callback was still in progress when the owner posted it.
            if (m_stopping && m_unit is null) { return; }
        }
    }
}
