using Puck.Abstractions.Counting;

namespace Puck.Physics;

/// <summary>
/// The deterministic work <see cref="FixedStaticContactSolver"/> spends resolving bodies against analytic colliders,
/// counted in a <see cref="ShardedWorkCounterSet"/> (each thread counts into a shard of its own) and read through
/// <see cref="IWorkCounterSource"/> under the source name
/// <see cref="SourceName"/>: the resolves it runs, the exact collider queries the bounds culls leave, how many of those
/// take the iterative convex query (GJK and EPA over a support map) and the support-map evaluations they spend, and the
/// pushes they return.
/// </summary>
/// <remarks>Each count is a monotonic total over the ledger's life, never reset; a reader takes a window by reading
/// twice and subtracting. None is part of simulation state: nothing hashes, exports or checkpoints them. Every kind is
/// <see cref="WorkClass.Deterministic"/>: the same world and input spend the same work on every run and host, though a
/// process running several solvers (a test host) sums them all.</remarks>
public sealed class FixedStaticContactWork : WorkLedger<ShardedWorkCounterSet> {
    /// <summary>The name a counters report heads this source's section with.</summary>
    public const string SourceName = "physics.contact";

    /// <summary>Gets the kind counting resolves: one per body move or rest solved against the analytic colliders.</summary>
    public static WorkKind Resolves { get; } = new(name: "physics.contact.resolves", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting support-distance queries: one per ground snap or step-up landing asked of the
    /// analytic colliders, beside the one landing resolve it costs.</summary>
    public static WorkKind SupportDistances { get; } = new(name: "physics.contact.support-distances", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the field queries (solves and casts) the support-distance queries spend.</summary>
    public static WorkKind SupportFieldQueries { get; } = new(name: "physics.contact.support-field-queries", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the field samples the support-distance queries spend.</summary>
    public static WorkKind SupportFieldSamples { get; } = new(name: "physics.contact.support-field-samples", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the bounds walks the support-distance queries spend (a pacing count, as
    /// <see cref="FieldBounds"/> is).</summary>
    public static WorkKind SupportFieldBounds { get; } = new(name: "physics.contact.support-field-bounds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting exact collider queries, one per body volume and collider the bounds culls keep in
    /// each relaxation pass.</summary>
    public static WorkKind Queries { get; } = new(name: "physics.contact.queries", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the exact queries the iterative convex query (a superellipsoid, a chamfered box, or
    /// any finite collider against an ellipsoid volume) iterates for, past its bounds rejection.</summary>
    public static WorkKind ConvexQueries { get; } = new(name: "physics.contact.convex-queries", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the support-map evaluations the convex queries spend.</summary>
    public static WorkKind Supports { get; } = new(name: "physics.contact.supports", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the exact queries that returned a push.</summary>
    public static WorkKind Pushes { get; } = new(name: "physics.contact.pushes", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the queries against a field collider, a push or a surface projection each.</summary>
    public static WorkKind FieldQueries { get; } = new(name: "physics.contact.field-queries", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the clearance proofs the field queries ask for, each a box the field must read
    /// above zero over: the deterministic count of what <see cref="FieldBounds"/> and <see cref="FieldInterior"/> split
    /// by how each was answered.</summary>
    public static WorkKind FieldClearances { get; } = new(name: "physics.contact.field-clearances", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the envelope evaluations the field queries spend proving a body clear: those a
    /// known interior point did not refuse first (<see cref="FieldInterior"/>), so a pacing count.</summary>
    public static WorkKind FieldBounds { get; } = new(name: "physics.contact.field-bounds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the clearance proofs a field query refused without an envelope evaluation, its box
    /// holding a point the field had read inside its solid (<see cref="FieldInteriorWitnesses"/>): each is
    /// an evaluation that could only have failed. Which proofs a witness catches follows the order queries ran in, so
    /// this kind, and <see cref="FieldBounds"/> beside it, is a pacing count.</summary>
    public static WorkKind FieldInterior { get; } = new(name: "physics.contact.field-interior", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the field evaluations the field queries spend.</summary>
    public static WorkKind FieldSamples { get; } = new(name: "physics.contact.field-samples", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the field queries that read the field at least once: those the envelope did not
    /// prove clear, whose samples <see cref="FieldSamples"/> counts.</summary>
    public static WorkKind FieldReads { get; } = new(name: "physics.contact.field-reads", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the field queries that ended unproved: neither proved clear nor in contact, nor
    /// projected onto the surface (<see cref="FixedFieldContactOutcome.Unproved"/>).</summary>
    public static WorkKind FieldUnproved { get; } = new(name: "physics.contact.field-unproved", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the queries against a field collider that its partition narrowed to one exact
    /// analytic collider or to none of its solid (<see cref="FixedFieldPartition"/>), so no field solve ran: a body apart
    /// from every piece that can add solid, or beside one exact piece no carve reaches.</summary>
    public static WorkKind FieldNarrowed { get; } = new(name: "physics.contact.field-narrowed", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the leaps a sweep took: each is a run of slices proved clear by the boxes' closing
    /// speed (<c>FixedAabb.ClearFraction</c>) and crossed without a solve.</summary>
    public static WorkKind Leaps { get; } = new(name: "physics.contact.leaps", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting surface casts (<see cref="FixedSurfaceQuery.TryCast"/>): a hold's take, track and
    /// edge probes.</summary>
    public static WorkKind Casts { get; } = new(name: "physics.contact.casts", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the exact nearest-surface queries the casts spend: one per collider a cast's
    /// bounds cull keeps and its distance bound does not skip, at each step of its trace.</summary>
    public static WorkKind CastQueries { get; } = new(name: "physics.contact.cast-queries", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the strike-and-body pairs the strike stage cut into its most sub-steps
    /// (<c>WorldPopulation.MaxSubSteps</c>): pairs whose path bend the cap held to more stray than the stage's
    /// tolerance, so a meeting there may be found later or missed by up to that much.</summary>
    public static WorkKind StrikeCapped { get; } = new(name: "physics.contact.strike-capped", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the ledger every analytic solve counts into. Declared after the kinds, which its counter set reads as
    /// it is created.</summary>
    public static FixedStaticContactWork Process { get; } = new();

    /// <summary>Initializes a new instance of the <see cref="FixedStaticContactWork"/> class, every kind at zero.</summary>
    public FixedStaticContactWork() : base(counters: new(
        kinds: [Resolves, SupportDistances, SupportFieldQueries, SupportFieldSamples, SupportFieldBounds, Queries, ConvexQueries, Supports, Pushes, FieldQueries, FieldClearances, FieldBounds, FieldInterior, FieldSamples, FieldReads, FieldUnproved, FieldNarrowed, Leaps, Casts, CastQueries, StrikeCapped],
        name: SourceName
    )) { }

    /// <summary>Counts one resolve of a body against the analytic colliders.</summary>
    public void CountResolve() => Counters.Count(kind: Resolves);
    /// <summary>Counts one support-distance query (<see cref="FixedStaticContactSolver.TrySupportDistance"/>).</summary>
    public void CountSupportDistance() => Counters.Count(kind: SupportDistances);
    /// <summary>Gets the calling thread's own counts, which no other thread writes: a caller reads a kind before and
    /// after a step of its own to take that step's work exactly, whatever other threads count meanwhile.</summary>
    public WorkCounterSet ThreadShard => Counters.ThreadShard;
    /// <summary>Counts the field work one support-distance query spent.</summary>
    /// <param name="queries">The field queries.</param>
    /// <param name="samples">The field samples.</param>
    /// <param name="bounds">The bounds walks.</param>
    public void CountSupportField(long queries, long samples, long bounds) {
        var shard = Counters.ThreadShard;

        shard.Add(amount: queries, kind: SupportFieldQueries);
        shard.Add(amount: samples, kind: SupportFieldSamples);
        shard.Add(amount: bounds, kind: SupportFieldBounds);
    }
    /// <summary>Counts one exact collider query.</summary>
    /// <param name="pushed">Whether it returned a push.</param>
    public void CountQuery(bool pushed) {
        var shard = Counters.ThreadShard;

        shard.Count(kind: Queries);

        if (pushed) {
            shard.Count(kind: Pushes);
        }
    }
    /// <summary>Counts one iterative convex query and the support-map evaluations it spent.</summary>
    /// <param name="supports">The support-map evaluations.</param>
    public void CountConvex(int supports) {
        var shard = Counters.ThreadShard;

        shard.Count(kind: ConvexQueries);
        shard.Add(amount: supports, kind: Supports);
    }
    /// <summary>Counts one query against a field collider and the evaluations it spent.</summary>
    /// <param name="bounds">The envelope evaluations.</param>
    /// <param name="refused">The clearance proofs a known interior point refused without an envelope evaluation.</param>
    /// <param name="samples">The field evaluations.</param>
    /// <param name="unproved">Whether the query ended unproved.</param>
    public void CountField(int bounds, int refused, int samples, bool unproved) {
        var shard = Counters.ThreadShard;

        shard.Count(kind: FieldQueries);
        // Every clearance proof the sampler asked for is either walked or refused by a witness, exactly one of the two.
        shard.Add(amount: (bounds + refused), kind: FieldClearances);
        shard.Add(amount: bounds, kind: FieldBounds);
        shard.Add(amount: refused, kind: FieldInterior);
        shard.Add(amount: samples, kind: FieldSamples);

        if (samples > 0) {
            shard.Count(kind: FieldReads);
        }

        if (unproved) {
            shard.Count(kind: FieldUnproved);
        }
    }
    /// <summary>Counts one leap over slices a sweep proved clear (<see cref="Leaps"/>).</summary>
    public void CountLeap() => Counters.Count(kind: Leaps);
    /// <summary>Counts one field-collider query its partition narrowed (<see cref="FieldNarrowed"/>).</summary>
    public void CountNarrowed() => Counters.Count(kind: FieldNarrowed);
    /// <summary>Counts one strike-and-body pair the strike stage cut into its most sub-steps (<see cref="StrikeCapped"/>).</summary>
    public void CountStrikeCapped() => Counters.Count(kind: StrikeCapped);
    /// <summary>Counts one surface cast and the exact nearest-surface queries it spent.</summary>
    /// <param name="queries">The nearest-surface queries.</param>
    public void CountCast(int queries) {
        var shard = Counters.ThreadShard;

        shard.Count(kind: Casts);
        shard.Add(amount: queries, kind: CastQueries);
    }
}
