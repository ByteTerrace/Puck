using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>
/// One-off background work whose outcome is a task (<see cref="JobPool.Run{T}(JobClass, Func{CancellationToken, T}, CancellationToken)"/>):
/// a job of one unit under its pool's shared owner of its class (<see cref="JobPool.SharedOwner"/>), for work whose
/// consumer awaits or polls a task rather than drains a channel: a build, a compile, a preview. The unit runs the work
/// whole, so work that is one call it cannot split (a driver's pipeline creation, a compiler's run) holds its worker past
/// <see cref="JobPool.UnitBound"/>, which the owner's <see cref="JobOwner.UnitsOverBound"/> counts; the pool's workers and
/// its cap, not a turnstile of the work's own, bound how many run at once.
/// <para>A thread that would otherwise wait for the outcome first takes the work where no thread has started it
/// (<see cref="TryRunHere"/>), as a fork's owner takes its own partitions, so a waiter never waits behind the queue and
/// a worker that waits never waits on work no worker will take. Asynchronous work runs its synchronous start in the unit,
/// and its task completes the outcome; each step between its own awaits, written <c>await work.OnJobs()</c>, runs as a
/// one-unit step of the job's pool at its class (<see cref="JobSteps"/>), wherever what it awaited completed.</para>
/// <para>The token cancels a job no thread has started, whose outcome then ends canceled, and is handed to the work.
/// A job cancelled through its pool (<see cref="BackgroundJob.Cancel"/>, the pool's settlement at shutdown) before any
/// thread took the work ends canceled too. Synchronous work a unit runs is handed a token that the pool's cancellation
/// cancels as well as the caller's (<see cref="BackgroundJob.OnCancelRequested"/>), so a call that takes a token (a
/// compiler's tool, which the token kills) stops when the pool settles rather than hold the unit, and the settlement, to
/// its end. Work a waiter runs itself (<see cref="TryRunHere"/>) is the waiter's, and takes the caller's token alone, as
/// does asynchronous work, whose unit runs only its start. The outcome's continuations run asynchronously, never inside
/// the scheduler.</para>
/// </summary>
/// <typeparam name="T">The work's result.</typeparam>
public sealed class TaskJob<T> : BackgroundJob {
    private readonly TaskCompletionSource<T> m_outcome = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<CancellationToken, T>? m_work;
    private readonly Func<CancellationToken, Task<T>>? m_asynchronousWork;
    private readonly CancellationToken m_cancellation;
    private readonly CancellationTokenRegistration m_registration;
    // Set once by the thread that takes the work: a worker's unit, a waiter (TryRunHere) or the job's settlement before
    // either, which ends the outcome canceled.
    private int m_taken;
    // The source of the token a unit's run of synchronous work is handed, linked to the caller's token and cancelled by
    // the pool's cancellation of the job (OnCancelRequested): published by the unit before it reads the job's
    // cancellation, so the cancellation and the unit's look cannot both miss each other. Never disposed: work may keep a
    // registration on the token past its return (a build's cancellation callback), which the caller's later cancellation
    // still runs, and a source with no timer holds nothing to release; a linked one's registration on the caller's token
    // lasts as long as the caller's source.
    private CancellationTokenSource? m_unitCancellation;
    private Task? m_cancelling;

    /// <summary>Initializes a new instance of the <see cref="TaskJob{T}"/> class over synchronous work.</summary>
    /// <param name="work">The work, given the token.</param>
    /// <param name="cancellationToken">Cancels the job before any thread starts it, and is handed to the work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    public TaskJob(Func<CancellationToken, T> work, CancellationToken cancellationToken = default) : this(cancellationToken: cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: work);
        m_work = work;
    }
    /// <summary>Initializes a new instance of the <see cref="TaskJob{T}"/> class over asynchronous work.</summary>
    /// <param name="work">The work, given the token; its synchronous start runs in the job's unit.</param>
    /// <param name="cancellationToken">Cancels the job before any thread starts it, and is handed to the work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    public TaskJob(Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken = default) : this(cancellationToken: cancellationToken) {
        ArgumentNullException.ThrowIfNull(argument: work);
        m_asynchronousWork = work;
    }
    private TaskJob(CancellationToken cancellationToken) {
        m_cancellation = cancellationToken;
        m_registration = cancellationToken.UnsafeRegister(callback: static state => ((TaskJob<T>)state!).Cancel(), state: this);
    }

    /// <summary>Gets the work's outcome: its result, its failure, or canceled when the job was cancelled before any thread
    /// took the work.</summary>
    public Task<T> Outcome => m_outcome.Task;
    /// <summary>Gets whether a thread has taken the work, or the job settled before any did.</summary>
    public bool Taken => (Volatile.Read(location: ref m_taken) != 0);

    /// <summary>Runs the work on the calling thread when no thread has taken it yet, withdrawing the job from its queue: what
    /// a thread that would otherwise wait for the outcome does first.</summary>
    /// <returns><see langword="true"/> when the calling thread ran the work, whose outcome has completed or, for
    /// asynchronous work, has started; <see langword="false"/> when another thread had taken it.</returns>
    public bool TryRunHere() {
        if (!Take()) { return false; }
        // A queued job settles at once, taken, so no worker runs it; the work runs here.
        Cancel();
        if (!CancelledBeforeStart()) { Run(token: m_cancellation); }
        return true;
    }

    /// <inheritdoc/>
    protected internal override JobStep RunUnit(JobUnit unit) {
        if (!Take() || CancelledBeforeStart()) { return JobStep.Done; }
        if (m_work is null) {
            Run(token: m_cancellation);
            return JobStep.Done;
        }

        var cancellation = (m_cancellation.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token: m_cancellation) : new CancellationTokenSource());

        // Published before the look at the job's cancellation, each a full fence, so a cancellation the pool requests
        // meanwhile is seen here or reaches the source through OnCancelRequested.
        _ = Interlocked.Exchange(location1: ref m_unitCancellation, value: cancellation);
        if (unit.CancellationRequested) { cancellation.Cancel(); }
        Run(token: cancellation.Token);
        return JobStep.Done;
    }
    /// <inheritdoc/>
    /// <remarks>Cancels the token a unit's run of synchronous work was handed, so the work stops its call.</remarks>
    protected internal override void OnCancelRequested() {
        if (Volatile.Read(location: ref m_unitCancellation) is { } cancellation) {
            // Off this thread: the work's cancellation callbacks (a tool's kill) and what resumes behind them are the
            // work's, never the cancelling thread's, which may be the frame thread settling the pool. Kept, so a waiter
            // for the cancelled work (BackgroundBuild's CancelAndWait) also waits out its callbacks.
            Volatile.Write(location: ref m_cancelling, value: cancellation.CancelAsync());
        }
    }
    /// <summary>Gets the run of the work's cancellation callbacks a cancellation of its unit started, or a completed task
    /// when none was: once both it and <see cref="Outcome"/> have completed, nothing the cancellation began still
    /// runs.</summary>
    internal Task Cancelling => (Volatile.Read(location: ref m_cancelling) ?? Task.CompletedTask);
    /// <inheritdoc/>
    protected internal override void OnSettled() {
        // Settled before any thread took the work: cancelled through the pool, or submitted to one settling.
        if (Take()) {
            _ = m_registration.Unregister();
            _ = m_outcome.TrySetCanceled(cancellationToken: (m_cancellation.IsCancellationRequested ? m_cancellation : default));
        }
    }

    private bool Take() => (Interlocked.Exchange(location1: ref m_taken, value: 1) == 0);
    // Whether the caller's token was cancelled before the work started, answering the outcome cancelled if so: a token
    // cancelled before the job reached a pool fires its registration in the constructor, when there is no pool to cancel
    // the job through, so the thread that takes the work is the first that can refuse it.
    private bool CancelledBeforeStart() {
        if (!m_cancellation.IsCancellationRequested) { return false; }
        _ = m_registration.Unregister();
        _ = m_outcome.TrySetCanceled(cancellationToken: m_cancellation);
        return true;
    }
    // Runs the work with the token it is handed: the caller's, or for a unit's run of synchronous work, the unit's.
    private void Run(CancellationToken token) {
        _ = m_registration.Unregister();
        if (m_work is { } work) {
            try {
                _ = m_outcome.TrySetResult(result: work(arg: token));
            } catch (Exception exception) {
                _ = m_outcome.TrySetException(exception: exception);
            }
            return;
        }

        Task<T> task;

        try {
            // The start names the job's pool and class for its awaits (JobSteps.OnJobs), on whichever thread runs it.
            if ((Volatile.Read(location: ref Pool) is { } pool) && (Owner is { } owner)) {
                using (JobSteps.Enter(jobClass: owner.Class, pool: pool)) {
                    task = m_asynchronousWork!(arg: token);
                }
            } else {
                task = m_asynchronousWork!(arg: token);
            }
        } catch (Exception exception) {
            _ = m_outcome.TrySetException(exception: exception);
            return;
        }
        if (task.IsCompleted) {
            Complete(task: task);
        } else {
            _ = task.ContinueWith(
                cancellationToken: CancellationToken.None,
                continuationAction: static (finished, state) => ((TaskJob<T>)state!).Complete(task: finished),
                continuationOptions: TaskContinuationOptions.ExecuteSynchronously,
                scheduler: TaskScheduler.Default,
                state: this
            );
        }
    }
    // Completes the outcome as the asynchronous work's task completed, unwrapped as Task.Run unwraps it.
    private void Complete(Task<T> task) {
        if (task.IsCanceled) {
            _ = m_outcome.TrySetCanceled();
        } else if (task.Exception is { } exception) {
            _ = m_outcome.TrySetException(exceptions: exception.InnerExceptions);
        } else if (task.IsCompletedSuccessfully) {
            _ = m_outcome.TrySetResult(result: task.Result);
        }
    }
}
