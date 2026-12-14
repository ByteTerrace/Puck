using System.Diagnostics.CodeAnalysis;

using Puck.Abstractions.Counting;
using Puck.Maths;
using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The result of a typed arena write through the live edit grant.</summary>
public enum WorldCellWriteVerdict {
    /// <summary>The value was stored.</summary>
    Applied,
    /// <summary>The address no longer belongs to this arena.</summary>
    StaleAddress,
    /// <summary>The recipient cannot read the row whole under its declared policy.</summary>
    NotDisclosed,
    /// <summary>The live grant refused the write.</summary>
    Denied,
    /// <summary>The grant's Set/Add mask refused the operation.</summary>
    Masked,
    /// <summary>The edit dispatch allowance is spent or missing.</summary>
    BudgetExhausted,
    /// <summary>The arena refused the operand.</summary>
    Rejected,
}
/// <summary>The server's authoritative columnar store. Bound plain values stream through snapshots; an immutable
/// document export is materialized for document edits and explicit definition reads.</summary>
/// <remarks>Construction, document installation, and checkpoint restoration validate the complete state section.
/// Pool storage is admitted through its typed snapshot; ordinary rows use <see cref="StateArena.TryLoad"/>.</remarks>
public sealed partial class WorldServer {
    private bool[] m_publicationRows = [];
    private bool[] m_snapshotRows = [];
    // Whether the next tick snapshot owes every document row whole. Set wherever the arena's layout moves
    // (AdoptLayout): a reader then rebuilds its rows from the delivered document, which holds declarations and seeds,
    // never the values the arena carried across, so a cell no later write moves would read its declaration until it
    // moved. Cleared only by the snapshot that carries the rows, never by a tick boundary, so a layout adopted outside a
    // tick reaches the next snapshot whenever it is built.
    private bool m_wholeCellsOwed;

    internal void EnterArenaTick() {
        Array.Clear(array: m_snapshotRows);
        m_snapshotKeys.Clear();
        m_disclosureImages.BeginTick(m_snapshotKeys);
    }
    internal void LeaveArenaTick() { }
    // Explicit export/edit boundary. The installed definition retains declarations and seeds.
    internal WorldDefinition MaterializeArena() => WorldStateReader.Export(m_document.Definition, m_arena);
    // Whether the snapshot being built carries every document row whole: a primer always does, and a tick's snapshot
    // does once after the layout moved, taking the debt so the snapshots after it carry the rows their ticks moved.
    internal bool TakeWholeCells(bool primer) {
        if (primer) { return true; }
        var owed = m_wholeCellsOwed;

        m_wholeCellsOwed = false;
        return owed;
    }
    internal int PublishedCellCount(bool full) {
        var count = 0;

        for (var row = 0; (row < m_documentRowCount); row++) {
            if (full || m_snapshotRows[row]) { count += (1 + m_arena.CellCount(rowOrdinal: row)); }
        }
        return count;
    }
    internal void CopyPublishedCells(Span<DocumentCellDelta> cells, bool full) {
        var next = 0;

        for (var row = 0; (row < m_documentRowCount); row++) {
            if (!full && !m_snapshotRows[row]) { continue; }
            cells[next++] = new DocumentCellDelta(Row: row, Cell: -1, Raw: m_arena.CellCount(rowOrdinal: row));
            var cursor = 0;
            var position = 0;

            while (m_arena.TryNextCellImage(cursor: ref cursor, image: out var image, rowOrdinal: row)) {
                cells[next++] = new DocumentCellDelta(Row: row, Cell: position++, Image: image);
            }
        }
    }

    private readonly Dictionary<(Principal Principal, GrantSubject Subject), int> m_cellWriteCounts = [];

    /// <summary>Writes an existing cell during the authoritative tick, under the caller's live edit grant,
    /// Set/Add mask and dispatch allowance. Rules see it immediately; the tick publishes it with its other writes.</summary>
    /// <param name="principal">The stamped actor.</param>
    /// <param name="row">The resolved document row.</param>
    /// <param name="key">The resolved arena key.</param>
    /// <param name="operand">Raw numeric bits.</param>
    /// <param name="write">Set or Add.</param>
    /// <param name="text">Text for a Text row, or null for a numeric write.</param>
    /// <returns>The live admission or storage verdict. A refusal changes no cell.</returns>
    public WorldCellWriteVerdict WriteStateCell(Principal principal, StateHandle row, CellKey key, long operand,
        WorldDocumentWriteKind write = WorldDocumentWriteKind.Set, string? text = null) {
        ThrowIfTickPending();
        if (!m_arena.Catalog.TryGetDescriptor(descriptor: out var descriptor, handle: row) || (descriptor.Lane != StateLane.Document)) {
            return WorldCellWriteVerdict.StaleAddress;
        }
        if (!WriteView(principal).Admits(descriptor.Name)) { return WorldCellWriteVerdict.NotDisclosed; }
        var subject = GrantSubject.State(name: descriptor.Name);

        if (!m_grants.Allows(capability: WorldCapability.Edit, principal: principal, subject: subject).IsAllowed) {
            return WorldCellWriteVerdict.Denied;
        }
        if (m_grants.TryGetWriteMask(capability: WorldCapability.Edit, grantee: principal, mask: out var mask, subject: subject) && !mask.Contains(kind: write)) {
            return WorldCellWriteVerdict.Masked;
        }
        if (!Grants.IsOperator(principal)) {
            var meter = (principal, subject);

            m_cellWriteCounts.TryGetValue(key: meter, value: out var count);
            if (!m_grants.TryGetBudget(budget: out var budget, capability: WorldCapability.Edit, principal: principal, subject: subject) || (count >= budget)) {
                return WorldCellWriteVerdict.BudgetExhausted;
            }
            m_cellWriteCounts[meter] = (count + 1);
        }
        if ((write is not (WorldDocumentWriteKind.Set or WorldDocumentWriteKind.Add)) ||
            ((text is not null) && (write != WorldDocumentWriteKind.Set)) || descriptor.Generated || descriptor.HostOwned ||
            (m_arena.Rows[row.Ordinal] is WorldStateRow { IsRuleWritten: true } or WorldStateRow { Follows: not null })) {
            return WorldCellWriteVerdict.Rejected;
        }
        var mark = BeginStateTransaction();
        var applied = ((text is not null)
            ? m_arena.TryWriteText(row.Ordinal, key, text, out _)
            : m_arena.TryWriteLive(row.Ordinal, key, operand, ((StateWriteKind)write), DeliveryTime, out _));

        var undisclosed = false;
        if (applied && TryCommitStateTransaction(mark: mark, principal: principal, reason: out _, undisclosed: out undisclosed)) {
            foreach (var scope in ScopedReplaySpan) {
                scope.Observe(mutation: new WorldMutation.UpsertStateCell(principal, descriptor.Name, m_arena.Keys[key].Value, operand, write, text));
            }
            return WorldCellWriteVerdict.Applied;
        }
        if (!applied) { RewindStateTransaction(mark: mark); }
        // A write whose validation reads a row the writer cannot read whole answers as the door does for a withheld row.
        return undisclosed ? WorldCellWriteVerdict.NotDisclosed : WorldCellWriteVerdict.Rejected;
    }

    internal void BeginCellWriteTick() => m_cellWriteCounts.Clear();

    // The arena's and the search's counters as the World registers them: the instance behind each is replaced when a
    // definition install adopts a new arena, and the forwarder carries the retired one's totals so neither goes down.
    private readonly ForwardingWorkCounterSource m_arenaWork = new(
        kinds: ArenaWork.Kinds,
        name: ArenaWork.SourceName
    );
    private readonly ForwardingWorkCounterSource m_searchWork = new(
        kinds: SearchWorkKinds.Kinds,
        name: SearchWorkKinds.SourceName
    );
    private StateArena m_arena = null!;
    // The store every document value this server binds reads: retargeted wherever m_arena is assigned, so a bound value
    // follows an arena replacement without a new binding (WorldStateDocumentValues.BindLive).
    private WorldLiveValues? m_liveValues;

    private StateCatalog? m_arenaCatalog;

    private string[] m_drawSites = [];
    // Versions at the last declaration installation, used to reconcile a subsequent edit boundary.
    private ulong[] m_publishedVersions = [];

    // Journal publication marks the consumers whose derived projections need refreshing.
    private bool m_consumersOwed;
    private bool m_driveGateOwed;
    private bool m_fieldsOwed;
    private bool m_inhabitOwed;
    // The document rows a cell-driven inhabit count or pool reads, by ordinal, collected for one placement list over
    // one layout. A row with a value-over-time trait moves without a commit, so one makes every publication owe the
    // reconcile (m_inhabitEvery).
    private bool[] m_inhabitRows = [];
    private object? m_inhabitPlacements;
    private object? m_inhabitLayout;
    private bool m_inhabitEvery;
    // Open DeferStateConsumers scopes; publications settle the consumers only while none is open.
    private int m_consumerDeferrals;
    // Document rows occupy the catalog's first ordinals, so this bounds every walk that only the exported document
    // depends on — a slot lane's write moves its own row's version and nothing the document carries.
    private int m_documentRowCount;

    /// <summary>Gets the columnar store every state read and write of the tick in flight addresses.</summary>
    public StateArena Arena { get { ThrowIfTickPending(); return m_arena; } }
    /// <summary>Gets the <c>state.arena</c> counters over every arena this server has held: the current arena's counts
    /// on top of the totals of each one a definition install retired, so a reading never goes down.</summary>
    public IWorkCounterSource ArenaWorkSource => m_arenaWork;
    /// <summary>Gets the <c>state.search</c> counters over every search this server has held, carried forward across
    /// each arena replacement the same way as <see cref="ArenaWorkSource"/>.</summary>
    public IWorkCounterSource SearchWorkSource => m_searchWork;

    // Refuses a document the arena cannot hold. A document the validator passed and the arena refuses is a
    // validator hole, never an authoring error reaching this far.
    [Replaces(root: typeof(StateArena))]
    private void BuildArena(WorldDefinition definition) {
        var catalog = definition.StateCatalog;
        var time = m_ruleHost.Time;

        WorldBootWork.Count(kind: WorldBootWork.ArenaBuilds);
        WorldBootWork.Count(kind: WorldBootWork.ArenaInstallBuilds);
        if (!StateArena.TryCreate(
            arena: out var built,
            catalog: catalog,
            options: WorldSlotLanes.Options(definition: definition),
            reason: out var reason,
            section: definition.StateRaw,
            time: in time
        )) {
            throw new InvalidOperationException(message: $"the world's state section does not load into the arena: {reason}");
        }

        var hadArena = (m_arena is not null);

        // Construction normally has no earlier arena. Keeping the copy here makes an explicitly rebuilt host carry
        // its session lanes through the same routine as a prepared replacement.
        m_arena?.CopyLanesTo(target: built);
        AssignArena(arena: built);
        AdoptLayout(definition: definition, oweWholeCells: hadArena);
    }
    // The one assignment of the live arena: the work counters and the store bound document values read follow it.
    [Replaces(root: typeof(StateArena))]
    private void AssignArena(StateArena arena) {
        foreach (var row in arena.Rows) {
            if (row.Draw is { PrivateStream: true } draw && !DrawKeys.Owns(draw.Secret)) {
                throw new InvalidDataException($"PrivateDrawSamplerRefused: row '{row.Name}' does not belong to this authority.");
            }
        }
        m_arena = arena;
        m_arenaWork.Retarget(target: arena);
        (m_liveValues ??= new WorldLiveValues(clock: () => m_ruleHost.Time)).Arena = arena;
    }
    // Settles against a seed taken at this host's current tick pair. Construction-time and load-time callers settle
    // before their one admission instead, so the document the receipt names is the document that installs.
    private WorldDefinition SettleInstalledRows(WorldDefinition definition) {
        var time = m_ruleHost.Time;

        return WorldStateSettlement.Settle(
            definition: definition,
            time: in time
        );
    }

    // Builds the exact arena a prepared document install will adopt. The live arena remains untouched until the
    // document's commit, so a capacity refusal cannot leave its catalog, rows, lanes, or retained keys half moved. An
    // edit's replacement is born with the rows the edit named and loads every other row's live values; a document
    // load's is born with the whole document.
    internal bool TryPrepareArenaReplacement(WorldDefinition definition, out StateArena prepared, out string reason, out WorldDefinition settled,
        WorldStateEdit? edit = null) {
        var time = m_ruleHost.Time;
        var named = edit?.Named;
        StateArena? built;

        WorldBootWork.Count(kind: WorldBootWork.ArenaBuilds);
        WorldBootWork.Count(kind: WorldBootWork.ArenaInstallBuilds);
        if (!((named is null)
            ? StateArena.TryCreate(arena: out built, catalog: definition.StateCatalog, options: WorldSlotLanes.Options(definition: definition),
                reason: out reason, section: definition.StateRaw, time: in time)
            : TryBuildEditArena(arena: out built, definition: definition, edit: edit!.Value, reason: out reason, time: in time))) {
            prepared = null!;
            settled = definition;
            return false;
        }

        prepared = built!;

        settled = WorldStateSettlement.SettleFrom(
            bornRows: named,
            definition: definition,
            seeded: prepared
        );
        if (!prepared.TryRestoreKeys(
            names: m_arena.Keys.Names,
            reason: out reason
        )) {
            prepared = null!;
            return false;
        }

        m_arena.CopyLanesTo(target: prepared);
        reason = string.Empty;
        return true;
    }

    private static readonly HashSet<string> NoRows = new(comparer: StringComparer.Ordinal);

    // An edit's replacement takes the live key ledger before any row, so every runtime name keeps the ordinal it holds
    // in the live arena wherever the catalog's own keys kept theirs; then the rows the edit named, born from the
    // candidate; then every other row's live values.
    private bool TryBuildEditArena(WorldDefinition definition, WorldStateEdit edit, in ArenaTime time, [NotNullWhen(true)] out StateArena? arena, out string reason) {
        if (!StateArena.TryCreateSeeding(arena: out var built, catalog: definition.StateCatalog, options: WorldSlotLanes.Options(definition: definition),
                reason: out reason, section: definition.StateRaw, seeded: NoRows, time: in time) ||
            !built.TryRestoreKeys(names: m_arena.Keys.Names, reason: out reason) ||
            !built.TryLoadSeeding(reason: out reason, rows: definition.AuthoredState, seeded: edit.Named!, time: in time) ||
            !built.TryLoad(reason: out reason, rows: edit.Carried, time: in time)) {
            arena = null;
            return false;
        }

        arena = built;
        return true;
    }
    [Replaces(root: typeof(StateArena))]
    internal void AdoptPreparedArena(StateArena arena, WorldDefinition definition, WorldArenaContinuity continuity, bool oweWholeCells = true) {
        ContinueArena(arena: arena, continuity: continuity, previous: m_arena);
        AssignArena(arena: arena);
        AdoptSearch(arena: arena);
        AdoptLayout(definition: definition, oweWholeCells: oweWholeCells);
        m_ruleHost.InvalidateArenaScheduling();
    }

    // Builds the search over an arena, makes it the one the server steps, and points the search counters at it.
    [MemberNotNull(member: nameof(m_search))]
    private void AdoptSearch(StateArena arena) {
        m_search = new ArenaSearch(
            arena: arena,
            narrate: (channel, text) => {
                if (m_output.HasNarrationSink) {
                    m_output.Narrate(channel: channel, text: text);
                }
            }
        );
        m_searchWork.Retarget(target: m_search);
        WorldSearchMemory.Track(search: m_search);
    }
    // Rebinds everything addressed by catalog ordinal after the arena's layout moved: the draw sites the seed
    // ladder folds, the per-row version marks, the bodies' action-state slot lanes, and the host that carries them.
    // The host's clock is the rule host's, not the layout's: a layout adopted mid-tick (a rule's placement removal
    // installs a document) keeps answering as of the tick in flight, so a verdict a later firing stamps names it.
    private void AdoptLayout(WorldDefinition definition, bool oweWholeCells = true) {
        m_arenaCatalog = definition.StateCatalog;
        m_drawSites = WorldDrawSites.Of(catalog: m_arenaCatalog);
        m_documentRowCount = m_arenaCatalog.Lane(lane: StateLane.Document).Count;
        m_publicationRows = new bool[m_arena.Layout.RowCount];
        m_snapshotRows = new bool[m_documentRowCount];
        m_wholeCellsOwed = oweWholeCells;
        m_publishedVersions = new ulong[m_arena.Layout.RowCount];
        MarkPublished();
        m_arena.CopyChangedRows(m_publicationRows, clear: true);
        m_movedEverything = true;
        m_population.BindActionStateLane(
            arena: m_arena,
            definition: definition
        );
        m_arenaHost = new WorldArenaHost(
            drawAuthority: DrawKeys,
            arena: m_arena,
            documentSeed: (definition.Generation?.WorldSeed ?? 0UL),
            dynamics: definition.Dynamics,
            generators: definition.Generators,
            instanceIdentity: InstanceIdentity,
            sites: m_drawSites,
            ticksPerSecond: definition.SimulationRateHz,
            verdicts: WorldVerdictStamp.From(
                catalog: m_arenaCatalog,
                definition: definition
            )
        );
        m_arenaHost.Advance(
            engineTick: m_ruleHost.EngineTick,
            tick: m_ruleHost.Tick
        );
    }

    /// <summary>Returns whether installing <paramref name="definition"/> keeps the live arena's columns and reloads
    /// their values: its state catalog is the one the arena stores and neither declares a pool. Any other document
    /// installs a replacement arena (<see cref="TryPrepareArenaReplacement"/>), which a door that can refuse prepares
    /// before it changes anything.</summary>
    /// <param name="definition">The document about to install.</param>
    /// <returns><see langword="true"/> when the install reloads the live arena in place.</returns>
    internal bool ReloadsArenaInPlace(WorldDefinition definition) => (
        ReferenceEquals(
            objA: m_arenaCatalog,
            objB: definition.StateCatalog
        ) &&
        (m_arena.Catalog.Pools.Count == 0) &&
        (definition.StateCatalog.Pools.Count == 0)
    );

    /// <summary>Returns whether a full install of <paramref name="candidate"/> installs the live arena as it stands:
    /// the candidate holds the installed document's own state section (a mutation that named no state row holds it,
    /// <see cref="WorldDocument"/>'s state edit restores it), compiled to the catalog the arena stores, so every
    /// compiled product binds to the arena's handles.</summary>
    /// <param name="candidate">The composed document, its unnamed rows restored.</param>
    /// <returns><see langword="true"/> when the install keeps the live arena, its key ordinals and every runtime
    /// binding keyed by its identity.</returns>
    internal bool KeepsArena(WorldDefinition candidate) => (
        ReferenceEquals(objA: candidate.StateRaw, objB: Definition.StateRaw) &&
        ReferenceEquals(objA: candidate.StateCatalog, objB: m_arenaCatalog)
    );

    // Re-seeds the arena from an installed document. A document whose catalog is the same instance keeps its
    // columns and reloads their values. Any other document is installed whole: its rows are the truth the install
    // loads, so nothing is carried from the replaced layout but the runtime key ledger and the participant and
    // identity lanes, and a row the document re-declares with another kind, shape or trait starts as the document
    // declares it. Generated pool rows take the same path, since they cannot pass through ordinary row import. A
    // refusal here is a door that did not prepare its replacement first (ApplyRebuild does), or a validator hole.
    [Replaces(root: typeof(StateArena))]
    internal void SyncArena(WorldDefinition definition, WorldArenaContinuity continuity) {
        if (!ReloadsArenaInPlace(definition: definition)) {
            if (!TryPrepareArenaReplacement(definition: definition, prepared: out var replacement,
                reason: out var replacementReason, settled: out var settled)) {
                throw new InvalidOperationException(message: $"the installed state section does not load into the arena: {replacementReason}");
            }

            AdoptPreparedArena(arena: replacement, continuity: continuity, definition: settled);
            return;
        }

        LoadInPlace(rows: definition.State);
        ContinueArena(arena: m_arena, continuity: continuity, previous: m_arena);
    }

    /// <summary>Re-seeds the arena from an installed document that replaced <paramref name="previous"/> in its state
    /// values alone, loading only the rows that are not the instances <paramref name="previous"/> holds at the same
    /// position.</summary>
    /// <remarks>A value write composes its candidate over the installed document and keeps every row it did not
    /// write, and the arena agrees with the installed document between ticks, so the replaced rows are the whole
    /// difference and the load costs what the write touched: an unwritten row keeps its columns, its version and its
    /// generation. Both documents hold the catalog the arena stores and no pool storage, which a value install
    /// requires before it reaches here.</remarks>
    /// <param name="definition">The document being installed.</param>
    /// <param name="previous">The document it replaces, which the arena holds.</param>
    internal void SyncArenaValues(WorldDefinition definition, WorldDefinition previous) {
        LoadInPlace(rows: ReplacedRows(definition: definition, previous: previous));
        BindArenaDocument();
    }

    private readonly List<StateRow> m_replacedRows = [];

    /// <summary>Collects the rows of <paramref name="definition"/> that are not the instances
    /// <paramref name="previous"/> holds at the same position.</summary>
    /// <param name="definition">The candidate document.</param>
    /// <param name="previous">The document it was composed over, which holds the same state catalog and so lists the
    /// same rows in the same order.</param>
    /// <returns>The replaced rows, in document order.</returns>
    internal List<StateRow> ReplacedRows(WorldDefinition definition, WorldDefinition previous) {
        var after = definition.AuthoredState;
        var before = previous.AuthoredState;
        var rows = m_replacedRows;

        rows.Clear();

        for (var index = 0; (index < after.Count); index++) {
            if (!ReferenceEquals(
                objA: after[index],
                objB: before[index]
            )) {
                rows.Add(item: after[index]);
            }
        }

        return rows;
    }

    // Reloads the named rows into the live columns and marks the document and the arena agreed. A refusal is a door
    // that did not validate the load first, or a validator hole.
    private void LoadInPlace(IReadOnlyList<StateRow> rows) {
        var time = m_ruleHost.Time;

        if (
            !m_arena.TryLoad(
            reason: out var reason,
            rows: rows,
            time: in time
        ) ||
            (reason.Length != 0)
        ) {
            throw new InvalidOperationException(message: $"the installed document does not load into the arena: {reason}");
        }

        MarkPublished();
    }
    // The document and the arena agree on every row as they stand.
    private void MarkPublished() {
        var rows = m_arena.Layout.RowCount;

        if (m_publishedVersions.Length < rows) {
            m_publishedVersions = new ulong[rows];
        }
        for (var ordinal = 0; (ordinal < rows); ordinal++) {
            var version = m_arena.RowVersion(rowOrdinal: ordinal);

            if (m_publishedVersions[ordinal] != version) {
                NoteMovedRow(
                    ordinal: ordinal,
                    rowCount: rows
                );
            }

            m_publishedVersions[ordinal] = version;
        }
    }
    // The rows a document value reads by name: a function of the document's own non-state sections, collected once
    // and carried across every publication's state-only replacement.
    private IReadOnlySet<string> DocumentValueRows() => WorldStateDocumentValues.ReferencedRows(definition: m_document.Definition);

    // Peek at changed rows before the publication consumes the journal's flags.
    private (bool Moved, bool DriveGate) PublicationChanges() {
        Array.Clear(array: m_publicationRows);
        m_arena.CopyChangedRows(rows: m_publicationRows);
        if (m_arena.Journal.Scopes != 0) { m_arena.FlagOpenRows(rows: m_publicationRows); }
        var moved = false;
        var drive = false;

        for (var row = 0; (row < m_documentRowCount); row++) {
            if (!m_publicationRows[row]) { continue; }
            moved = true;
            drive |= (m_arena.Rows[row] is WorldStateRow { GatesDrive: true });
        }
        return (moved, drive);
    }
    /// <summary>Publishes committed changed positions to every live consumer, without exporting document rows.</summary>
    public bool PublishArena(bool reconcile = true) {
        var proposal = PublicationChanges();

        if (proposal.Moved) {
            var inhabitRows = InhabitRows();

            m_snapshotKeys.Include(m_arena.ChangedKeys);
            m_arena.CopyChangedRows(clear: true, rows: m_publicationRows);
            for (var row = 0; (row < m_documentRowCount); row++) {
                if (!m_publicationRows[row]) { continue; }
                m_snapshotRows[row] = true;
                NoteMovedRow(ordinal: row, rowCount: m_documentRowCount);
                m_publishedVersions[row] = m_arena.RowVersion(rowOrdinal: row);
                m_fieldsOwed |= (m_arena.Rows[row] is WorldStateRow { Field: not null });
                m_inhabitOwed |= inhabitRows[row];
            }
            m_inhabitOwed |= m_inhabitEvery;
            m_document.MarkStateDeliveryPending();
            m_driveGateOwed |= proposal.DriveGate;
            m_consumersOwed = true;
        }
        if (reconcile && (m_consumerDeferrals == 0)) { SettleStateConsumers(); }
        return proposal.Moved;
    }

    /// <summary>Holds the state consumers (drive gates, field inputs, inhabit counts) unsettled across a run of
    /// publications until the returned scope is disposed, which settles everything those publications owed once. A
    /// writer that publishes many small writes in one pass (a field lattice's reactions) opens one so each write
    /// commits and publishes without re-deriving the consumers between writes; nothing inside the scope may read a
    /// consumer it expects one of its own writes to have moved. Scopes nest; the outermost disposal settles.</summary>
    /// <returns>The scope to dispose when the run of publications ends.</returns>
    internal StateConsumerDeferral DeferStateConsumers() {
        m_consumerDeferrals++;
        return new StateConsumerDeferral(server: this);
    }

    /// <summary>A run of publications whose state consumers settle once, at disposal (<see cref="DeferStateConsumers"/>).</summary>
    /// <param name="server">The server whose consumers the scope holds.</param>
    internal readonly ref struct StateConsumerDeferral(WorldServer server) {
        /// <summary>Ends the scope, settling the consumers when it is the outermost one.</summary>
        public void Dispose() {
            if (--server.m_consumerDeferrals == 0) { server.SettleStateConsumers(); }
        }
    }

    private void SettleStateConsumers() {
        if (!m_consumersOwed) { return; }
        var driveGate = m_driveGateOwed;
        var fields = m_fieldsOwed;
        var inhabit = m_inhabitOwed;

        m_consumersOwed = false; m_driveGateOwed = false; m_fieldsOwed = false; m_inhabitOwed = false;
        m_document.ReconcileStateConsumers(definition: m_document.Definition, driveGate: driveGate, fields: fields, inhabit: inhabit);
    }
    // The document rows whose move owes the inhabit counts a reconcile (m_inhabitRows), collected again when the
    // placements or the layout change.
    private bool[] InhabitRows() {
        var placements = m_document.Definition.Placements;
        var layout = m_arena.Layout;

        if (ReferenceEquals(objA: placements, objB: m_inhabitPlacements) && ReferenceEquals(objA: layout, objB: m_inhabitLayout)) {
            return m_inhabitRows;
        }

        var rows = new bool[m_documentRowCount];
        var every = false;

        foreach (var placement in placements) {
            if (placement.Inhabit is not { FollowsCells: true } inhabit) { continue; }
            foreach (var name in (ReadOnlySpan<string?>)[inhabit.Count?.Row, inhabit.Pool?.Row]) {
                if ((name is null) || !m_arena.Catalog.TryResolve(lane: StateLane.Document, name: name, handle: out var handle)) { continue; }
                if (layout[handle.Ordinal].VariesWithTime) { every = true; }
                if (handle.Ordinal < rows.Length) { rows[handle.Ordinal] = true; }
            }
        }

        m_inhabitRows = rows;
        m_inhabitEvery = every;
        m_inhabitPlacements = placements;
        m_inhabitLayout = layout;

        return rows;
    }
    private void BindArenaDocument() => AdoptBound(definition: m_document.Definition);
    /// <summary>Adopts this server's own projection of a definition whose state the arena already holds: every
    /// document value it binds reads the live arena (<see cref="WorldStateDocumentValues.BindLive"/>).</summary>
    /// <param name="definition">The definition to adopt.</param>
    internal void AdoptBound(WorldDefinition definition) =>
        m_document.AdoptDefinition(definition: WorldStateDocumentValues.BindLive(definition: definition, live: m_liveValues!));
    // Every search job is one resolved plan and one judge over this server's own arena, admitted at install: a
    // judge whose rules the host cannot serve refuses the plan by name rather than at a tick.
    private void RebuildSearch(WorldDefinition definition) {
        if (!WorldSearchCompilation.TryPlanAll(
            compilation: m_ruleCompilation!,
            judges: out var judgeRules,
            plans: out var authored,
            reason: out var planReason,
            scores: out var scores
        )) {
            throw new InvalidOperationException(message: $"search failed to plan after validation: {planReason}");
        }

        var plans = new ArenaSearchPlan[authored.Length];
        var judges = new IArenaSearchJudge[authored.Length];
        var host = new ArenaSearchEffectHost(
            arena: m_arena,
            documentSeed: (definition.Generation?.WorldSeed ?? 0UL),
            dynamics: definition.Dynamics,
            generators: definition.Generators,
            instanceIdentity: InstanceIdentity,
            sites: m_drawSites,
            ticksPerSecond: definition.SimulationRateHz
        );

        for (var index = 0; (index < authored.Length); index++) {
            if (!ArenaSearchPlan.TryResolve(
                catalog: m_arena.Catalog,
                drawSeed: 0UL,
                plan: authored[index],
                reason: out var resolveReason,
                resolved: out var resolved
            )) {
                throw new InvalidOperationException(message: $"search '{authored[index].Name}' does not resolve against the arena: {resolveReason}");
            }

            plans[index] = resolved;
            judges[index] = new RuleArenaSearchJudge(
                host: host,
                member: definition.Search.Rows[index].Member,
                rules: judgeRules[index],
                score: scores[index]
            );
        }

        if (!m_search.Rebuild(
            judges: judges,
            plans: plans,
            reason: out var rebuildReason
        )) {
            throw new InvalidOperationException(message: $"search failed to install after validation: {rebuildReason}");
        }
    }

    // The placement ordinal a 'placement:<id>'/'placement:$each' reference resolves to: the id's index in the
    // document's own placements list, rebuilt for a new list unless a mask-only response carried it across.
    private IReadOnlyList<WorldPlacement>? m_placementOrdinalsFrom;

    private Dictionary<string, int> m_placementOrdinals = [];

    // A response changes masks, never ids or row order. Keep the resolved addresses instead of rebuilding the
    // whole dictionary on the following tick's first placement read.
    internal void CarryPlacementOrdinals(WorldDefinition previous, WorldDefinition definition) {
        if (ReferenceEquals(objA: m_placementOrdinalsFrom, objB: previous.Placements)) {
            m_placementOrdinalsFrom = definition.Placements;
        }
    }
    internal int PlacementOrdinalOf(string id) {
        var placements = m_document.Definition.Placements;

        if (!ReferenceEquals(
            objA: m_placementOrdinalsFrom,
            objB: placements
        )) {
            var ordinals = new Dictionary<string, int>(
                capacity: placements.Count,
                comparer: StringComparer.Ordinal
            );

            for (var ordinal = 0; (ordinal < placements.Count); ordinal++) {
                ordinals[placements[ordinal].Id] = ordinal;
            }

            m_placementOrdinals = ordinals;
            m_placementOrdinalsFrom = placements;
        }

        return (m_placementOrdinals.TryGetValue(
            key: id,
            value: out var found
        )
            ? found
            : -1
        );
    }
    /// <summary>Returns one cell's fixed-point reading, preserving an absent cell as an absent outcome.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The interned cell key.</param>
    /// <returns>The value in Q48.16 raw bits, lifted from the row's own kind, or an absence.</returns>
    internal Outcome ReadArenaCell(int rowOrdinal, CellKey key) {
        if (((uint)rowOrdinal) >= ((uint)m_arena.Layout.RowCount)) {
            return Outcome.Absent;
        }

        ref readonly var layout = ref m_arena.Layout[rowOrdinal];
        var time = m_ruleHost.Time;

        if (!m_arena.TryReadLiveNumber(
            key: key,
            rowOrdinal: rowOrdinal,
            time: in time,
            value: out var raw
        )) {
            return Outcome.Absent;
        }

        return Outcome.Finite(raw: ((layout.Kind == CellKind.Fixed)
            ? raw
            : StateReader.LiftSaturating(raw: raw).Value
        ));
    }
    // The $argmax:/$argmin: extremum over a keyed row whose keys are body indices, filtered to the indices the live
    // population holds. Ties resolve to the lowest eligible index; -1 means no cell was eligible.
    internal int ResolveArgBodyOrdinal(int rowOrdinal, StateReduceOp op, int filterRowOrdinal) {
        if (((uint)rowOrdinal) >= ((uint)m_arena.Layout.RowCount)) {
            return -1;
        }

        var best = -1;
        var bestValue = FixedQ4816.Zero;
        var cursor = 0;
        var time = m_ruleHost.Time;
        var lifted = (m_arena.Layout[rowOrdinal].Kind != CellKind.Fixed);

        while (m_arena.TryNextLiveNumber(
            cursor: ref cursor,
            key: out var key,
            rowOrdinal: rowOrdinal,
            time: in time,
            value: out var raw
        )) {
            if (
                !m_arena.Keys.TryCandidateIndex(key: key, index: out var index) ||
                (index >= m_population.Capacity) ||
                (Body(index: index) is null)
            ) {
                continue;
            }
            if (
                (filterRowOrdinal >= 0) &&
                (!ReadArenaCell(
                key: key,
                rowOrdinal: filterRowOrdinal
            ).TryFinite(raw: out var filter) || (filter == 0L))
            ) {
                continue;
            }

            var value = (lifted ? StateReader.LiftSaturating(raw: raw) : FixedQ4816.FromRawBits(value: raw));

            if (
                (best < 0) ||
                ((op == StateReduceOp.Max)
                ? (value > bestValue)
                : (value < bestValue))
            ) {
                best = index;
                bestValue = value;
            }
        }

        return best;
    }

    [Replaces(root: typeof(StateArena))]
    public WorldDefinition RecompileRules(WorldDefinition definition, WorldArenaContinuity continuity, WorldRuleCompilation? compilation = null, StateArena? arena = null, bool oweWholeCells = true) {
        if (arena is null) {
            definition = SettleInstalledRows(definition: definition);
        }
        m_document.AdoptDefinition(definition: definition);
        // Recomposition may change dependencies: a compilation is reused for its exact definition, or for one that differs
        // from it only in state rows' values over the same compiled catalog, as a value install keeps the compiled rules.
        if (!ReferenceEquals(
            objA: compilation?.Definition,
            objB: definition
        )) {
            var recorded = compilation?.ReuseFor(definition) ?? m_ruleCompilation?.ReuseFor(definition);

            compilation = recorded ?? ((((compilation ?? m_ruleCompilation) is { } held) &&
                (WorldDocument.ReloadInstallKindOf(candidate: definition, live: held.Definition, rows: out _) is WorldInstallKind.Nothing or WorldInstallKind.Value))
                ? held
                : WorldRuleCompilation.Compile(definition: definition));
        }
        m_ruleHost.Install(compilation: compilation!);
        m_ruleCompilation = compilation;
        if (arena is null) {
            SyncArena(continuity: continuity, definition: definition);
        } else {
            AdoptPreparedArena(arena: arena, continuity: continuity, definition: definition, oweWholeCells: oweWholeCells);
        }
        m_ruleHost.ConfigureUndo(plans: compilation!.Groups.Where(predicate: group => (group.Undo is not null)).Select(selector: group => group.Undo!).ToArray());
        m_ruleHost.PruneLatches();
        m_tick.PruneBoardEnforcement(definition: definition);
        m_ruleHost.ReconcileDecisions();
        m_ruleHost.ReconcilePatterns(definition: definition);

        RebuildSearch(definition: definition);
        m_population.BindFlockAffinities(
            definition: definition,
            reader: m_ruleHost.EvaluateFlockAffinity
        );

        BindArenaDocument();
        return m_document.Definition;
    }

    // An edit that preserves the installed programs and arena still needs the current definition for cost reports.
    internal bool TryKeepRuleReceipt(WorldDefinition definition) {
        if (m_ruleCompilation?.ReuseFor(definition, installedBasis: m_document.Definition) is not { } receipt) { return false; }
        m_ruleCompilation = receipt;
        return true;
    }

    // The search jobs advance right after the rules, so a job judges the position this tick's rules settled and a
    // finished job's outputs are delivered with the same tick.
    private ulong m_searchTick;

    /// <summary>Advances every search job, delivering a landed job's writes with the same tick.</summary>
    /// <param name="tick">The simulation tick.</param>
    [Replaces(root: typeof(StateArena))]
    public void StepSearch(ulong tick) {
        m_searchTick = tick;

        if (m_search.Step(
            apply: m_searchApply,
            engineTick: CompletedEngineTicks,
            tick: tick
        )) {
            m_document.DeliverPending();
        }
    }
    /// <summary>Lists every search job's progress.</summary>
    public IReadOnlyList<ArenaSearchStatus> SearchStatus() {
        var status = new ArenaSearchStatus[m_search.Count];

        for (var index = 0; (index < status.Length); index++) {
            status[index] = m_search.Status(index: index);
        }

        return status;
    }
    /// <summary>Gets the installed search jobs' price: their resident bytes and per-tick upkeep, summed from their plans.</summary>
    public ArenaSearchPrice SearchPrice => m_search.Price;
    /// <summary>Gets the bytes the installed search jobs hold resident now, read from what they allocated.</summary>
    public long SearchResidentBytes => m_search.ResidentBytes;

}
