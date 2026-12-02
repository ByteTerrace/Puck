namespace Puck.Abstractions.Jobs;

/// <summary>
/// Runs a fork's partitions across the runtime's thread pool, for background work (a bake's stage) that must not take
/// <c>Puck.Hosting.Jobs.JobPool</c>'s workers from the frame or a tick. It keeps <c>JobPool.Fork</c>'s
/// contract: the calling thread takes partitions itself until none is left and then waits only for the partitions other
/// threads hold, so a pool busy with work queued before the fork never holds the caller behind it (a helper that starts
/// after every partition is taken takes none and returns), and every partition runs before the lowest-numbered failing
/// partition's exception is rethrown. Partition indices come from one counter, so which thread runs a partition varies
/// and what a partition holds does not.
/// </summary>
public static class PoolFork {
    /// <summary>Gets whether the runtime's thread pool holds work queued and not yet started: a fork opened now would
    /// most likely run on its caller alone, so work that only pays when other threads help is better run serially.</summary>
    public static bool Saturated => (ThreadPool.PendingWorkItemCount > 0);
    /// <summary>Gets a test of whether the runtime's thread pool holds no work queued (<see cref="Saturated"/>'s
    /// negation), the default a forking caller asks before letting other threads help, where no pool of its own says
    /// better whether processors stand idle.</summary>
    public static Func<bool> Idle { get; } = static () => !Saturated;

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
    /// <paramref name="idle"/> answers that no processor stands idle, else one fewer than the processors.</summary>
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
    /// runs partitions too, and waits on an event, never spinning, for those other threads hold.</summary>
    /// <param name="body">The partitions' work.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="helpers">The most thread-pool threads asked to help, or a negative count for one fewer than the
    /// processors; zero runs every partition on the calling thread, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <remarks>A partition that throws does not stop the others: every partition runs, and then the exception of the
    /// lowest-numbered partition that threw is rethrown here, on the calling thread.</remarks>
    public static void Run(IJobPartitions body, int partitions, int helpers = -1) {
        ArgumentNullException.ThrowIfNull(argument: body);
        if (partitions <= 0) { return; }

        var asked = Math.Min(val1: (partitions - 1), val2: ((helpers < 0) ? (Environment.ProcessorCount - 1) : helpers));
        var fork = new Fork(body: body, count: partitions);

        for (var helper = 0; (helper < asked); helper++) {
            _ = ThreadPool.UnsafeQueueUserWorkItem(callBack: fork, preferLocal: false);
        }
        fork.Take();
        fork.Join();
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
            if (Volatile.Read(location: ref m_done) < count) { m_finished.Wait(); }
            m_failure.Rethrow();
        }
    }
}
