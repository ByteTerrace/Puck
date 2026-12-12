using Puck.Abstractions.Memory;
using Puck.Assets;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>A replacement computed from the current view and this stream's last delivered image.</summary>
public readonly record struct WorldRowReplacement(int Row, WorldRecipientImage Image);

/// <summary>What a replica stream owes its reader, now, to complete a document it was just handed.</summary>
public enum WorldReplicaCompletion : byte {
    /// <summary>Nothing now: the stream's attach primer, or the running tick's own snapshot, completes it.</summary>
    None,
    /// <summary>The observation headers of its restricted rows, which a snapshot of the body table alone carries.</summary>
    Rows,
    /// <summary>The whole primer: every body, document cell and lattice cell.</summary>
    Whole,
}

/// <summary>One delivery stream's history. Definition and row delivery seed the same hashes; reads cannot move
/// them. Versions count observable deliveries in this stream, never authority installs.</summary>
/// <remarks><para>The cursor is the one place that knows what its stream was delivered, so it is the one place that
/// decides a cut, and while it serves the stream it is the one writer of the stream's generation
/// (<see cref="Stamp"/>, over the stream's <see cref="WorldStreamLineage"/>). A cut is the loss of something the
/// stream was delivered from a part of the world that can withhold from it, decided from two things the recipient itself
/// sees: what the stream last delivered and what its view discloses now. It happens when a cell held in a row that can
/// withhold (by its own policy, a cell policy or a containing zone) is missing from the row's image now (a row the stream
/// read whole and that begins to withhold among them, which cuts only when a cell it read is unreadable now), when the
/// stream stops observing (<see cref="Release"/>), and when the body policy changes to one that redacts
/// (<see cref="ObserveBodies"/>). A deletion in a row the recipient reads whole, a body leaving the recipient's projection
/// under an unchanged body policy, and a changed value in a cell it still reads are not cuts.</para>
/// <para>Every row that can withhold is imaged at every ceiling (<see cref="WorldRecipientView.ReadsWhole(int)"/>), so a
/// placement dealt from a row, a field region or a solid size leaves a recipient's projection only when a cell it reads
/// stops being readable, and the row rules decide those too. A row whose content does not reach the recipient at its
/// ceiling (<see cref="WorldRecipientView.ReadsWhole(int)"/> answers through the same inclusion: below a replica, a row
/// nobody presents that cannot withhold) is not held, so a restriction that first makes it a row the stream is imaged
/// loses nothing. Because the rules read nothing but the delivered images and the current disclosure, a change hidden
/// throughout (a hidden install, a policy the recipient never passed added or removed, a write to a row it never read)
/// cannot move the generation.</para></remarks>
public sealed class WorldDeliveryCursor {
    // A row as the stream last held it. A row it read cell by cell is held as the image it was delivered. A row it read
    // whole is held as the keys the row had, which is all a later loss is decided from (Loses), so a write to such a
    // row's values costs the cursor nothing and no image of the row is built for it.
    private readonly record struct HeldRow(WorldRecipientImage? Image, WorldRowMembers Keys) {
        public bool Whole => (Image is null);
        // Whether the stream read any cell of the row.
        public bool ReadCells => ((Image is { } image) ? (image.Cells.Count != 0) : !Keys.Keys.IsEmpty);
    }

    // Every row of the stream's document, by name, as it last held it.
    private readonly Dictionary<string, HeldRow> m_rows = new(comparer: StringComparer.Ordinal);
    private readonly HashSet<int> m_metadataPrimers = [];
    // Advance's scratch: the rows a change can move, and the same in row order.
    private readonly Puck.Abstractions.Collections.MarkedIndexSet m_affected = new();
    private int[] m_ordered = [];
    private Puck.Abstractions.Sha256Digest? m_definition;
    private ContentPin? m_frame;
    // The frame's digest less its placements, and the placement rows, of the document the stream holds: what a moved
    // frame is diffed against when the stream takes its placement rows alone (TryDeliverPlacements).
    private ContentPin? m_rest;
    private IReadOnlyList<WorldPlacement>? m_placements;
    private byte[]? m_placementsHeader;
    // The field regions of the stream's last document, whether that document kept every field cell of the one before
    // it, and whether it was the stream's first, which its attach primer completes.
    private IReadOnlyList<WorldFieldsSection>? m_fields;
    private bool m_keepsFields;
    private bool m_attachDocument;
    private bool m_admitted;
    private bool m_operator;
    // The stream's identity, its span and the last record it stamped, which this cursor stamps from while it is the
    // segment that last opened them.
    private readonly WorldStreamLineage m_lineage;
    private bool m_seeded;
    private bool m_cutOwed;
    private WorldObserverDisclosureMode? m_bodyMode;
    private float? m_bodyRadius;

    /// <summary>Initializes a new instance of the <see cref="WorldDeliveryCursor"/> class, as the segment that stamps
    /// <paramref name="lineage"/> from now on.</summary>
    /// <param name="lineage">The stream this cursor delivers a segment of, or <see langword="null"/> for a stream of
    /// its own. A stream another segment has stamped opens a new generation here, so the cursor owes its reader the
    /// cut and the whole disclosed document first (<see cref="CutOwed"/>).</param>
    public WorldDeliveryCursor(WorldStreamLineage? lineage = null) {
        m_lineage = (lineage ?? new WorldStreamLineage());
        m_cutOwed = m_lineage.Open(owner: this);
    }

    /// <summary>The sequence this stream has delivered.</summary>
    public long Sequence { get; private set; }
    /// <summary>Gets the stream's current span: zero at admission, one more at each cut.</summary>
    public long Generation => m_lineage.Generation;
    /// <summary>Gets the stream's opaque identity (<see cref="WorldStreamLineage.Stream"/>).</summary>
    public ulong Stream => m_lineage.Stream;
    /// <summary>Gets where the stream stands (<see cref="WorldStreamLineage.Position"/>): its identity, its current
    /// generation and the ordinal of the last record it stamped, which a reader that applied it holds.</summary>
    public WorldStreamStamp Position => m_lineage.Position;
    /// <summary>Stamps the stream's next record: the stream's identity, its current generation and the next ordinal.
    /// Every record a stream sends takes exactly one stamp, so the ordinals a reader receives rise by one.</summary>
    /// <returns>The record's stamp.</returns>
    /// <exception cref="InvalidOperationException">Another segment has opened the stream since this cursor
    /// did.</exception>
    public WorldStreamStamp Stamp() => m_lineage.Stamp(owner: this);
    /// <summary>Whether the replica's current disclosed document equals the one this stream delivered, including
    /// subsequent row snapshots. Used at a traveller's install boundary, never against the authority identity.</summary>
    public bool Holds(WorldRecipientView view) => m_definition is null || m_definition == view.Images.DefinitionIdentity(view);
    /// <summary>Whether a replica's disclosed document less its state rows (its placements among them) moved since
    /// this stream last delivered a document, or the recipient's authority did. A value-only change moves it when it
    /// changes what the recipient's placements read, a dealt cell turning readable or a zone move among them; an
    /// authority transition moves it when it makes or unmakes the recipient an operator; a hidden-only change never
    /// does, so whether a value-only delivery carries the document is a function of the recipient's view
    /// alone.</summary>
    /// <param name="view">The stream's view.</param>
    /// <returns><see langword="true"/> when the stream owes a document for a value-only change.</returns>
    public bool FrameMoved(WorldRecipientView view) => view.Observes && (view.Ceiling == Puck.World.Protocol.WorldDisclosureTier.Replica) &&
        (m_operator != view.IsAuthority || m_frame != view.Images.FrameIdentity(view));
    /// <summary>Delivers a definition only when its observable content differs, and seeds all its row images. The
    /// delivered document names its fonts and audio rows by their pins, which a recipient in another process reads
    /// through its content resolver (<see cref="WorldContentIndex"/>), never through the authority's paths.</summary>
    /// <param name="view">The stream's view.</param>
    /// <returns>The document owed, or <see langword="null"/> when the recipient already holds it.</returns>
    public WorldDefinition? DeliverDefinition(WorldRecipientView view) {
        if (!view.Observes || view.Ceiling != WorldDisclosureTier.Replica) { return null; }
        var identity = view.Images.DefinitionIdentity(view);
        (m_frame, m_rest) = view.Images.FramePins(view);
        // A stream that holds the identity holds its placements, whichever door brought them.
        (m_placements, m_placementsHeader) = view.Images.DisclosedPlacements(view);
        if (identity == m_definition) { if (m_operator != view.IsAuthority) { Seed(view); } return null; }
        m_definition = identity;
        Seed(view);
        Delivered();
        var document = view.Images.Definition(view);
        var fields = document.FieldRegions;
        m_keepsFields = (m_fields is not null) && WorldFieldsSection.KeepsCells(held: m_fields, next: fields);
        m_fields = fields;
        m_attachDocument = !m_admitted;
        m_admitted = true;
        return document;
    }

    /// <summary>Decides what the stream owes its reader, now, to complete the document <see cref="DeliverDefinition"/>
    /// just returned. Every document carries every cell the reader may read but no observation header, and a reader
    /// reloads the rows it replaces (all of them, or only those whose disclosed instance changed), so the headers of its
    /// restricted rows are owed (<see cref="OwesRows"/>) until a snapshot's rows advance through this cursor. The stream's first document is completed by its attach primer. A cut, a
    /// whole-document replacement (a shape change or a jump, whose bodies and lattice values may have moved without a
    /// delta) and a document whose fields the reader does not all keep owe the whole primer. Any other replacement (a
    /// frame move, an authority transition) owes only the headers, which the running tick's own snapshot carries when it
    /// follows the delivery to this reader.</summary>
    /// <param name="cut">Whether the delivery opened a new generation.</param>
    /// <param name="replaced">Whether the document came through the whole-document door rather than a state delivery.</param>
    /// <param name="snapshotFollows">Whether the running tick's snapshot reaches this reader after the delivery.</param>
    /// <returns>What completes the document now.</returns>
    public WorldReplicaCompletion Completion(bool cut, bool replaced, bool snapshotFollows) {
        if (m_attachDocument) { return WorldReplicaCompletion.None; }
        if (cut || replaced || !m_keepsFields) { return WorldReplicaCompletion.Whole; }
        return (OwesRows && !snapshotFollows) ? WorldReplicaCompletion.Rows : WorldReplicaCompletion.None;
    }

    /// <summary>Advances an already primed replica over a presentation edit, provided its disclosed state and
    /// policy still describe the same stream. A stream that needs a primer uses the ordinary definition door.</summary>
    public bool TryDeliverPresentation(WorldRecipientView view, WorldPresentationRows rows, out bool moved) {
        moved = false;
        if (rows.ChangesProjectionDependencies || !view.Observes || view.Ceiling != WorldDisclosureTier.Replica || m_cutOwed || m_definition is null ||
            m_operator != view.IsAuthority || !view.Images.TryAdvanceAppearance(view, m_frame, m_definition, out var frame, out var rest, out var identity)) {
            return false;
        }
        if (m_frame == frame) { return true; }
        m_frame = frame;
        m_rest = rest;
        m_definition = identity;
        moved = true;
        Delivered();
        return true;
    }
    /// <summary>Advances a primed replica over a value-only change that moved its frame (<see cref="FrameMoved"/>) in
    /// its placements alone, handing back the placement rows that moved in place of the whole document: the rows its
    /// audience's own composition holds now that differ from those the stream was last handed
    /// (<see cref="WorldDisclosureImages.TryAdvancePlacements"/>). Every row and holding is read from the document the
    /// whole-document door would deliver, so a recipient is handed nothing that document withholds; the state rows
    /// stay with the snapshots' cell channel, as for any value-only change. A stream owed a cut, an authority transition,
    /// a frame that moved in another section, or placements that changed shape takes the whole document instead.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="rows">The rows owed, possibly none, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the rows bring the stream's reader to the disclosed document's frame.</returns>
    public bool TryDeliverPlacements(WorldRecipientView view, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldPresentationRows? rows) {
        rows = null;
        if (!view.Observes || (view.Ceiling != WorldDisclosureTier.Replica) || m_cutOwed || (m_definition is null) || (m_rest is not { } rest) ||
            (m_placements is not { } held) || (m_placementsHeader is not { } heldHeader) || (m_operator != view.IsAuthority) ||
            !view.Images.TryAdvancePlacements(view, rest, held, heldHeader, out rows, out var placements, out var header, out var frame, out var identity)) {
            return false;
        }
        m_frame = frame;
        m_placements = placements;
        m_placementsHeader = header;
        m_definition = identity;
        if (rows.Count != 0) { Delivered(); }
        return true;
    }
    /// <summary>Records the images a presentation delivery actually carried.</summary>
    public void Delivered(WorldRecipientView view) { Seed(view); Delivered(); }
    /// <summary>Records the images a presentation delivery carried when only <paramref name="rows"/> can differ from
    /// what the stream holds: the rows whose versions or dependencies moved since its last delivery, under an unchanged
    /// audience and row layout. Every other row stands as the stream held it, so it is not imaged again; each named row
    /// is decided exactly as <see cref="Delivered(WorldRecipientView)"/> decides it, a lost cell cutting the
    /// stream.</summary>
    /// <param name="view">The stream's view.</param>
    /// <param name="rows">The authored rows that can have moved, each once.</param>
    public void Delivered(WorldRecipientView view, ReadOnlySpan<int> rows) {
        if (!m_seeded) { Delivered(view); return; }
        using (view.Admit()) {
            m_operator = view.IsAuthority;
            WorldProjectionWork.Count(amount: rows.Length, kind: WorldProjectionWork.SeededRows);
            var cut = false;
            foreach (var row in rows) {
                var name = view.Arena.Rows[row].Name.Value;
                var holds = m_rows.Remove(name, out var held);
                _ = m_metadataPrimers.Remove(row);
                cut |= SeedRow(view: view, row: row, name: name, holds: holds, held: in held);
            }
            if (cut) { Cut(cause: WorldProjectionWork.CutsLost); }
        }
        Delivered();
    }
    /// <summary>Records one observable delivery, preserving the sequence across a withheld span.</summary>
    public void Delivered() => Sequence = checked(Sequence + 1);
    /// <summary>Records the body policy a delivery is redacted under, and cuts when it changes to one that redacts: a
    /// body the stream was shown may be one it is no longer shown. A body leaving the projection under an unchanged
    /// policy is no cut.</summary>
    /// <param name="policy">The live body policy; its cadence never cuts.</param>
    public void ObserveBodies(WorldObserverDisclosure policy) {
        var (mode, radius) = (policy.Mode, policy.Radius);
        if (m_bodyMode is { } held && ((held != mode) || (m_bodyRadius != radius)) && (mode != WorldObserverDisclosureMode.All)) { Cut(cause: WorldProjectionWork.CutsBodies); }
        m_bodyMode = mode;
        m_bodyRadius = radius;
    }
    /// <summary>Takes the cut this cursor decided since the last take, once: when it returns <see langword="true"/>, the
    /// stream owes its reader the cut, the whole disclosed document under the new generation and a primer snapshot,
    /// before anything newer (<see cref="ForgetDocument"/> makes the next <see cref="DeliverDefinition"/> compose it
    /// whole). A stream on the wire announces the cut with the document's own record, so its reader replaces the
    /// document it held in one record; only a generation with no document to carry it is announced by a cut record of
    /// its own.</summary>
    /// <returns><see langword="true"/> when a cut happened since the last take.</returns>
    public bool TakeCut() {
        var cut = m_cutOwed;
        m_cutOwed = false;
        return cut;
    }
    /// <summary>Gets whether the stream owes its reader the observation headers of restricted rows, which a delivered
    /// document cannot carry. The next snapshot advanced through this cursor carries them, whatever cells it
    /// holds.</summary>
    public bool OwesRows => (m_metadataPrimers.Count != 0);
    /// <summary>Gets whether a cut was decided that <see cref="TakeCut"/> has not yet taken: the stream owes its reader
    /// the cut and the new generation's primer now, whatever its cadence.</summary>
    public bool CutOwed => m_cutOwed;
    /// <summary>Forgets the document identity this stream last delivered, so the next <see cref="DeliverDefinition"/>
    /// delivers the whole disclosed document even when its content did not move: a new generation is primed
    /// alone.</summary>
    public void ForgetDocument() => m_definition = null;
    /// <summary>Decides a cut because the stream's reader missed records: a transport that could not keep up dropped
    /// them, so nothing the reader holds is known to be whole. The stream owes the cut, the whole disclosed document and
    /// a primer under the new generation, as after any cut and by the same path (<see cref="TakeCut"/>).</summary>
    public void Lapse() => Cut(cause: WorldProjectionWork.CutsLapsed);
    /// <summary>Decides a cut because the stream's authority restored a checkpoint: everything the stream delivered was
    /// counted on the replaced timeline, so the reader drops it before it takes the restored world, and no proof issued
    /// on the replaced timeline stands in the new generation. The stream owes the cut, the whole disclosed document and a
    /// primer, by the same path as any cut (<see cref="TakeCut"/>).</summary>
    public void Rewind() => Cut(cause: WorldProjectionWork.CutsRewound);
    // A cursor whose stream another segment has opened decides nothing for it: the next segment's cut already ended
    // everything this one delivered.
    // Counts each cut it decides under its cause, since every cut owes the reader its whole disclosed document again.
    private void Cut(Puck.Abstractions.Counting.WorkKind cause) {
        if (m_lineage.Cut(owner: this)) {
            m_cutOwed = true;
            WorldProjectionWork.Count(kind: cause);
        }
    }
    private void Seed(WorldRecipientView view) {
        using var hold = view.Admit();
        m_operator = view.IsAuthority;
        var cut = false;
        var seeded = m_seeded;
        // The previous delivery's rows, consumed as each current row is matched: a held row that is gone now was deleted
        // by an install the recipient sees, which is a loss only when its row could withhold.
        Dictionary<string, HeldRow>? previous = (m_rows.Count == 0) ? null : new(m_rows, StringComparer.Ordinal);
        m_rows.Clear();
        m_metadataPrimers.Clear();
        WorldProjectionWork.Count(amount: view.Source.AuthoredState.Count, kind: WorldProjectionWork.SeededRows);
        for (var row = 0; row < view.Source.AuthoredState.Count; row++) {
            var name = view.Arena.Rows[row].Name.Value;
            var held = default(HeldRow);
            var holds = seeded && (previous is not null) && previous.Remove(name, out held);

            cut |= SeedRow(view: view, row: row, name: name, holds: holds, held: in held);
        }
        if (previous is not null) {
            foreach (var held in previous.Values) { cut |= (!held.Whole && held.ReadCells); }
        }
        m_seeded = true;
        if (cut) { Cut(cause: WorldProjectionWork.CutsLost); }
    }
    // Holds one row as the stream is delivered it now, answering whether the stream lost a cell of it. A row whose content
    // does not reach the recipient at its ceiling (WorldRecipientView.Includes: below a replica, a row nobody presents
    // that cannot withhold) is not held at all: the stream was delivered nothing of it, so a later restriction of it,
    // which makes it a row the stream is imaged, finds nothing to lose and cannot cut.
    private bool SeedRow(WorldRecipientView view, int row, string name, bool holds, in HeldRow held) {
        if (!view.Includes(row)) { return false; }
        if (view.HoldsWhole(row)) {
            m_rows[name] = new HeldRow(Image: null, Keys: view.Images.Members(view, row));
            return false;
        }
        var image = view.Image(row);
        // The definition carries no observation header, including when its hidden count is zero. Whether
        // the following primer is owed depends on the row's policy, never on its current hidden members.
        if ((view.Ceiling == Puck.World.Protocol.WorldDisclosureTier.Replica) && (image.Observation is not null)) { m_metadataPrimers.Add(row); }
        m_rows[name] = new HeldRow(Image: image, Keys: WorldRowMembers.Empty);
        return holds && Loses(held, image);
    }
    // Whether an image now lacks a cell the stream read in the row as it held it: a cell withheld or removed, which a
    // row that can withhold must not let the recipient tell apart. A row the stream read whole held every cell it had,
    // so the same test decides a row that turns withholding: it cuts only when a cell the stream read is unreadable now.
    private static bool Loses(in HeldRow held, WorldRecipientImage now) {
        if (ReferenceEquals(held.Image, now) || !held.ReadCells) { return false; }
        var current = now.Cells;
        var count = ((held.Image is { } image) ? image.Cells.Count : held.Keys.Keys.Length);
        HashSet<Puck.State.CellName>? indexed = null;

        if (current.Count > 16) {
            indexed = new HashSet<Puck.State.CellName>(current.Count);
            for (var index = 0; index < current.Count; index++) { indexed.Add(current[index].Key); }
        }
        for (var index = 0; index < count; index++) {
            var key = ((held.Image is { } cells) ? cells.Cells[index].Key : held.Keys.Keys[index]);
            var found = (indexed?.Contains(key) == true);

            for (var candidate = 0; (indexed is null) && !found && (candidate < current.Count); candidate++) { found = (current[candidate].Key == key); }
            if (!found) { return true; }
        }
        return false;
    }
    internal IReadOnlyList<WorldRowReplacement> Advance(WorldRecipientView view, ReadOnlySpan<int> rows) {
        using var hold = view.Admit();
        // Nothing changed and no primer is owed: no row can need a replacement, so the audience is not composed.
        var authorityChanged = m_operator != view.IsAuthority;
        if (!authorityChanged && rows.IsEmpty && (m_metadataPrimers.Count == 0)) { return []; }
        List<WorldRowReplacement>? result = null;
        WorldDisclosureImages.AudienceKey? audience = null;
        var cut = false;
        m_affected.Clear();
        view.Images.Affected(view, rows, m_affected);
        if (authorityChanged) { for (var row = 0; row < view.Source.AuthoredState.Count; row++) { m_affected.Add(row); } m_operator = view.IsAuthority; }
        foreach (var primer in m_metadataPrimers) { m_affected.Add(index: primer); }
        ArrayCapacity.EnsureScratch(ref m_ordered, m_affected.Count);
        var ordered = m_ordered.AsSpan(0, m_affected.Count);
        m_affected.Members.CopyTo(ordered);
        ordered.Sort();
        foreach (var row in ordered) {
            var name = view.Arena.Rows[row].Name.Value;
            if (!view.Includes(row)) { _ = m_rows.Remove(name); _ = m_metadataPrimers.Remove(row); continue; }
            var holds = m_rows.TryGetValue(name, out var held);
            if (view.HoldsWhole(row)) {
                // A row the stream reads whole is held as its keys, which stand while the row's membership does: the
                // tick's own carrier brings the values. One turning whole replaces its prior restricted image once.
                var keys = view.Images.Members(view, row);

                if (!holds || !held.Whole || !ReferenceEquals(held.Keys, keys)) { m_rows[name] = new HeldRow(Image: null, Keys: keys); }
                if (holds && !held.Whole) {
                    m_metadataPrimers.Remove(row);
                    (result ??= []).Add(new(row, view.Images.Image((audience ??= view.Images.Audience(view)), row)));
                }
                continue;
            }
            // A row whose digest stands is the row as the stream holds it: nothing is lost, nothing is sent, and the
            // stream keeps its own image, so no image is built. Only a header it is still owed sends the row again.
            var owed = m_metadataPrimers.Remove(row);

            if (!owed && holds && (held.Image is { } delivered) &&
                (delivered.Digest == view.Images.RowDigest((audience ??= view.Images.Audience(view)), row))) { continue; }
            var image = view.Images.Image((audience ??= view.Images.Audience(view)), row);

            if (holds) { cut |= Loses(held, image); }
            m_rows[name] = new HeldRow(Image: image, Keys: WorldRowMembers.Empty);
            (result ??= []).Add(new(row, image));
        }
        if (cut) { Cut(cause: WorldProjectionWork.CutsLost); }
        if (result is null) { return []; }
        DeliveredRows(view);
        return result;
    }
    /// <summary>Records a snapshot's delivered rows in the document identity too, so a later hidden-only install
    /// cannot resend public values already received through snapshots.</summary>
    public void DeliveredRows(WorldRecipientView view) {
        if (m_definition is not null) { m_definition = view.Images.DefinitionIdentity(view); }
        Delivered();
    }
    /// <summary>Releases content after withholding or detachment, and cuts: the stream stops observing, so everything
    /// it was delivered is lost to it. A resumed delivery seeds it again under the new generation, while the stream's
    /// sequence continues.</summary>
    public void Release() {
        if (m_seeded) { Cut(cause: WorldProjectionWork.CutsReleased); }
        m_rows.Clear(); m_metadataPrimers.Clear(); m_definition = null; m_fields = null; m_seeded = false; m_rest = null; m_placements = null; m_placementsHeader = null;
    }
}
