namespace Puck.State;

/// <summary>Where one row's cells sit, and where the cell and vector sections end, at one moment: what a change of the
/// row's room starts from and what a rewind of that change puts back exactly.</summary>
/// <param name="Row">The row's catalog ordinal.</param>
/// <param name="CellStart">The row's first cell slot.</param>
/// <param name="CellCapacity">The cells the row reserves.</param>
/// <param name="Extent">The slots the row holds from <paramref name="CellStart"/>, at least
/// <paramref name="CellCapacity"/>.</param>
/// <param name="VectorByteStart">A vector row's first component byte.</param>
/// <param name="CellSlotCount">Where the cell section ends.</param>
/// <param name="VectorByteCount">Where the vector section ends.</param>
internal sealed record ArenaRowPlacement(int Row, int CellStart, int CellCapacity, int Extent, int VectorByteStart, int CellSlotCount, int VectorByteCount);
/// <summary>One row's change of room: the placement it leaves and the one it takes.</summary>
/// <param name="From">The placement before the change.</param>
/// <param name="To">The placement after it.</param>
internal readonly record struct ArenaPlacementStep(ArenaRowPlacement From, ArenaRowPlacement To) {
    /// <summary>Gets the row the step changes.</summary>
    public int Row => To.Row;
    /// <summary>Gets a value indicating whether the row's cells change slots, which every position recorded against
    /// the row follows.</summary>
    public bool Moves => (From.CellStart != To.CellStart);
}

public sealed partial class ArenaLayout {
    /// <summary>Gets a value indicating whether any stored row can change its room (a keyed or ordered row with no
    /// authored capacity).</summary>
    internal bool Grows { get; private set; }
    /// <summary>Gets a value indicating whether every row sits where <see cref="Compact"/> would place it: true for a
    /// built layout until a row's room first changes.</summary>
    internal bool IsCompact { get; private set; }

    /// <summary>Binds the layout to the one arena that stores it, which alone changes its placements.</summary>
    /// <param name="owner">The arena.</param>
    /// <param name="from">The arena the layout passes from, when an arena adopts another's storage whole.</param>
    /// <exception cref="InvalidOperationException">Another arena stores the layout.</exception>
    internal void Claim(object owner, object? from = null) {
        if (!TryClaim(owner: owner, from: from)) {
            throw new InvalidOperationException(message: "An arena layout belongs to the one arena that stores it; build a layout for each arena.");
        }
    }
    /// <summary>Binds the layout to an arena unless another arena already stores it.</summary>
    /// <param name="owner">The arena.</param>
    /// <param name="from">The arena the layout passes from, when an arena adopts another's storage whole.</param>
    /// <returns><see langword="true"/> when <paramref name="owner"/> now stores the layout.</returns>
    internal bool TryClaim(object owner, object? from = null) {
        if ((m_owner is not null) && !ReferenceEquals(objA: m_owner, objB: owner) && !ReferenceEquals(objA: m_owner, objB: from)) { return false; }
        m_owner = owner;
        return true;
    }

    /// <summary>Returns a row's current placement.</summary>
    /// <param name="row">The row's catalog ordinal.</param>
    internal ArenaRowPlacement PlacementOf(int row) {
        ref readonly var layout = ref m_rows[row];

        return new ArenaRowPlacement(Row: row, CellStart: layout.CellStart, CellCapacity: layout.CellCapacity, Extent: m_extents[row],
            VectorByteStart: layout.VectorByteStart, CellSlotCount: CellSlotCount, VectorByteCount: VectorByteCount);
    }

    /// <summary>Plans a change of one row's room from a placement whose section ends already count the changes a
    /// reservation planned before it. A row grows in place into its own room, or past it when its cells (and a vector
    /// row's components) end where the sections end; otherwise it moves to the ends of both sections and its old slots
    /// become a gap. A shrink keeps the row's room, so a later growth reuses it.</summary>
    /// <param name="current">The row's placement as the step starts.</param>
    /// <param name="capacity">The cells the row reserves after the step.</param>
    /// <returns>The step.</returns>
    /// <exception cref="InvalidOperationException">The row cannot change its room, or the capacity is outside a row's
    /// cell ceiling.</exception>
    internal ArenaPlacementStep Plan(ArenaRowPlacement current, int capacity) {
        if ((capacity < 0) || (capacity > StateCapacity.MaxCellsPerRow) || !HasColumn(row: current.Row, column: ArenaColumn.CellCapacity) || !m_rows[current.Row].IsStored) {
            throw new InvalidOperationException(message: "Only a growable row can change its reserved cell room.");
        }
        var dimensions = m_rows[current.Row].Dimensions;

        if (capacity <= current.Extent) { return new(From: current, To: current with { CellCapacity = capacity }); }
        if (((current.CellStart + current.Extent) == current.CellSlotCount) && ((dimensions == 0) || ((current.VectorByteStart + (current.Extent * dimensions)) == current.VectorByteCount))) {
            return new(From: current, To: current with {
                CellCapacity = capacity,
                Extent = capacity,
                CellSlotCount = checked(current.CellStart + capacity),
                VectorByteCount = ((dimensions == 0) ? current.VectorByteCount : checked(current.VectorByteStart + (capacity * dimensions))),
            });
        }
        return new(From: current, To: current with {
            CellStart = current.CellSlotCount,
            CellCapacity = capacity,
            Extent = capacity,
            VectorByteStart = ((dimensions == 0) ? current.VectorByteStart : current.VectorByteCount),
            CellSlotCount = checked(current.CellSlotCount + capacity),
            VectorByteCount = checked(current.VectorByteCount + (capacity * dimensions)),
        });
    }

    /// <summary>Measures <see cref="Bytes"/> as it would stand after a run of planned steps. It judges nothing: the
    /// arena holds the total against <see cref="ArenaCapacity.MaxBytes"/> with everything else it keeps, through the
    /// one check its headroom watch sees.</summary>
    /// <param name="steps">The steps, in the order they apply.</param>
    /// <returns>The bytes.</returns>
    internal long BytesAfter(ReadOnlySpan<ArenaPlacementStep> steps) {
        if (steps.IsEmpty) { return Bytes; }
        var positions = (long[])m_declaredPositions.Clone();
        var cells = m_reservedCells;
        var vectors = m_reservedVectorBytes;
        var text = m_textSlots;

        foreach (var step in steps) {
            Account(cells: ref cells, positions: positions, row: step.Row, text: ref text, vectors: ref vectors, delta: (step.To.CellCapacity - step.From.CellCapacity));
        }
        return Measure(cellSlots: cells, declaredPositions: positions, textSlots: text, vectorBytes: vectors);
    }

    /// <summary>Moves one row to a planned placement: the one writer of a row's placement after the layout is built.
    /// It changes that row's record, room and slot ownership and the section ends, and no other row's.</summary>
    /// <param name="step">The step, whose <see cref="ArenaPlacementStep.From"/> is the row's current placement.</param>
    /// <exception cref="InvalidOperationException">The step does not start where the row stands.</exception>
    internal void Place(in ArenaPlacementStep step) {
        var (from, to) = (step.From, step.To);
        var row = to.Row;
        ref var layout = ref m_rows[row];

        if ((layout.CellStart != from.CellStart) || (layout.CellCapacity != from.CellCapacity) || (m_extents[row] != from.Extent)) {
            throw new InvalidOperationException(message: $"A placement step for row {row} does not start where the row stands.");
        }
        UpdateCellRange(row: row, fromStart: from.CellStart, fromCapacity: from.CellCapacity, toStart: to.CellStart, toCapacity: to.CellCapacity);
        layout = layout with { CellStart = to.CellStart, CellCapacity = to.CellCapacity, VectorByteStart = to.VectorByteStart };
        m_extents[row] = to.Extent;
        CellSlotCount = to.CellSlotCount;
        VectorByteCount = to.VectorByteCount;
        Account(cells: ref m_reservedCells, positions: m_declaredPositions, row: row, text: ref m_textSlots, vectors: ref m_reservedVectorBytes, delta: (to.CellCapacity - from.CellCapacity));
        Bytes = Measure(cellSlots: m_reservedCells, declaredPositions: m_declaredPositions, textSlots: m_textSlots, vectorBytes: m_reservedVectorBytes);
        IsCompact = false;
    }

    private static CellRange[] BuildCellRanges(ArenaRowLayout[] rows, out int count) {
        count = 0;
        for (var i = 0; (i < rows.Length); i++) {
            if (rows[i].IsStored && (rows[i].CellCapacity > 0)) { count++; }
        }
        if (count == 0) { return []; }
        var ranges = new CellRange[count];
        var next = 0;

        for (var i = 0; (i < rows.Length); i++) {
            ref readonly var row = ref rows[i];

            if (row.IsStored && (row.CellCapacity > 0)) {
                ranges[next++] = new CellRange(start: row.CellStart, end: (row.CellStart + row.CellCapacity), row: row.Ordinal);
            }
        }
        Array.Sort(array: ranges, comparison: static (left, right) => left.Start.CompareTo(value: right.Start));
        return ranges;
    }

    private void UpdateCellRange(int row, int fromStart, int fromCapacity, int toStart, int toCapacity) {
        if ((fromCapacity == 0) && (toCapacity == 0)) { return; }
        if ((fromCapacity > 0) && (toCapacity > 0) && (fromStart == toStart)) {
            var existing = IndexOfCellRangeStart(start: fromStart);

            m_cellRanges[existing] = new CellRange(start: toStart, end: (toStart + toCapacity), row: row);
            return;
        }
        if (fromCapacity > 0) {
            var removeAt = IndexOfCellRangeStart(start: fromStart);
            var tail = ((m_cellRangeCount - 1) - removeAt);

            if (tail > 0) {
                Array.Copy(sourceArray: m_cellRanges, sourceIndex: (removeAt + 1), destinationArray: m_cellRanges, destinationIndex: removeAt, length: tail);
            }
            m_cellRangeCount--;
        }
        if (toCapacity > 0) {
            if (m_cellRangeCount == m_cellRanges.Length) {
                Array.Resize(array: ref m_cellRanges, newSize: Math.Max(val1: 4, val2: (m_cellRanges.Length * 2)));
            }
            var insertAt = m_cellRangeCount;

            if ((insertAt > 0) && (m_cellRanges[(insertAt - 1)].Start > toStart)) {
                insertAt = InsertionIndexOfCellRange(start: toStart);
                Array.Copy(sourceArray: m_cellRanges, sourceIndex: insertAt, destinationArray: m_cellRanges, destinationIndex: (insertAt + 1), length: (m_cellRangeCount - insertAt));
            }
            m_cellRanges[insertAt] = new CellRange(start: toStart, end: (toStart + toCapacity), row: row);
            m_cellRangeCount++;
        }
    }

    private int IndexOfCellRangeStart(int start) {
        var lo = 0;
        var hi = (m_cellRangeCount - 1);

        while (lo <= hi) {
            var mid = ((int)((((uint)lo) + ((uint)hi)) >> 1));
            var candidate = m_cellRanges[mid].Start;

            if (candidate == start) { return mid; }
            if (candidate < start) { lo = (mid + 1); } else { hi = (mid - 1); }
        }
        throw new InvalidOperationException(message: $"Missing cell range starting at {start}.");
    }

    private int InsertionIndexOfCellRange(int start) {
        var lo = 0;
        var hi = m_cellRangeCount;

        while (lo < hi) {
            var mid = ((int)((((uint)lo) + ((uint)hi)) >> 1));

            if (m_cellRanges[mid].Start < start) { lo = (mid + 1); } else { hi = mid; }
        }
        return lo;
    }

    // What Bytes measures moves with a row's capacity: the cell slots, the row's cell-indexed optional columns, its text
    // slots and its vector components.
    private void Account(ref long cells, long[] positions, int row, ref long text, ref long vectors, int delta) {
        ref readonly var layout = ref m_rows[row];

        cells += delta;
        vectors += ((long)delta * layout.Dimensions);
        if (layout.Kind == CellKind.Text) { text += delta; }
        foreach (var column in ArenaColumns.All) {
            if (IsOptional(column: column) && (ArenaColumns.Space(column: column) == ArenaIndexSpace.Cell) && HasColumn(row: row, column: column)) {
                positions[(int)column] += delta;
            }
        }
    }

    /// <summary>Builds the layout a fresh build would give these rows at the given capacities: every column one
    /// contiguous run, no gap and no room past a row's capacity.</summary>
    /// <param name="capacities">One capacity per row ordinal, or <see langword="null"/> for each row's current one.</param>
    /// <returns>A new layout no arena stores yet.</returns>
    /// <exception cref="InvalidOperationException">The capacities bring the arena past its byte ceiling.</exception>
    internal ArenaLayout Compact(IReadOnlyList<int>? capacities = null) {
        var rows = (ArenaRowLayout[])m_rows.Clone();
        var cells = 0;
        var vectors = 0;

        foreach (var ordinal in m_columnRows) {
            var row = rows[ordinal];

            if (!row.IsStored) { continue; }
            var capacity = (capacities?[ordinal] ?? row.CellCapacity);

            rows[ordinal] = row with { CellStart = cells, CellCapacity = capacity, VectorByteStart = ((row.Dimensions > 0) ? vectors : 0) };
            cells = checked(cells + capacity);
            vectors = checked(vectors + (capacity * row.Dimensions));
        }
        var cellRanges = BuildCellRanges(rows: rows, count: out var cellRangeCount);
        var compact = new ArenaLayout(rows: rows, rowColumns: m_rowColumns, columns: m_columns, columnRows: m_columnRows, cellRanges: cellRanges,
            cellRangeCount: cellRangeCount, rowOfLaneSlot: m_rowOfLaneSlot, rowOfMaskWord: m_rowOfMaskWord, laneRosterBase: m_laneRosterBase,
            dependents: m_dependents, codeDependents: m_codeDependents, cellSlotCount: cells, vectorByteCount: vectors, laneSlotCount: LaneSlotCount,
            laneRosterCount: LaneRosterCount, maskWordCount: MaskWordCount, poolCount: m_poolCount, poolWordCount: m_poolWordCount, spaces: m_spaces, options: Options);

        RequireFits(bytes: compact.Bytes, what: "The restored reservations");
        return compact;
    }

    /// <summary>Copies the layout, placements and room included, for a caller that plans and checks a reservation
    /// before the arena that owns this layout applies it.</summary>
    /// <returns>A new layout no arena stores.</returns>
    internal ArenaLayout Detach() {
        var copiedRanges = (m_cellRangeCount == 0 ? [] : m_cellRanges.AsSpan(start: 0, length: m_cellRangeCount).ToArray());
        var copy = new ArenaLayout(rows: (ArenaRowLayout[])m_rows.Clone(), rowColumns: m_rowColumns, columns: m_columns, columnRows: m_columnRows,
            cellRanges: copiedRanges, cellRangeCount: m_cellRangeCount, rowOfLaneSlot: m_rowOfLaneSlot, rowOfMaskWord: m_rowOfMaskWord,
            laneRosterBase: m_laneRosterBase, dependents: m_dependents, codeDependents: m_codeDependents, cellSlotCount: CellSlotCount,
            vectorByteCount: VectorByteCount, laneSlotCount: LaneSlotCount, laneRosterCount: LaneRosterCount, maskWordCount: MaskWordCount,
            poolCount: m_poolCount, poolWordCount: m_poolWordCount, spaces: m_spaces, options: Options);

        m_extents.CopyTo(array: copy.m_extents, index: 0);
        copy.IsCompact = IsCompact;
        return copy;
    }

    /// <summary>Returns where a position of one layout stands in another over the same rows: a cell slot keeps its
    /// offset in its row, and every other position is unchanged.</summary>
    /// <param name="column">The position's column.</param>
    /// <param name="index">The position in this layout.</param>
    /// <param name="next">The layout to read it in.</param>
    /// <returns>The position in <paramref name="next"/>.</returns>
    internal int Translate(ArenaColumn column, int index, ArenaLayout next) {
        if (ArenaColumns.Space(column: column) != ArenaIndexSpace.Cell) { return index; }
        var row = RowOf(column: column, index: index);

        return ((next[row].CellStart + index) - m_rows[row].CellStart);
    }
}

/// <summary>Re-addresses a recorded position for a change of placement: the one rule every holder of recorded
/// positions (the journal, the change window, a retained undo turn) follows, including what each does with a position
/// the change drops. A struct, so a holder's loop over its entries inlines it.</summary>
internal interface IArenaEntryMap {
    /// <summary>Returns where a recorded entry stands in the new placement.</summary>
    /// <param name="entry">The entry as recorded.</param>
    /// <param name="mapped">The entry with its position moved, or unchanged when its position did not move.</param>
    /// <returns><see langword="false"/> when the change drops the entry's position: a cell at or past its row's new
    /// capacity, which no row holds afterwards.</returns>
    bool TryMap(ArenaJournalEntry entry, out ArenaJournalEntry mapped);
}
/// <summary>A whole layout replaced by another over the same rows: every cell keeps its offset in its row, and a cell
/// past its row's capacity in <paramref name="next"/> is dropped.</summary>
/// <param name="previous">The layout the entries were recorded in.</param>
/// <param name="next">The layout they are read in.</param>
internal readonly struct ArenaLayoutMap(ArenaLayout previous, ArenaLayout next) : IArenaEntryMap {
    /// <inheritdoc/>
    public bool TryMap(ArenaJournalEntry entry, out ArenaJournalEntry mapped) {
        mapped = entry;
        if (ArenaColumns.Space(column: entry.Column) != ArenaIndexSpace.Cell) { return true; }
        var row = previous.RowOf(column: entry.Column, index: entry.Index);

        if ((row < 0) || ((entry.Index - previous[row].CellStart) >= next[row].CellCapacity)) { return false; }
        mapped = (entry with { Index = previous.Translate(column: entry.Column, index: entry.Index, next: next) });
        return true;
    }
}
/// <summary>One row's change of room: a cell in its old slots [<paramref name="from"/>, <paramref name="from"/> +
/// <paramref name="length"/>) keeps its offset from <paramref name="to"/> while that offset is below
/// <paramref name="kept"/>, and is dropped past it; every other position stays.</summary>
/// <param name="from">The row's old first cell slot.</param>
/// <param name="length">The cells the row held there.</param>
/// <param name="to">The row's new first cell slot.</param>
/// <param name="kept">The cells the row keeps: the lesser of its old and new capacities.</param>
internal readonly struct ArenaRowStepMap(int from, int length, int to, int kept) : IArenaEntryMap {
    /// <inheritdoc/>
    public bool TryMap(ArenaJournalEntry entry, out ArenaJournalEntry mapped) {
        var offset = (entry.Index - from);

        mapped = entry;
        if ((ArenaColumns.Space(column: entry.Column) != ArenaIndexSpace.Cell) || (((uint)offset) >= ((uint)length))) { return true; }
        mapped = (entry with { Index = (to + offset) });
        return (offset < kept);
    }
}
