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
/// hand: a scratch the carrier holds until the sink settles the delivery (<see cref="Settle"/>) or delivers again, or,
/// when every cell is disclosed (and no row is replaced), the incoming carrier itself, as the authority's own snapshot
/// cells are borrowed (<see cref="WorldSnapshot.DocumentCells"/>, <see cref="WorldSnapshot.Fields"/>). A sink hands them
/// on within the delivery, and whatever applies, encodes or samples them copies what it keeps.</para>
/// <para>The scratches are shared: a delivery that needs one borrows it from a few every sink keeps between deliveries
/// (<see cref="Settle"/> gives it back, empty of every row and name it carried), so a world's high-water of cells, which a
/// sink's first delivery and every whole-world delivery after it (a cut, a primer, a whole-cells tick) carry, is grown
/// once and held by the deliveries in flight at once rather than by every session.</para>
/// <para>A stream's lattice disclosure and catalog are its <see cref="WorldFieldStream"/>'s.</para>
/// </remarks>
public sealed class WorldDeliveryRows {
    // The scratches no delivery holds, kept between deliveries for every sink, at most FreeKept, each empty of the cells
    // it carried; the largest are kept.
    private const int FreeKept = 4;
    private static readonly DocumentCellDelta[]?[] Free = new DocumentCellDelta[]?[FreeKept];

    private DocumentCellDelta[] m_cells = [];
    private readonly WorldFieldStream m_fields = new();
    private int m_count;
    // The cells the delivery in hand's carrier holds.
    private int m_carried;
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_changed = new();
    private int[] m_changedRows = [];

    /// <summary>Gives the scratch back once the delivery it carried has been handed on: emptied of the cells, and so of
    /// the rows and names they reference, it is kept for the next delivery that needs one, this sink's or another's. A
    /// sink that never settles gives it back at its next delivery.</summary>
    public void Settle() {
        if (m_cells.Length == 0) {
            m_count = 0;

            return;
        }

        var scratch = m_cells;

        Array.Clear(array: scratch, index: 0, length: m_count);
        m_cells = [];
        m_count = 0;
        lock (Free) {
            // An empty place takes it; otherwise it stands in for the smallest kept, if it is larger.
            var smallest = -1;

            for (var index = 0; (index < Free.Length); index++) {
                if (Free[index] is not { } held) {
                    Free[index] = scratch;

                    return;
                }
                if ((smallest < 0) || (held.Length < Free[smallest]!.Length)) {
                    smallest = index;
                }
            }
            if (Free[smallest]!.Length < scratch.Length) {
                Free[smallest] = scratch;
            }
        }
    }
    // Makes room for `required` cells, borrowing a kept scratch for the delivery in hand first: the smallest that holds
    // the delivery's carrier (m_carried, which a delivery copies at most of), so a tick's few cells leave a whole
    // world's scratch to the delivery that needs it, else the largest, which grows.
    private void EnsureRoom(int required) {
        var wanted = Math.Max(val1: required, val2: m_carried);

        if (m_cells.Length == 0) {
            lock (Free) {
                var chosen = -1;

                for (var index = 0; (index < Free.Length); index++) {
                    if (Free[index] is not { } held) {
                        continue;
                    }
                    if (chosen < 0) {
                        chosen = index;

                        continue;
                    }

                    var best = Free[chosen]!.Length;

                    if ((best < wanted) ? (held.Length > best) : ((held.Length >= wanted) && (held.Length < best))) {
                        chosen = index;
                    }
                }
                if ((chosen >= 0) && ((Free[chosen]!.Length >= wanted) || (wanted < 4096))) {
                    m_cells = Free[chosen]!;
                    Free[chosen] = null;
                }
            }
            if (m_cells.Length == 0) {
                if (wanted >= 4096) {
                    m_cells = new DocumentCellDelta[checked(wanted + (wanted >> 3))];
                } else {
                    ArrayCapacity.EnsureLength(array: ref m_cells, required: wanted);
                }
                return;
            }
        }
        if (m_cells.Length < required) {
            if (wanted >= 4096) {
                Array.Resize(array: ref m_cells, newSize: checked(wanted + (wanted >> 3)));
            } else {
                ArrayCapacity.EnsureLength(array: ref m_cells, required: wanted);
            }
        }
    }

    /// <summary>Discloses one snapshot's lattice runs to the stream: a field the view reads whole travels whole, any other
    /// carries only the cells the view discloses, and each run is renamed into the stream's catalog.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="fields">The authority's runs, under its catalog.</param>
    /// <returns>The stream's runs, borrowed until the next call.</returns>
    internal WorldFieldChanges AdvanceFields(WorldRecipientView view, in WorldFieldChanges fields) {
        using var hold = view.Admit();
        return m_fields.Advance(disclosure: view, fields: in fields);
    }

    /// <summary>Discloses one snapshot's document cells to the stream: a cell of a row the view reads whole travels as it
    /// came, any other is dropped, and every row whose image the stream is owed afresh travels as its image.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="cursor">The stream's delivery cursor.</param>
    /// <param name="changes">The authority's cells.</param>
    /// <param name="rows">Whether the stream is delivered rows (a replica); a stream that is not carries no cell.</param>
    /// <returns>The stream's cells: the carrier itself when it discloses every cell and replaces no row, else a scratch
    /// borrowed until <see cref="Settle"/> or the next call.</returns>
    public ReadOnlyMemory<DocumentCellDelta> Advance(WorldRecipientView view, WorldDeliveryCursor cursor,
        ReadOnlyMemory<DocumentCellDelta> changes, bool rows) {
        using var hold = view.Admit();
        // The delivery before this one is over (its cells were borrowed until this call), so a sink that never calls
        // Settle gives its scratch back here.
        Settle();
        m_changed.Clear();
        var sequence = cursor.Sequence;
        var span = changes.Span;
        m_carried = span.Length;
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
                EnsureRoom(required: checked(m_count + 1 + image.Cells.Count));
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
        EnsureRoom(required: (m_count + 1));
        m_cells[m_count++] = delta;
    }
    private void AppendRun(ReadOnlySpan<DocumentCellDelta> cells) {
        if (cells.IsEmpty) { return; }
        EnsureRoom(required: checked(m_count + cells.Length));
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
