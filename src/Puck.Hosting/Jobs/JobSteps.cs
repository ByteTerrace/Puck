using System.Runtime.CompilerServices;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>
/// The steps of asynchronous work the job pool runs: a build that awaits other builds, compiles, leases and tables
/// (<see cref="BackgroundBuild{T}.Start(Func{CancellationToken, Task{T}})"/>, <see cref="JobPool.Run{T}(JobClass, Func{CancellationToken, Task{T}}, CancellationToken)"/>).
/// Each step between its awaits is a one-unit job of its pool's shared owner at the work's class
/// (<see cref="JobPool.SharedOwner"/>), so no step of it runs where what it awaited completed: the runtime's thread pool,
/// an I/O completion, or a waiter's thread. An asynchronous job's start and each step names, on its own thread, the pool
/// and class its awaits resume on; an await written <c>await work.OnJobs()</c> in place of
/// <c>ConfigureAwait(false)</c> resumes there, as a step queued once what it awaits completes (only that queuing runs
/// where the completion lands), and one awaited where no step runs (a tool's, a law's) resumes as
/// <c>ConfigureAwait(false)</c> would.
/// <para>A step the pool cancels before it runs (its settlement at shutdown) runs at once on the thread that settles
/// it, as a disposal sweep the settlement cancels does: an awaiting build must go on to its end (its cancellation, its
/// failure or its result) for whoever waits it out.</para>
/// </summary>
public static class JobSteps {
    // The pool and class the calling thread's step resumes its awaits on: set while an asynchronous job's start or a step
    // runs (Enter), null elsewhere.
    [ThreadStatic] private static JobPool? StepPool;
    [ThreadStatic] private static JobClass StepClass;

    /// <summary>Awaits a task and resumes the awaiting step as a step of the pool and class the calling thread's
    /// asynchronous job runs on; where none runs, as <c>ConfigureAwait(false)</c> would.</summary>
    /// <param name="task">The task awaited.</param>
    /// <returns>The awaitable.</returns>
    public static JobStepAwaitable OnJobs(this Task task) => new(pool: StepPool, jobClass: StepClass, suppressThrowing: false, task: task);
    /// <summary>Awaits a task, never throwing what it ended with, and resumes the awaiting step as
    /// <see cref="OnJobs(Task)"/> does: the await of a caller that reads the task's outcome itself, as
    /// <see cref="ConfigureAwaitOptions.SuppressThrowing"/> awaits.</summary>
    /// <param name="task">The task awaited.</param>
    /// <returns>The awaitable.</returns>
    public static JobStepAwaitable OnJobsSuppressingThrow(this Task task) => new(pool: StepPool, jobClass: StepClass, suppressThrowing: true, task: task);
    /// <summary>Awaits a task and resumes the awaiting step as <see cref="OnJobs(Task)"/> does.</summary>
    /// <typeparam name="T">The task's result.</typeparam>
    /// <param name="task">The task awaited.</param>
    /// <returns>The awaitable.</returns>
    public static JobStepAwaitable<T> OnJobs<T>(this Task<T> task) => new(pool: StepPool, jobClass: StepClass, task: task);
    /// <summary>Awaits a value task and resumes the awaiting step as <see cref="OnJobs(Task)"/> does.</summary>
    /// <typeparam name="T">The task's result.</typeparam>
    /// <param name="task">The task awaited.</param>
    /// <returns>The awaitable.</returns>
    public static JobStepAwaitable<T> OnJobs<T>(this ValueTask<T> task) => task.AsTask().OnJobs();

    // Names the pool and class the calling thread's awaits resume on until the scope ends, restoring what stood before.
    internal static Scope Enter(JobPool pool, JobClass jobClass) {
        var scope = new Scope(pool: StepPool, jobClass: StepClass);

        StepPool = pool;
        StepClass = jobClass;
        return scope;
    }

    // Queues the continuation of an await as a step of the pool at the class once the awaited task completes; with no
    // pool, runs it as an await without a captured context would.
    internal static void ResumeOn(Task task, JobPool? pool, JobClass jobClass, Action continuation) {
        var awaiter = task.ConfigureAwait(continueOnCapturedContext: false).GetAwaiter();

        if (pool is null) {
            awaiter.UnsafeOnCompleted(continuation: continuation);
            return;
        }
        awaiter.UnsafeOnCompleted(continuation: new StepJob(jobClass: jobClass, pool: pool, step: continuation, completion: null).Post);
    }

    // What an Enter replaced, restored as the scope ends.
    internal readonly ref struct Scope(JobPool? pool, JobClass jobClass) {
        public void Dispose() {
            StepPool = pool;
            StepClass = jobClass;
        }
    }
}

/// <summary>An await that resumes on the job pool (<see cref="JobSteps.OnJobs(Task)"/>).</summary>
public readonly struct JobStepAwaitable {
    private readonly Task m_task;
    private readonly JobPool? m_pool;
    private readonly JobClass m_class;
    private readonly bool m_suppressThrowing;

    internal JobStepAwaitable(Task task, JobPool? pool, JobClass jobClass, bool suppressThrowing) {
        ArgumentNullException.ThrowIfNull(argument: task);

        m_task = task;
        m_pool = pool;
        m_class = jobClass;
        m_suppressThrowing = suppressThrowing;
    }

    /// <summary>Gets the awaiter.</summary>
    /// <returns>The awaiter.</returns>
    public Awaiter GetAwaiter() => new(awaitable: this);

    /// <summary>The awaiter of a <see cref="JobStepAwaitable"/>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion {
        private readonly JobStepAwaitable m_awaitable;

        internal Awaiter(JobStepAwaitable awaitable) => m_awaitable = awaitable;

        /// <summary>Gets whether the awaited task has completed, so the step goes on at once.</summary>
        public bool IsCompleted => m_awaitable.m_task.IsCompleted;

        /// <summary>Ends the await: rethrows what the task ended with, unless the await suppresses it.</summary>
        public void GetResult() {
            var task = m_awaitable.m_task;

            // An await ends only once its task has: at once when it was complete, or from its continuation.
            if (!task.IsCompleted) {
                throw new InvalidOperationException(message: "A job step's await ended before its task completed.");
            }
            if (!m_awaitable.m_suppressThrowing) {
                task.GetAwaiter().GetResult();
            }
        }
        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation: continuation);
        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) => JobSteps.ResumeOn(continuation: continuation, jobClass: m_awaitable.m_class, pool: m_awaitable.m_pool, task: m_awaitable.m_task);
    }
}

/// <summary>An await of a result that resumes on the job pool (<see cref="JobSteps.OnJobs{T}(Task{T})"/>).</summary>
/// <typeparam name="T">The awaited result.</typeparam>
public readonly struct JobStepAwaitable<T> {
    private readonly Task<T> m_task;
    private readonly JobPool? m_pool;
    private readonly JobClass m_class;

    internal JobStepAwaitable(Task<T> task, JobPool? pool, JobClass jobClass) {
        ArgumentNullException.ThrowIfNull(argument: task);

        m_task = task;
        m_pool = pool;
        m_class = jobClass;
    }

    /// <summary>Gets the awaiter.</summary>
    /// <returns>The awaiter.</returns>
    public Awaiter GetAwaiter() => new(awaitable: this);

    /// <summary>The awaiter of a <see cref="JobStepAwaitable{T}"/>.</summary>
    public readonly struct Awaiter : ICriticalNotifyCompletion {
        private readonly JobStepAwaitable<T> m_awaitable;

        internal Awaiter(JobStepAwaitable<T> awaitable) => m_awaitable = awaitable;

        /// <summary>Gets whether the awaited task has completed, so the step goes on at once.</summary>
        public bool IsCompleted => m_awaitable.m_task.IsCompleted;

        /// <summary>Ends the await: the task's result, or what it ended with, rethrown.</summary>
        /// <returns>The result.</returns>
        public T GetResult() {
            var task = m_awaitable.m_task;

            // An await ends only once its task has: at once when it was complete, or from its continuation.
            if (!task.IsCompleted) {
                throw new InvalidOperationException(message: "A job step's await ended before its task completed.");
            }

            return task.GetAwaiter().GetResult();
        }
        /// <inheritdoc/>
        public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation: continuation);
        /// <inheritdoc/>
        public void UnsafeOnCompleted(Action continuation) => JobSteps.ResumeOn(continuation: continuation, jobClass: m_awaitable.m_class, pool: m_awaitable.m_pool, task: m_awaitable.m_task);
    }
}

// One step of asynchronous work on the pool (JobSteps): one unit of the class's shared owner that runs the step with the
// pool and class named for the awaits it reaches, or, cancelled before any unit ran it (the pool settling), the same on
// the thread that settles it. A completion, where given, completes as the step returns, faulted with what it threw.
internal sealed class StepJob(JobPool pool, JobClass jobClass, Action step, TaskCompletionSource? completion) : BackgroundJob {
    private int m_ran;

    public Task? Completion => completion?.Task;

    // Submits the step: what an awaited task's completion calls, wherever it completes.
    public void Post() => pool.Submit(channel: null, job: this, owner: pool.SharedOwner(jobClass: jobClass));

    protected internal override JobStep RunUnit(JobUnit unit) {
        Run();
        return JobStep.Done;
    }
    // A step settled unrun runs here, on the settling thread; one a unit ran is left as it is.
    protected internal override void OnSettled() => Run();

    private void Run() {
        if (Interlocked.Exchange(location1: ref m_ran, value: 1) != 0) { return; }
        using (JobSteps.Enter(jobClass: jobClass, pool: pool)) {
            try {
                step();
            } catch (Exception exception) when (completion is not null) {
                _ = completion.TrySetException(exception: exception);
                return;
            } catch (Exception exception) {
                // An await's continuation keeps its failure in its own task; any other step reports what escaped it.
                EngineDiagnostics.For(source: "Puck.Hosting")?.WriteLine(value: $"[jobs: a step of '{jobClass}' work threw: {exception.GetType().Name}: {exception.Message}]");
                return;
            }
        }
        _ = completion?.TrySetResult();
    }
}
