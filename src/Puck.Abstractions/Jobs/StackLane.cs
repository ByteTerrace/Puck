using System.Runtime.ExceptionServices;
using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Jobs;

/// <summary>
/// Long-lived threads that each reserve a stated stack and run the calls handed to them while each caller waits for its
/// own (<see cref="Run"/>): for native code that recurses deeper than a calling thread's stack holds, such as a driver
/// translating a large shader on the thread that asks for its pipeline. A call costs a hand-off to a thread that already
/// exists rather than a thread of its own.
/// <para>
/// The lane keeps four promises, each at one place:
/// </para>
/// <list type="bullet">
/// <item><description>No call waits behind another. A call posted while every thread runs or is spoken for starts one
/// (the post's count of queued calls against the threads not running one, under the lane's gate), so the threads number
/// the most calls ever in flight at once, which the callers bound, and a call that waits for another call, on a lane's
/// thread or through any other, never waits for a thread that call holds.</description></item>
/// <item><description>A thread that already holds the stack runs the call itself. A lane's thread, or another lane's
/// whose stack is at least as deep, calling <see cref="Run"/> runs the work inline, so a call nested in a call takes no
/// hop and no second thread.</description></item>
/// <item><description>The caller gets the call's outcome. What the work returns is returned and what it throws is
/// rethrown on the caller with its original stack; a call still queued when the lane stops is answered with
/// <see cref="ObjectDisposedException"/>. The work runs in the caller's execution context, so an
/// <see cref="AsyncLocal{T}"/> (a scoped diagnostics sink) reads on the lane's thread as on the caller's; state bound to
/// the thread itself does not cross.</description></item>
/// <item><description>A caller never returns while its call runs. The work reads the caller's state, and a call cannot
/// be stopped, so the wait has no deadline that throws: each <see cref="WaitDeadline.SynchronousBudget"/> it outlasts is
/// written to the diagnostics, naming the lane and the reason, and the wait goes on.</description></item>
/// </list>
/// <para>
/// An idle thread waits on the lane's monitor as a queue's consumer (<see cref="HostWaits.IdleOnCondition"/>) and
/// never spins. The threads are background threads, so a process ends without waiting for them; <see cref="Stop"/>
/// ends them sooner. A caller's wait is charged as any other until a thread takes its call, and is then the delegated
/// form (<see cref="HostWaits.OnDelegatedWork"/>), since the work is the caller's own.
/// </para>
/// </summary>
public sealed class StackLane : IDisposable {
    private static readonly WaitReason IdleWait = new(Subsystem: "jobs", WaitsFor: "a stack lane's next call");
    private static readonly WaitReason StopWait = new(Subsystem: "jobs", WaitsFor: "a stack lane's threads to end");

    // The stack the calling thread reserved, when it is a lane's thread; zero on every other thread.
    [ThreadStatic] private static int HeldStackBytes;

    // A monitor rather than a System.Threading.Lock, which has no Monitor.Wait.
    private readonly object m_gate = new();

    private readonly string m_name;

    private readonly Queue<Call> m_queued = new();

    private readonly HostThreadClass m_threadClass;

    private readonly List<Thread> m_threads = [];

    // Threads running a call, from taking it until just before its outcome is published.
    private int m_running;
    private bool m_stopping;

    /// <summary>Initializes a new instance of the <see cref="StackLane"/> class. No thread starts until a call is
    /// posted.</summary>
    /// <param name="name">The lane's name, which each thread's name begins with.</param>
    /// <param name="stackBytes">The bytes of address space each thread's stack reserves; the host commits only the pages
    /// a call touches, and keeps them committed for the thread's life.</param>
    /// <param name="threadClass">The threads' scheduling class: <see cref="HostThreadClass.Normal"/> for a call that
    /// takes the place of whatever thread asked for it.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is <see langword="null"/> or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stackBytes"/> is not positive.</exception>
    public StackLane(string name, int stackBytes, HostThreadClass threadClass = HostThreadClass.Normal) {
        ArgumentException.ThrowIfNullOrEmpty(argument: name);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: stackBytes);

        m_name = name;
        m_threadClass = threadClass;
        StackBytes = stackBytes;
    }

    /// <summary>Gets the bytes each thread's stack reserves.</summary>
    public int StackBytes { get; }
    /// <summary>Gets how many threads the lane has started: the most calls it has held in flight at once.</summary>
    public int Threads {
        get {
            lock (m_gate) {
                return m_threads.Count;
            }
        }
    }

    /// <summary>Runs <paramref name="work"/> on a thread whose stack reserves <see cref="StackBytes"/> and waits for it,
    /// however long it runs. A thread that already holds such a stack runs it inline.</summary>
    /// <typeparam name="TState">What the work reads, passed through so the work can be a static method.</typeparam>
    /// <typeparam name="TResult">What the work returns.</typeparam>
    /// <param name="state">The state passed to <paramref name="work"/>.</param>
    /// <param name="work">The work.</param>
    /// <param name="reason">Why the caller waits.</param>
    /// <returns>What <paramref name="work"/> returned.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The lane has been stopped, before the call was posted or while it
    /// waited for a thread.</exception>
    /// <remarks>What <paramref name="work"/> throws is rethrown here with its original stack.</remarks>
    public TResult Run<TState, TResult>(TState state, Func<TState, TResult> work, in WaitReason reason) {
        ArgumentNullException.ThrowIfNull(argument: work);

        if (HeldStackBytes >= StackBytes) {
            return work(arg: state);
        }

        var call = new Call<TState, TResult>(state: state, work: work) {
            Context = ExecutionContext.Capture(),
        };

        Post(call: call);
        call.Await(lane: m_name, reason: in reason);

        return call.Result;
    }
    /// <summary>Stops the lane: it accepts no further call, a call still queued is answered with
    /// <see cref="ObjectDisposedException"/>, each thread finishes the call it runs and ends, and the method waits for
    /// that.</summary>
    /// <param name="deadline">How long to wait for the threads to end.</param>
    /// <returns><see langword="true"/> when every thread has ended; <see langword="false"/> when a call still runs at the
    /// deadline, in which case whatever it uses must outlive it.</returns>
    public bool Stop(WaitDeadline deadline) {
        Call[] abandoned;
        Thread[] threads;

        lock (m_gate) {
            m_stopping = true;
            abandoned = [.. m_queued];
            m_queued.Clear();
            threads = [.. m_threads];
            Monitor.PulseAll(obj: m_gate);
        }

        foreach (var call in abandoned) {
            call.Finish(fault: ExceptionDispatchInfo.Capture(source: new ObjectDisposedException(objectName: m_name)));
        }

        var ended = true;

        foreach (var thread in threads) {
            ended &= (
                (thread == Thread.CurrentThread) ||
                (HostWaits.Join(deadline: deadline, reason: in StopWait, thread: thread) == WaitOutcome.Completed)
            );
        }

        return ended;
    }
    /// <summary>Stops the lane (<see cref="Stop"/>) under the synchronous budget. A call still running then is left with
    /// its thread.</summary>
    public void Dispose() => _ = Stop(deadline: WaitDeadline.Synchronous());

    // Queues a call and makes sure a thread will take it. Every thread not running a call looks at the queue before it
    // next waits (one just started, one returning from its call) or is woken here (one idle), so each queued call past
    // the threads not running one needs a thread of its own. That thread starts before the call is queued, so a start
    // the host refuses leaves no call behind.
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private void Post(Call call) {
        lock (m_gate) {
            ObjectDisposedException.ThrowIf(condition: m_stopping, instance: this);

            if (m_queued.Count >= (m_threads.Count - m_running)) {
                var thread = HostThreads.Create(
                    name: $"{m_name} {m_threads.Count}",
                    stackBytes: StackBytes,
                    start: Work,
                    threadClass: m_threadClass
                );

                // A call brings its own ExecutionContext. Inheriting the first caller's here would root its
                // AsyncLocals for the worker's lifetime and expose them to callers that suppress flow.
                thread.UnsafeStart();
                m_threads.Add(item: thread);
            }

            m_queued.Enqueue(item: call);
            Monitor.PulseAll(obj: m_gate);
        }
    }
    private void Work() {
        HeldStackBytes = StackBytes;

        var consumer = HostWaits.ClaimConsumer(reason: in IdleWait);

        while (WorkOne(consumer: consumer)) { }
    }
    // End the entire frame that holds the call, its inputs and its outcome (including a thrown exception)
    // before the thread waits again. Otherwise the JIT can keep any of them live across the idle wait.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private bool WorkOne(WaitConsumer consumer) {
        Call call;

        lock (m_gate) {
            while (m_queued.Count == 0) {
                if (m_stopping) {
                    return false;
                }

                HostWaits.IdleOnCondition(consumer: consumer, monitor: m_gate);
            }

            call = m_queued.Dequeue();
            m_running++;
        }

        var fault = call.Execute(worker: consumer);

        // The thread counts as free before its caller can go on, so a call the caller posts next finds it.
        lock (m_gate) {
            m_running--;
        }

        call.Finish(fault: fault);
        return true;
    }

    // One call: the work, the thread that took it, and its outcome, behind the call's own monitor, which only its caller
    // waits on.
    private abstract class Call {
        private ExceptionDispatchInfo? m_fault;
        private bool m_finished;
        private WaitConsumer? m_worker;

        public ExecutionContext? Context { get; init; }

        protected abstract void Invoke();

        // Runs the call on a lane's thread and answers what it threw; Finish then publishes the outcome. The caller's wait
        // becomes the delegated form once the thread has the call.
        public ExceptionDispatchInfo? Execute(WaitConsumer worker) {
            lock (this) {
                m_worker = worker;
                Monitor.PulseAll(obj: this);
            }

            ExceptionDispatchInfo? fault = null;

            try {
                // Suppressing flow gives us no caller context. Run under the clean worker context
                // in that case, still restoring it if the work sets an AsyncLocal or throws.
                ExecutionContext.Run(callback: static call => ((Call)call!).Invoke(),
                    executionContext: (Context ?? ExecutionContext.Capture()!), state: this);
            } catch (Exception exception) {
                fault = ExceptionDispatchInfo.Capture(source: exception);
            }

            return fault;
        }
        public void Finish(ExceptionDispatchInfo? fault) {
            lock (this) {
                m_fault = fault;
                m_finished = true;
                Monitor.PulseAll(obj: this);
            }
        }
        public void Await(string lane, in WaitReason reason) {
            ExceptionDispatchInfo? fault;

            lock (this) {
                var deadline = WaitDeadline.Synchronous();

                while (!m_finished) {
                    var outcome = ((m_worker is { } worker)
                        ? HostWaits.OnDelegatedWork(deadline: deadline, monitor: this, reason: in reason, worker: worker)
                        : HostWaits.OnCondition(deadline: deadline, monitor: this, reason: in reason));

                    if ((outcome == WaitOutcome.DeadlinePassed) && !m_finished) {
                        EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"[jobs: the stack lane '{lane}' has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more for a call ({reason}); waiting on]");
                        deadline = WaitDeadline.Synchronous();
                    }
                }

                fault = m_fault;
            }

            fault?.Throw();
        }
    }
    private sealed class Call<TState, TResult>(TState state, Func<TState, TResult> work) : Call {
        public TResult Result { get; private set; } = default!;

        protected override void Invoke() => Result = work(arg: state);
    }
}
