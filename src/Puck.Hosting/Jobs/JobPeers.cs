using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>
/// Owners of one class that rank their jobs against one another's (<see cref="JobPool.CreateOwner(string, JobClass, JobPeers, IComparer{BackgroundJob}?)"/>):
/// several instances of one subsystem, each with an owner of its own (one residency's mesh bake beside another's), whose
/// work is one queue to the player. Among peers the job a worker takes is the peers' order's first of their owners' next
/// jobs, each owner still choosing its own next job by its own comparer; against the class's other owners the peers
/// compete as one owner at their urgency, sharing one account of the class's time on each pool. The scheduler still
/// decides no priority of its own: the order is the subsystem's, read live under the pool's scheduler gate, so it must be
/// cheap, must not throw and must not call into the pool. Ties go by submission.
/// </summary>
/// <param name="name">The peers' name, for diagnostics.</param>
/// <param name="urgency">How the peers, as one, share their class with its other owners.</param>
/// <param name="order">Ranks two peers' next jobs, a negative answer running its first argument first.</param>
public sealed class JobPeers(string name, JobUrgency urgency, IComparer<BackgroundJob> order) {
    private readonly IComparer<BackgroundJob> m_order = (order ?? throw new ArgumentNullException(paramName: nameof(order)));

    /// <summary>Gets the peers' name, for diagnostics.</summary>
    public string Name { get; } = (string.IsNullOrEmpty(value: name) ? throw new ArgumentException(message: "Peers need a name.", paramName: nameof(name)) : name);
    /// <summary>Gets how the peers, as one, share their class with its other owners.</summary>
    public JobUrgency Urgency { get; } = urgency;

    // The peers' order, ties by submission, so exactly one of any set of distinct jobs comes first.
    internal int Compare(BackgroundJob left, BackgroundJob right) {
        var order = m_order.Compare(x: left, y: right);

        return ((order != 0) ? order : left.Sequence.CompareTo(value: right.Sequence));
    }
}
