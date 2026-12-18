using Puck.Abstractions.Counting;

namespace Puck.World;

/// <summary>
/// The work a world boot does before its first tick, and the same work a live edit's install repeats, counted in a
/// <see cref="WorkCounterSet"/> and read
/// through <see cref="IWorkCounterSource"/> under the source name <see cref="SourceName"/>: the documents read, the
/// <c>.puck</c> sources compiled and the ones the compile cache answered, the basis-and-imports merges, the strict
/// parses and validations, and the builds and loads that follow. Each count is a monotonic total over the ledger's
/// life, never reset; a reader takes a window by reading twice and subtracting. None is part of simulation state:
/// nothing hashes, exports, or checkpoints them. Kinds whose work a cache can answer are
/// <see cref="WorkClass.Pacing"/>: document reads, compositions and their reuse, source compiles, parses and cache
/// hits, curve compiles, asset reads and preparation, compiled-world hits and chunk derivations. The remaining kinds are
/// <see cref="WorkClass.Deterministic"/>.
/// <para>
/// The work sites are static paths shared by every host (the boot loader, the composer, <c>world.reload</c>, the
/// neighbour resolver), so they count into <see cref="Current"/>: the ledger <see cref="Attribute"/> installed for the
/// calling flow, or the process ledger <see cref="Process"/> when none is. A host registers <see cref="Process"/>;
/// a law attributes a fresh ledger around the work it measures, so a sibling test running in parallel cannot move
/// its counts.
/// </para>
/// </summary>
[Puck.Abstractions.CodeIdentityBoundary]
public sealed class WorldBootWork : WorkLedger<WorkCounterSet> {
    /// <summary>The name a counters report heads this source's section with.</summary>
    public const string SourceName = "world.boot";

    private static readonly AsyncLocal<WorldBootWork?> Attributed = new();
    private static readonly AsyncLocal<bool> Compiling = new();
    private static readonly WorkKindRegistry Registry = new();

    /// <summary>Gets the ledger every work site counts into when no flow has attributed one of its own — the one a
    /// host registers as its <c>world.boot</c> source.</summary>
    public static WorldBootWork Process =>
        Shared.Ledger;
    /// <summary>Gets the ledger the calling flow counts into: the one <see cref="Attribute"/> installed, else
    /// <see cref="Process"/>.</summary>
    public static WorldBootWork Current => (Attributed.Value ?? Process);

    /// <summary>Gets the kind counting world document loads: one per document a file or byte load door admits
    /// work for, whatever it goes on to read, compose, parse and validate.</summary>
    public static WorkKind Loads { get; } = Registry.Declare(name: "world.boot.loads", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the documents a load or a composition reads: one per root file and one per
    /// basis or import read through an <see cref="IWorldDocumentSource"/>, whether it arrives as a file's bytes or as
    /// a <c>.puck</c> source lowered to its document.</summary>
    public static WorkKind DocumentsRead { get; } = Registry.Declare(name: "world.boot.documents-read", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting basis-and-imports merges: one per document whose graph was merged, counting
    /// every document a composition walked into.</summary>
    public static WorkKind Compositions { get; } = Registry.Declare(name: "world.boot.compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the compositions answered from an image held in memory or on disk
    /// rather than merged again.</summary>
    public static WorkKind CompositionsShared { get; } = Registry.Declare(name: "world.boot.compositions-shared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the root members compositions merged from their layers: every member of a
    /// document composed whole, and only the members a changed layer writes differently when a held composition is
    /// recomposed by layer.</summary>
    public static WorkKind CompositionMembers { get; } = Registry.Declare(name: "world.boot.composition-members", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting verified composition layers read from the persistent cache.</summary>
    public static WorkKind CompositionLayerHits { get; } = Registry.Declare(name: "world.boot.composition-layer-hits", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting unavailable or invalid entries in the persistent composition layer cache.</summary>
    public static WorkKind CompositionLayerMisses { get; } = Registry.Declare(name: "world.boot.composition-layer-misses", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting newly shaped layers recorded by the incremental composer.</summary>
    public static WorkKind CompositionLayersShaped { get; } = Registry.Declare(name: "world.boot.composition-layers-shaped", unit: "count", workClass: WorkClass.Pacing);

    /// <summary>Gets the kind counting keyed rows considered by a source reload's three-way merge.</summary>
    public static WorkKind ReloadRowsMerged { get; } = Registry.Declare("world.boot.reload-rows-merged", "count", WorkClass.Pacing);
    /// <summary>Gets the documents read while compiling a source, including its inherited basis declarations. A
    /// held compile performs none of this work.</summary>
    public static WorkKind CompileDocumentsRead { get; } = Registry.Declare(name: "world.boot.compile-documents-read", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the basis-and-imports merges performed inside source compilation.</summary>
    public static WorkKind CompileCompositions { get; } = Registry.Declare(name: "world.boot.compile-compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the held compositions reused inside source compilation.</summary>
    public static WorkKind CompileCompositionsShared { get; } = Registry.Declare(name: "world.boot.compile-compositions-shared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting <c>.puck</c> compilations that ran: one per source parsed, walked and
    /// lowered, whichever door asked.</summary>
    public static WorkKind Compiles { get; } = Registry.Declare(name: "world.boot.compiles", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the <c>.puck</c> texts compilations parsed: the compiled source and each
    /// module its import walk read.</summary>
    public static WorkKind PuckParses { get; } = Registry.Declare(name: "world.boot.puck-parses", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the compilations the compile cache answered without compiling, because every
    /// file the held compile read still holds the bytes it read.</summary>
    public static WorkKind PuckCacheHits { get; } = Registry.Declare(name: "world.boot.puck-cache-hits", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting template expansions, function calls and binding values a compile was served
    /// from records whose reads still held.</summary>
    public static WorkKind KeptServed { get; } = Registry.Declare(name: "world.boot.kept-served", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting evaluations recorded by a compile for later reuse.</summary>
    public static WorkKind KeptRecorded { get; } = Registry.Declare(name: "world.boot.kept-recorded", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting kept lookups without a record that proved its reads.</summary>
    public static WorkKind KeptMissed { get; } = Registry.Declare(name: "world.boot.kept-missed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the evaluation work units the served evaluations stood for: work a compile
    /// counted against its budget, as a compile from nothing counts it, without doing it.</summary>
    public static WorkKind KeptWork { get; } = Registry.Declare(name: "world.boot.kept-work", unit: "units", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting strict document parses: one per composed JSON text bound to a
    /// <see cref="WorldDefinition"/>. A boot whose compiled world is keyed by its composed bytes parses only the drawn
    /// definition, and that <c>DEFN</c> load counts the one parse; a boot that parses its authored definition counts that
    /// parse and not its <c>DEFN</c> load. Either way a boot counts the same parses whether or not it finds a compiled
    /// world. A verified release that reads only its installed product counts no source parse.</summary>
    public static WorkKind Parses { get; } = Registry.Declare(name: "world.boot.parses", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting validation units: one per unit a validation partition judged
    /// (<see cref="WorldDefinitionValidator.Partitions"/>), and one per state row a state write's row walk judged. A
    /// whole-document validation counts every unit of the document (<see cref="WorldDefinitionValidator.UnitsIn"/>); a
    /// change validated through <see cref="WorldDefinitionValidator.TryValidateChange"/> counts the units it reached; an
    /// environment completion over an existing receipt counts none.</summary>
    public static WorkKind Validations { get; } = Registry.Declare(name: "world.boot.validations", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting rule compilations: one per <see cref="WorldRuleCompilation"/> produced, whether
    /// a validation retained it or a host compiled it directly. A load that reuses its receipt counts one.</summary>
    public static WorkKind RuleCompilations { get; } = Registry.Declare(name: "world.boot.rule-compilations", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting neighbour resolutions: one per neighbour document a border proof or a
    /// derived corner reads through a file-backed resolver.</summary>
    public static WorkKind NeighbourResolves { get; } = Registry.Declare(name: "world.boot.neighbour-resolves", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting curvature-spline derivations: one per distinct curve shape the process
    /// compiles, since a shape compiled once is shared by every row and instance of it.</summary>
    public static WorkKind CurveCompiles { get; } = Registry.Declare(name: "world.boot.curve-compiles", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the signed-distance programs built from a world's shapes: the server's static
    /// solid field and each static scene a frame presenter emits from the prototypes and placements.</summary>
    public static WorkKind ShapeBuilds { get; } = Registry.Declare(name: "world.boot.shape-builds", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the static solid placements a collider set compiled, because the set it replaced held none for the
    /// same placement, stamp, creation and frame.</summary>
    public static WorkKind ColliderPlacementsCompiled { get; } = Registry.Declare(name: "world.boot.collider-placements-compiled", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the static solid placements a collider set took whole from the set it replaced.</summary>
    public static WorkKind ColliderPlacementsReused { get; } = Registry.Declare(name: "world.boot.collider-placements-reused", unit: "count", workClass: WorkClass.Deterministic);    /// <summary>Gets the kind counting asset loads: one per music, tune, patch or audio document an asset row
    /// resolves off disk, and one per machine content image a machine host prepares. This counts physical work,
    /// including validation and compilation work avoided by held products, rather than authored asset rows.</summary>
    public static WorkKind AssetLoads { get; } = Registry.Declare(name: "world.boot.asset-loads", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the boots whose drawn definition came from a compiled world's <c>DEFN</c> chunk
    /// rather than a fresh draw.</summary>
    public static WorkKind CompiledHits { get; } = Registry.Declare(name: "world.boot.compiled-hits", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting compiled-world chunks derived fresh: one per chunk a boot or a compile derived
    /// because no compiled world held it.</summary>
    public static WorkKind ChunkDerivations { get; } = Registry.Declare(name: "world.boot.chunk-derivations", unit: "count", workClass: WorkClass.Pacing);

    /// <summary>Surface descriptors validated and indexed after immutable context inputs change.</summary>
    public static WorkKind SurfaceDescriptors { get; } = Registry.Declare(name: "world.boot.surface.descriptors", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the surface descriptors a new compilation context took from another context's validation of the same
    /// row, since every row and creation that validation read stands.</summary>
    public static WorkKind SurfaceDescriptorsCarried { get; } = Registry.Declare(name: "world.boot.surface.descriptors-carried", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Candidate static surface occurrences considered.</summary>
    public static WorkKind SurfaceCandidates { get; } = Registry.Declare(name: "world.boot.surface.candidates", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Directed surface projection rays actually queried.</summary>
    public static WorkKind SurfaceRays { get; } = Registry.Declare(name: "world.boot.surface.rays", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Field gradients actually sampled for projected roots.</summary>
    public static WorkKind SurfaceNormals { get; } = Registry.Declare(name: "world.boot.surface.normals", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Projection roots rejected by the authored normal-facing threshold.</summary>
    public static WorkKind SurfaceSlopeRejected { get; } = Registry.Declare(name: "world.boot.surface.slope-rejected", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Projection rays without a proven surface and normal.</summary>
    public static WorkKind SurfaceMissed { get; } = Registry.Declare(name: "world.boot.surface.missed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Accepted projected static occurrences, including reflected copies.</summary>
    public static WorkKind SurfaceAccepted { get; } = Registry.Declare(name: "world.boot.surface.accepted", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Projected occurrence plans derived after a cache miss.</summary>
    public static WorkKind SurfacePlans { get; } = Registry.Declare(name: "world.boot.surface.plans", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Named contact-surface programs derived after a dependency change.</summary>
    public static WorkKind SurfaceFields { get; } = Registry.Declare(name: "world.boot.surface.fields", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Canonical occurrence/identity array payload created; not live or process memory.</summary>
    public static WorkKind StampPayloadBytes { get; } = Registry.Declare(name: "world.boot.stamp.payload-created", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the presentation manifests compiled, one per document instance a reader asks
    /// for.</summary>
    public static WorkKind ManifestCompiles { get; } = Registry.Declare(name: "world.boot.manifest.compiles", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the document parts a manifest compile walked: a direct member of the definition,
    /// or a placement, look or creation row, that no earlier compile met.</summary>
    public static WorkKind ManifestPartsWalked { get; } = Registry.Declare(name: "world.boot.manifest.parts-walked", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the document parts a manifest compile replayed from an earlier compile that met
    /// the same instance, without walking it.</summary>
    public static WorkKind ManifestPartsReplayed { get; } = Registry.Declare(name: "world.boot.manifest.parts-replayed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the placement frames a frame table composes from a row's authored transform
    /// and its parent's frame.</summary>
    public static WorkKind PlacementFramesComposed { get; } = Registry.Declare(name: "world.boot.placement-frames.composed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the placement frames a frame table carries from an earlier table: the same row
    /// instance under the same parent row, parent frame and seed.</summary>
    public static WorkKind PlacementFramesCarried { get; } = Registry.Declare(name: "world.boot.placement-frames.carried", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the state arenas a world builds from a document's state section: a server's
    /// arena or its prepared replacement, a seed view declarations are read through, a derived board's recompute, a
    /// settlement's seed, a compose or transform scratch store, and a client's state mirror.</summary>
    public static WorkKind ArenaBuilds { get; } = Registry.Declare(name: "world.boot.arena-builds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the <see cref="ArenaBuilds"/> that are a seed view of a state section no earlier
    /// read built (<c>WorldStateReader.Seed</c>).</summary>
    public static WorkKind ArenaSeedBuilds { get; } = Registry.Declare(name: "world.boot.arena-builds.seed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the <see cref="ArenaBuilds"/> that are a client state view's, one for each
    /// delivered document it could not reload in place.</summary>
    public static WorkKind ArenaViewBuilds { get; } = Registry.Declare(name: "world.boot.arena-builds.view", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the <see cref="ArenaBuilds"/> that are an authority's live arena or its prepared
    /// replacement.</summary>
    public static WorkKind ArenaInstallBuilds { get; } = Registry.Declare(name: "world.boot.arena-builds.install", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the <see cref="ArenaBuilds"/> that are scratch: a compose or transform store, a
    /// settlement's seed.</summary>
    public static WorkKind ArenaScratchBuilds { get; } = Registry.Declare(name: "world.boot.arena-builds.scratch", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the delivered documents a client state view could not reload in place because
    /// the new state section does not share the held one's declaration lists.</summary>
    public static WorkKind ArenaReloadsRefusedDeclarations { get; } = Registry.Declare(name: "world.boot.arena-reloads-refused.declarations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the delivered documents a client state view could not reload in place because
    /// the new catalog does not have the held one's shape.</summary>
    public static WorkKind ArenaReloadsRefusedCatalog { get; } = Registry.Declare(name: "world.boot.arena-reloads-refused.catalog", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the delivered documents a client state view could not reload in place because
    /// the new section holds another number of rows.</summary>
    public static WorkKind ArenaReloadsRefusedRows { get; } = Registry.Declare(name: "world.boot.arena-reloads-refused.rows", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the delivered documents a client state view could not reload in place because
    /// the kept arena refused the changed rows.</summary>
    public static WorkKind ArenaReloadsRefusedLoad { get; } = Registry.Declare(name: "world.boot.arena-reloads-refused.load", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the rows a client's state view reloads into the arena it keeps, in place of a
    /// build, when a document over the same catalog replaces only some rows.</summary>
    public static WorkKind ArenaRowReloads { get; } = Registry.Declare(name: "world.boot.arena-row-reloads", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the full installs of a live document: the rules recompiled and the arena, the
    /// fields and the screens reconciled against the candidate, with or without the population's rebuild.</summary>
    public static WorkKind FullInstalls { get; } = Registry.Declare(name: "world.boot.full-installs", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the installs of a live document that moved state values alone, keeping every
    /// compiled product.</summary>
    public static WorkKind ValueInstalls { get; } = Registry.Declare(name: "world.boot.value-installs", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the installs of a live document that changed only what presentation reads,
    /// keeping the arena, every compiled product and the population.</summary>
    public static WorkKind PresentationInstalls { get; } = Registry.Declare(name: "world.boot.presentation-installs", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the undos that installed narrowly, as the value or presentation install a reload of
    /// the same change takes (or nothing, when the undo moved nothing the session holds), keeping the arena and every
    /// compiled product; an undo that installs the replayed document whole counts a full install instead.</summary>
    public static WorkKind UndoNarrowInstalls { get; } = Registry.Declare("world.boot.undo-narrow-installs", "count", WorkClass.Deterministic);
    /// <summary>Gets the kind counting the keyed rows a journal patch's replay read into the document model: one per row
    /// a changed member held when it was read whole, and one per row a keyed replay merged or added.</summary>
    public static WorkKind PatchRowsRead { get; } = Registry.Declare("world.boot.patch-rows-read", "count", WorkClass.Deterministic);
    /// <summary>Gets the kind counting host pump calls with an enabled source watch.</summary>
    public static WorkKind WatchPumps { get; } = Registry.Declare("world.boot.watch-pumps", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting source input stamp queries on the host pump.</summary>
    public static WorkKind WatchStampReads { get; } = Registry.Declare("world.boot.watch-stamp-reads", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting source input queries that read file contents or directory listings.</summary>
    public static WorkKind WatchContentReads { get; } = Registry.Declare("world.boot.watch-content-reads", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting presentation-row deliveries to local or replica clients, one per recipient per
    /// install, so rows delivered over deliveries reads the rows each recipient received.</summary>
    public static WorkKind PresentationDeliveries { get; } = Registry.Declare("world.boot.presentation-deliveries", "count", WorkClass.Deterministic);
    /// <summary>Gets the kind counting the file and directory stamps a reload's preparation read through the compile
    /// input door, as the reload's own flow reads them (<c>Puck.Assets.CompileInputs.Measure</c>): what proving its
    /// sources and held compositions still stand cost it.</summary>
    public static WorkKind CompileStampReads { get; } = Registry.Declare("world.boot.compile-stamp-reads", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the file contents a reload's preparation read and the directories it listed
    /// through the compile input door, as the reload's own flow reads them.</summary>
    public static WorkKind CompileContentReads { get; } = Registry.Declare("world.boot.compile-content-reads", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting creation and shade rows delivered to local or replica clients.</summary>
    public static WorkKind PresentationRowsDelivered { get; } = Registry.Declare("world.boot.presentation-rows-delivered", "count", WorkClass.Deterministic);
    /// <summary>Gets the kind counting the compact row payload bytes a wire encoder wrote for a replica in another
    /// process; a delivery in the process hands the rows themselves and carries none.</summary>
    public static WorkKind PresentationBytesDelivered { get; } = Registry.Declare("world.boot.presentation-bytes-delivered", "bytes", WorkClass.Deterministic);
    /// <summary>Gets the kind counting the whole-state primer snapshots session observers were handed after their
    /// admission's own: a cut's new generation, a resumed span or a replaced document whose delivery could not be
    /// completed by the rows it owed.</summary>
    public static WorkKind SessionPrimers { get; } = Registry.Declare("world.boot.session-primers", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the cells those primers carried before each observer's disclosure filtered
    /// them.</summary>
    public static WorkKind SessionPrimerCells { get; } = Registry.Declare("world.boot.session-primer-cells", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the cells every snapshot handed a session observer carried, primers and ticks
    /// alike, after its disclosure.</summary>
    public static WorkKind SessionCellsDelivered { get; } = Registry.Declare("world.boot.session-cells-delivered", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the body entries every snapshot handed a session observer carried.</summary>
    public static WorkKind SessionEntriesDelivered { get; } = Registry.Declare("world.boot.session-entries-delivered", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the snapshots a session stream delivered nothing for because its observer
    /// presents the image of another stream disclosed alike (<c>WorldImageClasses</c>).</summary>
    public static WorkKind SessionSnapshotsFollowed { get; } = Registry.Declare("world.boot.session-snapshots-followed", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the hand-offs an authority's outbox recorded for its collect instead of making:
    /// deliveries to sinks that receive on the host loop, and the callbacks routed through it.</summary>
    public static WorkKind OutboxRecords { get; } = Registry.Declare("world.boot.outbox-records", "count", WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes the outbox copied out of the memory recorded deliveries lent.</summary>
    public static WorkKind OutboxBytesCopied { get; } = Registry.Declare("world.boot.outbox-bytes-copied", "bytes", WorkClass.Pacing);
    /// <summary>Gets the kind counting the installs that judged the compiled products against the parts of the
    /// document they were built from: a full install of a mutation or a reload, an undo, and a presentation install
    /// fitting the render envelope.</summary>
    public static WorkKind ProductPlans { get; } = Registry.Declare(name: "world.boot.product-plans", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the render envelope fits an install ran because a part the last fit read
    /// changed.</summary>
    public static WorkKind EnvelopeFits { get; } = Registry.Declare(name: "world.boot.envelope-fits", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the solid field builds an install ran because a part the field was built from
    /// changed.</summary>
    public static WorkKind SolidBuilds { get; } = Registry.Declare(name: "world.boot.solid-builds", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the addon host preparations an install ran because a part the last one read
    /// changed.</summary>
    public static WorkKind AddonPrepares { get; } = Registry.Declare(name: "world.boot.addon-prepares", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the machine host preparations an install ran because a part the last one read
    /// changed.</summary>
    public static WorkKind MachinePrepares { get; } = Registry.Declare(name: "world.boot.machine-prepares", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind counting the population rebuilds an install ran because a part the population was built
    /// from changed, or it received a new solid field.</summary>
    public static WorkKind PopulationRebuilds { get; } = Registry.Declare(name: "world.boot.population-rebuilds", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the kind summing the wall time installs spent fitting the render envelope.</summary>
    public static WorkKind EnvelopeMicroseconds { get; } = Registry.Declare(name: "world.boot.envelope-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind summing the wall time installs spent building the solid field contact reads.</summary>
    public static WorkKind SolidMicroseconds { get; } = Registry.Declare(name: "world.boot.solid-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind summing the wall time installs spent preparing the addon host.</summary>
    public static WorkKind AddonMicroseconds { get; } = Registry.Declare(name: "world.boot.addon-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind summing the wall time installs spent preparing the machine host.</summary>
    public static WorkKind MachineMicroseconds { get; } = Registry.Declare(name: "world.boot.machine-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind summing the wall time installs spent swapping the definition in and rebuilding the rules,
    /// the population and the other runtime products it rebuilds.</summary>
    public static WorkKind InstallMicroseconds { get; } = Registry.Declare(name: "world.boot.install-microseconds", unit: "microseconds", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the state-bound document values a rewrite replaced with a resolved, bound or
    /// flattened copy (<see cref="WorldStateDocumentValues"/>), each on a copied path; a value a server already bound
    /// is kept and counts nothing.</summary>
    public static WorkKind DocumentValueCopies { get; } = Registry.Declare(name: "world.boot.document-value-copies", unit: "count", workClass: WorkClass.Deterministic);
    /// <summary>Gets the number of edited layers whose unchanged namespace walk was proved by comparing the changed root members.</summary>
    public static WorkKind CompositionWalksShared { get; } = Registry.Declare("world.boot.composition-walks-shared", "count", WorkClass.Pacing);
    /// <summary>Gets the number of document literals re-emitted from a proved source edit without lowering the surrounding statements.</summary>
    public static WorkKind CompiledLiterals { get; } = Registry.Declare("world.boot.compiled-literals", "count", WorkClass.Pacing);

    /// <summary>Gets the number of root declarations submitted to lowering, including their local bindings.</summary>
    public static WorkKind DeclarationsLowered { get; } = Registry.Declare("world.boot.declarations-lowered", "count", WorkClass.Pacing);
    /// <summary>Gets the number of expanded root declarations sent to the emitter, excluding lexical bindings.</summary>
    public static WorkKind DeclarationsEmitted { get; } = Registry.Declare("world.boot.declarations-emitted", "count", WorkClass.Pacing);

    /// <summary>Gets the ledger's kinds, in the order a report lists them.</summary>
    public static ReadOnlySpan<WorkKind> Kinds =>
        Registry.Kinds;

    /// <summary>Initializes a new instance of the <see cref="WorldBootWork"/> class, every kind at zero.</summary>
    public WorldBootWork() : base(counters: new(
        kinds: Kinds,
        name: SourceName
    )) { }

    /// <summary>Makes <paramref name="work"/> the ledger the calling flow and every flow it starts count into until
    /// the returned scope is disposed, which restores the ledger the flow counted into before.</summary>
    /// <param name="work">The ledger to count into.</param>
    /// <returns>The scope that ends the attribution.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    public static Puck.Abstractions.AmbientScope<WorldBootWork?> Attribute(WorldBootWork work) {
        ArgumentNullException.ThrowIfNull(argument: work);

        return Puck.Abstractions.AmbientScope<WorldBootWork?>.Enter(slot: Attributed, value: work);
    }
    /// <summary>Attributes document and composition work to source compilation until the returned scope ends.
    /// Nested compiles preserve their enclosing attribution.</summary>
    /// <returns>The scope that restores the calling flow's previous compilation attribution.</returns>
    public static Puck.Abstractions.AmbientScope<bool> AttributeCompilation() => Puck.Abstractions.AmbientScope<bool>.Enter(slot: Compiling, value: true);
    /// <summary>Counts one unit of <paramref name="kind"/> into <see cref="Current"/>.</summary>
    /// <param name="kind">One of this ledger's kinds.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not one of <see cref="Kinds"/>.</exception>
    public static void Count(WorkKind kind) =>
        Count(amount: 1L, kind: kind);
    /// <summary>Counts <paramref name="amount"/> units of <paramref name="kind"/> into <see cref="Current"/>.</summary>
    /// <param name="kind">One of this ledger's kinds.</param>
    /// <param name="amount">The non-negative amount of work.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not one of <see cref="Kinds"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="amount"/> is negative.</exception>
    public static void Count(WorkKind kind, long amount) =>
        Current.Add(amount: amount, kind: (Compiling.Value ? CompilationKind(kind: kind) : kind));

    private static WorkKind CompilationKind(WorkKind kind) => ((kind == DocumentsRead) ? CompileDocumentsRead
        : ((kind == Compositions) ? CompileCompositions
        : ((kind == CompositionsShared) ? CompileCompositionsShared
        : kind)));

    /// <summary>Adds <paramref name="amount"/> units of <paramref name="kind"/>. Several flows may count at once.</summary>
    /// <param name="kind">One of this ledger's kinds.</param>
    /// <param name="amount">The non-negative amount of work.</param>
    /// <exception cref="ArgumentException"><paramref name="kind"/> is not one of <see cref="Kinds"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="amount"/> is negative.</exception>
    public void Add(WorkKind kind, long amount) =>
        Counters.Add(
            amount: amount,
            kind: kind
        );

    // The process ledger sizes itself from Kinds, so it is built only once every kind exists, whatever order the
    // members are declared in.
    private static class Shared {
        internal static readonly WorldBootWork Ledger = new();
    }
}
