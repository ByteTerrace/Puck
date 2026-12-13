using Puck.Abstractions.Jobs;
using Puck.Abstractions.Waiting;
using Puck.Hosting.Jobs;

namespace Puck.Hosting;

/// <summary>
/// One candidate built as a background job on the engine's job pool and taken back on the thread that owns it — the way a
/// render node compiles a shader pipeline or creates GPU pipelines without stalling the pump that drains the console,
/// steps the simulation, and produces frames. The owner starts a build, polls <see cref="TryTake"/> once per produced
/// frame, and installs the result at that frame boundary; until then it keeps presenting what it already has.
/// <para>
/// A build is a one-unit job (<see cref="TaskJob{T}"/>) of its pool's shared owner at its class
/// (<see cref="JobPool.SharedOwner"/>), behind the frame's and the tick's forks and under the pool's cap while the frame
/// works, so the pool's workers, not a turnstile of the build's own, bound how many builds run at once. A build is one
/// call it cannot split (a compile, a driver's pipeline creation), so its unit holds its worker past the pool's bound. A
/// build that waits for other work (another build, a residency's tables) is asynchronous and awaits it: its synchronous
/// start runs in the job's unit, it holds no thread while it waits, and each step after an await written
/// <c>await work.OnJobs()</c> runs as a one-unit step of the build's pool at its class (<see cref="JobSteps"/>), never
/// where the awaited work completed. An owner that waits for its build
/// (<see cref="WaitFinished"/>) runs it on its own thread where no worker has started it. The build delegate receives a
/// token that <see cref="Cancel"/> and <see cref="CancelAndWait"/> signal; it checks the token between units of work (one
/// pipeline, one compiler invocation), so a canceled build stops at the next boundary rather than mid-call, and a build
/// no thread has started is withdrawn from the pool's queue at once. A cancel runs the token's callbacks on the thread
/// pool, so a build's continuation never runs on the owner's thread.
/// </para>
/// <para>
/// Every member runs on the owner's thread. A result is handed to exactly one party: the owner through
/// <see cref="TryTake"/>, or the discard action given to a cancel, so a superseded result holding native objects is
/// released instead of leaked. Polling an idle or still-running build allocates nothing.
/// </para>
/// </summary>
/// <typeparam name="T">The built candidate.</typeparam>
public sealed class BackgroundBuild<T> where T : class {
    private readonly JobPool? m_jobs;
    private readonly JobClass m_class;
    private CancellationTokenSource? m_cancellation;
    private TaskJob<T>? m_job;
    private Task<T>? m_task;

    /// <summary>Initializes a new instance of the <see cref="BackgroundBuild{T}"/> class.</summary>
    /// <param name="jobs">The pool the builds run on: the host's, or <see langword="null"/> for a tool's or a law's,
    /// whose builds run on the process's offline pool (<see cref="JobPool.Offline"/>).</param>
    /// <param name="jobClass">The class the builds run at: <see cref="JobClass.Bake"/> for work the frame shows when it
    /// lands, <see cref="JobClass.Lighting"/> for work behind every bake.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="jobClass"/> is a foreground class.</exception>
    public BackgroundBuild(JobPool? jobs, JobClass jobClass = JobClass.Bake) {
        if (!jobClass.IsBackground()) {
            throw new ArgumentOutOfRangeException(actualValue: jobClass, message: "A background build runs at a background class.", paramName: nameof(jobClass));
        }
        m_jobs = jobs;
        m_class = jobClass;
    }

    /// <summary>Gets the pool the builds run on: the one the build was given, or the offline pool, made at the first
    /// build that runs on it.</summary>
    public JobPool Jobs => (m_jobs ?? JobPool.Offline);
    /// <summary>Gets whether the pending build has finished, successfully or not, so <see cref="TryTake"/> would take
    /// it; <see langword="false"/> while it runs and when none is pending.</summary>
    public bool IsCompleted => (m_task is { IsCompleted: true });
    /// <summary>Gets whether a build has started and its result has not been taken or canceled.</summary>
    public bool IsPending => (m_task is not null);
    /// <summary>Gets the pending build's task, which completes when the build finishes, successfully or not, or
    /// <see langword="null"/> when none is pending. A waiter on another thread reads it under the owner's lock and waits
    /// outside it, then takes the result through the owner; it never takes the result from the task itself. A build that
    /// waits for another awaits it rather than blocking, so it holds no pool thread while it waits.</summary>
    public Task? Completion => m_task;
    // The pending build's job, for a waiter under the owner's lock that runs it outside the lock where no worker has
    // started it (TaskJob.TryRunHere) before it waits on Completion.
    internal TaskJob<T>? PendingJob => m_job;

    // Cancellation callbacks can outlive the build and fault independently. Keep the source and the build's
    // dependencies alive until both finish, and observe callback failures like other detached failures: the build's own
    // token's callbacks, the build, then the callbacks its job's cancellation started on the unit's token when the pool
    // cancelled the running job first (TaskJob.Cancelling), which this cancel, finding the unit's source already
    // cancelled, does not wait for.
    private static async Task<T> CompleteCancellationAsync(Task<T> task, CancellationTokenSource cancellation, TaskJob<T>? job) {
        await cancellation.CancelAsync().ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);
        try {
            return await task.ConfigureAwait(continueOnCapturedContext: false);
        } finally {
            if (job is not null) {
                await job.Cancelling.ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
    // A faulted build's one exception, or every one; an asynchronous build that was canceled has none of its own.
    private static Exception FailureOf(Task<T> task) {
        if (task.Exception is not { } exception) {
            return new TaskCanceledException(task: task);
        }

        return ((exception.InnerExceptions.Count == 1)
            ? exception.InnerExceptions[0]
            : exception
        );
    }

    // Faults of a detached build are observed here, so a superseded failure never reaches the unobserved-task handler.
    internal static void Finish(Task<T> task, CancellationTokenSource cancellation, Action<T>? discard) {
        if (task.IsCompletedSuccessfully) {
            discard?.Invoke(obj: task.Result);
        } else {
            _ = task.Exception;
        }

        cancellation.Dispose();
    }

    /// <summary>Cancels the pending build without waiting for it. The build stops at its next check of the token; if it
    /// completes anyway, <paramref name="discard"/> receives the result in a unit of the build's pool after the
    /// cancellation callbacks finish (<see cref="CanceledBuild{T}.DiscardAsync"/>). Use this
    /// only when whatever the result depends on — the GPU device, above all — outlives the build; otherwise retire the
    /// <see cref="Detach"/>ed build into a <see cref="RetiredBuilds"/> that the dependency's release drains first, or use
    /// <see cref="CancelAndWait"/>. Does nothing when no build is pending.</summary>
    /// <param name="discard">Releases a result that completed after the cancel, or <see langword="null"/> when the result
    /// owns nothing.</param>
    public void Cancel(Action<T>? discard = null) =>
        _ = Detach().DiscardAsync(discard: discard);
    /// <summary>Cancels the pending build and blocks until it and its cancellation callbacks return, then hands a
    /// completed result to <paramref name="discard"/> on this thread. Use this
    /// before releasing what the build depends on: a device about to be destroyed must not have an object creation in
    /// flight. Does nothing when no build is pending.</summary>
    /// <param name="discard">Releases a result that completed, or <see langword="null"/> when the result owns nothing.</param>
    public void CancelAndWait(Action<T>? discard = null) =>
        Detach().Wait(discard: discard);
    /// <summary>Cancels the pending build and retires it into <paramref name="retired"/>, which discards it in a unit of
    /// the build's pool as it finishes, or, with no table, blocks until it returns as <see cref="CancelAndWait"/> does. An owner whose
    /// dependency's release drains a table never waits for its build. Does nothing when no build is pending.</summary>
    /// <param name="retired">The table whose drain precedes the release of what the build depends on, or
    /// <see langword="null"/> when the owner has none.</param>
    /// <param name="discard">Releases a result that completed, or <see langword="null"/> when the result owns nothing.</param>
    public void Retire(RetiredBuilds? retired, Action<T>? discard = null) {
        if (retired is null) {
            CancelAndWait(discard: discard);
        } else {
            retired.Retire(build: Detach(), discard: discard);
        }
    }
    /// <summary>Cancels the pending build and hands it to the caller to wait out with
    /// <see cref="CanceledBuild{T}.Wait"/>. The cancel takes effect before this returns, and the build is no longer
    /// pending; only the wait is deferred. Use it where the cancel must be visible inside a lock that guards the build
    /// and the wait must not hold that lock. Returns an empty handle when no build is pending.</summary>
    /// <returns>The canceled build, which the caller must wait out exactly once.</returns>
    public CanceledBuild<T> Detach() {
        if (m_task is not { } task) {
            return default;
        }

        var cancellation = m_cancellation!;
        var job = m_job;

        // A build no thread has started leaves the pool's queue at once, its task canceled.
        job?.Cancel();
        m_job = null;
        m_task = null;
        m_cancellation = null;
        return new CanceledBuild<T>(
            cancellation: cancellation,
            jobClass: m_class,
            jobs: Jobs,
            task: CompleteCancellationAsync(cancellation: cancellation, job: job, task: task)
        );
    }
    /// <summary>Starts a build that only works, such as a compilation or a bake, as a job on the build's pool.</summary>
    /// <param name="build">Builds the candidate. It runs on a pool worker (or on the owner's thread, once the owner waits
    /// for a build no worker has started), receives the token a cancel signals, and may throw; its exception is what
    /// <see cref="TryTake"/> reports.</param>
    /// <exception cref="ArgumentNullException"><paramref name="build"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A build is already pending; take or cancel it first.</exception>
    public void Start(Func<CancellationToken, T> build) {
        ArgumentNullException.ThrowIfNull(argument: build);

        Begin(job: token => new TaskJob<T>(cancellationToken: token, work: build));
    }
    /// <summary>Starts a build that waits for other work: its synchronous start runs as a job on the build's pool, never
    /// on the owner's thread unless the owner waits for it, and it awaits each wait, so it holds a thread only while it
    /// works.</summary>
    /// <param name="build">Builds the candidate. It receives the token a cancel signals, and may throw or be canceled;
    /// its exception is what <see cref="TryTake"/> reports.</param>
    /// <exception cref="ArgumentNullException"><paramref name="build"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A build is already pending; take or cancel it first.</exception>
    public void Start(Func<CancellationToken, Task<T>> build) {
        ArgumentNullException.ThrowIfNull(argument: build);

        Begin(job: token => new TaskJob<T>(cancellationToken: token, work: build));
    }
    /// <summary>Blocks until the pending build finishes, successfully or not, without taking it: <see cref="TryTake"/>
    /// takes its result or its failure afterwards. For an owner with nothing to do until the build finishes, which runs a
    /// build no worker has started on its own thread rather than wait behind the pool's queue.</summary>
    /// <param name="cancellationToken">The token that ends the wait; the build keeps running.</param>
    /// <returns><see langword="true"/> when a build was pending; <see langword="false"/> when none was.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public bool WaitFinished(CancellationToken cancellationToken) {
        _ = m_job?.TryRunHere();
        // A pool worker waiting on an asynchronous build runs the pool's work meanwhile: the build's continuations are the
        // pool's to run, and every worker so held would wait on them for ever.
        if (m_task is { IsCompleted: false } pending) { _ = JobPool.HelpUntil(cancellationToken: cancellationToken, task: pending); }

        return WaitOut(
            cancellationToken: cancellationToken,
            completion: m_task
        );
    }

    private void Begin(Func<CancellationToken, TaskJob<T>> job) {
        if (m_task is not null) {
            throw new InvalidOperationException(message: "A build is already pending; take or cancel it before starting another.");
        }

        var cancellation = new CancellationTokenSource();
        var started = job(arg: cancellation.Token);
        var jobs = Jobs;

        m_cancellation = cancellation;
        m_job = started;
        m_task = started.Outcome;
        jobs.Submit(channel: null, job: started, owner: jobs.SharedOwner(jobClass: m_class));
    }

    // Waits for a build's task, whose failure is left for its taker; returns whether there was one to wait for. Nothing
    // can abandon a build once it runs, so the wait settles through the door (HostWaits.Settle), named each budget it
    // outlasts; a canceled token ends the wait, not the build.
    internal static bool WaitOut(Task? completion, CancellationToken cancellationToken) {
        if (completion is null) {
            return false;
        }
        if (!completion.IsCompleted) {
            HostWaits.Settle(
                reason: in FinishWait,
                source: "Puck.Hosting",
                task: (cancellationToken.CanBeCanceled ? completion.WaitAsync(cancellationToken: cancellationToken) : completion)
            );
            cancellationToken.ThrowIfCancellationRequested();
        }

        return true;
    }

    private static readonly WaitReason FinishWait = new(Subsystem: "hosting", WaitsFor: "a background build to finish");

    /// <summary>Takes the finished build, if it has finished. Once this returns <see langword="true"/> the build is no
    /// longer pending and the caller owns the result.</summary>
    /// <param name="result">The built candidate when the build succeeded; otherwise <see langword="null"/>.</param>
    /// <param name="error">The exception the build threw when it failed; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when a build finished, successfully or not; <see langword="false"/> when none is
    /// pending or the pending one is still running.</returns>
    public bool TryTake(out T? result, out Exception? error) {
        result = null;
        error = null;

        if (m_task is not { IsCompleted: true } task) {
            return false;
        }

        m_task = null;
        m_job = null;
        m_cancellation!.Dispose();
        m_cancellation = null;

        if (task.IsCompletedSuccessfully) {
            result = task.Result;
        } else {
            error = FailureOf(task: task);
        }

        return true;
    }
}
/// <summary>
/// A build <see cref="BackgroundBuild{T}.Detach"/> canceled, still running or already finished, for the caller to wait
/// out once with <see cref="Wait"/> before releasing what the build depends on. The default value is an empty handle,
/// whose wait returns at once.
/// </summary>
/// <typeparam name="T">The built candidate.</typeparam>
public readonly struct CanceledBuild<T> where T : class {
    private static readonly WaitReason CanceledWait = new(Subsystem: "hosting", WaitsFor: "a canceled background build and its callbacks to return");

    private readonly CancellationTokenSource? m_cancellation;
    private readonly Task<T>? m_task;
    private readonly JobPool? m_jobs;
    private readonly JobClass m_class;

    /// <summary>Gets whether the build and its cancellation callbacks have returned, so <see cref="Wait"/> does not
    /// block. The empty handle is complete.</summary>
    public bool IsCompleted => (m_task is null or { IsCompleted: true });
    /// <summary>Gets whether this is the empty handle, which no pending build was detached into.</summary>
    public bool IsEmpty => (m_task is null);

    internal CanceledBuild(Task<T> task, CancellationTokenSource cancellation, JobPool jobs, JobClass jobClass) {
        m_cancellation = cancellation;
        m_task = task;
        m_jobs = jobs;
        m_class = jobClass;
    }

    /// <summary>Hands a completed result to <paramref name="discard"/> in a unit of the build's pool at its class
    /// (<see cref="JobPool.RunAfter"/>) once the canceled build and its cancellation callbacks return, without waiting for
    /// them: the one way a canceled build is let go of before it finishes (<see cref="BackgroundBuild{T}.Cancel"/>,
    /// <see cref="RetiredBuilds"/>). A discard the pool's settlement cancels runs on the settling thread, so it always
    /// runs. Call it, or <see cref="Wait"/>, exactly once.</summary>
    /// <param name="discard">Releases a result that completed, or <see langword="null"/> when the result owns
    /// nothing.</param>
    /// <returns>A task that completes once the discard has run, faulted with what it threw; the empty handle's has
    /// already completed.</returns>
    public Task DiscardAsync(Action<T>? discard = null) {
        if (m_task is not { } task) {
            return Task.CompletedTask;
        }

        var cancellation = m_cancellation!;

        return m_jobs!.RunAfter(
            jobClass: m_class,
            task: task,
            work: () => BackgroundBuild<T>.Finish(
                cancellation: cancellation,
                discard: discard,
                task: task
            )
        );
    }
    /// <summary>Blocks until the canceled build and its cancellation callbacks return, then hands a completed result to
    /// <paramref name="discard"/> on this thread.</summary>
    /// <param name="discard">Releases a result that completed, or <see langword="null"/> when the result owns
    /// nothing.</param>
    public void Wait(Action<T>? discard = null) {
        if (m_task is not { } task) {
            return;
        }

        // The task's own wait handle, not Task.Wait, so the waiting thread never runs the continuation inline. A canceled
        // build cannot be abandoned: the wait settles through the door, named each budget it outlasts.
        HostWaits.Settle(handle: ((IAsyncResult)task).AsyncWaitHandle, reason: in CanceledWait, source: "Puck.Hosting");
        BackgroundBuild<T>.Finish(
            cancellation: m_cancellation!,
            discard: discard,
            task: task
        );
    }
}
