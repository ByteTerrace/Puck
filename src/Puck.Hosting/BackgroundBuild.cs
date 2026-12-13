using Puck.Abstractions.Waiting;

namespace Puck.Hosting;

/// <summary>
/// One candidate built on the shared thread pool and taken back on the thread that owns it — the way a render node
/// compiles a shader pipeline or creates GPU pipelines without stalling the pump that drains the console, steps the
/// simulation, and produces frames. The owner starts a build, polls <see cref="TryTake"/> once per produced frame, and
/// installs the result at that frame boundary; until then it keeps presenting what it already has.
/// <para>
/// A build runs on the thread pool, never on a thread of its own. A build that waits for other work (a turn, another
/// build, a residency's tables) is asynchronous and awaits it, so a waiting build holds no thread; only a build doing
/// work occupies one. The build delegate receives a token that <see cref="Cancel"/> and <see cref="CancelAndWait"/>
/// signal; it checks the token between units of work (one pipeline, one compiler invocation), so a canceled build stops
/// at the next boundary rather than mid-call. A cancel runs the token's callbacks on the thread pool, so a build's
/// continuation never runs on the owner's thread.
/// </para>
/// <para>
/// Every member runs on the owner's thread. A result is handed to exactly one party: the owner through
/// <see cref="TryTake"/>, or the discard action given to a cancel, so a superseded result holding native objects is
/// released instead of leaked. Polling an idle or still-running build allocates nothing.
/// </para>
/// </summary>
/// <typeparam name="T">The built candidate.</typeparam>
public sealed class BackgroundBuild<T> where T : class {
    private CancellationTokenSource? m_cancellation;
    private Task<T>? m_task;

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

    // Cancellation callbacks can outlive the build and fault independently. Keep the source and the build's
    // dependencies alive until both finish, and observe callback failures like other detached failures.
    private static async Task<T> CompleteCancellationAsync(Task<T> task, CancellationTokenSource cancellation) {
        await cancellation.CancelAsync().ConfigureAwait(options: ConfigureAwaitOptions.SuppressThrowing);

        return await task.ConfigureAwait(continueOnCapturedContext: false);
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
    /// completes anyway, <paramref name="discard"/> receives the result on a pool thread after the cancellation callbacks
    /// finish. Use this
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
    /// <summary>Cancels the pending build and retires it into <paramref name="retired"/>, which discards it on a pool
    /// thread as it finishes, or, with no table, blocks until it returns as <see cref="CancelAndWait"/> does. An owner whose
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

        m_task = null;
        m_cancellation = null;
        return new CanceledBuild<T>(
            cancellation: cancellation,
            task: CompleteCancellationAsync(cancellation: cancellation, task: task)
        );
    }
    /// <summary>Starts a build that only works on the thread pool, such as a compilation or a bake.</summary>
    /// <param name="build">Builds the candidate. It runs on a pool thread, receives the token a cancel signals, and may
    /// throw; its exception is what <see cref="TryTake"/> reports.</param>
    /// <exception cref="ArgumentNullException"><paramref name="build"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A build is already pending; take or cancel it first.</exception>
    public void Start(Func<CancellationToken, T> build) {
        ArgumentNullException.ThrowIfNull(argument: build);

        Begin(task: token => Task.Run(
            cancellationToken: CancellationToken.None,
            function: () => build(arg: token)
        ));
    }
    /// <summary>Starts a build that waits for other work on the thread pool: it awaits each wait, so it holds a pool
    /// thread only while it works.</summary>
    /// <param name="build">Builds the candidate. Its synchronous start runs on a pool thread, never the owner's; it
    /// receives the token a cancel signals, and may throw or be canceled; its exception is what <see cref="TryTake"/>
    /// reports.</param>
    /// <exception cref="ArgumentNullException"><paramref name="build"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A build is already pending; take or cancel it first.</exception>
    public void Start(Func<CancellationToken, Task<T>> build) {
        ArgumentNullException.ThrowIfNull(argument: build);

        Begin(task: token => Task.Run(
            cancellationToken: CancellationToken.None,
            function: () => build(arg: token)
        ));
    }
    /// <summary>Blocks until the pending build finishes, successfully or not, without taking it: <see cref="TryTake"/>
    /// takes its result or its failure afterwards. For an owner with nothing to do until the build finishes.</summary>
    /// <param name="cancellationToken">The token that ends the wait; the build keeps running.</param>
    /// <returns><see langword="true"/> when a build was pending; <see langword="false"/> when none was.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public bool WaitFinished(CancellationToken cancellationToken) =>
        WaitOut(
            cancellationToken: cancellationToken,
            completion: m_task
        );

    private void Begin(Func<CancellationToken, Task<T>> task) {
        if (m_task is not null) {
            throw new InvalidOperationException(message: "A build is already pending; take or cancel it before starting another.");
        }

        var cancellation = new CancellationTokenSource();

        m_cancellation = cancellation;
        m_task = task(arg: cancellation.Token);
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

    /// <summary>Gets whether the build and its cancellation callbacks have returned, so <see cref="Wait"/> does not
    /// block. The empty handle is complete.</summary>
    public bool IsCompleted => (m_task is null or { IsCompleted: true });
    /// <summary>Gets whether this is the empty handle, which no pending build was detached into.</summary>
    public bool IsEmpty => (m_task is null);

    internal CanceledBuild(Task<T> task, CancellationTokenSource cancellation) {
        m_cancellation = cancellation;
        m_task = task;
    }

    /// <summary>Hands a completed result to <paramref name="discard"/> on a pool thread once the canceled build and its
    /// cancellation callbacks return, without waiting for them: the one way a canceled build is let go of before it
    /// finishes (<see cref="BackgroundBuild{T}.Cancel"/>, <see cref="RetiredBuilds"/>). Call it, or <see cref="Wait"/>,
    /// exactly once.</summary>
    /// <param name="discard">Releases a result that completed, or <see langword="null"/> when the result owns
    /// nothing.</param>
    /// <returns>A task that completes once the discard has run, faulted with what it threw; the empty handle's has
    /// already completed.</returns>
    public Task DiscardAsync(Action<T>? discard = null) {
        if (m_task is not { } task) {
            return Task.CompletedTask;
        }

        return task.ContinueWith(
            cancellationToken: CancellationToken.None,
            continuationAction: static (completed, state) => {
                var (cancellation, discard) = ((ValueTuple<CancellationTokenSource, Action<T>?>)state!);

                BackgroundBuild<T>.Finish(
                    cancellation: cancellation,
                    discard: discard,
                    task: completed
                );
            },
            continuationOptions: TaskContinuationOptions.None,
            scheduler: TaskScheduler.Default,
            state: (m_cancellation!, discard)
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
