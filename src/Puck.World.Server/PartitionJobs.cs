using Puck.Hosting.Jobs;

namespace Puck.World.Server;

/// <summary>Cuts one fork's fixed partitions into the jobs it hands out, by each partition's latest measured weight: runs
/// of consecutive partitions holding at least a paying weight each (<see cref="PartitionRuns.PayingTicks"/>), at most a
/// job count of them, a partition never measured weighing one paying share, so new work forks until it is read. A job
/// runs its partitions in order on whichever thread takes it, and each partition writes only what it owns, so the cut is
/// a scheduling choice and reads the wall clock freely. Its owner keeps it between forks, so a warm cut allocates
/// nothing.</summary>
internal sealed class PartitionJobs {
    private long[] m_weights = [];
    private int[] m_ends = [];
    // Job j runs partitions [m_starts[j], m_starts[j + 1]).
    private int[] m_starts = new int[2];

    /// <summary>Gets the number of jobs the latest cut made.</summary>
    public int Count { get; private set; }

    /// <summary>Returns the first partition a job runs.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The partition's ordinal in the fork.</returns>
    public int Start(int job) => m_starts[job];
    /// <summary>Returns one past the last partition a job runs.</summary>
    /// <param name="job">The job.</param>
    /// <returns>The ordinal after the job's last partition.</returns>
    public int End(int job) => m_starts[(job + 1)];
    /// <summary>Returns the weights the next <see cref="Cut"/> reads, one per partition, for the caller to fill.</summary>
    /// <param name="partitions">The fork's partition count.</param>
    /// <returns>The weights, in partition order.</returns>
    public Span<long> Weights(int partitions) {
        if (m_weights.Length < partitions) {
            m_weights = new long[partitions];
            m_ends = new int[partitions];
        }
        return m_weights.AsSpan(start: 0, length: partitions);
    }
    /// <summary>Cuts the partitions whose weights <see cref="Weights"/> handed out into at most
    /// <paramref name="jobs"/> runs; a weight of zero or less is a partition never measured.</summary>
    /// <param name="partitions">The fork's partition count, at least one.</param>
    /// <param name="jobs">The most jobs.</param>
    /// <returns>The number of jobs cut; one runs on the forking thread.</returns>
    public int Cut(int partitions, int jobs) {
        var weights = Weights(partitions: partitions);

        for (var at = 0; (at < partitions); at++) {
            if (weights[at] <= 0L) { weights[at] = PartitionRuns.PayingTicks; }
        }

        var runs = PartitionRuns.CutByWeight(ends: m_ends, limit: Math.Max(val1: jobs, val2: 1), target: PartitionRuns.PayingTicks, weights: weights);

        if (m_starts.Length < (runs + 1)) { m_starts = new int[(runs + 1)]; }
        m_starts[0] = 0;
        for (var run = 0; (run < runs); run++) { m_starts[(run + 1)] = m_ends[run]; }
        Count = runs;
        return runs;
    }
    /// <summary>Holds every partition in one job.</summary>
    /// <param name="partitions">The fork's partition count.</param>
    public void Whole(int partitions) {
        m_starts[0] = 0;
        m_starts[1] = partitions;
        Count = 1;
    }
}
