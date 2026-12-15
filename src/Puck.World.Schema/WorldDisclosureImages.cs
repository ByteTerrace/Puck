using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Documents;
using Puck.Assets;
using Puck.Maths;

namespace Puck.World;

/// <summary>World-owned row images and the disclosed definitions composed from them.
/// <para>What an audience is disclosed of a row is read from the store and one <see cref="RowMask"/>, the audience's
/// answers about that row, and from nothing else about the audience: one pass (<see cref="Pass"/>) writes the
/// canonical bytes of what the mask discloses and builds the image they describe, over one walk of the row
/// (<see cref="WorldStateDisclosure.VisitRow"/>). Only this table can make a mask. It asks an audience for one in
/// <see cref="Reading"/> and shares a row's composition between two audiences only when their masks for the row are
/// equal, byte for byte. A composition is the bytes' digest, which costs no allocation and is all a steady tick asks
/// for, and the image, built from the store only when a delivery carries it and dropped whenever the composition is
/// written again. An image is never found by a digest: an audience is handed the one built from the store under its
/// own mask, and a digest decides only whether a stream is sent a row again.</para>
/// <para>A row is read through an <see cref="AudienceKey"/>, which names the view it was taken for, so no caller
/// pairs one view with another's audience; a key taken before the store moved is taken again where it is used, which
/// also brings the table current to a replaced arena or policy index. While a journal scope is open nothing the
/// table keeps is read or written (<see cref="Unsettled"/>). A row every audience reads whole has one
/// composition.</para></summary>
public sealed partial class WorldDisclosureImages {
    /// <summary>The name a counters report heads this table's monotonic work with.</summary>
    public const string SourceName = "world.disclosure";
    /// <summary>Gets the kind counting row images composed.</summary>
    public static WorkKind RowCompositions { get; } = new(name: "world.disclosure.row-compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the canonical bytes of the row images composed.</summary>
    public static WorkKind RowBytes { get; } = new(name: "world.disclosure.row-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting cached row images a key proof kept across a write.</summary>
    public static WorkKind RowSkips { get; } = new(name: "world.disclosure.row-skips", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting rebuilds of the policy dependency index, each of which drops every cached image.</summary>
    public static WorkKind IndexRebuilds { get; } = new(name: "world.disclosure.index-rebuilds", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting disclosed definitions composed from the whole document.</summary>
    public static WorkKind DefinitionCompositions { get; } = new(name: "world.disclosure.definition-compositions", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the bytes serialized to identify disclosed definitions: a whole composition's
    /// document less its rows, and each row's cell-free declaration and storage.</summary>
    public static WorkKind DefinitionBytes { get; } = new(name: "world.disclosure.definition-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting digest bytes hashed into segments and the final disclosed definition identity.</summary>
    public static WorkKind IdentityBytes { get; } = new(name: "world.disclosure.identity-bytes", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the rows whose versions a pass read to find the ones that changed: each window's
    /// start, and each audience's definition and frame check.</summary>
    public static WorkKind RowVisits { get; } = new(name: "world.disclosure.row-visits", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting row images built from the store for a delivery to carry: a composition whose
    /// content stands builds none.</summary>
    public static WorkKind RowImages { get; } = new(name: "world.disclosure.row-images", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the passes that checked every row of an audience's definition because the arena
    /// could not name the rows that moved since the audience was last brought current: every version was reset at
    /// once, or the definition was held against another arena.</summary>
    public static WorkKind FullScans { get; } = new(name: "world.disclosure.full-scans", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting placement rows adopted through a proven holding-only move.</summary>
    public static WorkKind HoldingRows { get; } = new(name: "world.disclosure.holding-rows", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting placement projections composed for a view's door (<see cref="WorldRecipientView.Placements"/>);
    /// a reading whose inputs stand is answered from the table and counts nothing.</summary>
    public static WorkKind PlacementReadings { get; } = new(name: "world.disclosure.placement-readings", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting walks of every arena row to derive the policy dependency index again.</summary>
    public static WorkKind IndexWalks { get; } = new(name: "world.disclosure.index-walks", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting reads of the table made while a journal scope is open on its store, each of which
    /// keeps nothing it reads.</summary>
    public static WorkKind UnsettledReads { get; } = new(name: "world.disclosure.unsettled-reads", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting scene identities read again from their rows because something they were taken
    /// at moved; an identity whose inputs stand is answered from the table and counts nothing.</summary>
    public static WorkKind SceneReadings { get; } = new(name: "world.disclosure.scene-readings", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Gets the kind counting the placement rows a replica stream's placement delivery compared with the rows
    /// it holds (<see cref="TryAdvancePlacements"/>): the ordinals the holding edits since its last delivery replaced,
    /// or every row when its placements were composed afresh.</summary>
    public static WorkKind PlacementVisits { get; } = new(name: "world.disclosure.placement-visits", unit: "count", workClass: WorkClass.Pacing);
    private static readonly WorkKind[] WorkKindOrder = [RowCompositions, RowBytes, RowSkips, IndexRebuilds, DefinitionCompositions, DefinitionBytes, IdentityBytes, RowVisits, RowImages, FullScans, HoldingRows, PlacementReadings, IndexWalks, UnsettledReads, SceneReadings, PlacementVisits];

    // One audience's disclosed definition. Between whole compositions it changes only row by row: a keyed write changes
    // a row's cells, which its image carries, and every other write moves the arena's DisclosureRevision, after which a
    // changed row's skeleton (its declaration and storage, cells removed) is derived again. Everything else in the
    // document (the frame) moves with the source, the audience or a withheld row the placements read. A source reached
    // by holdings moves and value installs alone (TryReadSourceRun) can keep the current projection, the moved rows
    // taking their new masks. Identity commits to the frame and the tree of disclosed images
    // and skeletons. A withheld replica row still has a disclosed declaration and a redacted image.
    // FrameOf reads canonical bytes only when an identity is first asked for, so a console read of a section through
    // a seat's view composes rows and skeletons without serializing the frame. It keeps each row's digest and no
    // image: the document's cells are built when the document is asked for (Definition).
    private sealed class AudienceDefinition(WorldDefinition source, WorldDefinition composed, WorldDefinition frame,
        WorldStateDisclosure.DisclosedFields? fields, bool[] frameRows, WorldStateRow[] rows, ulong[] versions,
        ulong[] dependencies, long revision, SegmentedDigest<Sha256Digest> digests, WorkCounterSet work) {
        public WorldDefinition Source { get; private set; } = source;
        public WorldDefinition Composed { get; private set; } = composed;
        private WorldStateSection? FrameState { get; } = frame.StateRaw;
        // The composed document less its rows, whose digest fills the frame slot once (FrameOf); released once digested.
        public WorldDefinition? FrameDocument { get; private set; } = frame;
        public WorldStateDisclosure.DisclosedFields? Fields { get; } = fields;
        public bool[] FrameRows { get; } = frameRows;
        // The ordinals FrameRows marks, in row order: the only rows whose images can move the frame.
        public int[] FrameRowOrdinals { get; } = [.. Enumerable.Range(0, frameRows.Length).Where(row => frameRows[row])];
        public WorldStateRow[] Rows { get; } = rows;
        public ulong[] Versions { get; } = versions;
        public ulong[] Dependencies { get; } = dependencies;
        // Each row's structure version when its skeleton was last derived.
        public ulong[] Structures { get; init; } = [];
        public long Revision { get; set; } = revision;
        // The arena whose rows Versions and Dependencies describe, and the place in its version moves they are current
        // to: a row that has not moved since then, and that depends on none that has, stands as recorded.
        public StateArena? Arena { get; set; }
        public long MovesRead { get; set; } = -1L;
        // The arena and the place in its version moves at which every frame row was last proven to hold the image it
        // was composed with (FrameRowsMoved): a frame row neither moved since, nor depending on a row that did, holds.
        public StateArena? FrameArena { get; set; }
        public long FramePlace { get; set; } = -1L;
        private Sha256Digest m_identity;
        private bool m_identityStale = true;
        // Only FrameOf completes a frame. The row count binds the shape of the ordered digest tree to the identity.
        public Sha256Digest Identity {
            get {
                if (FrameDocument is not null) { throw new InvalidOperationException("The frame digest is taken before the identity is read."); }
                if (m_identityStale) {
                    Span<byte> content = stackalloc byte[sizeof(int) + (2 * Sha256Digest.SizeInBytes)];
                    BinaryPrimitives.WriteInt32LittleEndian(content, Rows.Length);
                    FrameDigest.CopyTo(content[sizeof(int)..]);
                    digests.Root.CopyTo(content[(sizeof(int) + Sha256Digest.SizeInBytes)..]);
                    work.Add(IdentityBytes, content.Length);
                    m_identity = Sha256Digest.Compute(content);
                    m_identityStale = false;
                }
                return m_identity;
            }
        }
        // FillFrame changes only the frame. Row changes invalidate the paths from their own digest slots.
        public Sha256Digest FrameDigest { get; private set; }
        public ContentPin Frame { get; private set; }
        // The frame's digest less its placements section: two frames that agree here differ in their placements alone.
        public ContentPin Rest { get; private set; }
        public ContentPin? BeforeAppearance { get; private set; }
        public Sha256Digest? BeforeAppearanceIdentity { get; private set; }
        public WorldDefinition? Disclosed { get; set; }
        public bool Dirty { get; set; }
        public int PlacementOrdinal(WorldPlacement previous, int sourceOrdinal) {
            if (ReferenceEquals(Composed.PlacementRowsRaw, Source.PlacementRowsRaw)) { return sourceOrdinal; }

            // The placement index follows holding-only edits. Its first-match rule proves
            // identity only when the composed ids are unique. Recompose on ambiguity.
            var rows = Composed.Placements;
            var index = WorldPlacementIndex.ById(placements: rows);
            return (((index.Count == rows.Count) && index.TryGetPosition(key: previous.Id, position: out var ordinal)) ? ordinal : -1);
        }

        public void AdoptHoldings(WorldDefinition next, IReadOnlyList<(int Row, WorldResponseHolding Holding)> projected) {
            BeforeAppearance = null;
            Composed = ReferenceEquals(Composed.PlacementsRaw, Source.PlacementsRaw)
                ? Composed with { PlacementsRaw = next.PlacementsRaw }
                : Composed.WithPlacementHoldings(projected);
            Source = next;
            FrameDocument = Composed with { StateRaw = FrameState };
            Disclosed = null;
        }

        public void AdoptAppearance(WorldDefinition next, ContentPin before) {
            BeforeAppearance = before;
            BeforeAppearanceIdentity = Identity;
            var graceChanged = Source.Population.ReconnectGraceSeconds != next.Population.ReconnectGraceSeconds;
            Source = next;
            Composed = Refresh(Composed);
            FrameDocument = Composed with { StateRaw = FrameState };
            if (Disclosed is { } held) { Disclosed = Refresh(held); }

            WorldDefinition Refresh(WorldDefinition document) => document with {
                CreationsRaw = next.CreationsRaw,
                ShadesRaw = next.ShadesRaw,
                Metadata = next.Metadata,
                PopulationRaw = graceChanged && document.PopulationRaw is { } population
                    ? population with { ReconnectGraceSeconds = next.Population.ReconnectGraceSeconds }
                    : document.PopulationRaw,
            };
        }
        public void AdoptValues(WorldDefinition next) => Source = next;

        // The row each disclosed document carried last, with the digest of the skeleton and the image cells it was built
        // from, carried over when the audience's definition is composed again (Inherit). A row whose skeleton digest and
        // image stand is handed out as the same instance, so a reader reloads only the rows that moved
        // (WorldDocumentStateView keeps its arena for a section whose other rows are the instances it holds).
        private WorldStateRow?[] m_disclosedRows = [];
        private Sha256Digest[] m_disclosedSkeletons = [];
        private object?[] m_disclosedCells = [];

        public void Inherit(AudienceDefinition? previous) {
            if ((previous is null) || (previous.m_disclosedRows.Length != Rows.Length)) { return; }
            m_disclosedRows = previous.m_disclosedRows;
            m_disclosedSkeletons = previous.m_disclosedSkeletons;
            m_disclosedCells = previous.m_disclosedCells;
        }
        public WorldStateRow DisclosedRow(int row, IReadOnlyList<StateCell> cells) {
            var skeleton = digests[SkeletonSlot(row)];

            if (m_disclosedRows.Length != Rows.Length) {
                m_disclosedRows = new WorldStateRow?[Rows.Length];
                m_disclosedSkeletons = new Sha256Digest[Rows.Length];
                m_disclosedCells = new object?[Rows.Length];
            }
            if ((m_disclosedRows[row] is { } held) && (m_disclosedSkeletons[row] == skeleton) && ReferenceEquals(m_disclosedCells[row], cells)) {
                return held;
            }

            var built = (Rows[row] with { Cells = cells });

            m_disclosedRows[row] = built;
            m_disclosedSkeletons[row] = skeleton;
            m_disclosedCells[row] = cells;

            return built;
        }

        public static int ImageSlot(int row) => 2 * row;
        public static int SkeletonSlot(int row) => ImageSlot(row) + 1;
        public bool Holds(int slot, Sha256Digest digest) => digests[slot] == digest;
        public void Store(int slot, Sha256Digest digest) {
            if (!digests.Set(slot, digest)) { return; }
            BeforeAppearanceIdentity = null;
            m_identityStale = true;
            Dirty = true;
        }
        public void FillFrame(ReadOnlySpan<byte> digest, ReadOnlySpan<byte> rest) {
            FrameDigest = Sha256Digest.Of(digest);
            Frame = ContentPin.FromDigest(digest);
            Rest = ContentPin.FromDigest(rest);
            FrameDocument = null;
            m_identityStale = true;
        }
        public void Settle() {
            if (!Dirty) { return; }
            Disclosed = null; Dirty = false;
        }
    }
    private readonly WorkCounterSet m_work = new(name: SourceName, kinds: WorkKindOrder);
    private readonly System.Buffers.ArrayBufferWriter<byte> m_imageBytes = new();
    private readonly List<int> m_keyScratch = [];
    private byte[] m_maskScratch = [];
    private readonly List<int> m_movedScratch = [];
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_affectedScratch = new();
    // FrameRowsMoved's own, since it runs inside DefinitionFor between Current's reads; and TryAdvancePlacements'.
    private readonly List<int> m_frameMovedScratch = [];
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_frameAffectedScratch = new();
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_holdingOrdinals = new();
    private StateArena? m_exportArena;
    private StateRow?[] m_exports = [];
    /// <summary>Gets the table's monotonic work totals, an operator measurement like <see cref="Describe"/>.</summary>
    public IWorkCounterSource Work => m_work;
    private StateArena? m_arena;
    // The store's StateArena.PolicyGeneration the policy index was walked at; -1 before any walk.
    private long m_indexGeneration = -1;
    private long m_policyGeneration;
    // The generation of the policies the audience keys answer (one bit a policy, AudienceText), which a policy edit
    // advances; read after a view's audience is taken, which brings it current (WorldRecipientView.DisclosureClass).
    internal long PolicyGeneration => m_policyGeneration;
    private StateVisibility[] m_policies = [];
    private int[] m_policyReaderRows = [];
    private int[][] m_dependencies = [];
    // Prepare's scratch, refilled on every walk: each row's own policies, and one row's policies and dependencies.
    private HashSet<StateVisibility>?[] m_rowPolicies = [];
    private readonly HashSet<StateVisibility> m_policyScratch = [];
    private readonly HashSet<StateVisibility> m_rowPolicyScratch = [];
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_dependencyScratch = new();
    private int[][] m_dependents = [];
    private readonly Dictionary<(int Row, string Audience), Entry> m_rows = [];
    // Per row of the arena the table is current to: the composition every whole reader shares, the compositions of the
    // masks its cell-by-cell readers answer, and the keys it holds, as of the structure version they were read at.
    private Composition?[] m_whole = [];
    private List<Composition>?[] m_masked = [];
    private WorldRowMembers?[] m_members = [];
    private ulong[] m_memberStructures = [];
    private long m_window;
    private readonly Dictionary<string, AudienceDefinition> m_definitions = [];
    // A run of consecutive value installs: every definition in it differs from the one the run started at (Start, the
    // definition the first of them was installed over) in its state values alone.
    private sealed class ValueRun(WorldDefinition start) {
        public WeakReference<WorldDefinition> Start { get; } = new(target: start);
    }
    [SideTable(reason: "records consecutive accepted value installs on the live authority")]
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorldDefinition, ValueRun> m_valueSources = new();

    /// <summary>Registers two installed definitions whose state values alone differ.</summary>
    public void ContinueValues(WorldDefinition before, WorldDefinition after) =>
        m_valueSources.AddOrUpdate(after, m_valueSources.GetValue(before, static held => new ValueRun(start: held)));
    // The most installs a source run is followed back across (TryReadSourceRun).
    private const int SourceRunReach = 64;
    // TryReadSourceRun's answer: the placement rows the run's holdings moves changed.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_runRows = new();
    // Reads the installs that lead from a source an entry holds to the installed one, when every one of them is a value
    // install (ContinueValues) or a holdings move (WorldDefinition.WithPlacementHoldings), in any order and up to
    // SourceRunReach of them: into m_runRows, the placement rows the holdings moves changed (none for values alone). A
    // run of value installs is crossed at once, from its last definition to the one it started at. Each step keeps the
    // placements section, or replaces only the rows a holdings move names, so every other row of the installed source
    // is the very row the held source has.
    private bool TryReadSourceRun(WorldDefinition held, WorldDefinition current) {
        var rows = m_runRows;
        var at = current;

        rows.Clear();
        for (var steps = 0; (steps < SourceRunReach); steps++) {
            if (ReferenceEquals(objA: at, objB: held)) { return true; }
            if (m_valueSources.TryGetValue(key: at, value: out var run)) {
                // The held source in the same run differs in values alone.
                if (m_valueSources.TryGetValue(key: held, value: out var heldRun) && ReferenceEquals(objA: run, objB: heldRun)) {
                    return ReferenceEquals(objA: held.PlacementsRaw, objB: at.PlacementsRaw);
                }
                if (!run.Start.TryGetTarget(target: out var start) || !ReferenceEquals(objA: start.PlacementsRaw, objB: at.PlacementsRaw)) { break; }
                at = start;
                if (ReferenceEquals(objA: at, objB: held)) { return true; }
            }
            if (!at.TryReadHoldingMove(previous: out var previous, rows: out var moved)) { break; }
            foreach (var (row, _) in moved.Span) { _ = rows.Add(index: row); }
            at = previous;
        }
        rows.Clear();

        return false;
    }
    private ArenaChangedKeys? m_changes;
    private StateArena? m_windowArena;
    private ulong[] m_windowVersions = [];
    private readonly Dictionary<string, HashSet<int>> m_observationRows = new(StringComparer.Ordinal);
    private WorldDefinition? m_observationSource;
    private StateArena? m_observationArena;
    private long m_observationRevision;

    // The rows a projection delivers, shared by audiences whose policies answer alike. A restriction can change
    // membership through a clock's cell or its zones, so the selection stands only for this disclosure revision.
    internal HashSet<int> ObservationRows(WorldRecipientView view) {
        var source = view.Source;
        var arena = view.Arena;
        var observer = view.Observer;
        if (!Settled(arena)) {
            return WorldStateDisclosure.ObservationRows(arena, source.AuthoredState.Count, WorldProjection.PresentedRows(source), ref observer);
        }
        if (!ReferenceEquals(source, m_observationSource) || !ReferenceEquals(arena, m_observationArena) ||
            arena.DisclosureRevision != m_observationRevision) {
            m_observationRows.Clear();
            m_observationSource = source;
            m_observationArena = arena;
            m_observationRevision = arena.DisclosureRevision;
        }
        var audience = AudienceText(view);
        if (!m_observationRows.TryGetValue(audience, out var rows)) {
            rows = WorldStateDisclosure.ObservationRows(arena, source.AuthoredState.Count, WorldProjection.PresentedRows(source), ref observer);
            m_observationRows.Add(audience, rows);
        }
        return rows;
    }

    /// <summary>Gets the row compositions during the current tick, independent of recipient count.</summary>
    public long Compositions { get; private set; }
    /// <summary>Gets the canonical image bytes composed during the current tick.</summary>
    public long ComposedBytes { get; private set; }
    /// <summary>Gets the key changes proven irrelevant to a cached image during this tick.</summary>
    public long Skipped { get; private set; }
    /// <summary>Gets the whole disclosed definitions composed during the current tick, independent of recipient count.</summary>
    public long DefinitionsComposed { get; private set; }
    /// <summary>Starts the world's next disclosure window. The carrier accumulates its committed writes.</summary>
    /// <param name="changes">The carrier of the window's committed key changes.</param>
    public void BeginTick(ArenaChangedKeys changes) {
        m_changes = changes; m_windowArena = m_arena; Compositions = 0; ComposedBytes = 0; Skipped = 0; DefinitionsComposed = 0;
        m_window++;
        // Capture each row once, independently of audience count. Only an image at least this current is covered
        // by the new window's key proof; a throttled stream may have missed a write whose keys were just cleared. A
        // row whose version has not moved since the last capture holds the version captured then, so only the rows
        // the arena names as moved since are read again.
        if (m_windowArena is { } arena) {
            var moved = m_windowMoved;
            var place = m_windowPlace;

            moved.Clear();
            if (ReferenceEquals(m_windowPlaceArena, arena) && (m_windowVersions.Length == arena.Rows.Count) && arena.TryReadMoves(ref place, moved)) {
                // The feed names every layout row, lane rows past the declared ones included, which no window captures.
                foreach (var row in moved) { if ((uint)row < (uint)m_windowVersions.Length) { m_windowVersions[row] = arena.RowVersion(row); } }
                m_work.Add(RowVisits, moved.Count);
            } else {
                // Read before any row: a row that moves after this place is one the next window reads again.
                place = arena.MoveSequence;
                if (m_windowVersions.Length != arena.Rows.Count) { m_windowVersions = new ulong[arena.Rows.Count]; }
                for (var row = 0; row < m_windowVersions.Length; row++) { m_windowVersions[row] = arena.RowVersion(row); }
                m_work.Add(RowVisits, m_windowVersions.Length);
            }
            m_windowPlace = place;
            m_windowPlaceArena = arena;
        }
    }
    private readonly List<int> m_windowMoved = [];
    private long m_windowPlace = -1L;
    private StateArena? m_windowPlaceArena;
    /// <summary>Reports live shared image storage and current tick work, for the operator's budget.</summary>
    /// <returns>The one-line report.</returns>
    public string Describe() {
        var images = 0;
        var bytes = 0L;

        void Count(Composition? composition) {
            if (composition?.Image is { } image) { images++; bytes += image.Bytes; }
        }
        for (var row = 0; row < m_whole.Length; row++) {
            Count(composition: m_whole[row]);
            foreach (var composition in (m_masked[row] ?? [])) { Count(composition: composition); }
        }
        return $"disclosure images {images}, bytes {bytes}, tick compositions {Compositions}, composed bytes {ComposedBytes}, skipped {Skipped}, definitions {DefinitionsComposed}";
    }
    // Whether no journal scope is open on a store. Row versions and the disclosure revision settle when the outermost
    // scope commits, so while one is open the table reads the store as it stands and keeps nothing: no mask, digest,
    // image, definition, scene or placement reading it holds can be told current, and none is written, so a rewind
    // leaves the table as the scope found it. The policy index alone is exact inside a scope (Prepare).
    private static bool Settled(StateArena arena) => (arena.Journal.Scopes == 0);
    // Brings the policy index current to the view's store. The index is a function of the store's declared and cell
    // policies, the zones containing each row, the rows each row's advance nests on (the catalog's, whose adoption
    // moves the generation) and the rows a policy reads its readers from, every one of which moves
    // StateArena.PolicyGeneration when it can change, inside an open scope and on a rewind as on a commit, and the
    // generation never repeats: an index taken at the store's current generation is the index a walk would derive now,
    // so a recipient is never judged by policies the store no longer holds, and the walk runs only when one could have
    // changed.
    private void Prepare(WorldRecipientView view) {
        if (!Settled(view.Arena)) { m_work.Count(UnsettledReads); }
        var arena = view.Arena;
        if (ReferenceEquals(m_arena, arena) && (m_indexGeneration == arena.PolicyGeneration)) { return; }
        var sameArena = ReferenceEquals(m_arena, arena);
        m_arena = arena; m_indexGeneration = arena.PolicyGeneration;
        m_work.Count(IndexWalks);
        var count = arena.Rows.Count;
        // What the table holds per row describes one arena's rows: another arena, or another number of rows, starts it
        // empty. A relayout that keeps the count restarts every version, which every per-row record is checked against.
        if (!sameArena || (m_whole.Length != count)) {
            m_whole = new Composition?[count];
            m_masked = new List<Composition>?[count];
            m_members = new WorldRowMembers?[count];
            m_memberStructures = new ulong[count];
        }
        // Each row's own policies, its declaration's and every cell's, in sets this table keeps and refills.
        if (m_rowPolicies.Length != count) { m_rowPolicies = new HashSet<StateVisibility>?[count]; }
        for (var row = 0; row < count; row++) {
            var set = m_rowPolicies[row];
            set?.Clear();
            if (arena.Rows[row].Visibility is { } policy) { (set ??= m_rowPolicies[row] = []).Add(policy); }
            if (!arena.HasCellVisibility(row)) { continue; }
            var cursor = 0;
            while (arena.TryNextCell(row, ref cursor, out var key)) { if (arena.Visibility(row, key) is { } cell) { (set ??= m_rowPolicies[row] = []).Add(cell); } }
        }
        // Cached images and definitions are keyed by policy bit positions and checked against row and dependency
        // versions, so they hold while the index they were built under is the same; a row whose dependencies stand
        // keeps its array, so a walk that changes no policy allocates nothing. Each row's dependencies are gathered in
        // a marked set, so the walk costs the zones and policies it reads, never their square.
        var policies = m_policyScratch;
        policies.Clear();
        var dependencies = (sameArena && (m_dependencies.Length == count)) ? m_dependencies : new int[count][];
        var rowSet = m_rowPolicyScratch;
        var rowDependencies = m_dependencyScratch;
        for (var row = 0; row < count; row++) {
            rowSet.Clear(); rowDependencies.Clear();
            foreach (var policy in arena.Catalog.ReadPolicies(row)) {
                if (policy.Row != row) { _ = rowDependencies.Add(policy.Row); }
                if (m_rowPolicies[policy.Row] is { } own) { rowSet.UnionWith(own); }
            }
            foreach (var policy in rowSet) {
                policies.Add(policy);
                if (arena.Catalog.ReadersOf(policy) is { IsValid: true } source) { _ = rowDependencies.Add(source.Ordinal); }
            }
            rowDependencies.Sort();
            if (ReferenceEquals(dependencies, m_dependencies) && rowDependencies.Members.SequenceEqual(m_dependencies[row])) { continue; }
            if (ReferenceEquals(dependencies, m_dependencies)) { dependencies = [.. m_dependencies]; }
            dependencies[row] = rowDependencies.Members.ToArray();
        }
        // A policy keeps its bit while the set of policies is the same, whatever order the walk met them in, so a walk
        // after members only moved within a row answers every audience with the key it held.
        var samePolicies = sameArena && (policies.Count == m_policies.Length);
        if (samePolicies) {
            foreach (var policy in m_policies) { if (!policies.Contains(policy)) { samePolicies = false; break; } }
        }
        if (samePolicies && ReferenceEquals(dependencies, m_dependencies)) { return; }
        if (!samePolicies) { m_policies = [.. policies]; }
        m_policyGeneration++;
        var readerRows = new SortedSet<int>();
        foreach (var policy in m_policies) {
            if (arena.Catalog.ReadersOf(policy) is { IsValid: true } source) { readerRows.Add(source.Ordinal); }
        }
        m_policyReaderRows = [.. readerRows];
        m_dependencies = dependencies;
        var dependents = new List<int>[arena.Rows.Count];
        for (var row = 0; row < dependents.Length; row++) { dependents[row] = []; }
        for (var row = 0; row < dependencies.Length; row++) { foreach (var source in dependencies[row]) { dependents[source].Add(row); } }
        m_dependents = [.. dependents.Select(rows => rows.ToArray())];
        m_rows.Clear(); m_definitions.Clear(); m_placementReadings.Clear(); m_scenes.Clear();
        m_work.Count(IndexRebuilds);
    }
    // Dependency versions are compared as an exact tuple through a monotone sum: versions only increase within this
    // arena, whose replacement clears the table.
    private ulong DependencyVersions(StateArena arena, int row) {
        var dependencies = 0UL;
        foreach (var dependency in m_dependencies[row]) { dependencies = checked(dependencies + arena.RowVersion(dependency)); }
        return dependencies;
    }
    // A row's version and its dependencies' versions (containing zones and the rows its policies read readers from),
    // folded as DependencyVersions folds them: while both stand, nothing a policy answers about the row can have moved
    // under an unchanged audience key.
    internal (ulong Row, ulong Dependencies) Versions(WorldRecipientView view, int row) {
        Prepare(view);
        var arena = view.Arena;
        return (arena.RowVersion(row), DependencyVersions(arena, row));
    }
    // Adds the authored rows whose image the changed rows can move (each row and the rows whose policies read it) to
    // affected, unordered.
    internal void Affected(WorldRecipientView view, ReadOnlySpan<int> rows, Puck.Abstractions.Collections.MarkedIndexSet affected) {
        Prepare(view);
        AddAffected(rows, view.Source.AuthoredState.Count, affected);
    }
    // Each changed row that is authored, and every authored row whose policies read a changed row (authored or not),
    // each once: the set's marks are what keep a row many changes name from being visited once per change.
    private void AddAffected(ReadOnlySpan<int> rows, int authored, Puck.Abstractions.Collections.MarkedIndexSet affected) {
        foreach (var row in rows) {
            if ((uint)row < (uint)authored) { affected.Add(row); }
            if ((uint)row >= (uint)m_dependents.Length) { continue; }
            foreach (var dependent in m_dependents[row]) {
                if (dependent < authored) { affected.Add(dependent); }
            }
        }
    }
    private string AudienceText(WorldRecipientView view) {
        Prepare(view);
        var arena = view.Arena;
        var settled = Settled(arena);
        var unrestricted = view.Unrestricted;
        var ceilingKey = view.Observes ? (char)('1' + (int)view.Ceiling) : '0';
        var readerVersions = 0UL;

        foreach (var row in m_policyReaderRows) { readerVersions = checked(readerVersions + arena.RowVersion(row)); }
        if (settled && (view.AudienceKey is { } cached) && ReferenceEquals(view.AudienceArena, arena) &&
            (view.AudiencePolicyGeneration == m_policyGeneration) && (view.AudienceReaderVersions == readerVersions) &&
            (view.AudienceCeilingKey == ceilingKey) && (view.AudienceUnrestricted == unrestricted)) {
            return cached;
        }
        var observer = view.ObserverAs(unrestricted);
        var length = (m_policies.Length + 2);
        var key = ((length <= 512) ? stackalloc char[length] : new char[length]);
        key[0] = ceilingKey;
        // An authority reads storage bookkeeping even on a declaration that can withhold cells. A recipient
        // admitted by every current policy still does not, so their definition caches cannot share a class.
        key[1] = unrestricted ? '1' : '0';
        for (var index = 0; index < m_policies.Length; index++) { key[index + 2] = observer.Allows(m_policies[index]) ? '1' : '0'; }
        // The key is a function of the answers alone, so a view whose answers stand keeps the string it was handed.
        var text = ((view.AudienceKey is { } held) && key.SequenceEqual(held)) ? held : new string(key);
        if (settled) {
            view.AudienceKey = text;
            view.AudienceArena = arena;
            view.AudiencePolicyGeneration = m_policyGeneration;
            view.AudienceReaderVersions = readerVersions;
            view.AudienceCeilingKey = ceilingKey;
            view.AudienceUnrestricted = unrestricted;
        }
        return text;
    }
    // The content identity of the recipient's disclosed definition. Two documents that disclose the same frame, rows and
    // row observations share it; work follows the rows that changed since the audience's last read.
    internal Sha256Digest DefinitionIdentity(WorldRecipientView view) {
        var entry = Current(view);
        _ = FrameOf(entry);
        return entry.Identity;
    }
    // The entry's frame identity, digesting the composed document less its rows the first time any identity is asked for.
    // A frame is digested in three parts: its placements section, its state section (rows already removed) and everything
    // else. A composition differs from its source only in those two sections (DiscloseDocument re-deals placements and
    // projects field lattices, nothing more). The rest shares its digest across holding moves and audiences. The
    // sections have their own digests, and the placement section reuses the canonical digest of each retained row.
    private ContentPin FrameOf(AudienceDefinition entry) {
        if (entry.FrameDocument is { } frame) {
            var basis = frame with { PlacementsRaw = null, StateRaw = null, CreationsRaw = null, ShadesRaw = null };
            if (!basis.Equals(m_frameBaseOf)) {
                var members = WorldDefinitionMembers.Of(basis, m_frameBaseOf, out var written);

                m_work.Add(DefinitionBytes, written);
                m_frameBase = members.Digest;
                m_frameBaseOf = basis;
            }
            Span<byte> parts = stackalloc byte[5 * SHA256.HashSizeInBytes];
            m_frameBase.CopyTo(parts);
            PlacementDigest(frame.PlacementsRaw).CopyTo(parts[SHA256.HashSizeInBytes..]);
            StateDigest(frame.StateRaw).CopyTo(parts[(2 * SHA256.HashSizeInBytes)..]);
            RowsDigest(frame.CreationsRaw, m_creationDigests, m_creationLists).CopyTo(parts[(3 * SHA256.HashSizeInBytes)..]);
            ShadeDigest(frame.ShadesRaw).CopyTo(parts[(4 * SHA256.HashSizeInBytes)..]);
            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            Span<byte> rest = stackalloc byte[SHA256.HashSizeInBytes];
            _ = SHA256.HashData(parts, digest);
            // The rest is the same parts with the placements' digest zeroed, so it moves with every part but that one.
            parts.Slice(SHA256.HashSizeInBytes, SHA256.HashSizeInBytes).Clear();
            _ = SHA256.HashData(parts, rest);
            entry.FillFrame(digest, rest);
        }
        return entry.Frame;
    }
    /// <summary>Gets the placement rows of a replica audience's disclosed document and the digest of their section's
    /// header (everything in the section but its rows, an absent row list told from an empty one).</summary>
    internal (IReadOnlyList<WorldPlacement> Rows, byte[] Header) DisclosedPlacements(WorldRecipientView view) {
        var composed = Current(view).Composed;
        return (composed.Placements, PlacementHeader(composed.PlacementsRaw));
    }
    /// <summary>Gets the frame of a replica audience's disclosed document (<see cref="FrameIdentity"/>) and its digest
    /// less the placements section.</summary>
    internal (ContentPin Frame, ContentPin Remainder) FramePins(WorldRecipientView view) {
        var entry = Framed(Audience(view));
        return (entry.Frame, entry.Rest);
    }
    /// <summary>Finds the placement rows that moved between those a replica stream holds and its audience's disclosed
    /// document, when the frame moved in its placements alone. The rows come from the audience's own composition
    /// (<see cref="WorldStateDisclosure.DiscloseDocument"/>, which removes every withheld cell and deals every dealt
    /// placement again from what remains), the document the whole-document door would hand the stream, so a row
    /// delivery carries nothing that document withholds; the holding of a responsive placement is the one its disclosure
    /// left. A row whose holding alone moved travels as the holding, a row whose content moved as the row, and a row
    /// rebuilt with the content it had travels not at all.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="heldRest">The frame digest less placements the stream holds.</param>
    /// <param name="held">The placement rows the stream holds.</param>
    /// <param name="heldHeader">The digest of the placements section header the stream holds
    /// (<see cref="DisclosedPlacements"/>).</param>
    /// <param name="rows">The rows owed, possibly none, when the method returns <see langword="true"/>.</param>
    /// <param name="placements">The disclosed placement rows the stream holds once the rows apply.</param>
    /// <param name="header">The digest of the disclosed placements section header.</param>
    /// <param name="frame">The frame the stream holds once the rows apply.</param>
    /// <param name="identity">The disclosed document's identity.</param>
    /// <returns><see langword="false"/> when the frame moved in another section, the placements section's header moved
    /// (its policy, or its row list turning absent or present), or the placements changed shape (a row added, removed or
    /// moved to another ordinal), which only the whole document carries.</returns>
    internal bool TryAdvancePlacements(WorldRecipientView view, ContentPin heldRest, IReadOnlyList<WorldPlacement> held, byte[] heldHeader,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldPresentationRows? rows, out IReadOnlyList<WorldPlacement> placements,
        out byte[] header, out ContentPin frame, out Sha256Digest identity) {
        var entry = Current(view);
        frame = FrameOf(entry);
        identity = entry.Identity;
        placements = entry.Composed.Placements;
        header = PlacementHeader(entry.Composed.PlacementsRaw);
        rows = null;
        if ((entry.Rest != heldRest) || !header.AsSpan().SequenceEqual(heldHeader) || (placements.Count != held.Count)) { return false; }
        List<WorldPresentationHolding>? holdings = null;
        List<WorldPresentationPlacement>? replaced = null;
        // A run of holding edits (a door swap, a lamp) that leads from the rows the stream holds to these names every
        // ordinal at which the two can differ; every other ordinal holds the very row the stream holds, which the
        // comparison below skips. Only those are compared, in ascending order as a whole comparison visits them, so a
        // delivery costs the rows the edits replaced. Rows composed afresh (dealt again) are compared whole.
        var ordinals = m_holdingOrdinals;
        var named = WorldDefinition.TryReadHoldingRows(held: held, current: placements, into: ordinals);

        if (named) { ordinals.Sort(); }
        var count = (named ? ordinals.Count : placements.Count);

        m_work.Add(PlacementVisits, count);
        for (var index = 0; index < count; index++) {
            var ordinal = (named ? ordinals.Members[index] : index);
            var (before, after) = (held[ordinal], placements[ordinal]);
            if (ReferenceEquals(before, after)) { continue; }
            if (!string.Equals(before.Id, after.Id, StringComparison.Ordinal)) { return false; }
            if ((before.Holding != after.Holding) && WorldPlacementResponse.SameBesidesHolding(previous: before, next: after)) {
                (holdings ??= []).Add(new(ordinal, after.Holding));
            } else if (!LeafDigest(before, m_placementDigests).AsSpan().SequenceEqual(LeafDigest(after, m_placementDigests))) {
                (replaced ??= []).Add(new(ordinal, after));
            }
        }
        rows = new([], [], HasCreations: (entry.Composed.CreationsRaw is not null), HasShades: (entry.Composed.ShadesRaw is not null)) {
            Holdings = ((holdings is null) ? [] : [.. holdings]),
            Placements = ((replaced is null) ? [] : [.. replaced]),
        };
        return true;
    }
    // One row's or section's canonical digest, kept per object: a section's leaf, and what a row delivery compares. A
    // shape digests a part of the object (a section less its rows) under the object's own key.
    private byte[] LeafDigest<T>(T row, Puck.Abstractions.CodeDerivedTable<T, byte[]> digests, Func<T, T>? shape = null) where T : class {
        if (!digests.TryGetValue(row, out var digest)) {
            digest = DigestSection((shape is null) ? row : shape(row));
            digests.AddOrUpdate(row, digest);
        }
        return digest;
    }
    private static readonly byte[] AbsentSection = SHA256.HashData(ReadOnlySpan<byte>.Empty);
    private readonly Puck.Abstractions.CodeDerivedTable<WorldPlacement, byte[]> m_placementDigests = new();
    private readonly Puck.Abstractions.CodeDerivedTable<WorldPlacementsSection, byte[]> m_placementSections = new();
    private readonly Puck.Abstractions.CodeDerivedTable<WorldPlacementsSection, byte[]> m_placementHeaders = new();
    private readonly Puck.Abstractions.CodeDerivedTable<WorldStateSection, byte[]> m_stateSections = new();
    private readonly Puck.Abstractions.CodeDerivedTable<WorldPrototype, byte[]> m_creationDigests = new();
    private readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldPrototype>, byte[]> m_creationLists = new();
    private readonly Puck.Abstractions.CodeDerivedTable<Puck.SignedDistance.SdfShadeDefinition, byte[]> m_shadeDigests = new();
    private readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>, byte[]> m_shadeTables = new();
    private readonly System.Buffers.ArrayBufferWriter<byte> m_frameLeaves = new();

    private byte[] PlacementDigest(WorldPlacementsSection? section) {
        if (section is null) { return AbsentSection; }
        if (m_placementSections.TryGetValue(section, out var stored)) { return stored; }
        // The header and the root of the rows' ordered digest tree distinguish absent and empty row lists and preserve
        // row order. An immutable row reused across a holding patch or a disclosure never serializes its bytes again, and
        // a row list a holdings move produced folds only the paths of the rows the move replaced (PlacementRoot).
        var header = PlacementHeader(section);
        Span<byte> parts = stackalloc byte[2 * SHA256.HashSizeInBytes];
        header.CopyTo(parts);
        PlacementRoot(section.Rows ?? []).CopyTo(parts[SHA256.HashSizeInBytes..]);
        stored = SHA256.HashData(parts);
        m_placementSections.AddOrUpdate(section, stored);
        return stored;
    }

    // One placement row list's digest tree: its leaves are the rows' canonical digests in order, folded a segment at a
    // time (SegmentedDigest), so its root is a function of the rows alone, however the tree came to hold them. It
    // describes the list it was last brought to (Owner): a list a holdings move produced takes over the tree of the list
    // it came from, and that list's own tree is gone (its sections' digests are kept by section).
    private sealed class PlacementTree(SegmentedDigest<Sha256Digest> digests, int count) {
        public SegmentedDigest<Sha256Digest> Digests { get; } = digests;
        public int Count { get; } = count;
        public IReadOnlyList<WorldPlacement>? Owner { get; set; }
    }
    private readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldPlacement>, PlacementTree> m_placementTrees = new();
    // PlacementRoot's scratch: the ordinals the holdings moves back to a held tree replaced.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_treeOrdinals = new();

    // The root of a placement row list's digest tree. A list a run of holdings moves (up to SourceRunReach of them)
    // produced from a list whose tree is held takes that tree over and sets only the leaves the moves replaced, so a door
    // swap costs the paths of the rows it swapped; any other list builds its tree from every row's digest.
    private Sha256Digest PlacementRoot(IReadOnlyList<WorldPlacement> rows) {
        if (m_placementTrees.TryGetValue(rows, out var held) && ReferenceEquals(held.Owner, rows)) { return held.Digests.Root; }

        var ordinals = m_treeOrdinals;
        var at = rows;
        PlacementTree? tree = null;

        ordinals.Clear();
        for (var steps = 0; (steps < SourceRunReach) && WorldDefinition.TryReadHoldingRowsMove(current: at, previous: out var previous, rows: out var moved); steps++) {
            foreach (var (row, _) in moved.Span) { _ = ordinals.Add(index: row); }
            if (m_placementTrees.TryGetValue(previous, out var basis) && ReferenceEquals(basis.Owner, previous) && (basis.Count == rows.Count)) {
                tree = basis;
                break;
            }
            at = previous;
        }
        if (tree is null) {
            tree = new PlacementTree(new SegmentedDigest<Sha256Digest>(leafCount: rows.Count, fold: FoldPlacementSegment), rows.Count);
            for (var row = 0; (row < rows.Count); row++) { _ = tree.Digests.Set(row, Sha256Digest.Of(LeafDigest(rows[row], m_placementDigests))); }
        } else {
            foreach (var row in ordinals.Members) { _ = tree.Digests.Set(row, Sha256Digest.Of(LeafDigest(rows[row], m_placementDigests))); }
        }
        tree.Owner = rows;
        m_placementTrees.AddOrUpdate(rows, tree);
        return tree.Digests.Root;
    }
    // Folds one segment of a placement tree: the digest of its children's digests in order, an empty segment the digest of
    // no bytes.
    private static Sha256Digest FoldPlacementSegment(ReadOnlySpan<Sha256Digest> children) {
        Span<byte> bytes = stackalloc byte[SegmentedDigest<Sha256Digest>.SegmentSize * Sha256Digest.SizeInBytes];
        var length = (children.Length * Sha256Digest.SizeInBytes);

        for (var index = 0; (index < children.Length); index++) { children[index].CopyTo(bytes[(index * Sha256Digest.SizeInBytes)..]); }
        return Sha256Digest.Compute(bytes[..length]);
    }

    // The digest of a placements section less its rows, kept per section object: the section with an empty row list
    // when it has one, so an absent list and an empty one digest apart.
    private byte[] PlacementHeader(WorldPlacementsSection? section) => (section is null)
        ? AbsentSection
        : LeafDigest(section, m_placementHeaders, static held => held with { Rows = (held.Rows is null ? null : []) });

    private byte[] RowsDigest<T>(IReadOnlyList<T>? rows, Puck.Abstractions.CodeDerivedTable<T, byte[]> digests,
        Puck.Abstractions.CodeDerivedTable<IReadOnlyList<T>, byte[]> lists) where T : class {
        if (rows is null) { return AbsentSection; }
        if (lists.TryGetValue(rows, out var digest)) { return digest; }
        m_frameLeaves.ResetWrittenCount();
        WriteRowDigests(rows, digests);
        digest = SHA256.HashData(m_frameLeaves.WrittenSpan.Length == 0 ? [0] : m_frameLeaves.WrittenSpan);
        lists.AddOrUpdate(rows, digest);
        return digest;
    }

    private void WriteRowDigests<T>(IReadOnlyList<T>? rows, Puck.Abstractions.CodeDerivedTable<T, byte[]> digests) where T : class {
        if (rows is null) { return; }
        for (var index = 0; index < rows.Count; index++) { m_frameLeaves.Write(LeafDigest(rows[index], digests)); }
    }

    private byte[] ShadeDigest(IReadOnlyDictionary<string, Puck.SignedDistance.SdfShadeDefinition>? shades) {
        if (shades is null) { return AbsentSection; }
        if (m_shadeTables.TryGetValue(shades, out var digest)) { return digest; }
        m_frameLeaves.ResetWrittenCount();
        m_frameLeaves.Write<byte>([0]);
        foreach (var (name, shade) in shades.OrderBy(static pair => pair.Key, StringComparer.Ordinal)) {
            m_frameLeaves.Write(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name)));
            m_frameLeaves.Write(LeafDigest(shade, m_shadeDigests));
        }
        digest = SHA256.HashData(m_frameLeaves.WrittenSpan);
        m_shadeTables.AddOrUpdate(shades, digest);
        return digest;
    }

    private byte[] StateDigest(WorldStateSection? section) => (section is null) ? AbsentSection : LeafDigest(section, m_stateSections);
    // An absent section digests no bytes, which no serialized section is.
    private byte[] DigestSection<T>(T? section) where T : class {
        if (section is null) { return SHA256.HashData(ReadOnlySpan<byte>.Empty); }
        using var bytes = new Puck.Abstractions.Memory.OwnedBufferWriter<byte>();
        CanonicalJsonDocument.SerializeCompact(bytes, section, WorldJsonContext.Default.For<T>());
        m_work.Add(DefinitionBytes, bytes.WrittenCount);
        return SHA256.HashData(bytes.WrittenSpan);
    }
    // The last frame with both variable sections removed.
    private WorldDefinition? m_frameBaseOf;
    private Sha256Digest m_frameBase;
    // The content identity of the recipient's disclosed document less its state rows: placements and every other
    // section a row snapshot does not carry. A value-only delivery owes the document again exactly when it moved.
    // Only the source, the audience and the images of the rows the placements read (FrameRows) move it, so only those
    // rows are imaged here: every other changed row waits for the definition's own identity (Current), which a session
    // sink's per-tick check never asks for.
    internal ContentPin FrameIdentity(WorldRecipientView view) => Framed(Audience(view)).Frame;
    // The audience's definition with its frame current and digested.
    private AudienceDefinition Framed(AudienceKey audience) {
        var view = audience.View;
        var entry = DefinitionFor(audience);

        if (FrameRowsMoved(audience, entry)) { entry = Compose(audience); }
        _ = FrameOf(entry);
        return entry;
    }
    internal bool TryAdvanceAppearance(WorldRecipientView view, ContentPin? held, Sha256Digest? heldIdentity, out ContentPin next, out ContentPin rest, out Sha256Digest identity) {
        var entry = Current(view);
        next = FrameOf(entry);
        rest = entry.Rest;
        identity = entry.Identity;
        return (held == next && heldIdentity == identity) ||
            (held is not null && held == entry.BeforeAppearance && heldIdentity == entry.BeforeAppearanceIdentity);
    }
    // Whether a row the placements read moved its image from the one the entry was composed with, which only a whole
    // composition follows. A frame row keeps that image for the entry's life (Refresh composes again rather than store a
    // frame row's moved image), so a frame row proven to hold at a place in the store's version moves holds while neither
    // it nor a row it depends on has moved since: only the rows the store names as moved since the entry was last proven
    // (FramePlace), and the rows whose policies read them, are read. A stream's per-delivery check (FrameMoved) costs
    // the rows that changed, and nothing once another stream of its audience has read them. A store that cannot name its
    // moves (another store, a wholesale reset, an open scope) has every frame row read. The entry's row record changes
    // only in Current, which refreshes skeletons with it; here a row whose image stands is left to Current, and the image
    // table answers its repeated reads from its own cache.
    private bool FrameRowsMoved(AudienceKey audience, AudienceDefinition entry) {
        var frameRows = entry.FrameRowOrdinals;

        if (frameRows.Length == 0) { return false; }
        var arena = audience.View.Arena;
        var settled = Settled(arena);
        var moved = m_frameMovedScratch;
        var place = entry.FramePlace;

        moved.Clear();
        if (settled && ReferenceEquals(entry.FrameArena, arena) && arena.TryReadMoves(ref place, moved)) {
            var affected = m_frameAffectedScratch;
            var visits = 0;

            affected.Clear();
            AddAffected(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(moved), entry.Rows.Length, affected);
            foreach (var row in affected.Members) {
                if (!entry.FrameRows[row]) { continue; }
                visits++;
                if (FrameRowMoved(audience, entry, arena, row)) {
                    m_work.Add(RowVisits, visits);
                    return true;
                }
            }
            m_work.Add(RowVisits, visits);
        } else {
            // Read before any row: a row that moves after this place is one the next check reads again.
            place = arena.MoveSequence;
            m_work.Add(RowVisits, frameRows.Length);
            foreach (var row in frameRows) {
                if (FrameRowMoved(audience, entry, arena, row)) { return true; }
            }
        }
        // Every frame row holds as of the place read: the next check starts there. Inside an open scope nothing is kept.
        if (settled) {
            entry.FrameArena = arena;
            entry.FramePlace = place;
        }
        return false;
    }
    // Whether one frame row's image moved from the one the entry was composed with: a row whose version and dependency
    // versions stand as the entry recorded them has not, and costs no digest.
    private bool FrameRowMoved(AudienceKey audience, AudienceDefinition entry, StateArena arena, int row) =>
        ((arena.RowVersion(row) != entry.Versions[row]) || (DependencyVersions(arena, row) != entry.Dependencies[row])) &&
        !entry.Holds(AudienceDefinition.ImageSlot(row), RowDigest(audience, row));
    // The recipient's disclosed definition, assembled only after its identity moved. Its rows' cells are built here,
    // from the store the entry was just brought current to: a tick that only identifies the definition builds none.
    internal WorldDefinition Definition(WorldRecipientView view) {
        var entry = Current(view);
        if (entry.Disclosed is { } disclosed) { return disclosed; }
        if (entry.Composed.StateRaw is not { } state) { return entry.Disclosed = entry.Composed; }
        var audience = Audience(view);
        var rows = new WorldStateRow[entry.Rows.Length];

        for (var row = 0; row < rows.Length; row++) { rows[row] = entry.DisclosedRow(row: row, cells: Cells(audience, row)); }
        // The disclosed section keeps the composed one's shape, so its catalog and the other compiled products that
        // read state carry across (WithStateSection) and a reader keeps the arena it shaped for that catalog.
        return entry.Disclosed = entry.Composed.WithStateSection(state: state with { World = rows });
    }
    // Brings one audience's definition current: rows whose version and dependency versions stand are skipped without a
    // lookup, a changed row refreshes its image digest and, when its structure moved, its skeleton digest.
    private AudienceDefinition Current(WorldRecipientView view) {
        var audience = Audience(view);
        var entry = DefinitionFor(audience);
        var arena = view.Arena;
        // Inside an open scope the definition was composed from the store as it stands and is kept nowhere.
        if (!Settled(arena)) { return entry; }
        if (ReferenceEquals(entry.Arena, arena) && TryCatchUp(entry, audience, out var current)) { return (current ? entry : Compose(audience)); }
        // An entry the arena cannot serve (another arena, or a wholesale reset since) checks every row, from the place
        // read before the scan: another arena's place means nothing here.
        var place = arena.MoveSequence;
        m_work.Count(FullScans);
        for (var row = 0; row < entry.Rows.Length; row++) {
            if (!Refresh(entry, audience, row)) { return Compose(audience); }
        }
        Brought(entry, arena, place);
        return entry;
    }
    // Brings an entry current to the store it was last brought current to. A row's version and its dependencies'
    // versions move only through the arena's version moves, so the rows it names since then, and the rows whose policies
    // read them, are the only ones that can differ from the record. Each is visited once, so a pass costs the distinct
    // rows that changed and their readers, never the number of writes. False when the store cannot name them (a
    // wholesale reset since); otherwise current says whether every such row was brought current, which a frame row
    // whose image moved refuses (Refresh): the whole definition is composed again.
    private bool TryCatchUp(AudienceDefinition entry, AudienceKey audience, out bool current) {
        var arena = audience.View.Arena;
        var moved = m_movedScratch;
        var place = entry.MovesRead;

        moved.Clear();
        current = false;
        if (!arena.TryReadMoves(ref place, moved)) { return false; }
        var affected = m_affectedScratch;
        affected.Clear();
        AddAffected(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(moved), entry.Rows.Length, affected);
        foreach (var row in affected.Members) {
            if (!Refresh(entry, audience, row)) { return true; }
        }
        Brought(entry, arena, place);
        current = true;
        return true;
    }
    // Records an entry brought current to a store at a place in its version moves: every row as the store holds it
    // there, every frame row among them holding the image it was composed with (Refresh refuses one that moved).
    private static void Brought(AudienceDefinition entry, StateArena arena, long place) {
        entry.Arena = arena;
        entry.MovesRead = place;
        entry.Revision = arena.DisclosureRevision;
        entry.FrameArena = arena;
        entry.FramePlace = place;
        entry.Settle();
    }

    private readonly List<(int Row, WorldResponseHolding Holding)> m_holdingRows = [];

    private AudienceDefinition DefinitionFor(AudienceKey audience) {
        var view = audience.View;
        if (!Settled(view.Arena) || !m_definitions.TryGetValue(audience.Text, out var entry)) { return Compose(audience); }
        var source = view.Source;
        if (ReferenceEquals(entry.Source, source)) { return entry; }

        // A run of installs that moved values and holdings alone (a door swap, a lamp, a state write, in any order and
        // however many since the audience was last asked) is adopted into the entry as the store stands: the rows the
        // holdings moves changed, gathered over the whole run (TryReadSourceRun), take their new masks, and every other
        // part of the entry stands. An entry the store moved under beyond values since it was last brought current (a
        // member, order, cursor or cell audience write moves DisclosureRevision) is brought current first, under the
        // source it holds, row by row as Current brings it: the rows the store names as moved, and the rows whose
        // policies read them. Only a frame row whose image moved, a store that cannot name its moves, or a changed row
        // the composition deals or redacts still composes the whole definition, so a door swap two installs behind, or
        // beside a state write, costs the rows that moved, not a composition of the whole document per audience.
        if (ReferenceEquals(entry.Arena, view.Arena) && TryReadSourceRun(held: entry.Source, current: source)) {
            if (((entry.Revision != view.Arena.DisclosureRevision) && !(TryCatchUp(entry, audience, out var current) && current)) ||
                FrameRowsMoved(audience, entry)) {
                return Compose(audience);
            }
            if (m_runRows.Count == 0) {
                entry.AdoptValues(source);
                return entry;
            }
            m_runRows.Sort();
            return AdoptHoldings(audience, entry, source, m_runRows.Members);
        }

        if (ReferenceEquals(entry.Arena, view.Arena) && entry.Revision == view.Arena.DisclosureRevision &&
            WorldPresentationRows.CanAdvance(entry.Source, source) &&
            !FrameRowsMoved(audience, entry)) {
            entry.AdoptAppearance(source, FrameOf(entry));
            return entry;
        }

        return Compose(audience);
    }
    // A direct row can be patched even if the audience re-deals other placements. Reuse the existing composer for
    // derived children, transformed or omitted rows, and newly active bits that read restricted state. Apart from
    // DefinitionFor, which every tick calls, so the test below captures the view only when holdings moved. Each changed
    // row takes the mask the installed source holds, whichever move of the run set it last; the rows are visited in
    // ascending order.
    private AudienceDefinition AdoptHoldings(AudienceKey audience, AudienceDefinition entry, WorldDefinition source, ReadOnlySpan<int> rows) {
        var view = audience.View;
        bool Restricted(string name, string? _) => !view.ReadsWhole(name);
        m_holdingRows.Clear();
        foreach (var row in rows) {
            var previous = entry.Source.Placements[row];
            var ordinal = entry.PlacementOrdinal(previous, row);
            if (ordinal < 0 || previous != entry.Composed.Placements[ordinal] ||
                (previous.Parent is not null && WorldPlacementDeal.TrySplitChildId(previous.Id, out _, out _))) {
                return Compose(audience);
            }
            var placement = source.Placements[row];
            if (!ReferenceEquals(placement, WorldPlacementResponse.Disclosed(placement, Restricted))) {
                return Compose(audience);
            }
            m_holdingRows.Add((ordinal, placement.Holding));
        }
        entry.AdoptHoldings(source, m_holdingRows);
        m_work.Add(HoldingRows, rows.Length);
        return entry;
    }
    // Brings one row of an audience's definition current, reporting false when the frame moved with it and the whole
    // definition must be composed again. A row beyond the authored rows, or one whose version and dependency versions
    // stand as recorded, is left as it is.
    private bool Refresh(AudienceDefinition entry, AudienceKey audience, int row) {
        var view = audience.View;
        if ((uint)row >= (uint)entry.Rows.Length) { return true; }
        var arena = view.Arena;
        m_work.Count(RowVisits);
        var version = arena.RowVersion(row);
        var dependencies = DependencyVersions(arena, row);
        if ((version == entry.Versions[row]) && (dependencies == entry.Dependencies[row])) { return true; }
        var digest = RowDigest(audience, row);
        if (entry.FrameRows[row] && !entry.Holds(AudienceDefinition.ImageSlot(row), digest)) { return false; }
        entry.Versions[row] = version; entry.Dependencies[row] = dependencies;
        entry.Store(AudienceDefinition.ImageSlot(row), digest);
        // A skeleton carries no cell, so only a write that moved the row's structure can have changed it: a value,
        // clock, behaviour or stamp write leaves it, and so does a move of a row this one only depends on.
        var structure = arena.RowStructureVersion(row);

        if (structure != entry.Structures[row]) {
            var observer = view.Observer;
            var skeleton = WorldStateDisclosure.DiscloseRow(arena, row, ref observer, entry.Fields, out _) with { Cells = null };
            entry.Structures[row] = structure;
            entry.Rows[row] = skeleton;
            entry.Store(AudienceDefinition.SkeletonSlot(row), Sha256Digest.Of(DigestOf(skeleton)));
        }
        return true;
    }
    private AudienceDefinition Compose(AudienceKey audience) {
        var view = audience.View;
        var source = view.Source;
        var arena = view.Arena;
        var count = source.AuthoredState.Count;
        // Read before any row: a row that moved after this place is one the next pass visits.
        var moves = arena.MoveSequence;
        var versions = new ulong[count];
        var dependencies = new ulong[count];
        var structures = new ulong[count];
        var digests = new SegmentedDigest<Sha256Digest>(leafCount: AudienceDefinition.ImageSlot(count), fold: FoldIdentitySegment, digestsPerRow: 2);
        for (var row = 0; row < count; row++) {
            versions[row] = arena.RowVersion(row);
            dependencies[row] = DependencyVersions(arena, row);
            structures[row] = arena.RowStructureVersion(row);
            digests.Set(AudienceDefinition.ImageSlot(row), RowDigest(audience, row));
        }
        var fields = WorldStateDisclosure.DisclosedFields.For(source, arena, view.Recipient, view.Unrestricted);
        var disclosed = WorldStateDisclosure.DiscloseDocument(source, arena, view.Recipient, view.Unrestricted, fields);
        var composed = disclosed.Definition;
        var rows = composed.AuthoredState.Select(row => row with { Cells = null }).ToArray();
        var frame = (composed.StateRaw is { } state) ? composed with { StateRaw = state with { World = [] } } : composed;
        // FrameOf shares the source's frame less these two sections with every composition, so a disclosure that changed
        // any other section would be digested as its source: refused here instead.
        if (!(composed with { PlacementsRaw = source.PlacementsRaw, StateRaw = source.StateRaw }).Equals(source)) {
            throw new InvalidOperationException("A disclosed document differs from its source beyond its placements and state sections.");
        }
        for (var row = 0; row < count; row++) {
            digests.Set(AudienceDefinition.SkeletonSlot(row), Sha256Digest.Of(DigestOf(rows[row])));
        }
        var frameRows = rows.Select(row => disclosed.PlacementReads.Contains(row.Name.Value)).ToArray();
        DefinitionsComposed++;
        m_work.Count(DefinitionCompositions);
        var entry = new AudienceDefinition(source, composed, frame, fields, frameRows, rows, versions, dependencies,
            arena.DisclosureRevision, digests, m_work) { Arena = arena, MovesRead = moves, FrameArena = arena, FramePlace = moves, Structures = structures };

        if (Settled(arena)) {
            entry.Inherit(previous: m_definitions.GetValueOrDefault(audience.Text));
            m_definitions[audience.Text] = entry;
        }
        return entry;
    }
    private Sha256Digest FoldIdentitySegment(ReadOnlySpan<Sha256Digest> children) {
        m_work.Add(IdentityBytes, (long)children.Length * Sha256Digest.SizeInBytes);
        return Sha256Digest.Fold(children);
    }
    private byte[] DigestOf(WorldStateRow skeleton) => DigestSection(skeleton);
}
