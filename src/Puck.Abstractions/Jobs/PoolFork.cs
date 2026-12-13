using Puck.Abstractions.Waiting;

namespace Puck.Abstractions.Jobs;

/// <summary>
/// Runs a fork's partitions for code below the host that cannot name <c>Puck.Hosting.Jobs.JobPool</c>: on the engine's
/// job pool (<see cref="IForkPool"/>) when the calling thread is one of its workers, at the class of the work it runs (a
/// bake's stage runs as a background job there, so its contour's forks run at the bake's class and the frame's and the
/// tick's forks still come first), and across the runtime's thread pool for a caller no pool runs (a tool's thread, a
/// law's). Either way it keeps <c>JobPool.Fork</c>'s contract: the calling thread takes partitions itself until none is
/// left and then waits only for the partitions other threads hold, so a pool busy with work queued before the fork never
/// holds the caller behind it (a helper that starts after every partition is taken takes none and returns), and every
/// partition runs before the lowest-numbered failing partition's exception is rethrown. Partition indices come from one
/// counter, so which thread runs a partition varies and what a partition holds does not. A caller that names its pool
/// and the class of its work itself (a frame thread's own lighting work, which no pool runs) forks through the overloads
/// that take them (<see cref="Run(IForkPool, JobClass, IJobPartitions, int)"/>, <see cref="ForkTarget"/>).
/// </summary>
public static class PoolFork {
    // The runs an explicit fork's items are cut into for each thread of its pool and its caller (For): about four each,
    // so a thread that finishes early takes another.
    private const int RunsPerThread = 4;
    // The pool the calling thread works for, named once by each of its workers as it starts (WorkFor).
    [ThreadStatic] private static IForkPool? Worker;

    /// <summary>Gets the pool whose worker the calling thread is, which every fork opened on it runs on, or
    /// <see langword="null"/> on a thread no pool runs (a frame or tick thread, which forks its own work through the pool
    /// it holds; a tool's thread).</summary>
    public static IForkPool? Pool => Worker;
    /// <summary>Gets whether a fork opened now would most likely run on its caller alone, so work that only pays when
    /// other threads help is better run serially: on a pool's worker, no worker of that pool stands idle
    /// (<see cref="IForkPool.HelpersIdle"/>); elsewhere the runtime's thread pool holds work queued and not yet
    /// started.</summary>
    public static bool Saturated => ((Worker is { } pool) ? !pool.HelpersIdle : (ThreadPool.PendingWorkItemCount > 0));
    /// <summary>Gets a test of whether other threads would take a fork's partitions now (<see cref="Saturated"/>'s
    /// negation), the default a forking caller asks before letting other threads help.</summary>
    public static Func<bool> Idle { get; } = static () => !Saturated;

    /// <summary>Names the pool the calling thread works for, for the thread's life: each worker of the engine's job pool
    /// calls it as it starts, so a fork opened inside the work it runs runs on that pool.</summary>
    /// <param name="pool">The pool.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pool"/> is <see langword="null"/>.</exception>
    public static void WorkFor(IForkPool pool) {
        ArgumentNullException.ThrowIfNull(argument: pool);
        Worker = pool;
    }

    /// <summary>Returns how a list of independent items is cut into contiguous runs: about four a processor, so a thread
    /// that finishes early takes another, and none shorter than <paramref name="least"/>, so a short list is one run.</summary>
    /// <param name="count">The item count; zero or less needs no partition.</param>
    /// <param name="least">The fewest items a run holds; at least one is used.</param>
    /// <returns>The partition count, and the items each holds, the last holding the rest.</returns>
    public static (int Partitions, int Run) Runs(int count, int least) {
        var share = (4L * Environment.ProcessorCount);
        var run = (int)Math.Max(val1: Math.Max(val1: 1L, val2: least), val2: ((count + share - 1L) / share));

        return (((count <= 0) ? 0 : (int)((count + (run - 1L)) / run)), run);
    }
    /// <summary>Returns the helpers a fork of <paramref name="partitions"/> asks for: none where it holds one partition or
    /// <paramref name="idle"/> answers that no processor stands idle, else every thread that can help.</summary>
    /// <param name="partitions">The fork's partition count.</param>
    /// <param name="idle">Whether other threads would help now, or <see langword="null"/> for <see cref="Idle"/>; asked
    /// once, and only for more than one partition.</param>
    /// <returns>The helpers argument of <see cref="Run(IJobPartitions, int, int)"/>.</returns>
    public static int Helpers(int partitions, Func<bool>? idle) => (((partitions > 1) && (idle ?? Idle)()) ? -1 : 0);
    /// <summary>Runs <paramref name="body"/> over the items from zero below <paramref name="count"/>, one contiguous run a
    /// partition (<see cref="Runs"/>), with helpers only while <paramref name="idle"/> allows (<see cref="Helpers"/>).</summary>
    /// <param name="count">The item count.</param>
    /// <param name="least">The fewest items a run holds.</param>
    /// <param name="idle">Whether other threads would help now, or <see langword="null"/> for <see cref="Idle"/>.</param>
    /// <param name="body">The work of one run, given its partition, its first item and one past its last.</param>
    /// <returns>The partition count, from which a caller joins what each partition kept, in partition order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public static int RunRanges(int count, int least, Func<bool>? idle, Action<int, int, int> body) {
        ArgumentNullException.ThrowIfNull(argument: body);

        var (partitions, run) = Runs(count: count, least: least);

        Run(helpers: Helpers(idle: idle, partitions: partitions), partitions: partitions, body: partition => {
            var start = (partition * run);

            body(partition, start, (int)Math.Min(val1: count, val2: ((long)start + run)));
        });

        return partitions;
    }

    /// <summary>Runs every partition of <paramref name="body"/> and returns once all have finished; the calling thread
    /// runs partitions too, and waits on an event, never spinning, for those other threads hold. On a pool's worker the
    /// fork is the pool's (<see cref="IForkPool.Fork(int, IJobPartitions)"/>), whose workers help as its cap allows.</summary>
    /// <param name="body">The partitions' work.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="helpers">The most threads asked to help, or a negative count for every one that can (on the runtime's
    /// pool one fewer than the processors at most, however many are asked; a job pool's workers as its cap allows,
    /// however many are asked); zero runs every partition on the calling thread, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <remarks>A partition that throws does not stop the others: every partition runs, and then the exception of the
    /// lowest-numbered partition that threw is rethrown here, on the calling thread.</remarks>
    public static void Run(IJobPartitions body, int partitions, int helpers = -1) {
        ArgumentNullException.ThrowIfNull(argument: body);
        if (partitions <= 0) { return; }
        if ((helpers == 0) || (partitions == 1)) {
            RunInline(body: body, partitions: partitions);
            return;
        }
        if (Worker is { } pool) {
            pool.Fork(body: body, partitions: partitions);
            return;
        }

        // The runtime's pool keeps about a thread a processor busy, so a helper past the other processors would only wait.
        var asked = Math.Min(val1: (partitions - 1), val2: Math.Min(val1: (Environment.ProcessorCount - 1), val2: ((helpers < 0) ? int.MaxValue : helpers)));
        var fork = new Fork(body: body, count: partitions);

        for (var helper = 0; (helper < asked); helper++) {
            _ = ThreadPool.UnsafeQueueUserWorkItem(callBack: fork, preferLocal: false);
        }
        fork.Take();
        fork.Join();
    }

    /// <summary>Runs every partition of <paramref name="body"/> on <paramref name="pool"/> at <paramref name="jobClass"/>
    /// (<see cref="IForkPool.Fork(JobClass, int, IJobPartitions)"/>): the fork of a caller that names its pool and the
    /// class of its work itself (<see cref="ForkTarget"/>), such as a frame thread's own lighting work, which no pool runs.
    /// With no pool every partition runs on the calling thread, in order. Either way every partition runs before the
    /// lowest-numbered failing partition's exception is rethrown.</summary>
    /// <param name="pool">The pool, or <see langword="null"/> to run every partition on the calling thread.</param>
    /// <param name="jobClass">The class the partitions run at; a fork opened inside work the pool runs runs at that
    /// work's class.</param>
    /// <param name="body">The partitions' work.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public static void Run(IForkPool? pool, JobClass jobClass, IJobPartitions body, int partitions) {
        ArgumentNullException.ThrowIfNull(argument: body);
        if (partitions <= 0) { return; }
        if (pool is null) {
            RunInline(body: body, partitions: partitions);
            return;
        }
        pool.Fork(body: body, jobClass: jobClass, partitions: partitions);
    }
    /// <summary>Runs <paramref name="body"/> for every item from zero below <paramref name="count"/> on
    /// <paramref name="pool"/> at <paramref name="jobClass"/>, as <see cref="Run(IForkPool, JobClass, IJobPartitions, int)"/>
    /// runs a fork: the items cut into contiguous runs of at least <paramref name="least"/>, about four for each thread
    /// the pool has and the caller. A body that writes only its own items' results makes the same results however the
    /// runs are cut and run.</summary>
    /// <param name="pool">The pool, or <see langword="null"/> to run every item on the calling thread.</param>
    /// <param name="jobClass">The class the runs run at.</param>
    /// <param name="count">The item count; zero or less runs nothing.</param>
    /// <param name="least">The fewest items a run holds; at least one is used.</param>
    /// <param name="body">The work of one item, given its index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public static void For(IForkPool? pool, JobClass jobClass, int count, int least, Action<int> body) {
        ArgumentNullException.ThrowIfNull(argument: body);
        if (count <= 0) { return; }

        var threads = (1L + (pool?.WorkerThreads ?? 0));
        var run = (int)Math.Max(val1: Math.Max(val1: 1L, val2: least), val2: ((count + ((threads * RunsPerThread) - 1L)) / (threads * RunsPerThread)));
        var partitions = (int)((count + (run - 1L)) / run);

        Run(body: new DelegatedPartitions(body: partition => {
            var start = (partition * run);
            var end = (int)Math.Min(val1: count, val2: ((long)start + run));

            for (var item = start; (item < end); item++) { body(obj: item); }
        }), jobClass: jobClass, partitions: partitions, pool: pool);
    }

    /// <summary>Runs <paramref name="body"/> for every partition index, as <see cref="Run(IJobPartitions, int, int)"/>
    /// runs a body's partitions.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The work of one partition, given its index.</param>
    /// <param name="helpers">The most thread-pool threads asked to help, or a negative count for one fewer than the
    /// processors.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public static void Run(int partitions, Action<int> body, int helpers = -1) {
        ArgumentNullException.ThrowIfNull(argument: body);
        Run(body: new DelegatedPartitions(body: body), helpers: helpers, partitions: partitions);
    }

    // Runs every partition on the calling thread, in order, with the fork's error policy.
    private static void RunInline(IJobPartitions body, int partitions) {
        var failure = default(PartitionFailure);

        for (var partition = 0; (partition < partitions); partition++) {
            try {
                body.Run(partition: partition);
            } catch (Exception exception) {
                failure.Record(error: exception, partition: partition);
            }
        }
        failure.Rethrow();
    }

    // One fork's partitions: the next unclaimed one, how many have finished, the event the last to finish sets, and the
    // lowest-numbered failure. A helper holds the fork past its join only to find no partition left.
    private sealed class Fork(IJobPartitions body, int count) : IThreadPoolWorkItem {
        private readonly ManualResetEventSlim m_finished = new(initialState: false, spinCount: 0);
        private readonly Lock m_failureGate = new();
        private int m_next;
        private int m_done;
        private PartitionFailure m_failure;

        public void Execute() => Take();

        // Runs partitions until none is left unclaimed.
        public void Take() {
            for (var partition = (Interlocked.Increment(location: ref m_next) - 1); (partition < count); partition = (Interlocked.Increment(location: ref m_next) - 1)) {
                try {
                    body.Run(partition: partition);
                } catch (Exception exception) {
                    lock (m_failureGate) { m_failure.Record(error: exception, partition: partition); }
                }
                if (Interlocked.Increment(location: ref m_done) == count) { m_finished.Set(); }
            }
        }
        // Waits for the partitions other threads hold, then rethrows the lowest-numbered failure. Only the caller joins,
        // once its own Take found nothing left, so every partition it waits for is running. The event is never disposed:
        // the thread that finished the last partition may still be inside its Set, and an event never asked for its wait
        // handle holds no kernel object.
        public void Join() {
            // The caller's own partitions, which nothing can abandon once a thread runs them: they settle through the door.
            if (Volatile.Read(location: ref m_done) < count) { HostWaits.Settle(reason: in JoinReason, signal: m_finished, source: "Puck.Abstractions"); }
            m_failure.Rethrow();
        }

        private static readonly WaitReason JoinReason = new(Subsystem: "jobs", WaitsFor: "a fork's partitions other threads hold");
    }
}
