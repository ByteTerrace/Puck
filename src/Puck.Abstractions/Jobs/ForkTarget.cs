namespace Puck.Abstractions.Jobs;

/// <summary>
/// Where a piece of work forks its independent items when it names its pool and class itself rather than taking the pool
/// of the worker it runs on (<see cref="PoolFork"/>): the engine's job pool at the class of the work that asks
/// (<see cref="JobClass.Lighting"/> for the irradiance volume's background work, <see cref="JobClass.Frame"/> for a
/// lighting-converged frame's own on the frame thread), or, with no pool, every partition in order on the calling thread.
/// A fork opened inside work the pool runs runs at that work's class whatever is named here. Each partition holds a fixed
/// contiguous run of items, so a body that writes only its own items' results makes the same results however the
/// partitions are run.
/// </summary>
/// <param name="Pool">The pool, or <see langword="null"/> to run every partition on the calling thread.</param>
/// <param name="Class">The class the fork runs at.</param>
public readonly record struct ForkTarget(IForkPool? Pool, JobClass Class) {
    /// <summary>Gets a target that runs every partition on the calling thread.</summary>
    public static ForkTarget Inline => default;

    /// <summary>Runs every partition of <paramref name="body"/> and returns once all have run, rethrowing the
    /// lowest-numbered partition's exception (<see cref="PoolFork.Run(IForkPool, JobClass, IJobPartitions, int)"/>).</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The partitions' work.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public void Run(int partitions, IJobPartitions body) => PoolFork.Run(body: body, jobClass: Class, partitions: partitions, pool: Pool);
    /// <summary>Runs <paramref name="body"/> for every partition index, as <see cref="Run(int, IJobPartitions)"/>
    /// does.</summary>
    /// <param name="partitions">The partition count; zero or less runs nothing.</param>
    /// <param name="body">The work of one partition, given its index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public void Run(int partitions, Action<int> body) {
        ArgumentNullException.ThrowIfNull(argument: body);
        if (partitions <= 0) { return; }
        Run(body: new DelegatedPartitions(body: body), partitions: partitions);
    }
    /// <summary>Runs <paramref name="body"/> for every item from zero below <paramref name="count"/>, the items cut into
    /// contiguous runs of at least <paramref name="least"/> (<see cref="PoolFork.For(IForkPool, JobClass, int, int, Action{int})"/>).</summary>
    /// <param name="count">The item count; zero or less runs nothing.</param>
    /// <param name="least">The fewest items a run holds; at least one is used.</param>
    /// <param name="body">The work of one item, given its index.</param>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    public void For(int count, int least, Action<int> body) => PoolFork.For(body: body, count: count, jobClass: Class, least: least, pool: Pool);
}
