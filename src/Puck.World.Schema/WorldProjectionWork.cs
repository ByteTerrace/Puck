using Puck.Abstractions.Counting;

namespace Puck.World;

/// <summary>
/// The work an authority does to keep presentation-tier recipients current, counted in a
/// <see cref="WorkCounterSet"/> under the source name <see cref="SourceName"/>: the projections it composes, the whole
/// projections and the member
/// deltas it delivers and their bytes, the clock anchors it sends, and the anchor rows it holds for its recipients,
/// one per recipient per clock, as rows retained and rows released, so a reader takes the rows held as the
/// difference. Each count is a monotonic total; a reader takes a window by reading twice and subtracting. None is
/// simulation state.
/// <para>
/// Every recipient's feed counts into <see cref="Current"/>: the ledger <see cref="Attribute"/> installed for the
/// calling flow, or the process ledger <see cref="Process"/> a host registers. A law attributes a fresh ledger around
/// the work it measures.
/// </para>
/// </summary>
public sealed class WorldProjectionWork : WorkLedger<WorkCounterSet> {
    /// <summary>The name a counters report heads this source's section with.</summary>
    public const string SourceName = "world.projection";

    private static readonly AsyncLocal<WorldProjectionWork?> Attributed = new();
    private static readonly WorkKindRegistry Registry = new();

    /// <summary>Gets the ledger every feed counts into when no flow has attributed one of its own.</summary>
    public static WorldProjectionWork Process => Shared.Ledger;
    /// <summary>Gets the ledger the calling flow counts into: the one <see cref="Attribute"/> installed, else
    /// <see cref="Process"/>.</summary>
    public static WorldProjectionWork Current => (Attributed.Value ?? Process);

    /// <summary>Number of sample records written to the transport.</summary>
    public static WorkKind SamplesSent { get; } = Registry.Declare("world.projection.samples-sent", "count", WorkClass.Pacing);
    /// <summary>Samples overtaken by a later authority tick before their transport write completed.</summary>
    public static WorkKind StalledSamples { get; } = Registry.Declare("world.projection.stalled-samples", "count", WorkClass.Pacing);
    /// <summary>Age in authority ticks summed over completed sample writes.</summary>
    public static WorkKind SampleAgeTicks { get; } = Registry.Declare("world.projection.sample-age-ticks", "ticks", WorkClass.Pacing);

    /// <summary>Gets the kind counting whole projections delivered: a recipient's first, and every one a delta could not
    /// carry.</summary>
    public static WorkKind Documents { get; } = Registry.Declare(name: "world.projection.documents", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting projections composed: every disclosure of the document to a presentation-tier
    /// reader, a recipient's delivery and a one-off read alike, whether or not it then owes anything. Fetch authorization
    /// also composes, so this count depends on the recipient cache retained across runs.</summary>
    public static WorkKind Compositions { get; } = Registry.Declare(name: "world.projection.compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting compositions that projected the whole disclosed document again (serialized,
    /// parsed into a tree and diffed against the held one), where neither an unchanged identity nor a state-only
    /// composition could answer.</summary>
    public static WorkKind WholeCompositions { get; } = Registry.Declare(name: "world.projection.whole-compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the document values whose members the document walk entered while a recipient's
    /// delivery composed (<see cref="WorldDocumentWalker.MembersVisited"/>, taken around each composition).</summary>
    public static WorkKind WalkedMembers { get; } = Registry.Declare(name: "world.projection.walked-members", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes the composing thread allocated while a recipient's delivery
    /// composed.</summary>
    public static WorkKind ComposedBytes { get; } = Registry.Declare(name: "world.projection.composed-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the authored state rows a delivery cursor imaged again from the whole document
    /// (<see cref="WorldDeliveryCursor.Delivered(WorldRecipientView)"/>), each read through the recipient's live
    /// admission.</summary>
    public static WorkKind SeededRows { get; } = Registry.Declare(name: "world.projection.seeded-rows", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting member deltas delivered: the members of a recipient's projection that changed,
    /// and nothing else.</summary>
    public static WorkKind Deltas { get; } = Registry.Declare(name: "world.projection.deltas", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the compact canonical bytes of every projection and delta delivered, as they
    /// travel.</summary>
    public static WorkKind Bytes { get; } = Registry.Declare(name: "world.projection.bytes", unit: "bytes", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting clock anchors sent: one per clock whose recipient's prediction differed from the
    /// authority's phase.</summary>
    public static WorkKind Anchors { get; } = Registry.Declare(name: "world.projection.anchors", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting anchor rows retained: one per recipient per clock it was first sent an anchor
    /// of.</summary>
    public static WorkKind AnchorRowsRetained { get; } = Registry.Declare(name: "world.projection.anchor-rows.retained", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting anchor rows released: every row a recipient held, when it leaves or loses
    /// disclosure.</summary>
    public static WorkKind AnchorRowsReleased { get; } = Registry.Declare(name: "world.projection.anchor-rows.released", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the count of prototype objects fetched on recipient cache misses.</summary>
    public static WorkKind PrototypeFetches { get; } = Registry.Declare(name: "world.projection.prototype-fetches", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the canonical prototype body bytes delivered by fetches.</summary>
    public static WorkKind PrototypeBytes { get; } = Registry.Declare(name: "world.projection.prototype-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the ticks an authority sealed its machine calls for a stream relaying its
    /// machines (<c>Server.WorldMachineTape</c>): one per authoritative tick, however many streams read it.</summary>
    public static WorkKind MachineSteps { get; } = Registry.Declare(name: "world.projection.machine-steps", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting machine images sent to a stream: one each time a recipient starts running the
    /// world's machines, or starts again after the machines were replaced.</summary>
    public static WorkKind MachineImages { get; } = Registry.Declare(name: "world.projection.machine-images", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes of the machine images an authority captured, each counted once
    /// however many recipients share it.</summary>
    public static WorkKind MachineImageBytes { get; } = Registry.Declare(name: "world.projection.machine-image-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the machine images a client started a copy of another authority's machines
    /// from.</summary>
    public static WorkKind MachineImagesAdopted { get; } = Registry.Declare(name: "world.projection.machine-images-adopted", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the machine steps a client replayed from another authority's records.</summary>
    public static WorkKind MachineStepsReplayed { get; } = Registry.Declare(name: "world.projection.machine-steps-replayed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the digests on which a client's machines differed from the authority's: an engine
    /// defect, never expected.</summary>
    public static WorkKind MachineDigestDifferences { get; } = Registry.Declare(name: "world.projection.machine-digest-differences", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the session tables an authority relayed on a stream (<c>Server.WorldSessionRelay</c>):
    /// one each time what the world's screens observe, or which of them the stream's own picture shows, moved.</summary>
    public static WorkKind SessionTables { get; } = Registry.Declare(name: "world.projection.session-tables", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting, in each session table relayed, the sessions whose picture is the stream's own: the
    /// session is disclosed what the stream is, so its window draws from the scene the recipient already presents.</summary>
    public static WorkKind SessionsShared { get; } = Registry.Declare(name: "world.projection.sessions-shared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting, in each session table relayed, the sessions withheld from the recipient's
    /// picture: disclosed otherwise than the stream, or observing another world, whose relay is not built.</summary>
    public static WorkKind SessionsWithheld { get; } = Registry.Declare(name: "world.projection.sessions-withheld", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting own-body continuations a stream sent whole: an owner's first on a stream
    /// generation, or its first of a new body or occupant.</summary>
    public static WorkKind OwnBodyWholes { get; } = Registry.Declare(name: "world.projection.own-body-wholes", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes of the own-body continuations sent whole.</summary>
    public static WorkKind OwnBodyWholeBytes { get; } = Registry.Declare(name: "world.projection.own-body-whole-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting own-body continuations a stream sent as their difference from the one its
    /// recipient held.</summary>
    public static WorkKind OwnBodyDeltas { get; } = Registry.Declare(name: "world.projection.own-body-deltas", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes of the own-body continuations sent as differences.</summary>
    public static WorkKind OwnBodyDeltaBytes { get; } = Registry.Declare(name: "world.projection.own-body-delta-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes those same continuations take whole, beside
    /// <see cref="OwnBodyDeltaBytes"/>: what the differences saved.</summary>
    public static WorkKind OwnBodyDeltaWholeBytes { get; } = Registry.Declare(name: "world.projection.own-body-delta-whole-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the session tables a client adopted from another authority's stream.</summary>
    public static WorkKind SessionTablesAdopted { get; } = Registry.Declare(name: "world.projection.session-tables-adopted", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting replica documents sent as manifests (<see cref="WorldDocumentManifest"/>).</summary>
    public static WorkKind Manifests { get; } = Registry.Declare(name: "world.projection.manifests", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes of every manifest sent, the members it carries inline included.</summary>
    public static WorkKind ManifestBytes { get; } = Registry.Declare(name: "world.projection.manifest-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the member bytes manifests carried inline: what disclosure and the running world
    /// changed from the sender's source, which no recipient's package holds.</summary>
    public static WorkKind ManifestInlineBytes { get; } = Registry.Declare(name: "world.projection.manifest-inline-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the members a recipient, assembling a manifest, already held under the digest
    /// the manifest names.</summary>
    public static WorkKind ManifestMembersHeld { get; } = Registry.Declare(name: "world.projection.manifest-members-held", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the members a recipient read inline from a manifest.</summary>
    public static WorkKind ManifestMembersInline { get; } = Registry.Declare(name: "world.projection.manifest-members-inline", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the members a recipient read from its store or fetched by digest.</summary>
    public static WorkKind ManifestMembersFetched { get; } = Registry.Declare(name: "world.projection.manifest-members-fetched", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes of the members <see cref="ManifestMembersFetched"/> counts.</summary>
    public static WorkKind ManifestFetchedBytes { get; } = Registry.Declare(name: "world.projection.manifest-fetched-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the authored rows a value composition read: the rows the arena's journal named as
    /// moved since the recipient's last composition and the rows whose policies read them, or every row when the
    /// journal could not name them.</summary>
    public static WorkKind RowsRead { get; } = Registry.Declare(name: "world.projection.rows-read", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the cuts delivery cursors decided because a stream's reader missed records: its
    /// transport fell a full queue behind (<see cref="WorldDeliveryCursor.Lapse"/>). Each cut owes the reader its whole
    /// disclosed document again.</summary>
    public static WorkKind CutsLapsed { get; } = Registry.Declare(name: "world.projection.cuts.lapsed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the cuts decided because the stream's authority restored a checkpoint, which counts
    /// its ticks again from an earlier one (<see cref="WorldDeliveryCursor.Rewind"/>).</summary>
    public static WorkKind CutsRewound { get; } = Registry.Declare(name: "world.projection.cuts.rewound", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the cuts decided because a cell a stream read in a row that can withhold is no
    /// longer readable or is gone.</summary>
    public static WorkKind CutsLost { get; } = Registry.Declare(name: "world.projection.cuts.lost", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the cuts decided because the body policy changed to one that redacts.</summary>
    public static WorkKind CutsBodies { get; } = Registry.Declare(name: "world.projection.cuts.bodies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the cuts decided because a stream stopped observing
    /// (<see cref="WorldDeliveryCursor.Release"/>).</summary>
    public static WorkKind CutsReleased { get; } = Registry.Declare(name: "world.projection.cuts.released", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the ledger's kinds, in the order a report lists them.</summary>
    public static ReadOnlySpan<WorkKind> Kinds => Registry.Kinds;

    /// <summary>Initializes a new instance of the <see cref="WorldProjectionWork"/> class, every kind at zero.</summary>
    public WorldProjectionWork() : base(counters: new(
        kinds: Kinds,
        name: SourceName
    )) { }

    /// <summary>Makes <paramref name="work"/> the ledger the calling flow and every flow it starts count into until
    /// the returned scope is disposed, which restores the ledger the flow counted into before.</summary>
    /// <param name="work">The ledger to count into.</param>
    /// <returns>The scope that ends the attribution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    public static Puck.Abstractions.AmbientScope<WorldProjectionWork?> Attribute(WorldProjectionWork work) {
        ArgumentNullException.ThrowIfNull(argument: work);

        return Puck.Abstractions.AmbientScope<WorldProjectionWork?>.Enter(slot: Attributed, value: work);
    }
    /// <summary>Adds <paramref name="amount"/> units of <paramref name="kind"/> into <see cref="Current"/>.</summary>
    /// <param name="kind">One of this ledger's kinds.</param>
    /// <param name="amount">The non-negative amount of work.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not one of <see cref="Kinds"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="amount"/> is negative.</exception>
    public static void Count(WorkKind kind, long amount = 1L) =>
        Current.Counters.Add(
            amount: amount,
            kind: kind
        );

    // The process ledger sizes itself from Kinds, so it is built only once every kind exists.
    private static class Shared {
        internal static readonly WorldProjectionWork Ledger = new();
    }
}
