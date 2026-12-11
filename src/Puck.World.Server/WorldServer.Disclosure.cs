using Puck.Abstractions.Memory;
using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldServer {
    private readonly WorldDisclosureImages m_disclosureImages = new();
    internal void ContinueValueDisclosure(WorldDefinition before, WorldDefinition after) =>
        m_disclosureImages.ContinueValues(before, after);
    private readonly ArenaChangedKeys m_snapshotKeys = new();
    private readonly Dictionary<Principal, List<WorldDeliveryCursor>> m_deliveryCursors = [];
    // The attached streams no principal receives (a public federation observer), which a rewind cuts beside the rest.
    private readonly List<WorldDeliveryCursor> m_anonymousCursors = [];
    private readonly Dictionary<Principal, WorldRecipientView> m_readViews = [];
    [SideTable(reason: "one capability view per mounted addon, carrying its own write scratch")]
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<WorldAddonRow, WorldRecipientView> m_addonReadViews = new();

    /// <summary>The operator's disclosure work and shared storage measurement.</summary>
    public string DescribeDisclosureBudget() => m_disclosureImages.Describe();
    /// <summary>Gets the <c>world.disclosure</c> counters: the shared image table's monotonic composition work.</summary>
    public Puck.Abstractions.Counting.IWorkCounterSource DisclosureWorkSource => m_disclosureImages.Work;

    // The operator's replica view, which reads every row whole: the whole reader a session's scene is compared with.
    private WorldRecipientView? m_wholeView;
    // The scene identity a whole reader of this world is handed now (WorldRecipientView.SceneIdentity), computed once
    // per audience while nothing it reads moves.
    internal Puck.Assets.ContentPin WholeSceneIdentity() => (m_wholeView ??= DeliveryView(Principal.Console, WorldDisclosureTier.Replica)).SceneIdentity!.Value;

    internal WorldRecipientView DeliveryView(Principal? recipient, WorldDisclosureTier tier, Func<bool>? observes = null, Func<bool>? readsDocument = null) =>
        new(() => Definition, () => Arena, recipient, tier, observes ?? (() => true), m_disclosureImages,
            AuthorityIdentity, () => DeliveryTime, () => recipient is { } actor && Grants.IsOperator(actor), readsDocument, () => MachineCatalog);
    // The host's machine vocabulary, whose descriptors say which machine configuration fields name a state row: every
    // write capability this server mints, live or detached, reads a machine's configuration through it.
    internal Puck.Abstractions.Machines.IMachineValidationCatalog? MachineCatalog => m_machines?.ValidationCatalog;

    /// <summary>Mints the live capability this ingress-stamped console invocation reads through.</summary>
    /// <param name="context">The invocation's context, carrying its stamped principal.</param>
    /// <returns>The caller's view at its admission ceiling.</returns>
    /// <exception cref="InvalidOperationException">The caller is a session whose state-observation query is refused:
    /// it is admitted at <see cref="WorldDisclosureTier.Frames"/>, its observation ended or its epoch is retired, or
    /// it holds no observe all.</exception>
    public WorldRecipientView ReadView(CommandContext context) => ReadView(context.Principal);

    /// <summary>Mints the live capability for a mounted addon's host-side identity.</summary>
    public WorldRecipientView ReadAddonView(string name) => PolicyView(Principal.Addon(name));

    // The read door. A session reads only while its state-observation query would be answered: its observation is
    // attached and live, its tier carries a document and it holds observe all. Frames, an ended or retired epoch and
    // a revoked grant refuse here, the same decision the query door makes, so no read answers a session that the
    // query door refuses, and an admitted session reads at its own delivery ceiling.
    internal WorldRecipientView ReadView(Principal? recipient) {
        using (EnterAtTickBoundary()) {
            ThrowIfTickPending();
            return ReadSettledView(recipient);
        }
    }

    private WorldRecipientView ReadSettledView(Principal? recipient) {
        if (recipient is { Kind: PrincipalKind.Session } session) {
            if (!AllowsSessionQuery(session, StateObservationsQuery) || !m_sessionSinks.TryGetValue(session, out var attached)) {
                throw new InvalidOperationException(WorldSessionObservation.QueryRefusal);
            }
            return attached.Observation.View;
        }
        return PolicyView(recipient);
    }
    private static readonly WorldQuery StateObservationsQuery = new WorldQuery.StateObservations();

    // The write door: the capability every recipient write, guard and refusal is decided through (complete admission,
    // live state commands, typed cell writes). A write is judged by the writer's declared policy alone, so the door
    // mints the policy's own tier for every principal: never a session's delivery ceiling or its live observation,
    // which restrict what its stream carries, not what it may write. Whether a session may act at all is the
    // submission door's (a stale epoch is refused before admission), and what it may write is its grants'.
    // A guard over the document is a read of it, so a session's write capability answers one only while its read
    // door hands it a replica document (WorldRecipientView.AdmitsDefinition); every other principal reads at Replica.
    internal WorldRecipientView WriteView(Principal? recipient) => (recipient is { Kind: PrincipalKind.Session } session)
        ? DeliveryView(session, WorldDisclosureTier.Replica, readsDocument: () => ReadsDocument(session))
        : PolicyView(recipient);
    private bool ReadsDocument(Principal session) => AllowsSessionQuery(session, StateObservationsQuery) &&
        m_sessionSinks.TryGetValue(session, out var attached) && (attached.Observation.View.Ceiling == WorldDisclosureTier.Replica);

    internal StateReadAccess ReadForWrite(WorldRecipientView view) {
        var arena = Arena;
        return view.IsAuthority ? arena.ReadAccess : arena.RestrictReads(ordinal => view.Admits(arena.Catalog.Descriptors[ordinal].Name));
    }

    // The capability at the policy's own tier: Replica, always observing. Seats, the console, the world and mounted
    // addons keep theirs; any other principal is minted one per use.
    private WorldRecipientView PolicyView(Principal? recipient) {
        if (recipient is { Kind: PrincipalKind.Addon } addon &&
            WorldDefinitionRows.FindAddon(Definition.Addons, addon.Name!) is { } declaration) {
            if (!m_addonReadViews.TryGetValue(declaration, out var addonView)) {
                addonView = DeliveryView(addon, WorldDisclosureTier.Replica);
                m_addonReadViews.AddOrUpdate(declaration, addonView);
            }
            return addonView;
        }
        if (recipient is not { } actor || actor.Kind is not (PrincipalKind.Seat or PrincipalKind.Console or PrincipalKind.World)) {
            return DeliveryView(recipient, WorldDisclosureTier.Replica);
        }
        if (!m_readViews.TryGetValue(actor, out var view)) {
            m_readViews[actor] = view = DeliveryView(actor, WorldDisclosureTier.Replica);
        }
        return view;
    }

    internal void AttachCursor(Principal? recipient, WorldDeliveryCursor cursor) {
        var streams = m_anonymousCursors;
        if ((recipient is { } actor) && !m_deliveryCursors.TryGetValue(actor, out streams)) { m_deliveryCursors[actor] = streams = []; }
        if (!streams!.Contains(cursor)) { streams.Add(cursor); }
    }
    // Opens the next span of every stream the world delivers when a restored checkpoint replaces its timeline: the
    // authority's own fan-out moves to its next timeline and every attached stream cuts, so the restored world reaches
    // each reader only after it dropped what the replaced timeline delivered, and every scene proof, issued in a span,
    // ends with it. Called before the restored world is delivered.
    internal void RewindStreams() {
        Output.BeginTimeline();
        foreach (var cursor in m_anonymousCursors) { cursor.Rewind(); }
        foreach (var streams in m_deliveryCursors.Values) {
            foreach (var cursor in streams) { cursor.Rewind(); }
        }
    }
    internal void DetachCursor(Principal? recipient, WorldDeliveryCursor cursor) {
        if (recipient is not { } actor) {
            _ = m_anonymousCursors.Remove(cursor);
            return;
        }
        if (!m_deliveryCursors.TryGetValue(actor, out var streams)) { return; }
        streams.Remove(cursor);
        if (streams.Count == 0) { m_deliveryCursors.Remove(actor); }
    }
    internal WorldDocumentVersion RecipientVersion(Principal recipient) {
        if (Grants.IsOperator(recipient)) { return DocumentVersion; }
        // A submission with no unambiguous observation stream has received no version. Never substitute an
        // authority install count, or another stream's potentially higher-fidelity delivery count.
        var sequence = m_deliveryCursors.TryGetValue(recipient, out var streams) && streams.Count == 1 ? streams[0].Sequence : 0;
        return DocumentVersion with { Sequence = sequence };
    }
}

/// <summary>Adapts the view's row replacements and lattice disclosure to the snapshot carrier. Both sinks use this one
/// path.</summary>
/// <remarks>
/// <para>The cells <see cref="Advance"/> and the runs <see cref="AdvanceFields"/> return are borrowed for the delivery in
/// hand: this carrier's scratch, which its next call overwrites, or, when every cell is disclosed (and no row is
/// replaced), the incoming carrier itself, as the authority's own snapshot cells are borrowed
/// (<see cref="WorldSnapshot.DocumentCells"/>, <see cref="WorldSnapshot.Fields"/>). A sink hands them on within the
/// delivery, and whatever applies, encodes or samples them copies what it keeps.</para>
/// <para>A stream's lattice runs name fields through a catalog of its own (<see cref="WorldFieldCatalog"/>): the
/// authority's, when the stream read every field whole as it first carried one, and otherwise one that lists each
/// field the first time the stream discloses a cell of it, so no catalog names a field its stream never disclosed.
/// Runs a stream reads whole under the authority's catalog are handed on as they came, serial included, which is what
/// lets readers in one process apply them once (<see cref="Puck.World.Client.WorldFieldImage"/>).</para>
/// </remarks>
internal sealed class WorldDeliveryRows {
    // The cells a scratch may stand at whatever its deliveries carry: past it, a scratch whose last delivery filled
    // less than one part in ScratchSlack of it is let go.
    private const int ScratchKept = 1024;
    private const int ScratchSlack = 8;

    private DocumentCellDelta[] m_cells = [];
    // The stream's lattice runs, the authority catalog they were last mapped from, this stream's catalog, and each
    // authority ordinal's ordinal in it (-1 for a field the stream has not disclosed).
    private readonly WorldFieldChangeBuffer m_fields = new();
    private WorldFieldCatalog? m_authorityCatalog;
    private WorldFieldCatalog? m_catalog;
    private int[] m_streamOrdinals = [];
    private int m_count;
    // Whether the scratch has carried no delivery yet: a sink's first is its whole world.
    private bool m_first = true;
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_changed = new();
    private int[] m_changedRows = [];

    /// <summary>Lets the scratch go once the delivery it carried has been handed on, when it stands at a size its
    /// deliveries do not use. A sink's first delivery carries the whole world and every later one a tick's changes, so
    /// a scratch kept at its high-water holds a world's cells, and the rows and names they reference, for the life of
    /// every session, a session that then goes quiet included. A scratch a sink's deliveries keep filling stays.</summary>
    internal void Settle() {
        if ((m_cells.Length > ScratchKept) && (m_first || (m_count < (m_cells.Length / ScratchSlack)))) {
            m_cells = [];
            m_count = 0;
        }
        m_fields.TrimExcess(kept: ScratchKept, slack: ScratchSlack, whatever: m_first);
        m_first = false;
    }

    /// <summary>Discloses one snapshot's lattice runs to the stream: a field the view reads whole travels whole, any other
    /// carries only the cells the view discloses, and each run is renamed into the stream's catalog.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="fields">The authority's runs, under its catalog.</param>
    /// <returns>The stream's runs, borrowed until the next call.</returns>
    internal WorldFieldChanges AdvanceFields(WorldRecipientView view, in WorldFieldChanges fields) {
        using var hold = view.Admit();
        var authority = (fields.Catalog ?? m_authorityCatalog);

        if (authority is null) { return default; }
        if (!ReferenceEquals(objA: authority, objB: m_authorityCatalog)) { MapCatalog(authority: authority); }
        // A stream that reads every field whole as it first carries one, or as it carries a full image (which a reader
        // takes whole, catalog and all), names fields by the authority's catalog; any other names them by its own.
        if (((m_catalog is null) || (fields.Full && !ReferenceEquals(objA: m_catalog, objB: authority))) && ReadsEveryField(view: view, authority: authority)) {
            m_catalog = authority;
            for (var ordinal = 0; (ordinal < m_streamOrdinals.Length); ordinal++) { m_streamOrdinals[ordinal] = ordinal; }
        }
        m_catalog ??= WorldFieldCatalog.Empty;

        var runs = fields.Runs.Span;
        var whole = ReferenceEquals(objA: m_catalog, objB: authority);

        for (var index = 0; (whole && (index < runs.Length)); index++) { whole = view.ReadsWhole(row: authority[runs[index].Field].Field); }
        // Every run read whole under the authority's catalog: the runs are handed on as they came.
        if (whole) { return fields; }

        var cells = fields.Cells.Span;
        var values = fields.Values.Span;

        m_fields.Clear();
        foreach (ref readonly var run in runs) {
            var address = authority[run.Field];

            if (!view.TryResolveRow(ordinal: out var row, row: address.Field)) { continue; }
            var reads = view.ReadsWhole(row: row);
            var source = values.Slice(start: run.ValueStart, length: run.Count);
            var stream = m_streamOrdinals[run.Field];

            if (reads && run.Dense) {
                source.CopyTo(destination: m_fields.AppendDense(count: run.Count, field: Ordinal(address: address, authorityOrdinal: run.Field, stream: stream)));
                continue;
            }
            // A sparse run read whole is copied as it is; any other run keeps only the cells the view discloses.
            var kept = m_fields.AppendSparse(cells: out var keptCells, count: run.Count, field: Math.Max(val1: stream, val2: 0));
            var count = 0;

            for (var index = 0; (index < run.Count); index++) {
                var cell = (run.Dense ? index : cells[(run.CellStart + index)]);

                if (!reads && !view.Discloses(key: IndexKeyCache.Get(index: cell), row: row)) { continue; }
                keptCells[count] = cell;
                kept[count++] = source[index];
            }
            m_fields.TrimLast(count: count);
            if ((count > 0) && (stream < 0)) { m_fields.RenameLast(field: Ordinal(address: address, authorityOrdinal: run.Field, stream: stream)); }
        }
        return m_fields.ToChanges(catalog: (m_catalog ?? WorldFieldCatalog.Empty), full: fields.Full);
    }
    // Maps a new authority catalog onto the stream's: by address into a catalog of the stream's own, or afresh when the
    // stream named fields by the authority's previous catalog.
    private void MapCatalog(WorldFieldCatalog authority) {
        if (ReferenceEquals(objA: m_catalog, objB: m_authorityCatalog)) { m_catalog = null; }
        m_authorityCatalog = authority;
        m_streamOrdinals = new int[authority.Count];
        for (var ordinal = 0; (ordinal < m_streamOrdinals.Length); ordinal++) {
            m_streamOrdinals[ordinal] = ((m_catalog is { } held) ? held.Addresses.IndexOf(value: authority[ordinal]) : -1);
        }
    }
    // Whether the view reads every field of the authority's catalog whole.
    private static bool ReadsEveryField(WorldRecipientView view, WorldFieldCatalog authority) {
        foreach (var address in authority.Addresses) {
            if (!view.ReadsWhole(row: address.Field)) { return false; }
        }
        return true;
    }
    // The stream ordinal of an authority field the stream now discloses, listing it in the stream's catalog the first
    // time.
    private int Ordinal(WorldFieldAddress address, int authorityOrdinal, int stream) {
        if (stream >= 0) { return stream; }
        m_catalog = (m_catalog ?? WorldFieldCatalog.Empty).Append(address: address);
        return (m_streamOrdinals[authorityOrdinal] = (m_catalog.Count - 1));
    }

    internal ReadOnlyMemory<DocumentCellDelta> Advance(WorldRecipientView view, WorldDeliveryCursor cursor,
        ReadOnlyMemory<DocumentCellDelta> changes, bool rows) {
        using var hold = view.Admit();
        // The delivery before this one is over (its cells were borrowed until this call), so a sink that never calls
        // Settle lets an oversized scratch go here.
        if ((m_cells.Length > ScratchKept) && (m_count < (m_cells.Length / ScratchSlack))) { m_cells = []; }
        m_count = 0;
        m_changed.Clear();
        var sequence = cursor.Sequence;
        var span = changes.Span;
        // The view's answers stand for the whole call, so consecutive cells of one row share one answer.
        var wholeRow = -1;
        var wholeRowReads = false;
        // The disclosed cells keep their order; each unbroken run of them is copied at once.
        var run = 0;
        for (var index = 0; index < span.Length; index++) {
            ref readonly var delta = ref span[index];
            var discloses = false;
            if (rows) {
                m_changed.Add(index: delta.Row);
                if (delta.Row != wholeRow) { wholeRow = delta.Row; wholeRowReads = view.ReadsWhole(delta.Row); }
                discloses = wholeRowReads;
            }
            if (!discloses) {
                AppendRun(span[run..index]);
                run = (index + 1);
            }
        }
        // Every cell disclosed and nothing to replace: the carrier is handed on as it came.
        var passThrough = (run == 0);
        if (!passThrough) { AppendRun(span[run..]); }
        if (rows) {
            var changedCount = m_changed.Count;
            ArrayCapacity.EnsureScratch(ref m_changedRows, changedCount);
            m_changed.Members.CopyTo(m_changedRows);
            var changedRows = m_changedRows.AsSpan(0, changedCount);
            changedRows.Sort();
            foreach (var replacement in view.Advance(cursor, changedRows)) {
                var image = replacement.Image;
                if (passThrough) { AppendRun(span); passThrough = false; }
                // A row becoming wholly readable replaces its prior restricted image once, even when the raw
                // carrier also included that row's writes.
                RemoveRow(replacement.Row);
                Append(new DocumentCellDelta(replacement.Row, -1, image.Cells.Count,
                    Observation: view.ReadsWhole(replacement.Row) ? null : image.Observation));
                for (var position = 0; position < image.Cells.Count; position++) {
                    var cell = image.Cells[position];
                    Append(new DocumentCellDelta(replacement.Row, position,
                        Image: new ArenaCellImage(cell.Key, cell.Value, cell.Behavior, cell.Clock)));
                }
            }
        }
        var delivered = (passThrough ? changes : m_cells.AsMemory(0, m_count));
        if (rows && !delivered.IsEmpty && cursor.Sequence == sequence) { cursor.DeliveredRows(view); }
        return delivered;
    }
    private void Append(in DocumentCellDelta delta) {
        ArrayCapacity.EnsureLength(ref m_cells, m_count + 1);
        m_cells[m_count++] = delta;
    }
    private void AppendRun(ReadOnlySpan<DocumentCellDelta> cells) {
        if (cells.IsEmpty) { return; }
        ArrayCapacity.EnsureLength(ref m_cells, checked(m_count + cells.Length));
        cells.CopyTo(m_cells.AsSpan(m_count));
        m_count += cells.Length;
    }
    // Drops the row's cells already carried, keeping the rest in order.
    private void RemoveRow(int row) {
        var kept = 0;
        for (var index = 0; index < m_count; index++) {
            if (m_cells[index].Row != row) { m_cells[kept++] = m_cells[index]; }
        }
        Array.Clear(m_cells, kept, m_count - kept);
        m_count = kept;
    }
}
