using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Reduces full-rate authority snapshots to an independently authored remote-projection cadence. Skipped
/// lattice writes are coalesced per field into a value page and a bit a cell, the latest write winning, and come out in
/// canonical order (field ordinal, then cell) with no sort; skipped document-cell writes are coalesced by row and cell;
/// one-shot teleport/correction hints are retained by entity generation. The returned image is therefore
/// self-contained for the elapsed interval rather than merely the last tick sampled.</summary>
/// <remarks>One sampler is one stream generation's history: a cut replaces it, so nothing it accumulated outlives the
/// generation it was accumulated for. Within a generation ticks never go back, and a snapshot at the tick last observed
/// (a paused world's administrative edit) is accepted in record order, charged no time and delivered at once. The image
/// it returns borrows the sampler's columns until its next projection.</remarks>
public sealed class WorldProjectionSampler {
    // One field's coalesced writes since the last image: the latest value of each written cell, a bit a written cell, how
    // many are set, and the field's cell count once a dense run told it (zero before).
    private sealed class PendingField {
        public long[] Values = [];
        public ulong[] Written = [];
        public int Count;
        public int Cells;

        public void Write(int cell, long raw) {
            if (cell >= Values.Length) {
                ArrayCapacity.EnsureLength(ref Values, (cell + 1));
                ArrayCapacity.EnsureLength(ref Written, BitWords.WordsFor(members: Values.Length));
            }
            Values[cell] = raw;
            ref var word = ref Written[cell >> 6];
            var bit = (1UL << (cell & 63));

            if ((word & bit) != 0UL) { return; }
            word |= bit;
            Count++;
        }
        public void Clear() {
            if (Count == 0) { return; }
            Array.Clear(array: Written);
            Count = 0;
        }
    }

    private ulong m_accumulatedStepTicks;
    private bool m_hasDeliveredSnapshot;
    private bool m_hasObservedSnapshot;
    private ulong m_lastObservedTick;
    private bool m_pendingFieldsFull;
    // Whether a primer (WorldFieldChanges.Primer) reached the interval, which the image keeps saying.
    private bool m_pendingPrimer;
    private ulong m_updateTicks;

    // The catalog the pending fields are keyed by, and each field's pending writes by its ordinal in it.
    private WorldFieldCatalog? m_catalog;
    private PendingField?[] m_pendingLattice = [];
    private readonly WorldFieldChangeBuffer m_composed = new();
    private readonly Dictionary<(int Row, int Cell), DocumentCellDelta> m_pendingCells = [];
    // The keys of m_pendingCells by row, in the order they were added.
    private readonly Dictionary<int, List<(int Row, int Cell)>> m_pendingRows = [];
    private readonly Dictionary<int, (int Generation, EntityContinuity Hint)> m_pendingContinuity = [];
    private float m_updateSeconds = float.NaN;

    /// <summary>Creates a sampler. Zero delivers every snapshot; a positive interval delivers the first snapshot
    /// immediately and then the first snapshot whose accumulated engine time reaches the interval.</summary>
    /// <param name="updateSeconds">The remote projection interval in seconds.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="updateSeconds"/> is non-finite, negative, or
    /// greater than <see cref="WorldObserverDisclosure.MaximumUpdateSeconds"/>.</exception>
    public WorldProjectionSampler(float updateSeconds) {
        SetUpdateSeconds(updateSeconds: updateSeconds);
    }

    private void Accumulate(in WorldSnapshot snapshot, ulong elapsedTicks) {
        m_accumulatedStepTicks = m_accumulatedStepTicks.AddSaturating(right: elapsedTicks);
        AccumulateFields(fields: snapshot.Fields);
        foreach (var delta in snapshot.DocumentCells.Span) {
            // A whole row's write supersedes every pending write to that row: the row's own key list names them, so a
            // full image of many rows costs one pass over its deltas, not one over the pending set per row.
            if ((delta.Cell == -1) && m_pendingRows.TryGetValue(key: delta.Row, value: out var superseded)) {
                foreach (var pending in superseded) { _ = m_pendingCells.Remove(key: pending); }
                superseded.Clear();
            }
            var key = (delta.Row, delta.Cell);

            if (m_pendingCells.TryAdd(key: key, value: delta)) {
                if (!m_pendingRows.TryGetValue(key: delta.Row, value: out var keys)) {
                    m_pendingRows[delta.Row] = keys = [];
                }
                keys.Add(item: key);
            } else {
                m_pendingCells[key] = delta;
            }
        }
    }
    // Coalesces one snapshot's lattice runs into the pending pages. A full image replaces every pending write; runs under
    // another catalog than the pending writes' carry those writes over to it by address.
    private void AccumulateFields(in WorldFieldChanges fields) {
        if ((fields.Catalog is { } catalog) && !ReferenceEquals(objA: catalog, objB: m_catalog)) { Recatalog(catalog: catalog); }
        if (fields.Full) {
            ClearPendingLattice();
            m_pendingFieldsFull = true;
            m_pendingPrimer |= fields.Primer;
        }

        var cells = fields.Cells.Span;
        var values = fields.Values.Span;

        foreach (ref readonly var run in fields.Runs.Span) {
            if (((uint)run.Field) >= ((uint)m_pendingLattice.Length)) { continue; }
            var pending = (m_pendingLattice[run.Field] ??= new PendingField());
            var source = values.Slice(start: run.ValueStart, length: run.Count);

            if (run.Dense) {
                pending.Cells = run.Count;
                for (var cell = 0; (cell < run.Count); cell++) { pending.Write(cell: cell, raw: source[cell]); }
                continue;
            }
            for (var index = 0; (index < run.Count); index++) { pending.Write(cell: cells[(run.CellStart + index)], raw: source[index]); }
        }
    }
    private void Recatalog(WorldFieldCatalog catalog) {
        var held = m_catalog;
        var pending = m_pendingLattice;

        m_catalog = catalog;
        m_pendingLattice = new PendingField?[catalog.Count];
        if (held is null) { return; }
        for (var ordinal = 0; (ordinal < catalog.Count); ordinal++) {
            var before = held.Addresses.IndexOf(value: catalog[ordinal]);

            if (before >= 0) { m_pendingLattice[ordinal] = pending[before]; }
        }
    }
    private void ClearPendingLattice() {
        foreach (var pending in m_pendingLattice) { pending?.Clear(); }
    }

    // Keeps each row's list for the next interval's writes to it.
    private void ClearPendingRows() {
        foreach (var keys in m_pendingRows.Values) { keys.Clear(); }
    }

    private void AccumulateContinuity(in WorldSnapshot snapshot, WorldBodyView? view) {
        var events = view is { } recipient ? recipient.Frame.Continuity : snapshot.Entries.Span;
        foreach (ref readonly var entry in events) {
            if (
                (entry.Continuity.Kind == EntityContinuityKind.Continuous) ||
                (view is { } bodyView && !bodyView.Contains(entry.Index, entry.Generation)) ||
                (uint)entry.Index >= WorldBodiesLimits.IndexLimit
            ) { continue; }
            var hint = m_pendingContinuity.TryGetValue(entry.Index, out var held) && held.Generation == entry.Generation
                ? held.Hint.Then(entry.Continuity) : entry.Continuity;
            m_pendingContinuity[entry.Index] = (entry.Generation, hint);
        }
    }
    private void ClearAccumulation() {
        ClearPendingLattice();
        m_pendingCells.Clear();
        ClearPendingRows();
        m_pendingFieldsFull = false;
        m_pendingPrimer = false;
        m_pendingContinuity.Clear();
    }
    private WorldSnapshot Compose(in WorldSnapshot snapshot, WorldBodyView? view) {
        var entries = snapshot.Entries;
        if (m_pendingContinuity.Count != 0) {
            entries = view is { } recipient
                ? recipient.Frame.ApplyContinuity(entries, m_pendingContinuity)
                : ApplyContinuity(entries, m_pendingContinuity);
        }

        var cells = snapshot.DocumentCells;

        if (m_pendingCells.Count != 0) {
            var combined = m_pendingCells.Values.ToArray();

            Array.Sort(
                array: combined,
                comparison: static (left, right) => LexicographicOrder.Compare(
                    leftPrimary: left.Row,
                    leftSecondary: left.Cell,
                    rightPrimary: right.Row,
                    rightSecondary: right.Cell
                )
            );
            cells = combined;
        }

        return snapshot with {
            DocumentCells = cells,
            Entries = entries,
            Fields = ComposeFields(),
            StepTicks = m_accumulatedStepTicks,
        };
    }
    // The pending lattice writes as runs in canonical order: a dense plane for a field whose every cell was written, and
    // otherwise its written cells in ascending order.
    private WorldFieldChanges ComposeFields() {
        m_composed.Clear();
        for (var ordinal = 0; (ordinal < m_pendingLattice.Length); ordinal++) {
            if ((m_pendingLattice[ordinal] is not { Count: > 0 } pending)) { continue; }
            if ((pending.Cells > 0) && (pending.Count == pending.Cells)) {
                pending.Values.AsSpan(start: 0, length: pending.Cells).CopyTo(destination: m_composed.AppendDense(count: pending.Cells, field: ordinal));
                continue;
            }
            var values = m_composed.AppendSparse(cells: out var indices, count: pending.Count, field: ordinal);
            var index = 0;

            foreach (var cell in BitWords.Members(words: pending.Written)) {
                indices[index] = cell;
                values[index++] = pending.Values[cell];
            }
        }
        return m_composed.ToChanges(catalog: m_catalog, full: m_pendingFieldsFull, primer: m_pendingPrimer);
    }

    internal static ReadOnlyMemory<EntitySnapshot> ApplyContinuity(ReadOnlyMemory<EntitySnapshot> entries,
        Dictionary<int, (int Generation, EntityContinuity Hint)> hints) {
        EntitySnapshot[]? patched = null;
        for (var i = 0; i < entries.Length; i++) {
            ref readonly var entry = ref entries.Span[i];
            if (hints.TryGetValue(entry.Index, out var held) && held.Generation == entry.Generation) {
                patched ??= entries.ToArray();
                patched[i] = entry with { Continuity = held.Hint.Then(entry.Continuity) };
            }
        }
        return patched is null ? entries : patched;
    }

    /// <summary>Changes the cadence without discarding the interval already accumulated. This lets a live
    /// <c>bodies.disclosure</c> edit take effect on an existing projection without losing skipped field writes or
    /// continuity hints.</summary>
    /// <param name="updateSeconds">The new remote projection interval in seconds.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="updateSeconds"/> is non-finite, negative, or
    /// greater than <see cref="WorldObserverDisclosure.MaximumUpdateSeconds"/>.</exception>
    public void SetUpdateSeconds(float updateSeconds) {
        if (
            !float.IsFinite(f: updateSeconds) ||
            (updateSeconds < 0f) ||
            (updateSeconds > WorldObserverDisclosure.MaximumUpdateSeconds)
        ) {
            throw new ArgumentOutOfRangeException(paramName: nameof(updateSeconds));
        }
        if (updateSeconds == m_updateSeconds) {
            return;
        }

        m_updateTicks = ((updateSeconds > 0f)
            ? FixedTickConversion.DurationEngineTicks(seconds: DecimalSpelling.Of(value: updateSeconds))
            : 0UL
        );
        m_updateSeconds = updateSeconds;
    }
    /// <summary>Accumulates one borrowed authority snapshot and returns the next projection image when due.</summary>
    /// <param name="snapshot">The next full-rate snapshot, at the tick last observed or later. One at the tick last
    /// observed elapsed no time: its <see cref="WorldSnapshot.StepTicks"/> is not charged to the cadence, and it is
    /// always due, since the edit it carries would otherwise wait on time a paused world never passes.</param>
    /// <param name="projected">The self-contained sampled image when due, whose lattice runs borrow the sampler's
    /// columns until the next call; otherwise the default value.</param>
    /// <param name="due">Whether the image is owed now whatever the cadence, as the primer of a stream's new generation
    /// is.</param>
    /// <returns><see langword="true"/> when <paramref name="projected"/> should be delivered.</returns>
    /// <exception cref="ArgumentException"><paramref name="snapshot"/> is earlier than the tick last observed.</exception>
    public bool TryProject(in WorldSnapshot snapshot, out WorldSnapshot projected, bool due = false) => TryProject(snapshot, out projected, due, null);

    internal bool TryProject(in WorldSnapshot snapshot, out WorldSnapshot projected, bool due, WorldBodyView? view) {
        if (
            m_hasObservedSnapshot &&
            (snapshot.Tick < m_lastObservedTick)
        ) {
            throw new ArgumentException(
                message: $"projection snapshot tick {snapshot.Tick} precedes {m_lastObservedTick}.",
                paramName: nameof(snapshot)
            );
        }
        var elapsed = (!m_hasObservedSnapshot || (snapshot.Tick > m_lastObservedTick));

        m_hasObservedSnapshot = true;
        m_lastObservedTick = snapshot.Tick;
        Accumulate(snapshot: in snapshot, elapsedTicks: (elapsed ? snapshot.StepTicks : 0UL));
        if (
            !due &&
            elapsed &&
            m_hasDeliveredSnapshot &&
            snapshot.Cues.IsEmpty &&
            snapshot.MusicBoundary == 0 &&
            snapshot.MusicSenses == 0 &&
            (m_updateTicks != 0UL) &&
            (m_accumulatedStepTicks < m_updateTicks)
        ) {
            AccumulateContinuity(snapshot, view);
            projected = default;
            return false;
        }

        var disclosed = view is { } recipient ? snapshot with { Entries = recipient.Project() } : snapshot;
        projected = Compose(disclosed, view);
        m_accumulatedStepTicks = 0UL;
        m_hasDeliveredSnapshot = true;
        ClearAccumulation();
        return true;
    }
}
