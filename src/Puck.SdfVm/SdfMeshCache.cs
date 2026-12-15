using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>
/// What the bakes holding one library (<see cref="SdfMeshLibrary.Policy"/>) do about a rung of a group's tier ladder
/// (<see cref="SdfMeshTier"/>: every tier between <see cref="SdfMeshBakeGroup.FinestTier"/> and
/// <see cref="SdfMeshBakeGroup.CoarsestTier"/> whose mesh no coarser rung equals is its own store entry) that neither the
/// library nor its store holds.
/// </summary>
public enum SdfMeshCachePolicy : byte {
    /// <summary>Bakes the rung the demand asks, and no other: what an author's own boot does.</summary>
    Demand,
    /// <summary>Bakes the rung the demand asks and then every other rung of each group's ladder, into the store alone:
    /// what the producer of a whole cache does, so a later boot that draws only stored rungs
    /// (<see cref="Stored"/>) finds whichever one its own demand, window size or memory budget asks.</summary>
    Ladder,
    /// <summary>Starts from stored rungs, a shipped cache being a warm start: a group arriving draws the nearest stored
    /// rung of its shape, coarser first, before anything bakes, and a rung the store lacks is counted
    /// (<see cref="SdfMeshCache.RungsMissed"/>) and baked by the tier decisions as <see cref="Demand"/> bakes it, under
    /// the budget and on the memory the process plays in. A stored entry the account has no room to read is never baked
    /// instead. What a player's build runs.</summary>
    Stored,
}
/// <summary>
/// The counts of what the bakes holding one library asked of its cache beyond a hit
/// (<see cref="SdfMeshCachePolicy"/>): the load-independent reading of whether a shipped cache covers what a boot
/// demands. A boot of a whole cache under <see cref="SdfMeshCachePolicy.Stored"/> dispatches only live geometry's
/// lattices, bakes no other group and misses no rung.
/// </summary>
public static class SdfMeshCache {
    /// <summary>The counter source's name.</summary>
    public const string SourceName = "sdf.mesh-cache";

    /// <summary>Counts each granted lattice ticket, including those returned before GPU submission.</summary>
    public static readonly WorkKind Dispatches = new(name: "sdf.mesh-cache.dispatches", unit: "lattices", workClass: WorkClass.Pacing);
    /// <summary>Counts the sample rows granted with <see cref="Dispatches"/> across all residencies and fills.</summary>
    public static readonly WorkKind SamplesGranted = new(name: "sdf.mesh-cache.samples-granted", unit: "rows", workClass: WorkClass.Pacing);
    /// <summary>Counts actual GPU value, gradient and surface rows once per completed field dispatch window.</summary>
    public static readonly WorkKind FieldRows = new(name: "sdf.mesh-cache.field-rows", unit: "rows", workClass: WorkClass.Pacing);
    /// <summary>Counts answered fine refinement rows, excluding certified vertices.</summary>
    public static readonly WorkKind FineSamples = new(name: "sdf.mesh-cache.fine-samples", unit: "rows", workClass: WorkClass.Pacing);
    /// <summary>Counts each group, live geometry apart (<see cref="LiveBaked"/>), that began baking its geometry because
    /// neither the library nor its store held it: under <see cref="SdfMeshCachePolicy.Stored"/>, a shape the store holds
    /// no rung of.</summary>
    public static readonly WorkKind GroupsBaked = new(name: "sdf.mesh-cache.groups-baked", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each lattice of <see cref="Dispatches"/> a bake dispatched for live geometry
    /// (<see cref="LiveBaked"/>).</summary>
    public static readonly WorkKind LiveDispatches = new(name: "sdf.mesh-cache.live-dispatches", unit: "lattices", workClass: WorkClass.Pacing);
    /// <summary>Counts each group that began baking because a frame input its geometry reads moved as the world ran: an
    /// operand's pose or a sampled field's snapshot. Such geometry is made in play, so no cache made beforehand holds
    /// it, and it bakes under every policy.</summary>
    public static readonly WorkKind LiveBaked = new(name: "sdf.mesh-cache.live-baked", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each rung a <see cref="SdfMeshCachePolicy.Stored"/> bake asked that the store lacked, which another
    /// rung of the shape drew in place of until a stored rung or a bake answered it.</summary>
    public static readonly WorkKind RungsMissed = new(name: "sdf.mesh-cache.rungs-missed", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each rung of <see cref="RungsMissed"/> asked by a sampled field's reader whose field the world
    /// then moved past the snapshot that geometry was planned at: a field state the world passed through, which no cache
    /// made beforehand holds the ladder of, as no cache holds live geometry's (<see cref="LiveBaked"/>). The misses a
    /// whole cache answers for are <see cref="RungsMissed"/> less these.</summary>
    public static readonly WorkKind RungsMissedLive = new(name: "sdf.mesh-cache.rungs-missed-live", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each stored entry a <see cref="SdfMeshCachePolicy.Stored"/> bake could not read because the
    /// account had no room for it: a tier's replacement then keeps what it draws, and a group with nothing to draw reads
    /// again later. A device whose memory bar is under what its view demands counts these while it bakes nothing.</summary>
    public static readonly WorkKind LoadsDeclined = new(name: "sdf.mesh-cache.loads-declined", unit: "loads", workClass: WorkClass.Pacing);
    /// <summary>Counts each rung a <see cref="SdfMeshCachePolicy.Ladder"/> bake baked beyond the one its demand asked.</summary>
    public static readonly WorkKind RungsFilled = new(name: "sdf.mesh-cache.rungs-filled", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each stored rung a <see cref="SdfMeshCachePolicy.Demand"/> bake took in place of a tier the store
    /// lacked: one finer than a finer tier asked, or one between the drawn tier and a coarser one asked.</summary>
    public static readonly WorkKind RungsTaken = new(name: "sdf.mesh-cache.rungs-taken", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each group of <see cref="RungsTaken"/> that was still waiting to bake, with nothing to draw, when
    /// another group of its shape landed a finer rung, and took that rung in its place: a far copy of a body drawn at the
    /// detail a near copy already holds, instead of nothing, until the tier decisions bring it its own.</summary>
    public static readonly WorkKind RungsShared = new(name: "sdf.mesh-cache.rungs-shared", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts each take of a mesh the library held whose store could not restore its planes
    /// (<see cref="SdfMeshLibrary.LostRevision"/>): a miss, after which the taking group reads its entry again or bakes.
    /// A temporary workspace shortage defers restoration and does not count as a lost mesh.</summary>
    public static readonly WorkKind TakesLost = new(name: "sdf.mesh-cache.takes-lost", unit: "takes", workClass: WorkClass.Pacing);
    /// <summary>Counts disk decodes completed while a payload already answers the same geometry and identity.
    /// Restoring released planes in place and renumbering a mesh do not create a duplicate.</summary>
    public static readonly WorkKind DuplicateDecodes = new(name: "sdf.mesh-cache.duplicate-decodes", unit: "meshes", workClass: WorkClass.Pacing);
    /// <summary>Counts each geometry whose final lattice showed tiers of its ladder that a coarser rung equals, which no
    /// demand asks from then on (the bake's <c>CanonicalTier</c>).</summary>
    public static readonly WorkKind LaddersMerged = new(name: "sdf.mesh-cache.ladders-merged", unit: "geometries", workClass: WorkClass.Pacing);
    /// <summary>Counts each group that began baking a tier whose mesh a stored rung of its geometry equals, found once its
    /// box settled, and loaded that rung in place of sampling its final lattice.</summary>
    public static readonly WorkKind RungsEqual = new(name: "sdf.mesh-cache.rungs-equal", unit: "groups", workClass: WorkClass.Pacing);

    /// <summary>Counts each group of <see cref="GroupsBaked"/> by why its tier was asked, as its <c>bake-begun</c> line names
    /// it: an arrival, a first detail over a floor, a finer or a coarser tier than the one drawn, a ladder's fill, an
    /// evicted detail's floor, or the drawn tier again.</summary>
    public static readonly WorkKind BegunArrival = new(name: "sdf.mesh-cache.begun.arrival", unit: "groups", workClass: WorkClass.Pacing);
    /// <inheritdoc cref="BegunArrival"/>
    public static readonly WorkKind BegunFirstDetail = new(name: "sdf.mesh-cache.begun.first-detail", unit: "groups", workClass: WorkClass.Pacing);
    /// <inheritdoc cref="BegunArrival"/>
    public static readonly WorkKind BegunFiner = new(name: "sdf.mesh-cache.begun.finer", unit: "groups", workClass: WorkClass.Pacing);
    /// <inheritdoc cref="BegunArrival"/>
    public static readonly WorkKind BegunCoarser = new(name: "sdf.mesh-cache.begun.coarser", unit: "groups", workClass: WorkClass.Pacing);
    /// <inheritdoc cref="BegunArrival"/>
    public static readonly WorkKind BegunOther = new(name: "sdf.mesh-cache.begun.other", unit: "groups", workClass: WorkClass.Pacing);

    private static readonly WorkKind[] DeclaredKinds = [Dispatches, SamplesGranted, FieldRows, FineSamples, LiveDispatches, GroupsBaked, LiveBaked, RungsMissed, RungsMissedLive, LoadsDeclined, RungsFilled, RungsTaken, RungsShared, TakesLost, DuplicateDecodes, LaddersMerged, RungsEqual, BegunArrival, BegunFirstDetail, BegunFiner, BegunCoarser, BegunOther];

    /// <summary>Gets the kinds the counters count, in report order, for a reader that registers the source before a
    /// library exists.</summary>
    public static ReadOnlySpan<WorkKind> Kinds => DeclaredKinds;

    /// <summary>Creates the counters one library's bakes count into.</summary>
    /// <returns>A set over <see cref="Kinds"/>, every count zero.</returns>
    public static WorkCounterSet Counters() => new(kinds: DeclaredKinds, name: SourceName);
}
