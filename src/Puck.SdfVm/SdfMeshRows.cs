using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

/// <summary>A retained draw table and the look entries its rows name. Only its creator receives the writer; frames expose
/// this reader.</summary>
/// <remarks>
/// A row holds what one copy alone decides (<see cref="SdfMeshDraw.WithoutLook"/>) and names a look entry
/// (<see cref="SdfMeshDraw.Entry"/>); an entry holds what a look decides for one piece slot (<see cref="SdfMeshEntry"/>).
/// A row written with a draw that names an entry names that entry, which every placement of its owner shares; a row
/// written with a draw holding its own look takes an entry of its own, which the table allocates, keeps and frees with
/// the row. Reading a row (<see cref="this[int]"/>) resolves its look through its entry, so a consumer of the table sees
/// one draw per row whatever names its look.
/// <para>
/// Invariant: every live row names a live entry. Enforced here: a row naming an entry is set only while that entry's run
/// is allocated (<see cref="Writer.Set"/> refuses another), an own entry lives exactly as long as its row holds an own
/// look, and freeing an entry run its rows still name is refused. Each publication journals the rows it changed and,
/// apart, the entries it changed (<see cref="EntryChanges"/>): a change of look journals entries and no row, so a
/// consumer that derives anything from a row's look reads both journals, and finds the rows naming a changed entry
/// through <see cref="FirstRowOf"/>.
/// </para>
/// </remarks>
public sealed class SdfMeshRows {
    /// <summary>Starts over once free rows exceed one third of the extent.</summary>
    public const int PackingFreeDivisor = 3;

    /// <summary>An owner's allocation, protected against reuse by the allocator's ticket.</summary>
    public readonly record struct Run(int Start, int Count, ulong Ticket);
    /// <summary>The picking provenance of a row: a host ordinal, program instance, or copied row.</summary>
    public readonly record struct Owner(int Host = -1, int Instance = -1, int CopiedRow = -1, bool RigidCopy = false) {
        /// <summary>Creates provenance that names no host or program surface.</summary>
        public Owner() : this(-1, -1, -1) { }
    }

    private struct Cell {
        public SdfMeshDraw Base;
        // The row's draw without its look, naming its entry; meaningful while Live.
        public SdfMeshDraw Draw;
        public bool Live;
        // The entry the row owns, plus one, or zero for a row that names a shared entry or none.
        public int OwnEntry;
        public ulong Occupancy;
        public Owner Owner;
        public long IdentityRevision;
        public ClipState? Clip;
        public int CopyOffset;
    }

    private struct EntryCell {
        public SdfMeshEntry Look;
        public ulong Occupancy;
        public bool Live;
    }

    private sealed class ClipState(SdfSlotClip clip) {
        public SdfSlotClip Clip = clip;
        public Run Copies;
        public readonly List<(int Row, ulong Occupancy)> Sources = [];
        public bool MembershipChanged;
    }

    private readonly GpuRangeAllocator m_ranges = new(((ulong)SdfMeshRegion.MaxDraws));
    private readonly Dictionary<int, Run> m_runs = [];
    private readonly GpuChangedRows m_changes = new(capacity: GpuRegion.MaxCopyRuns, history: SdfMovedTransforms.History, stableRows: true, trackReseats: false);
    private readonly GpuUploadRuns m_pending = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly HashSet<int> m_ownedChanges = [];
    private readonly SdfMeshClaims m_claims = new();
    private readonly GpuRowIndex<int> m_rowsBySlot = new();
    private readonly GpuRowIndex<ClipState> m_rowsByClip = new();
    private readonly List<ClipState> m_clips = [];
    private readonly HashSet<int> m_clipCandidates = [];
    private readonly List<(int Row, ulong Occupancy)> m_copySources = [];
    private Cell[] m_cells = [];

    private readonly GpuRangeAllocator m_entryRanges = new(((ulong)SdfMeshRegion.MaxEntries));
    private readonly Dictionary<int, Run> m_entryRuns = [];
    private readonly GpuChangedRows m_entryChanges = new(capacity: GpuRegion.MaxCopyRuns, history: SdfMovedTransforms.History, stableRows: true, trackReseats: false);
    private readonly GpuUploadRuns m_entryPending = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuRowIndex<int> m_rowsByEntry = new();
    private EntryCell[] m_entries = [];

    private ulong m_occupancy;
    private bool m_everything;
    private bool m_portalChanged;

    private bool m_startingOver = true;

    private SdfMeshRows() { }

    /// <summary>Creates a reader and its sole writer. No reader can obtain that writer later.</summary>
    public static (SdfMeshRows Rows, Writer Writer) Create() => Writer.Create();

    /// <summary>Gets the highest allocated row's end, including interior holes.</summary>
    public int Count => ((int)m_ranges.LiveEnd);
    /// <summary>Gets the populated row count.</summary>
    public int LiveCount { get; private set; }
    /// <summary>Gets the rows the live runs hold, drawing or empty; the rest of <see cref="Count"/> are holes no run
    /// holds.</summary>
    public int AllocatedCount { get; private set; }
    /// <summary>Gets the live glass row count, maintained by writes.</summary>
    public int GlassCount { get; private set; }
    /// <summary>Gets the published row revision, which moves with every publication that changed a row. A change of an
    /// entry alone leaves it, and moves <see cref="EntryRevision"/>, so a consumer of the row journal sees no change of
    /// look as a change of every row.</summary>
    public long Revision { get; private set; }
    /// <summary>Gets the published entry revision, which moves with every publication that changed an entry.</summary>
    public long EntryRevision { get; private set; }
    /// <summary>Gets whether allocations still have the canonical rebuild order.</summary>
    public bool Canonical { get; private set; }
    /// <summary>Gets the row journal's read side.</summary>
    public GpuRowChanges Changes => m_changes.Reader;
    /// <summary>Gets the published row journal endpoint.</summary>
    public long Serial => m_changes.Serial;
    /// <summary>Gets the highest allocated entry's end, including interior holes.</summary>
    public int EntryCount => ((int)m_entryRanges.LiveEnd);
    /// <summary>Gets the entry journal's read side: the entries each publication changed or freed, the journal a change of
    /// look alone moves.</summary>
    public GpuRowChanges EntryChanges => m_entryChanges.Reader;
    /// <summary>Gets the published entry journal endpoint.</summary>
    public long EntrySerial => m_entryChanges.Serial;
    /// <summary>Gets the retained clip indexes' logical row storage.</summary>
    public long ClipIndexBytes => ((m_rowsBySlot.StorageBytes + m_rowsByClip.StorageBytes) + m_rowsByEntry.StorageBytes);
    /// <summary>Gets the cause of the journal entry ending at <see cref="Serial"/>: a start over's
    /// <see cref="SdfMeshStagingCause.Rebuild"/> or <see cref="SdfMeshStagingCause.Retry"/>, a clip derivation's
    /// <see cref="SdfMeshStagingCause.Portal"/>, or <see langword="null"/> for ordinary row changes. The tables count the
    /// records a staging packs under it (<see cref="SdfMeshHistory.RowsPackedOf"/>).</summary>
    public SdfMeshStagingCause? Cause { get; private set; }

    /// <summary>Reads a staged row with its look resolved through its entry (<see cref="SdfMeshDraw.WithLook"/>), or the
    /// absent draw for a free row. A row owning its entry (<see cref="OwnsEntry"/>) reads as the draw that was set, holding
    /// its own look and naming no entry, as an undressed list's row does; <see cref="RecordOf"/> names its entry.</summary>
    public SdfMeshDraw this[int row] {
        get {
            if ((((uint)row) >= ((uint)Count)) || !m_cells[row].Live) { return default; }
            ref readonly var cell = ref m_cells[row];
            var resolved = cell.Draw.WithLook(look: in m_entries[cell.Draw.Entry].Look);

            return ((cell.OwnEntry != 0) ? (resolved with { Entry = -1 }) : resolved);
        }
    }
    /// <summary>Reads a staged row without its look: what its record holds, naming its entry; the absent draw for a free
    /// row.</summary>
    /// <param name="row">The row.</param>
    /// <returns>The draw without its look.</returns>
    public SdfMeshDraw RecordOf(int row) => (((((uint)row) < ((uint)Count)) && m_cells[row].Live) ? m_cells[row].Draw : default);
    /// <summary>Returns whether a live row owns its entry, as a row drawing a copy's own mesh or a host draw does, rather
    /// than naming one its owner's placements share.</summary>
    /// <param name="row">The row.</param>
    /// <returns><see langword="true"/> for a row that owns its entry.</returns>
    public bool OwnsEntry(int row) => ((((uint)row) < ((uint)Count)) && (m_cells[row].OwnEntry != 0));
    /// <summary>Reads an entry's look, or the empty look for a free entry.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The look.</returns>
    public SdfMeshEntry Entry(int entry) => (((((uint)entry) < ((uint)EntryCount)) && m_entries[entry].Live) ? m_entries[entry].Look : SdfMeshEntry.Empty);
    /// <summary>Gets an entry's allocation incarnation; zero means free. An index freed and allocated again takes another,
    /// so a consumer keyed by entry index tells a new entry from the one it replaced.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The incarnation.</returns>
    public ulong EntryOccupancy(int entry) => ((((uint)entry) < ((uint)EntryCount)) ? m_entries[entry].Occupancy : 0);
    /// <summary>Returns the first live row naming an entry, or -1; <see cref="NextRowOf"/> walks the rest.</summary>
    /// <param name="entry">The entry.</param>
    /// <returns>The row, or -1.</returns>
    public int FirstRowOf(int entry) => m_rowsByEntry.First(key: entry);
    /// <summary>Returns the next live row naming the entry a row names, or -1.</summary>
    /// <param name="row">A row <see cref="FirstRowOf"/> or this method returned.</param>
    /// <returns>The row, or -1.</returns>
    public int NextRowOf(int row) => m_rowsByEntry.Next(row: row);
    /// <summary>Adds every row whose draw may read one of a set of dynamic-transform slots: each row set with one as its
    /// frame slot, each live row whose look's mesh has members (which read slots offset from its frame slot), and each
    /// row a clip carries a copy of a row into. A superset: a reader judges each row it adds.</summary>
    /// <param name="slots">The slots.</param>
    /// <param name="slotEnd">One past the highest slot read.</param>
    /// <param name="rows">The set the rows are added to.</param>
    internal void AddRowsReading(GpuUploadRuns slots, int slotEnd, Puck.Abstractions.Collections.MarkedIndexSet rows) {
        for (var run = 0; (run < slots.Count); run++) {
            var end = Math.Min(val1: slotEnd, val2: (slots.Start(index: run) + slots.Length(index: run)));

            for (var slot = Math.Max(val1: 0, val2: slots.Start(index: run)); (slot < end); slot++) {
                for (var row = m_rowsBySlot.First(key: slot); (row >= 0); row = m_rowsBySlot.Next(row: row)) { _ = rows.Add(index: row); }
            }
        }
        for (var entry = 0; (entry < EntryCount); entry++) {
            if (!m_entries[entry].Live || (m_entries[entry].Look.Mesh is not { Members.IsEmpty: false })) { continue; }
            for (var row = m_rowsByEntry.First(key: entry); (row >= 0); row = m_rowsByEntry.Next(row: row)) { _ = rows.Add(index: row); }
        }
        foreach (var clip in m_clips) {
            for (var row = clip.Copies.Start; (row < (clip.Copies.Start + clip.Copies.Count)); row++) { _ = rows.Add(index: row); }
        }
    }

    /// <summary>Gets a row's allocation incarnation; zero means free.</summary>
    public ulong Occupancy(int row) => ((((uint)row) < ((uint)Count)) ? m_cells[row].Occupancy : 0);
    /// <summary>Gets a live row's picking provenance.</summary>
    public Owner OwnerOf(int row) => m_cells[row].Owner;
    /// <summary>Whether the row still has the identity rendered under a captured table revision.</summary>
    public bool IdentityStands(int row, long revision) => ((((uint)row) < ((uint)Count)) && (m_cells[row].Occupancy != 0) && (m_cells[row].IdentityRevision <= revision));
    /// <summary>Enumerates live rows with their addresses and resolved draws, and counts this whole-table walk.</summary>
    public IEnumerable<(int Row, SdfMeshDraw Draw)> Live() {
        for (var row = 0; (row < Count); row++) {
            if (!m_cells[row].Live) { continue; }
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.RowsWalkedWhole);
            yield return (row, this[row]);
        }
    }

    /// <summary>The table's sole write capability, returned only by creation.</summary>
    public sealed class Writer {
        private readonly SdfMeshRows m_table;

        private Writer(SdfMeshRows table) { m_table = table; }

        internal static (SdfMeshRows, Writer) Create() { var rows = new SdfMeshRows(); return (rows, new Writer(table: rows)); }

        /// <summary>Allocates an owner run with a fresh occupancy at every address.</summary>
        public Run Allocate(int count) {
            if (count == 0) { return default; }
            var start = ((int)m_table.m_ranges.Allocate(((ulong)count)));
            var run = new Run(start, count, m_table.m_ranges.TicketOf(start: ((ulong)start)));

            m_table.m_runs.Add(key: start, value: run);
            m_table.AllocatedCount += count;
            ArrayCapacity.EnsureLength(ref m_table.m_cells, start + count);
            for (var row = start; (row < (start + count)); row++) {
                m_table.m_ownedChanges.Add(item: row);
                m_table.m_cells[row].Occupancy = checked(++m_table.m_occupancy);
                m_table.m_cells[row].IdentityRevision = checked((m_table.Revision + 1));
            }
            m_table.Canonical = false;
            m_table.m_pending.Add(length: count, start: start);
            return run;
        }
        /// <summary>Frees a complete allocation by ticket, releasing its claims and its own entries inside the same
        /// door.</summary>
        public void Free(Run run) {
            if (run.Count == 0) { return; }
            Validate(run: run);
            _ = m_table.m_ranges.Free(start: ((ulong)run.Start), ticket: run.Ticket);
            _ = m_table.m_runs.Remove(key: run.Start);
            m_table.AllocatedCount -= run.Count;
            for (var row = run.Start; (row < (run.Start + run.Count)); row++) {
                ref var cell = ref m_table.m_cells[row];

                if (cell.Clip is { } clip) { clip.MembershipChanged = true; m_table.m_portalChanged = true; }
                m_table.m_rowsByClip.Remove(row: row);
                m_table.m_rowsBySlot.Remove(row: row);
                if (cell.Live) {
                    m_table.m_ownedChanges.Add(item: row);
                    m_table.LiveCount--;
                    if (cell.Draw.Glass) { m_table.GlassCount--; }
                }
                Unlink(row: row);
                cell = new Cell { IdentityRevision = checked((m_table.Revision + 1)) };
            }
            m_table.m_pending.Add(run.Start, run.Count);
            m_table.Canonical = false;
        }
        /// <summary>Empties an allocated row, which then draws nothing until it is set again, and journals the change. An
        /// empty row stays its run's, so an owner whose placements shrink keeps the rest where they stand. The row takes a
        /// fresh occupancy, as an allocation's rows do, so a draw set there again is a new incarnation to every consumer,
        /// one that skipped the empty frame included, and starts its history anew.</summary>
        /// <param name="run">The owner's run.</param>
        /// <param name="offset">The row's offset in <paramref name="run"/>.</param>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> lies outside <paramref name="run"/>.</exception>
        /// <exception cref="InvalidOperationException"><paramref name="run"/> is not a live allocation.</exception>
        public void Vacate(Run run, int offset) {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, run.Count);
            Validate(run: run);
            var row = (run.Start + offset);
            ref var cell = ref m_table.m_cells[row];

            if (!cell.Live) { return; }
            if (cell.Clip is { } clip) { clip.MembershipChanged = true; m_table.m_portalChanged = true; }
            m_table.m_rowsByClip.Remove(row: row);
            m_table.m_rowsBySlot.Remove(row: row);
            m_table.m_ownedChanges.Add(item: row);
            m_table.LiveCount--;
            if (cell.Draw.Glass) { m_table.GlassCount--; }
            Unlink(row: row);
            cell = new Cell { Occupancy = checked(++m_table.m_occupancy), IdentityRevision = checked((m_table.Revision + 1)) };
            m_table.m_pending.Add(length: 1, start: row);
        }
        /// <summary>Records that the owners' rows no longer stand in the order a rebuild from empty gives them, as an
        /// allocation or a free does, so a tick-locked dress rebuilds them (<see cref="Canonical"/>).</summary>
        public void Reorder() => m_table.Canonical = false;
        /// <summary>Sets an allocated row and journals every content or picking identity change. A draw naming an entry
        /// (<see cref="SdfMeshDraw.NamesEntry"/>) names that entry, which must be live; any other draw holds its own look,
        /// which the row's own entry takes.</summary>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> lies outside <paramref name="run"/>.</exception>
        /// <exception cref="InvalidOperationException"><paramref name="run"/> is not a live allocation, or the draw names
        /// an entry that is not live.</exception>
        public void Set(Run run, int offset, in SdfMeshDraw draw, Owner owner) {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, run.Count);
            Validate(run: run);
            if (draw.NamesEntry && ((((uint)draw.Entry) >= ((uint)m_table.EntryCount)) || !m_table.m_entries[draw.Entry].Live)) {
                throw new InvalidOperationException(message: "A row names a live entry.");
            }
            var row = (run.Start + offset);

            m_table.m_cells[row].Base = draw;
            if (draw.FrameSlot is { } slot) { m_table.m_rowsBySlot.Set(row: row, key: slot); } else { m_table.m_rowsBySlot.Remove(row: row); }
            StageBase(row: row, owner: owner);
        }

        /// <summary>Allocates a run of entries, each empty, with a fresh occupancy.</summary>
        /// <param name="count">The entries.</param>
        /// <returns>The run, or the empty run for none.</returns>
        public Run AllocateEntries(int count) {
            if (count == 0) { return default; }
            var start = ((int)m_table.m_entryRanges.Allocate(((ulong)count)));
            var run = new Run(start, count, m_table.m_entryRanges.TicketOf(start: ((ulong)start)));

            m_table.m_entryRuns.Add(key: start, value: run);
            for (var entry = start; (entry < (start + count)); entry++) { OpenEntry(entry: entry); }
            return run;
        }
        /// <summary>Frees a run of entries by ticket, releasing their claims. No live row may name one of them.</summary>
        /// <param name="run">The run.</param>
        /// <exception cref="InvalidOperationException"><paramref name="run"/> is not a live allocation, or a live row still
        /// names one of its entries.</exception>
        public void FreeEntries(Run run) {
            if (run.Count == 0) { return; }
            ValidateEntries(run: run);
            // A clip's copies of rows freed since the last publication still name their sources' entries until derived.
            FlushCopies();
            for (var entry = run.Start; (entry < (run.Start + run.Count)); entry++) {
                if (m_table.m_rowsByEntry.First(key: entry) >= 0) { throw new InvalidOperationException(message: "An entry a live row names is never freed."); }
            }
            _ = m_table.m_entryRanges.Free(start: ((ulong)run.Start), ticket: run.Ticket);
            _ = m_table.m_entryRuns.Remove(key: run.Start);
            for (var entry = run.Start; (entry < (run.Start + run.Count)); entry++) { CloseEntry(entry: entry); }
        }
        /// <summary>Sets an entry's look and journals it when it changed: every row naming the entry draws the look from
        /// the next publication on, though no row changes.</summary>
        /// <param name="run">The entries' run.</param>
        /// <param name="offset">The entry's offset in <paramref name="run"/>.</param>
        /// <param name="look">The look.</param>
        /// <returns>Whether the entry's look changed.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> lies outside <paramref name="run"/>.</exception>
        /// <exception cref="InvalidOperationException"><paramref name="run"/> is not a live allocation.</exception>
        public bool SetEntry(Run run, int offset, in SdfMeshEntry look) {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(offset, run.Count);
            ValidateEntries(run: run);
            return WriteEntry(entry: (run.Start + offset), look: in look);
        }

        // An entry newly allocated: empty, with a fresh occupancy, and journaled. An allocation moves the entries from the
        // order a rebuild gives them, as a row's does (Canonical).
        private void OpenEntry(int entry) {
            ArrayCapacity.EnsureLength(ref m_table.m_entries, (entry + 1));
            m_table.m_entries[entry] = new EntryCell { Look = SdfMeshEntry.Empty, Occupancy = checked(++m_table.m_occupancy), Live = true };
            m_table.m_entryPending.Add(length: 1, start: entry);
            m_table.Canonical = false;
        }
        // An entry freed: its claim released, and journaled.
        private void CloseEntry(int entry) {
            ref var cell = ref m_table.m_entries[entry];

            if (cell.Look.Mesh is { } mesh) { m_table.m_claims.Release(mesh: mesh); }
            cell = default;
            m_table.m_entryPending.Add(length: 1, start: entry);
            m_table.Canonical = false;
        }
        private bool WriteEntry(int entry, in SdfMeshEntry look) {
            ref var cell = ref m_table.m_entries[entry];

            if (cell.Look == look) { return false; }
            if (look.Mesh is { } mesh) { m_table.m_claims.Claim(mesh: mesh); }
            if (cell.Look.Mesh is { } held) { m_table.m_claims.Release(mesh: held); }
            cell.Look = look;
            m_table.m_entryPending.Add(length: 1, start: entry);
            return true;
        }

        /// <summary>Derives clips in list order over the affected slots only, and reconciles each clip's carried run.</summary>
        public void SetClips(IReadOnlyList<SdfSlotClip> clips) {
            ArgumentNullException.ThrowIfNull(clips);
            var held = m_table.m_clips;

            m_table.m_clipCandidates.Clear();
            for (var i = 0; (i < Math.Max(held.Count, clips.Count)); i++) {
                if ((i < held.Count) && (i < clips.Count) && held[i].Clip.SameStagedContent(other: clips[i])) { continue; }
                if (i < held.Count) { AddClipCandidates(clip: held[i].Clip); }
                if (i < clips.Count) { AddClipCandidates(clip: clips[i]); }
            }
            // Update the complete ordered list before asking which clip wins any affected row.
            while (held.Count > clips.Count) {
                Free(run: held[^1].Copies);
                held.RemoveAt(index: (held.Count - 1));
            }
            for (var i = 0; (i < clips.Count); i++) {
                if (i == held.Count) { held.Add(item: new ClipState(clip: clips[i])); } else { held[i].Clip = clips[i]; }
            }
            foreach (var row in m_table.m_clipCandidates) { StageBase(row: row, owner: m_table.m_cells[row].Owner); }
            FlushCopies();
        }

        private void AddClipCandidates(SdfSlotClip clip) {
            for (long slot = clip.FirstSlot; ((slot <= int.MaxValue) && (slot < ((long)clip.FirstSlot + clip.SlotCount))); slot++) {
                for (var row = m_table.m_rowsBySlot.First(key: ((int)slot)); (row >= 0); row = m_table.m_rowsBySlot.Next(row: row)) { m_table.m_clipCandidates.Add(item: row); }
            }
        }

        private void StageBase(int row, Owner owner) {
            var draw = m_table.m_cells[row].Base;
            ClipState? selected = null;

            if (draw.FrameSlot is { } slot) {
                foreach (var clip in m_table.m_clips) { if (clip.Clip.Contains(slot: slot)) { selected = clip; break; } }
            }
            var previous = m_table.m_cells[row].Clip;

            if ((previous is not null) || (selected is not null)) { m_table.m_portalChanged = true; }
            if (!ReferenceEquals(objA: previous, objB: selected)) {
                if (previous is not null) { previous.MembershipChanged = true; }
                m_table.m_rowsByClip.Remove(row: row);
                if (selected is not null) { selected.MembershipChanged = true; m_table.m_rowsByClip.Set(row: row, key: selected); }
                m_table.m_cells[row].Clip = selected;
            }
            WriteDraw(row: row, draw: ((selected is null) ? draw : draw with { ClipPlane = selected.Clip.Plane }), owner: owner);
            if (selected is not null) {
                SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.RowsClippedOf(owner: owner));
                if (!selected.MembershipChanged) { StageCopy(source: row, clip: selected); }
            } else if (previous is not null) { SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.RowsRestoredOf(owner: owner)); }
        }

        private void StageCopy(int source, ClipState clip) {
            var row = (clip.Copies.Start + m_table.m_cells[source].CopyOffset);

            WriteDraw(row: row, draw: clip.Clip.Carried(draw: m_table.m_cells[source].Base), owner: new Owner(CopiedRow: source));
        }

        private void FlushCopies() {
            foreach (var clip in m_table.m_clips) {
                if (!clip.MembershipChanged) { continue; }
                var sources = m_table.m_copySources;

                sources.Clear();
                for (var row = m_table.m_rowsByClip.First(key: clip); (row >= 0); row = m_table.m_rowsByClip.Next(row: row)) { sources.Add(item: (row, m_table.m_cells[row].Occupancy)); }
                sources.Sort(comparison: static (a, b) => a.Row.CompareTo(value: b.Row));
                if (!sources.SequenceEqual(second: clip.Sources)) {
                    var old = clip.Copies;

                    clip.Copies = Allocate(count: sources.Count);
                    Free(run: old);
                    clip.Sources.Clear(); clip.Sources.AddRange(collection: sources);
                }
                for (var offset = 0; (offset < sources.Count); offset++) {
                    var source = sources[offset].Row;

                    m_table.m_cells[source].CopyOffset = offset;
                    StageCopy(source: source, clip: clip);
                }
                clip.MembershipChanged = false;
            }
        }

        // The one door a row's draw enters by: a draw holding its own look writes it into the row's own entry (taken if
        // the row has none), a draw naming an entry lets any own entry go; the row keeps the draw without its look.
        private void WriteDraw(int row, in SdfMeshDraw draw, Owner owner) {
            ref var cell = ref m_table.m_cells[row];
            SdfMeshDraw record;

            if (draw.NamesEntry) {
                record = draw.WithoutLook;
                if (cell.OwnEntry != 0) { CloseOwnEntry(cell: ref cell); }
            } else if (draw.Mesh is null) {
                // A draw with no look draws nothing: the row empties, keeping its occupancy.
                if (!cell.Live) { return; }
                if (cell.Draw.Glass) { m_table.GlassCount--; }
                m_table.LiveCount--;
                Unlink(row: row);
                cell.Live = false;
                cell.Draw = default;
                m_table.m_ownedChanges.Add(item: row);
                m_table.m_pending.Add(length: 1, start: row);
                return;
            } else {
                if (cell.OwnEntry == 0) {
                    var own = ((int)m_table.m_entryRanges.Allocate(1UL));

                    m_table.m_entryRuns.Add(key: own, value: new Run(own, 1, m_table.m_entryRanges.TicketOf(start: ((ulong)own))));
                    OpenEntry(entry: own);
                    cell.OwnEntry = (own + 1);
                }
                _ = WriteEntry(entry: (cell.OwnEntry - 1), look: draw.OwnLook);
                record = (draw.WithoutLook with { Entry = (cell.OwnEntry - 1) });
            }

            var previous = cell.Draw;
            var identityChanged = (!cell.Live || !Equals(objA: previous.Identity, objB: record.Identity) || (cell.Owner != owner));

            if (identityChanged || (previous.Entry != record.Entry)) { m_table.m_ownedChanges.Add(item: row); }
            if (cell.Live && !identityChanged && previous.SameStagedContent(other: in record)) { return; }
            SdfMeshHistory.ProcessWork.Count(kind: SdfMeshHistory.RowsWrittenOf(owner: owner));
            if (!cell.Live) { m_table.LiveCount++; } else if (previous.Glass) { m_table.GlassCount--; }
            if (record.Glass) { m_table.GlassCount++; }
            if (!cell.Live || (previous.Entry != record.Entry)) { m_table.m_rowsByEntry.Set(row: row, key: record.Entry); }
            cell.Draw = record;
            cell.Live = true;
            cell.Owner = owner;
            if (identityChanged) { cell.IdentityRevision = checked((m_table.Revision + 1)); }
            m_table.m_pending.Add(length: 1, start: row);
        }
        // Lets a row's own entry go, after the row stops naming it.
        private void CloseOwnEntry(ref Cell cell) {
            var own = (cell.OwnEntry - 1);

            cell.OwnEntry = 0;
            if (m_table.m_rowsByEntry.First(key: own) is var named and >= 0) { m_table.m_rowsByEntry.Remove(row: named); }
            _ = m_table.m_entryRanges.Free(start: ((ulong)own), ticket: m_table.m_entryRuns[own].Ticket);
            _ = m_table.m_entryRuns.Remove(key: own);
            CloseEntry(entry: own);
        }
        // A row stops naming its entry: it leaves the entry's rows, and its own entry, if any, goes.
        private void Unlink(int row) {
            ref var cell = ref m_table.m_cells[row];

            m_table.m_rowsByEntry.Remove(row: row);
            if (cell.OwnEntry != 0) { CloseOwnEntry(cell: ref cell); }
        }

        /// <summary>Releases every run and entry run, including one not yet remembered by a failed publication's
        /// owner.</summary>
        public void StartOver() {
            foreach (var run in m_table.m_runs.Values.ToArray()) { Free(run: run); }
            m_table.m_clips.Clear();
            m_table.m_rowsByClip.Clear();
            m_table.m_rowsBySlot.Clear();
            m_table.m_rowsByEntry.Clear();
            foreach (var run in m_table.m_entryRuns.Values.ToArray()) { FreeEntries(run: run); }
            m_table.m_clipCandidates.Clear();
            m_table.m_copySources.Clear();
            m_table.m_everything = true;
            m_table.m_startingOver = true;
        }
        /// <summary>Publishes row and entry writes as one captured endpoint of each journal.</summary>
        /// <param name="cause">An explicit publication cause, or <see langword="null"/> to derive portal or ordinary row changes; kept
        /// only when the publication begins an entry, so a publication that owes nothing leaves the entry's cause standing.</param>
        public void Publish(SdfMeshStagingCause? cause = null) {
            FlushCopies();
            var owned = 0;

            foreach (var row in m_table.m_ownedChanges) { if (row < m_table.Count) { owned++; } }
            SdfMeshHistory.ProcessWork.Add(SdfMeshHistory.RowsOwnedChanged, owned);
            m_table.m_ownedChanges.Clear();
            if (m_table.m_everything || (m_table.m_pending.Count > 0)) { m_table.Revision = checked((m_table.Revision + 1)); }
            if (m_table.m_everything || (m_table.m_entryPending.Count > 0)) { m_table.EntryRevision = checked((m_table.EntryRevision + 1)); }
            // A publication that owes nothing and leaves the extent alone is the endpoint already published, so a consumer
            // current through it is still current and a frame that carries it stands.
            if (m_table.m_everything || (m_table.m_pending.Count > 0) || (m_table.m_changes.Serial == 0L) || (m_table.m_changes.RowCount != m_table.Count)) {
                m_table.m_changes.Begin(rows: m_table.Count, everything: m_table.m_everything);
                m_table.Cause = (cause ?? (m_table.m_portalChanged ? SdfMeshStagingCause.Portal : null));
            }
            for (var run = 0; (run < m_table.m_pending.Count); run++) {
                var start = m_table.m_pending.Start(index: run);
                var length = Math.Min(val1: (m_table.Count - start), val2: m_table.m_pending.Length(index: run));

                if (length > 0) { m_table.m_changes.Owe(start, length); }
            }
            if (m_table.m_everything || (m_table.m_entryPending.Count > 0) || (m_table.m_entryChanges.Serial == 0L) || (m_table.m_entryChanges.RowCount != m_table.EntryCount)) {
                m_table.m_entryChanges.Begin(rows: m_table.EntryCount, everything: m_table.m_everything);
            }
            for (var run = 0; (run < m_table.m_entryPending.Count); run++) {
                var start = m_table.m_entryPending.Start(index: run);
                var length = Math.Min(val1: (m_table.EntryCount - start), val2: m_table.m_entryPending.Length(index: run));

                if (length > 0) { m_table.m_entryChanges.Owe(start, length); }
            }
            m_table.m_everything = false;
            m_table.m_portalChanged = false;
            m_table.m_pending.Clear();
            m_table.m_entryPending.Clear();
            if (m_table.m_startingOver) { m_table.Canonical = true; m_table.m_startingOver = false; }
        }

        private void Validate(Run run) {
            if (!m_table.m_runs.TryGetValue(key: run.Start, value: out var allocated) || (allocated != run)) { throw new InvalidOperationException(message: "Stale or altered row run."); }
        }
        private void ValidateEntries(Run run) {
            if (!m_table.m_entryRuns.TryGetValue(key: run.Start, value: out var allocated) || (allocated != run)) { throw new InvalidOperationException(message: "Stale or altered entry run."); }
        }
    }
}

// A non-owning view over host inputs or retained rows. It cannot be downcast to a writable list.
// The one door a consumer of the frame's staged draws reads their revision, journals and look entries through: the
// dresser's retained rows when the frame was dressed, the producer's own list otherwise. An undressed list's rows each own
// an entry at their own index (entry i is row i's own look), so the entry journal is the row journal and a band's floor
// entries are its floor rows. A dressed frame's host inputs (MeshDraws and its journal) stay the dresser's inputs, so
// dressing the frame again reads them unchanged.
internal readonly struct SdfMeshDraws(SdfFrame frame) {
    public SdfMeshRows? Rows => frame.MeshRows;
    public long Revision => ((frame.MeshRows is { } rows) ? rows.Revision : frame.MeshDrawsRevision);
    public GpuRowChanges? Changes => ((frame.MeshRows is { } rows) ? rows.Changes : frame.MeshDrawChanges);
    public long Serial => ((frame.MeshRows is { } rows) ? rows.Serial : frame.MeshDrawChangesSerial);
    public SdfMeshStagingCause? Cause => frame.MeshRows?.Cause;
    public object Roster => (((object?)frame.MeshRows) ?? frame.MeshDraws);
    public int Count => (frame.MeshRows?.Count ?? frame.MeshDraws.Count);
    public GpuRowChanges? EntryChanges => ((frame.MeshRows is { } rows) ? rows.EntryChanges : frame.MeshDrawChanges);
    public long EntrySerial => ((frame.MeshRows is { } rows) ? rows.EntrySerial : frame.MeshDrawChangesSerial);
    public long EntryRevision => ((frame.MeshRows is { } rows) ? rows.EntryRevision : frame.MeshDrawsRevision);
    public int EntryCount => (frame.MeshRows?.EntryCount ?? frame.MeshDraws.Count);

    // The rows whose resolved draw may differ since a consumer's two cursors last committed: the rows the row journal
    // names, then the rows naming each entry the entry journal names, since a change of look journals entries and no row.
    // The one door a consumer that derives anything from a row's look (its mesh, trace, band) collects its window through;
    // it commits both cursors once it consumed the runs. Answers whether the window is the whole table.
    public bool CollectResolved(GpuRowCursor rowCursor, GpuRowCursor entryCursor, GpuUploadRuns rows, GpuUploadRuns entries) {
        var whole = rowCursor.Collect(Changes, Serial, Roster, Count, Revision, rows);

        if (entryCursor.Collect(EntryChanges, EntrySerial, Roster, EntryCount, EntryRevision, entries)) {
            rows.Clear();
            rows.Add(length: Count, start: 0);
            return true;
        }
        if (whole) { return true; }
        for (var run = 0; (run < entries.Count); run++) {
            var end = (entries.Start(index: run) + entries.Length(index: run));

            for (var entry = entries.Start(index: run); (entry < end); entry++) {
                for (var row = FirstRowOf(entry: entry); (row >= 0); row = NextRowOf(row: row)) {
                    if (row < Count) { rows.Add(length: 1, start: row); }
                }
            }
        }
        return false;
    }

    // A row with its look resolved.
    public SdfMeshDraw this[int row] => ((frame.MeshRows is { } rows) ? rows[row] : frame.MeshDraws[row]);
    // A row without its look, naming its entry.
    public SdfMeshDraw RecordOf(int row) {
        if (frame.MeshRows is { } rows) { return rows.RecordOf(row: row); }
        var draw = frame.MeshDraws[row];

        return ((draw.Mesh is null) ? default : (draw.WithoutLook with { Entry = row }));
    }
    public SdfMeshEntry Entry(int entry) => ((frame.MeshRows is { } rows) ? rows.Entry(entry: entry) : ((entry < frame.MeshDraws.Count) ? frame.MeshDraws[entry].OwnLook : SdfMeshEntry.Empty));
    public ulong EntryOccupancy(int entry) => (frame.MeshRows?.EntryOccupancy(entry: entry) ?? 0);
    public bool OwnsEntry(int row) => (frame.MeshRows?.OwnsEntry(row: row) ?? true);
    public int FirstRowOf(int entry) => ((frame.MeshRows is { } rows) ? rows.FirstRowOf(entry: entry) : (((entry < frame.MeshDraws.Count) && (frame.MeshDraws[entry].Mesh is not null)) ? entry : -1));
    public int NextRowOf(int row) => ((frame.MeshRows is { } rows) ? rows.NextRowOf(row: row) : -1);

    public ulong Occupancy(int row) => (frame.MeshRows?.Occupancy(row: row) ?? 0);
}
