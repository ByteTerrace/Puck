using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// Where a piece of the renderer's CPU work forks its independent items: a <see cref="JobPool"/> fork at the class of the
/// work that asks (<see cref="JobClass.Lighting"/> for the irradiance volume's background work, <see cref="JobClass.Frame"/>
/// for a lighting-converged frame's own), or, with no pool, every partition in order on the calling thread. A fork
/// opened inside background work runs at that work's class whatever is named here (<see cref="JobPool.Fork(JobClass, int, IJobPartitions)"/>).
/// Each partition holds a fixed contiguous run of items (<see cref="PartitionRuns"/>), so which items a partition holds
/// never depends on the worker count, and a body that writes only its own items' results makes the same results however
/// the partitions are run.
/// </summary>
/// <param name="Pool">The pool, or <see langword="null"/> to run every partition on the calling thread.</param>
/// <param name="Class">The class the fork runs at.</param>
internal readonly record struct SdfFork(JobPool? Pool, JobClass Class) {
    // The runs a fork of items is cut into, for each worker a pool has and the calling thread: about four each, so a thread
    // that finishes early takes another.
    private const int RunsPerThread = 4;

    /// <summary>Gets a fork that runs every partition on the calling thread.</summary>
    public static SdfFork Inline => default;

    /// <summary>Runs every partition of <paramref name="body"/> and returns once all have run, rethrowing the
    /// lowest-numbered partition's exception.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    public void Run(int partitions, IJobPartitions body) {
        if (partitions <= 0) { return; }
        if (Pool is { } pool) {
            pool.Fork(body: body, jobClass: Class, partitions: partitions);
            return;
        }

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
    /// <summary>Runs <paramref name="body"/> for every partition index, as <see cref="Run(int, IJobPartitions)"/>
    /// does.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The work of one partition, given its index.</param>
    public void Run(int partitions, Action<int> body) {
        if (partitions <= 0) { return; }
        Run(body: new DelegatedPartitions(body: body), partitions: partitions);
    }
    /// <summary>Runs <paramref name="body"/> for every item from zero below <paramref name="count"/>, the items cut into
    /// contiguous runs of at least <paramref name="least"/>, about four for each thread the pool has.</summary>
    /// <param name="count">The item count; zero or less runs nothing.</param>
    /// <param name="least">The fewest items a run holds; at least one is used.</param>
    /// <param name="body">The work of one item, given its index.</param>
    public void For(int count, int least, Action<int> body) {
        if (count <= 0) { return; }

        var threads = ((Pool is { } pool) ? (pool.WorkerThreads + 1) : 1);
        var run = Math.Max(val1: Math.Max(val1: 1, val2: least), val2: Puck.Maths.BinaryIntegerFunctions.CeilingDivide(value: count, divisor: (threads * RunsPerThread)));

        Run(partitions: PartitionRuns.Count(count: count, run: run), body: partition => {
            var (start, end) = PartitionRuns.Of(count: count, partition: partition, run: run);

            for (var item = start; (item < end); item++) { body(obj: item); }
        });
    }
}
