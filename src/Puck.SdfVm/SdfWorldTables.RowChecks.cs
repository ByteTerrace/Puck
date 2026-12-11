using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

// The row checks (world.rows check on): every staging's records and entries are rebuilt from first principles and
// compared with the words the tables staged, and each generation's transitions are checked by a ledger independent of
// the code that moves it.
public sealed partial class SdfWorldTables {
    private readonly record struct RowLedger(SdfMeshDraw Draw, ulong Occupancy, bool Live, uint Generation);
    private readonly record struct EntryLedger(SdfMesh? Mesh, ulong Occupancy, bool Shows, uint Generation, bool Empty);

    private RowLedger[] m_rowLedger = [];
    private int m_ledgerExtent;
    private EntryLedger[] m_entryLedger = [];
    private int m_entryLedgerExtent;
    private bool m_ledgerEnabled;
    private object? m_ledgerRoster;
    private long m_skipDrawThrough;

    private readonly HashSet<int> m_namedRowCuts = [];

    /// <summary>Gets the first row comparison failure since these tables were created, including the row's identity.</summary>
    public string? RowCheckFailure { get; private set; }

    /// <summary>Caps the presentation's mesh region through its arena's one placing function
    /// (<see cref="SdfMeshRegionStore.ForceLimit"/>), then restages this residency's entries, absent until landed.</summary>
    /// <param name="bytes">The admission cap in bytes; null restores the device limit.</param>
    public void ForceMeshLimit(ulong? bytes) { m_meshStore.ForceLimit(bytes: bytes); m_meshSource = null; m_meshStaged = false; }
    /// <summary>Leaves the table consumer's cursor uncommitted longer than its bounded journal history.</summary>
    public void ForceSkipTables() => m_skipDrawThrough = checked(((m_drawCursor.Serial + SdfMovedTransforms.History) + 2));

    // Rebuilds every staged entry from its look and the store, and every staged record from its row without its look and
    // the entry it names, and compares each with the words staged; then checks each generation moved exactly where its
    // ledger says it must. Under the store's gate, at the end of a staging.
    private void CheckMeshRows(SdfFrame frame) {
        if (!SdfRowChecks.Enabled) {
            if (m_ledgerEnabled) { (m_rowLedger, m_ledgerExtent, m_entryLedger, m_entryLedgerExtent, m_ledgerEnabled) = ([], 0, [], 0, false); }
            return;
        }
        var draws = frame.DrawRows;

        if (!m_ledgerEnabled) { (m_rowLedger, m_ledgerExtent, m_entryLedger, m_entryLedgerExtent, m_ledgerEnabled) = ([], 0, [], 0, true); }
        var rosterChanged = !ReferenceEquals(objA: m_ledgerRoster, objB: draws.Rows);

        CheckEntries(draws: draws);
        // A staging that shed rows (EnsureMeshDrawCapacity) holds records for the first m_stagedCount alone.
        var extent = Math.Min(val1: draws.Count, val2: m_stagedCount);

        ArrayCapacity.EnsureLength(ref m_rowLedger, extent);
        var words = MemoryMarshal.Cast<byte, uint>(span: m_meshRegion.ContentsAt(length: (extent * SdfMeshRegion.DrawBytes), offset: 0));
        Span<uint> expected = stackalloc uint[SdfMeshRecord.DrawWords];

        for (var row = 0; (row < extent); row++) {
            var record = words.Slice(length: SdfMeshRecord.DrawWords, start: (row * SdfMeshRecord.DrawWords));
            var draw = draws.RecordOf(row: row);
            var live = draw.NamesEntry;
            var generation = record[SdfMeshRecord.GenerationWord];

            if (!live) { SdfMeshRegion.WriteAbsent(record: expected); } else {
                SdfMeshRegion.WriteRecord(draw: in draw, entry: draw.Entry, generation: Math.Max(val1: 1u, val2: generation), mesh: draws.Entry(entry: draw.Entry).Mesh, record: expected);
                expected[SdfMeshRecord.GenerationWord] = generation;
                // A skinned draw's bound is the tables' to write as its members move (NoteSkinnedRows), not the record's.
                if ((expected[SdfMeshRecord.SelectionFlagsWord] & SdfMeshRecord.SkinBoundFlag) != 0u) {
                    record.Slice(start: SdfMeshRecord.BoundWord, length: SdfMeshRecord.BoundWords).CopyTo(destination: expected[SdfMeshRecord.BoundWord..]);
                    expected[SdfMeshRecord.SelectionFlagsWord] = ((expected[SdfMeshRecord.SelectionFlagsWord] & ~SdfMeshRecord.UnboxedFlag) | (record[SdfMeshRecord.SelectionFlagsWord] & SdfMeshRecord.UnboxedFlag));
                }
            }
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Packed);
            if (!record.SequenceEqual(other: expected)) { RowMismatch(SdfRowChecks.PackMismatch, row, draw.Identity, "pack"); }

            var last = m_rowLedger[row];
            var known = (row < m_ledgerExtent);
            // Deliberately independent of Observe's identity predicate and of its cells. Ordinary matrix, material,
            // bounds, displacement and look changes are not incarnation changes: a look's are its entry's generation's.
            // Naming another entry index is one, so two entries' counts never alias in the surface generation's sum.
            var changed = (known && (!last.Live || rosterChanged || (last.Occupancy != draws.Occupancy(row: row)) || (last.Draw.Entry != draw.Entry) ||
                !Equals(objA: (last.Draw.MotionIdentity ?? last.Draw.Identity), objB: (draw.MotionIdentity ?? draw.Identity)) ||
                (last.Draw.FrameSlot != draw.FrameSlot) || (last.Draw.IsDynamic != draw.IsDynamic) || (last.Draw.Glass != draw.Glass) ||
                (last.Draw.UsesRootMaterialFrame != draw.UsesRootMaterialFrame) || (last.Draw.ClipPlane != draw.ClipPlane) ||
                (last.Draw.CarryRotation != draw.CarryRotation) || (last.Draw.CarryTranslation != draw.CarryTranslation) ||
                (last.Draw.CarryScale != draw.CarryScale) || m_namedRowCuts.Contains(item: row)));

            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Ledger);
            if (!live ? (generation != 0) : ((generation == 0) || (known && ((generation != last.Generation) != changed)))) {
                RowMismatch(SdfRowChecks.LedgerMismatch, row, draw.Identity, "generation ledger");
            }
            if (live && (known ? (generation != last.Generation) : m_seededMeshDraws.Contains(value: row))) {
                SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Seeds);
                if (!m_seedMeshHistory && !m_seededMeshDraws.Contains(value: row)) { RowMismatch(SdfRowChecks.SeedMismatch, row, draw.Identity, "seed"); }
            }
            m_rowLedger[row] = new(Live: live, Draw: draw, Occupancy: draws.Occupancy(row: row), Generation: generation);
        }
        // A removed suffix is absent to a subsequent grow, even when the returning identity is unchanged.
        for (var row = extent; (row < m_ledgerExtent); row++) { m_rowLedger[row] = new(Live: false, Draw: default, Generation: 0, Occupancy: 0); }
        m_ledgerExtent = extent;
        m_ledgerRoster = draws.Rows;
    }
    // Rebuilds every staged entry from the look its rows' table holds and the store's standing and placement, compares
    // its words (an empty slot against an absent mesh included), and checks its generation: nonzero exactly while it
    // shows its mesh, one past the count its index last showed exactly where the surface starts anew (another mesh, a
    // return to showing, another occupancy) and that count otherwise (an address-only move, another roster showing the
    // same surface). The ledger keeps an index's count across its absence and its retirement, so a count that went back
    // is caught.
    private void CheckEntries(SdfMeshDraws draws) {
        var extent = Math.Min(val1: draws.EntryCount, val2: m_stagedEntryCount);
        Span<uint> expected = stackalloc uint[SdfMeshRecord.EntryWords];

        ArrayCapacity.EnsureLength(ref m_entryLedger, extent);
        for (var entry = 0; (entry < extent); entry++) {
            var look = draws.Entry(entry: entry);
            var stands = ((look.Mesh is { } mesh) && MeshStands(mesh: mesh));
            var words = EntryWordsOf(entry: entry);

            if (words.IsEmpty) { continue; }
            var generation = words[SdfMeshRecord.EntryGenerationWord];
            var placement = default(SdfMeshRegionMesh);

            if (stands) { _ = m_meshStore.TryPlacement(mesh: look.Mesh!, placement: out placement); }
            SdfMeshRegion.WriteEntry(entry: in look, generation: Math.Max(val1: 1u, val2: generation), placement: placement, stands: stands, words: expected);
            if (!stands) { expected[SdfMeshRecord.EntryGenerationWord] = generation; }
            SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Entries);
            if (!words.SequenceEqual(other: expected)) { RowMismatch(SdfRowChecks.EntryMismatch, entry, look.Mesh, "entry"); }

            var last = m_entryLedger[entry];
            var known = (entry < m_entryLedgerExtent);
            var occupancy = draws.EntryOccupancy(entry: entry);
            // An index the ledger saw show a surface holds its count; one it never saw may start anywhere.
            var counted = (last.Generation != 0u);
            var renews = (!known || (last.Occupancy != occupancy) || !last.Shows || !ReferenceEquals(objA: last.Mesh, objB: look.Mesh));
            var next = ((last.Generation == uint.MaxValue) ? 1u : (last.Generation + 1u));

            if (stands ? ((generation == 0) || (counted && (generation != (renews ? next : last.Generation)))) : (generation != 0)) {
                RowMismatch(SdfRowChecks.EntryMismatch, entry, look.Mesh, "entry generation");
            }
            m_entryLedger[entry] = new(Empty: look.IsEmpty, Generation: (stands ? generation : last.Generation), Mesh: look.Mesh, Occupancy: occupancy, Shows: stands);
        }
        // A retired index keeps the count it last showed.
        for (var entry = extent; (entry < m_entryLedgerExtent); entry++) { m_entryLedger[entry] = new(Empty: true, Generation: m_entryLedger[entry].Generation, Mesh: null, Occupancy: 0, Shows: false); }
        m_entryLedgerExtent = extent;
    }
    private void RowMismatch(WorkKind kind, int row, object? owner, string comparison) {
        SdfRowChecks.ProcessWork.Count(kind: kind);
        RowCheckFailure ??= $"{comparison}: row {row}, identity {owner}";
        EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[sdf.rows.check] {RowCheckFailure}");
    }

    // Compares a region the tables write (the draw records, or the look entries) on the device with the host bytes it was
    // recorded from. The service owns the readback slot until completion. A replaced region's buffer retires only after a
    // later upload fence, which is ordered after this job on the same queue.
    private sealed class MeshRowsReadback(SdfWorldTables tables, bool entries) : ISdfGpuWorkClient {
        private sealed class Job { public byte[]? Expected; public object?[]? Owners; }

        private bool m_pending;
        private long m_checkedRevision = -1;

        public GpuQueueCategory Category => GpuQueueCategory.Upload;
        public GpuMemoryBytes OwnedBytes => default;

        private GpuRegion Region => (entries ? tables.m_entryRegion : tables.m_meshRegion);
        private int Items => (entries ? Math.Min(val1: tables.m_stagedEntryCount, val2: tables.m_entryCapacity) : ((int)tables.m_meshDrawCount));
        private int ItemBytes => (entries ? SdfMeshRegion.EntryBytes : SdfMeshRegion.DrawBytes);

        public bool TryTake(SdfWorldTables current, int uploadBytes, SdfGpuWorkAllowance allowance,
            [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object? job, out double estimatedSeconds) {
            estimatedSeconds = 0;
            job = null;
            if (!SdfRowChecks.Enabled || m_pending || (Items == 0) || Region.OwesCopy ||
                Region.OwesCarry || (current.m_meshStore.LandingCount > 0) || (m_checkedRevision == current.m_meshRevision)) { return false; }
            m_pending = true;
            m_checkedRevision = current.m_meshRevision;
            job = new Job();
            return true;
        }
        public void Record(object job, in SdfGpuWorkRecording recording) {
            var check = ((Job)job);

            if (Region.OwesCopy || (tables.m_meshStore.LandingCount > 0)) { return; }
            var items = Items;
            var bytes = (items * ItemBytes);

            check.Expected = Region.ContentsAt(length: bytes, offset: 0).ToArray();
            check.Owners = new object?[items];
            for (var item = 0; (item < items); item++) { check.Owners[item] = (entries ? tables.StagedLook(entry: item).Mesh : tables.StagedDraw(row: item).Identity); }
            recording.CopyToReadback(Region.Buffer(slot: tables.m_currentSlot), ((ulong)bytes));
            recording.Recorder.TransitionBuffer(commandBufferHandle: recording.CommandBuffer,
                bufferHandle: Region.Buffer(slot: tables.m_currentSlot).BufferHandle,
                sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: RegionReaders);
        }
        public void Complete(object job, SdfGpuWorkReadback readback) {
            try {
                if (((Job)job).Expected is not { } expected) { return; }
                var actual = new byte[expected.Length];

                readback.Read(destination: actual);
                for (var item = 0; (item < (expected.Length / ItemBytes)); item++) {
                    SdfRowChecks.ProcessWork.Count(kind: SdfRowChecks.Device);
                    var start = (item * ItemBytes);

                    if (!actual.AsSpan(length: ItemBytes, start: start).SequenceEqual(other: expected.AsSpan(length: ItemBytes, start: start))) {
                        tables.RowMismatch(SdfRowChecks.DeviceMismatch, item, ((Job)job).Owners![item], (entries ? "device entry" : "device"));
                    }
                }
            } finally { m_pending = false; readback.Release(); }
        }
        public void Abandon(object job) { m_pending = false; m_checkedRevision = -1; }
        public void Dispose() { }
    }
}
