using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

// The residency's look entries (SdfMeshRecord's entry layout): a GpuRegion of the tables' own beside the draw records,
// one entry a piece slot of a look's owner, which the draw records name (SdfMeshDraws.Entry). The store's names, claims,
// landing priority and change notices are kept per entry: an entry names the mesh its look draws, and a mesh that lands,
// moves or loses its place restages the entries naming it, never a row (NoteStoreChange). A change of look restages a
// look's entries alone; what record staging feeds besides the GPU (motion scopes and slot unions, shadow damage, static
// casters, bent and posed rows, the still words, the form bands) is fed for the rows naming a changed entry by
// NoteRowLook, which every one of those rows passes, since a changed static surface owes its damage at every placement.
//
// Invariant: an entry's words name a mesh's words only while the store answers that the mesh stands (MeshStands), read
// under the store's gate in the same staging that packs the entry; an entry whose mesh does not stand is absent, and a
// record naming no live entry reads as empty. StageChangedEntries is the one place an entry is staged, inside
// StageMeshRegion's hold of the store's gate, from the entry's names to its words.
//
// Invariant: an entry index's generation (SdfMeshRecord.EntryGenerationWord) counts up by one whenever the surface it
// shows starts anew (another mesh, a return from absent or empty, a new entry at its index) and never otherwise: not for
// an address-only move of the mesh, not for another roster showing the same surface at the same occupancy, and never
// back, since an index keeps its count across its occupants and its retirement (UnnameEntry clears its words, not its
// count). A draw's histories key on its record's generation plus its entry's (sdfMeshSurfaceGeneration), so each step
// on either side moves the sum by one, and a reprojection tag (the sum modulo SdfMeshRecord.SurfaceTagPeriod) repeats
// only after a period of steps on that row and entry; a row that names another entry index aligns its record's step to
// the two entries' counts so the sum still moves by one (SdfMeshHistory.Observe's surfaceShift, from SurfaceShiftOf).
// Enforced by StageChangedEntries, the one writer of m_entryGenerations, and checked by the row checks' entry ledger.
//
// Invariant: every staged row naming an entry is fed each change of the entry's look (NoteRowLook): a change staged
// here, an entry retired past the extent (UnnameEntry, fed before its words go), and an entry the region newly holds
// after a refused growth (fed with the empty look as the one before). A change of look that changes how its records'
// words are written (SdfMeshRegion.RecordFacetsOf) restages those records (m_restagedRecords).
public sealed partial class SdfWorldTables {
    private const int MeshEntryRegionIndex = 16;
    /// <summary>The fewest look entries the entry region holds.</summary>
    public const int MinimumEntryCapacity = 256;

    private readonly GpuRegion m_entryRegion;
    // The entry words as the next write sends them, and the words a staging changed.
    private uint[] m_entryWords = [];
    private readonly GpuUploadRuns m_entryDifferences = new(capacity: GpuRegion.MaxCopyRuns, mergeGap: GpuRegion.StagedMergeGapWords);
    private int m_entryCapacity;
    // The entries the latest staging staged: their looks, their rows' table's occupancies and how many there are; and each
    // index's generation count, kept past the staged extent (the generation invariant).
    private int m_stagedEntryCount;
    private SdfMeshEntry[] m_stagedEntries = [];
    private ulong[] m_stagedEntryOccupancies = [];
    private uint[] m_entryGenerations = [];
    private object? m_entrySource;
    // The entry journal's consumer cursor and the entries a staging owes: those the journal names and those whose mesh
    // the store changed since (NoteStoreChange), written and read under the store's gate.
    private readonly GpuRowCursor m_entryCursor = new();
    private readonly GpuUploadRuns m_owedEntries = new(capacity: GpuRegion.MaxCopyRuns);
    private readonly GpuUploadRuns m_landedEntries = new(capacity: GpuRegion.MaxCopyRuns);
    // The entries naming each mesh in the store, and the staged rows naming each entry with how many there are.
    private readonly GpuRowIndex<SdfMesh> m_entriesByMesh = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly GpuRowIndex<int> m_rowsByEntry = new();
    private int[] m_entryRows = [];
    // The entries whose mesh does not stand, and which of them were staged this staging.
    private readonly HashSet<int> m_absentEntries = [];
    // The entries a staging wrote and switched, for its counters.
    private long m_entriesWritten;
    private long m_entriesSwitched;
    private long m_entryRowsVisited;
    // The staging's entry words before it wrote them, for the rows naming a changed entry (NoteRowLook), and the words of
    // an entry the region holds none of, which read as absent.
    private readonly uint[] m_entryWordsBefore = new uint[SdfMeshRecord.EntryWords];
    private static readonly uint[] NoEntryWords = new uint[SdfMeshRecord.EntryWords];
    // The rows whose look changed how their records' words are written (SdfMeshRegion.RecordFacetsOf): the record staging
    // that follows writes each again though its record compares equal, then the set is cleared.
    private readonly HashSet<int> m_restagedRecords = [];

    /// <summary>Gets the look entries the latest staging staged.</summary>
    public int MeshEntryCount => m_stagedEntryCount;

    // The words of an entry as staged, or none past the entry region's staged extent, which reads as empty.
    private ReadOnlySpan<uint> EntryWordsOf(int entry) =>
        (((((uint)entry) < ((uint)m_stagedEntryCount)) && (entry < m_entryCapacity)) ? m_entryWords.AsSpan(start: (entry * SdfMeshRecord.EntryWords), length: SdfMeshRecord.EntryWords) : default);
    // The look an entry was staged with, or the empty look.
    private SdfMeshEntry StagedLook(int entry) => ((((uint)entry) < ((uint)m_stagedEntryCount)) ? m_stagedEntries[entry] : SdfMeshEntry.Empty);
    // A staged row's draw with its look resolved through the entry it names as staged.
    private SdfMeshDraw StagedDraw(int row) {
        ref readonly var record = ref m_stagedDraws[row];

        return (record.NamesEntry ? record.WithLook(look: StagedLook(entry: record.Entry)) : record);
    }
    // A staged row's record's words.
    private Span<uint> RecordWordsOf(int row) => m_meshDrawWords.AsSpan(start: (row * SdfMeshRecord.DrawWords), length: SdfMeshRecord.DrawWords);
    // Whether a staged row draws: its record names an entry that shows a mesh.
    private bool RowShows(int row) => SdfMeshRegion.Shows(entry: EntryWordsOf(entry: SdfMeshRegion.EntryOf(record: RecordWordsOf(row: row))));

    /// <summary>Gets whether at least one staged row points at drawable geometry. The boot screen reads
    /// this only until the first mesh arrives, since even a nonempty draw table can contain only absent entries.</summary>
    public bool HasDrawableMesh {
        get {
            for (var row = 0; (row < m_meshDrawCount); row++) {
                if (RowShows(row: row)) { return true; }
            }
            return false;
        }
    }

    // Like the draw region, report what a refused growth can still hold. SelectDraws admits
    // rows and their distinct look entries together, before any changes to the store's names.
    private int EnsureMeshEntryCapacity(int count) {
        if (count <= m_entryCapacity) { return count; }

        var capacity = ((int)GpuCapacity.Grown(ceiling: SdfMeshRegion.MaxEntries, current: m_entryCapacity, divisor: 1, minimum: MinimumEntryCapacity, required: count));
        var bytes = (((long)capacity) * SdfMeshRegion.EntryBytes);

        if (bytes > m_entryRegion.ByteCount) {
            m_retired.Reserve();
            try {
                Retire(replaced: m_entryRegion.Grow(byteCount: bytes), carryingRegion: m_entryRegion);
            } catch (GpuMemoryRefusedException) {
                return m_entryCapacity;
            }
            m_bindingRevision++;
        }
        m_entryCapacity = capacity;
        m_meshGrant.Floor(bytes: ((((long)m_meshDrawCapacity) * SdfMeshRegion.DrawBytes) + bytes));
        return count;
    }

    // Names the meshes of the entries a staging owes in the store, before its plan: an entry whose mesh changed, or that
    // is a new entry at its index, names its new mesh before it lets go of its old one, so a mesh two entries swap keeps
    // its place. Under the store's gate.
    private int NameChangedEntries(StagedDraws draws, bool rosterChanged, bool compareAll) {
        (m_entriesWritten, m_entriesSwitched, m_entryRowsVisited) = (0L, 0L, 0L);
        var count = draws.EntryCount;

        if (m_stagedEntries.Length < Math.Max(val1: count, val2: m_entryCapacity)) {
            var capacity = Math.Max(val1: count, val2: m_entryCapacity);

            Array.Resize(array: ref m_stagedEntries, newSize: capacity);
            Array.Resize(array: ref m_stagedEntryOccupancies, newSize: capacity);
            Array.Resize(array: ref m_entryGenerations, newSize: capacity);
            Array.Resize(array: ref m_entryRows, newSize: capacity);
            for (var entry = m_stagedEntryCount; (entry < capacity); entry++) { m_stagedEntries[entry] = SdfMeshEntry.Empty; }
        }
        ArrayCapacity.EnsureLength(ref m_entryWords, (Math.Max(val1: count, val2: m_entryCapacity) * SdfMeshRecord.EntryWords));
        var whole = m_entryCursor.Collect(draws.EntryChanges, draws.EntrySerial, draws.Roster, draws.EntryCount, draws.EntryRevision, m_owedEntries,
            force: (compareAll || rosterChanged));

        if (whole) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.TablesWhole); }
        if (count > m_stagedEntryCount) { m_owedEntries.Add(m_stagedEntryCount, (count - m_stagedEntryCount)); }
        for (var entry = count; (entry < m_stagedEntryCount); entry++) { UnnameEntry(entry: entry); }
        for (var run = 0; (run < m_owedEntries.Count); run++) {
            var end = Math.Min(val1: count, val2: (m_owedEntries.Start(index: run) + m_owedEntries.Length(index: run)));

            for (var entry = m_owedEntries.Start(index: run); (entry < end); entry++) {
                var previous = entry < m_stagedEntryCount ? m_stagedEntries[entry] : SdfMeshEntry.Empty;
                var look = draws.Entry(entry);
                var old = previous.Mesh;
                var mesh = look.Mesh;
                var wasFloor = previous.Band.Role != SdfMeshBandRole.Fine;
                var floor = look.Band.Role != SdfMeshBandRole.Fine;

                if (ReferenceEquals(objA: old, objB: mesh) && wasFloor == floor) {
                    if ((mesh is not null) && (rosterChanged || (draws.EntryOccupancy(entry: entry) != m_stagedEntryOccupancies[entry]))) { m_meshStore.TouchLanding(mesh: mesh); }
                    continue;
                }
                if (mesh is not null) {
                    m_meshStore.Name(this, mesh, floor);
                    m_meshClaims!.Claim(mesh: mesh);
                    m_entriesByMesh.Set(key: mesh, row: entry);
                } else {
                    m_entriesByMesh.Remove(row: entry);
                }
                m_clusterCommands += (((long)m_entryRows[entry]) * (ClusterCommandsOf(mesh: mesh) - ClusterCommandsOf(mesh: old)));
                if (old is not null) { m_meshStore.Unname(this, old, wasFloor); m_meshClaims!.Release(mesh: old); }
            }
        }
        return count;
    }
    // An entry past the staged extent: its name and its words go, its generation's count stays (the generation invariant),
    // and each staged row still naming it is fed the loss of its look before the rows are staged, so the box, caster and
    // glass the row drew are given up while the staging still knows them.
    private void UnnameEntry(int entry) {
        var old = m_stagedEntries[entry];

        if (old.Mesh is { } mesh) {
            m_meshStore.Unname(this, mesh, old.Band.Role != SdfMeshBandRole.Fine);
            m_meshClaims!.Release(mesh: mesh);
            m_clusterCommands -= (((long)m_entryRows[entry]) * ClusterCommandsOf(mesh: mesh));
            m_meshPublicationOwed = true;
        }
        m_entriesByMesh.Remove(row: entry);
        _ = m_absentEntries.Remove(item: entry);
        m_stagedEntries[entry] = SdfMeshEntry.Empty;
        m_stagedEntryOccupancies[entry] = 0;

        var before = m_entryWordsBefore.AsSpan();

        if (entry < m_entryCapacity) {
            var words = m_entryWords.AsSpan(start: (entry * SdfMeshRecord.EntryWords), length: SdfMeshRecord.EntryWords);

            words.CopyTo(destination: before);
            words.Clear();
        } else {
            before.Clear();
        }
        NoteEntryRows(after: NoEntryWords, before: before, entry: entry, look: SdfMeshEntry.Empty, lookChanged: true, previous: in old);
    }
    // Feeds every staged row naming an entry its change of look (NoteRowLook), and marks for record staging the rows whose
    // records the change writes otherwise (SdfMeshRegion.RecordFacetsOf).
    private void NoteEntryRows(int entry, ReadOnlySpan<uint> before, ReadOnlySpan<uint> after, in SdfMeshEntry previous, in SdfMeshEntry look, bool lookChanged) {
        var refacet = (lookChanged && (SdfMeshRegion.RecordFacetsOf(mesh: previous.Mesh) != SdfMeshRegion.RecordFacetsOf(mesh: look.Mesh)));

        for (var row = m_rowsByEntry.First(key: entry); (row >= 0); row = m_rowsByEntry.Next(row: row)) {
            if (row >= m_stagedCount) { continue; }
            m_entryRowsVisited++;
            NoteRowLook(after: after, before: before, previous: in previous, look: in look, lookChanged: lookChanged, row: row);
            if (refacet && m_restagedRecords.Add(item: row)) { m_owedDraws.Add(length: 1, start: row); }
        }
    }

    // Stages the words of the entries a staging owes, after its plan, from the store's placements and standing, and feeds
    // each changed entry's rows what their look feeds besides the GPU (NoteRowLook). Under the store's gate.
    private void StageChangedEntries(StagedDraws draws, int count) {
        m_entryDifferences.Clear();
        var before = m_entryWordsBefore.AsSpan();

        for (var run = 0; (run < m_owedEntries.Count); run++) {
            var end = Math.Min(val1: count, val2: (m_owedEntries.Start(index: run) + m_owedEntries.Length(index: run)));

            for (var entry = m_owedEntries.Start(index: run); (entry < end); entry++) {
                var look = draws.Entry(entry: entry);
                var occupancy = draws.EntryOccupancy(entry: entry);
                var known = (entry < m_stagedEntryCount);
                var old = (known ? m_stagedEntries[entry] : SdfMeshEntry.Empty);
                var words = m_entryWords.AsSpan(start: (entry * SdfMeshRecord.EntryWords), length: SdfMeshRecord.EntryWords);
                var stands = ((look.Mesh is { } mesh) && MeshStands(mesh: mesh));
                var shows = (known && SdfMeshRegion.Shows(entry: words));
                // Another roster renews no entry by itself: an index of the new roster showing the surface the old one's
                // showed at the same occupancy draws what it drew (an undressed producer hands a new list every revision),
                // and any other look, occupancy or standing takes a new generation below.
                var renewed = (!known || (occupancy != m_stagedEntryOccupancies[entry]));
                // A surface that starts anew counts the index's generation up by one; one that stands as it stood keeps it.
                // The words hold it only while the entry shows its mesh.
                var held = m_entryGenerations[entry];
                var steps = (stands && (renewed || !shows || !old.SameSurface(other: in look)));
                var generation = (steps ? NextEntryGeneration(held: held) : held);
                var placement = default(SdfMeshRegionMesh);

                // An entry the region did not hold before (a new one, or one a refused growth left out) was read as absent.
                if (known) { words.CopyTo(destination: before); } else { before.Clear(); }
                if (stands) { _ = m_meshStore.TryPlacement(mesh: look.Mesh!, placement: out placement); }
                SdfMeshRegion.WriteEntry(entry: in look, generation: (stands ? generation : 0u), placement: placement, stands: stands, words: words);
                if ((look.Mesh is not null) && !stands) {
                    _ = m_absentEntries.Add(item: entry);
                    m_meshStore.TouchLanding(mesh: look.Mesh);
                    if (m_meshStore.Refuses(mesh: look.Mesh)) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.RefusedAbsent); }
                } else {
                    _ = m_absentEntries.Remove(item: entry);
                }
                var mask = (known ? BitWords.DifferenceMask(left: words, right: before) : (ulong.MaxValue >> (64 - SdfMeshRecord.EntryWords)));
                var lookChanged = (renewed || (old != look) || (shows != stands) || steps);

                if (steps) { m_entriesSwitched++; }
                if (known && stands && !shows && (old.Mesh is not null)) { SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.ReturnedLive); }
                m_stagedEntries[entry] = look;
                m_stagedEntryOccupancies[entry] = occupancy;
                m_entryGenerations[entry] = generation;
                if (mask != 0UL) {
                    m_entriesWritten++;
                    _ = m_entryDifferences.AddMask(mask, start: (entry * SdfMeshRecord.EntryWords));
                    m_meshRevision++;
                    m_meshPublicationOwed |= (lookChanged || (look.Mesh is not null));
                } else if (!lookChanged) {
                    continue;
                }
                // The rows whose staged records name the entry draw its new words: each is fed its change of look, or, for a
                // mesh that only moved, the posed rows the move's words reach. A new entry's rows are the staged rows a
                // refused growth left naming it (EnsureMeshEntryCapacity); rows staged with it are fed by their records.
                NoteEntryRows(after: words, before: before, entry: entry, look: in look, lookChanged: lookChanged, previous: in old);
            }
        }
        if (m_entryDifferences.Count > 0) { _ = m_entryRegion.WriteRuns(runs: m_entryDifferences, words: m_entryWords.AsSpan(length: (count * SdfMeshRecord.EntryWords), start: 0)); }
        m_stagedEntryCount = count;
        m_entrySource = draws.Roster;
        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.EntriesWritten, amount: m_entriesWritten);
        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.EntriesSwitched, amount: m_entriesSwitched);
        SdfMeshHistory.ProcessWork.Add(kind: SdfMeshHistory.EntryRowsVisited, amount: m_entryRowsVisited);
    }

    // Feeds a row whose entry changed what its look feeds besides the GPU, as staging its record would: its motion (the
    // box its draw was selected by and is now, a reshape of the surface inside it, the union of a slot it rides, a skin's
    // bound), its static caster (SdfMeshDraw.SameCaster's exemption and the absent caster's epoch), its bent box, its posed
    // vertices and its glass membership. A change of the entry's words alone (its mesh moved in the store) reaches only a
    // posed row, whose pose reads the mesh's words.
    private void NoteRowLook(int row, ReadOnlySpan<uint> before, ReadOnlySpan<uint> after, in SdfMeshEntry previous, in SdfMeshEntry look, bool lookChanged) {
        var record = RecordWordsOf(row: row);
        ref readonly var staged = ref m_stagedDraws[row];
        var was = staged.WithLook(look: in previous);
        var now = staged.WithLook(look: in look);
        var shows = SdfMeshRegion.Shows(entry: after);

        NotePosedRow(draw: in now, live: shows, record: record, recordChanged: true, row: row);
        if (!lookChanged) { return; }
        if (before[SdfMeshRecord.EntryGenerationWord] != after[SdfMeshRecord.EntryGenerationWord]) { ForgetRowSelection(row); }
        if (now.Glass && shows) { _ = m_glassIndices.Add(item: row); } else { _ = m_glassIndices.Remove(item: row); }
        m_glassDrawCount = ((uint)m_glassIndices.Count);
        NoteCaster(index: row, known: true, now: in now, previous: in was, stands: shows);
        NoteDrawDeformation(was: in was, now: in now);
        SdfMeshBox? boxBefore = null;
        var wasGlass = false;
        var wasLive = ((MotionSlotOf(in was) < 0) && !m_skinRows.ContainsKey(key: row) && SdfMeshRegion.ReadBox(entry: before, glass: out wasGlass, box: out boxBefore, record: record, transforms: m_motionTransforms));

        if (!wasLive) { (boxBefore, wasGlass) = (null, false); }
        NoteStagedRow(after: after, before: in boxBefore, draw: in now, previous: in was, record: record, row: row, wasCaster: SdfMeshRegion.CastsShadow(record: record), wasGlass: wasGlass, wasLive: wasLive);
    }
    // Moves a staged row from the entry its record named to the entry it names now: the rows each entry counts, and the
    // cluster commands a row adds for its entry's mesh.
    private void MoveRowEntry(int row, int was, int now) {
        if (was == now) { return; }
        if ((uint)was < (uint)m_entryRows.Length) {
            m_entryRows[was]--;
            m_clusterCommands -= ClusterCommandsOf(mesh: StagedLook(entry: was).Mesh);
        }
        if (now >= 0) {
            ArrayCapacity.EnsureLength(ref m_entryRows, (now + 1));
            m_entryRows[now]++;
            m_clusterCommands += ClusterCommandsOf(mesh: StagedLook(entry: now).Mesh);
            m_rowsByEntry.Set(row: row, key: now);
        } else {
            m_rowsByEntry.Remove(row: row);
        }
    }
    // An entry index's next generation: one past the count it holds, nonzero (the generation invariant).
    private static uint NextEntryGeneration(uint held) => ((held == uint.MaxValue) ? 1u : (held + 1u));
    // The step a row's record generation takes past one when the row names another entry index (SdfMeshHistory.Observe):
    // the one that keeps its surface generation (record plus entry, sdfMeshSurfaceGeneration) one past the sum it drew,
    // modulo the reprojection tag's period, whatever the two entries' counts, so naming another entry is one step too.
    private uint SurfaceShiftOf(int was, int now) {
        var from = (((uint)was < (uint)m_entryGenerations.Length) ? m_entryGenerations[was] : 0u);
        var to = (((uint)now < (uint)m_entryGenerations.Length) ? m_entryGenerations[now] : 0u);

        return ((((from % SdfMeshRecord.SurfaceTagPeriod) + SdfMeshRecord.SurfaceTagPeriod) - (to % SdfMeshRecord.SurfaceTagPeriod)) % SdfMeshRecord.SurfaceTagPeriod);
    }
    // The commands past the first a row naming an entry of a mesh adds to a view's selection.
    private static long ClusterCommandsOf(SdfMesh? mesh) => ((mesh is null) ? 0L : (((long)(mesh.Clusters?.Count ?? 1)) - 1L));
}
