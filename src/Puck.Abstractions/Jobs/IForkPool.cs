namespace Puck.Abstractions.Jobs;

/// <summary>
/// The engine's job pool as a fork reaches it from below the host (<c>Puck.Hosting.Jobs.JobPool</c> implements it): the
/// one pool a thread works for, which its workers name to <see cref="PoolFork"/> as they start
/// (<see cref="PoolFork.WorkFor"/>), so a fork opened inside a partition or a background unit runs on the pool that runs
/// that work, at that work's class, and nested work never takes a thread of its own.
/// </summary>
public interface IForkPool {
    /// <summary>Gets whether a worker of the pool stands idle that would take a partition of a fork the calling thread
    /// opened now: one waits for work with no wake on its way, and a background caller's class has room under the pool's
    /// cap. A moment's reading, a hint for work that pays only when other threads help.</summary>
    bool HelpersIdle { get; }
    /// <summary>Gets the worker threads the pool runs, the calling thread of a fork not counted.</summary>
    int WorkerThreads { get; }

    /// <summary>Runs every partition of <paramref name="body"/> and returns once all have finished: the calling thread
    /// takes partitions too, and the pool's workers help at the class of the work the calling thread runs (a background
    /// fork where it runs none). A partition that throws does not stop the others; the lowest-numbered failing partition's
    /// exception is rethrown here once all have run.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    void Fork(int partitions, IJobPartitions body);
    /// <summary>Runs every partition of <paramref name="body"/> at <paramref name="jobClass"/> and returns once all have
    /// finished, as <see cref="Fork(int, IJobPartitions)"/> does: the fork of a thread that names the class of its work
    /// itself, a frame thread's (<see cref="JobClass.Frame"/>) or a tick thread's (<see cref="JobClass.Tick"/>), which no
    /// pool runs. A fork opened inside work the pool runs runs at that work's class whatever is named here.</summary>
    /// <param name="jobClass">The class the fork's partitions run at.</param>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    void Fork(JobClass jobClass, int partitions, IJobPartitions body);
}
