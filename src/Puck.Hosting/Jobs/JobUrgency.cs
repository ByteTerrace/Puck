using Puck.Abstractions.Jobs;

namespace Puck.Hosting.Jobs;

/// <summary>
/// How a background owner's jobs share their class with the class's other owners (<see cref="JobPool.CreateOwner(string, JobClass, JobUrgency, IComparer{BackgroundJob}?)"/>):
/// the class order stands above it, and the owner's comparer below it. Within a class each owner, or each set of peers
/// (<see cref="JobPeers"/>), is given the class's worker time in proportion to its urgency's share while it has runnable
/// work, and an owner whose work comes back after none has been runnable runs next, so no owner's queue delays another's
/// next job by more than a bounded share of the class however long it is (<see cref="JobPool.AwaitedShare"/>,
/// <see cref="JobPool.ShareLeadUnits"/>).
/// </summary>
public enum JobUrgency {
    /// <summary>Work queued in bulk ahead of need, which the owner's own order ranks: a cold bake's group stages and
    /// floor judgements, the irradiance volume's traces. It runs in the share the class's awaited work leaves it, and
    /// never in less than its own.</summary>
    Backlog = 0,
    /// <summary>Work a visible frame or a waiting consumer is waiting for: a composition rebuild, the presentation's query
    /// field, looks, minimap ground and far products, response preparation, the mesh region's packs, a mesh's restore,
    /// and the one-off builds, compiles and previews of the pool's shared owners. It is given
    /// <see cref="JobPool.AwaitedShare"/> times a backlog owner's time while both have runnable work.</summary>
    Awaited = 1,
}

// One competitor's account of its class's worker time (an owner, or every owner of one set of peers on one pool), in
// the class's virtual time: each unit it runs advances its pass by the unit's ticks times its stride, the inverse of its
// urgency's share. Under the pool's scheduler gate.
internal sealed class JobShare(JobUrgency urgency) {
    public JobUrgency Urgency { get; } = urgency;
    // The virtual ticks one tick of a unit costs: an awaited owner pays one, a backlog owner AwaitedShare.
    public long Stride { get; } = ((urgency == JobUrgency.Awaited) ? 1L : JobPool.AwaitedShare);
    // The class time the competitor has been given, against the class's clock (JobPool.TakeLocked).
    public long Pass;
}
