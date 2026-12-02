using System.Runtime.ExceptionServices;

namespace Puck.Abstractions.Jobs;

/// <summary>A fork's error policy: every partition runs, the exception of the lowest-numbered partition that threw is
/// kept, and it is rethrown once all have run, so which exception a fork reports never depends on which thread ran which
/// partition or in what order they finished. Not thread-safe: a fork whose partitions run on several threads records
/// under its own lock.</summary>
public struct PartitionFailure {
    private ExceptionDispatchInfo? m_error;
    private int m_partition;

    /// <summary>Gets whether any partition's exception is recorded.</summary>
    public readonly bool Failed => (m_error is not null);

    /// <summary>Records a partition's exception, kept when no lower-numbered partition's is.</summary>
    /// <param name="error">The exception the partition threw.</param>
    /// <param name="partition">The partition's index.</param>
    public void Record(Exception error, int partition) {
        if ((m_error is null) || (partition < m_partition)) {
            m_error = ExceptionDispatchInfo.Capture(source: error);
            m_partition = partition;
        }
    }
    /// <summary>Rethrows the recorded exception with its original stack, or returns when none is recorded.</summary>
    public readonly void Rethrow() => m_error?.Throw();
}
