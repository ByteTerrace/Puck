using Puck.Maths;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Puck.State;

/// <summary>One row's place in a <see cref="StateArena"/>: which column carries it, where its cell slots start, and
/// the per-shape payloads a read or write needs without consulting the authored row again.</summary>
/// <param name="Ordinal">The row's catalog ordinal.</param>
/// <param name="Lane">The lane that owns the row.</param>
/// <param name="Shape">The row's storage shape.</param>
/// <param name="Kind">The cell kind every one of the row's cells is stored in.</param>
/// <param name="HostOwned">Whether a host facet serves the row; a host-owned row has no cell slots.</param>
/// <param name="Column">The index of the column this row sits in.</param>
/// <param name="CellStart">The row's first cell slot, or <c>-1</c> when the row stores no cells.</param>
/// <param name="CellCapacity">How many cell slots the row reserves.</param>
/// <param name="VectorByteStart">A vector row's first component byte.</param>
/// <param name="Dimensions">A vector row's component count per cell, the stride between its cells.</param>
/// <param name="Topology">A lattice row's compiled topology.</param>
/// <param name="Empty">A lattice or ring row's declared empty value.</param>
/// <param name="DomainOrdinal">An ordered row's token-domain row ordinal, or <c>-1</c>.</param>
/// <param name="InverseTokensOrdinal">A derived board's tokens row ordinal, or <c>-1</c>.</param>
/// <param name="InverseCodesOrdinal">A derived board's codes row ordinal, or <c>-1</c>.</param>
/// <param name="MaskWordStart">A draw site's first drawn-mask word, or <c>-1</c>.</param>
/// <param name="MaskCount">How many drawn masks a draw site reserves — the count its declaration carries, four
/// words each.</param>
/// <param name="LaneSlotStart">A lane slot's first lane-slot index, or <c>-1</c>.</param>
/// <param name="LaneCapacity">How many lane ordinals a lane slot reserves.</param>
/// <param name="HasTraits">Whether the row or any of its cells declares a value-over-time trait.</param>
/// <param name="OptionalColumns">The optional columns this row's declaration reserves.</param>
/// <param name="ValueTopology">The topology bounding a token-position row's values.</param>
/// <param name="VariesWithTime">Whether a live read of the row can answer differently at another tick with nothing
/// written (<see cref="ArenaLayout.VariesWithTime"/>): an advance or a cycle, which a dynamics trait alone is not.</param>
public readonly record struct ArenaRowLayout(
    int Ordinal,
    StateLane Lane,
    RowShape Shape,
    CellKind Kind,
    bool HostOwned,
    int Column,
    int CellStart,
    int CellCapacity,
    int VectorByteStart,
    int Dimensions,
    CompiledTopology? Topology,
    long Empty,
    int DomainOrdinal,
    int InverseTokensOrdinal,
    int InverseCodesOrdinal,
    int MaskWordStart,
    int MaskCount,
    int LaneSlotStart,
    int LaneCapacity,
    bool HasTraits,
    ulong OptionalColumns = 0UL,
    CompiledTopology? ValueTopology = null,
    bool VariesWithTime = false
) {
    /// <summary>Gets a value indicating whether this board's cells are derived from a token row rather than
    /// written directly.</summary>
    public bool IsDerivedBoard => ((InverseTokensOrdinal >= 0) && (InverseCodesOrdinal >= 0));
    /// <summary>Gets a value indicating whether the row reserves cell slots of its own.</summary>
    public bool IsStored => (CellStart >= 0);
    /// <summary>Gets a value indicating whether the row's cell order carries gameplay meaning.</summary>
    public bool IsOrdered => (Shape == RowShape.Ordered);
    /// <summary>Returns whether this row declares storage for a column.</summary>
    /// <param name="column">The column.</param>
    public bool HasColumn(ArenaColumn column) => !ArenaLayout.IsOptional(column: column) || ((OptionalColumns & (1UL << (int)column)) != 0UL);
}
/// <summary>One column of a <see cref="StateArena"/>: the rows sharing a lane, a shape, and a cell kind, in the order a
/// fold visits them. A freshly built layout places them as one contiguous run of cell slots; a row that grows past its
/// room later moves to the end of the cell section (<see cref="ArenaLayout"/>), so a column names rows, not a slot
/// range.</summary>
/// <param name="Lane">The lane the column's rows belong to.</param>
/// <param name="Shape">The shape the column's rows share.</param>
/// <param name="Kind">The cell kind the column's rows share.</param>
/// <param name="FirstRow">The column's first entry in <see cref="ArenaLayout.ColumnRows"/>.</param>
/// <param name="RowCount">How many rows the column carries.</param>
public readonly record struct ArenaColumnRange(StateLane Lane, RowShape Shape, CellKind Kind, int FirstRow, int RowCount);
/// <summary>
/// The column plan of one <see cref="StateArena"/>: one column per cell kind per shape per lane, a cell-slot offset
/// for every key a row declares, ring and history cursors, ordered-row membership, the derived boards each token and
/// code row feeds, vector strides, and a column for every runtime-state field a row or cell carries.
/// </summary>
/// <remarks>
/// A host-owned row (<see cref="StateRowShape.HostOwned"/>) is laid out with a descriptor and no cell slots: the arena
/// answers nothing for it, and its owning facet does.
/// <para>A built layout places each column's rows as one contiguous run, a function of the catalog and the authored
/// rows alone. The arena that owns the layout then changes one row's placement at a time as the row's room changes:
/// a row grows in place into its own room or at the end of the cell section, and otherwise moves to the end, leaving
/// a gap no row owns. Every other row keeps its slots. A gap is reclaimed when a layout is built whole again
/// (<see cref="StateArena.RestoreSnapshot"/>). Offsets are therefore a function of the document and the growth that
/// committed, and nothing outside the arena's storage reads them: hashes, checkpoints and retained turns carry
/// logical positions.</para>
/// <para>A layout an arena stores belongs to that arena alone; a second arena given the same instance refuses it.</para>
/// </remarks>
public sealed partial class ArenaLayout {
    // A settle keeps one eight-byte stamp and one flag for every position a journal entry can name.
    private const long ChangeBytesPerPosition = (sizeof(long) + sizeof(bool));
    private const long ArrayOverheadBytes = 32L;
    // A cell slot's share of the indexes: the row it belongs to, and a key-to-slot map that spans at most four
    // key ordinals a cell.
    private const long IndexBytesPerCellSlot = (sizeof(int) + (4L * sizeof(int)));
    // A row's bookkeeping: its layout record, its versions, generations and stamps, and its key map's slack.
    private const long BytesPerRow = 512L + sizeof(ulong); // position generation
    // A string a reference column points at: the object's header, length and terminator, then two bytes a UTF-16
    // code unit. Every slot of a text row reserves a text at its write door's length ceiling.
    private const long StringOverheadBytes = 32L;
    private const long TextBytesPerTextSlot = (StringOverheadBytes + (2L * StateCapacity.MaxTextValueLength));

    private readonly ulong[] m_rowColumns;
    private readonly int m_poolCount;
    private readonly int m_poolWordCount;
    private readonly ArenaColumnRange[] m_columns;
    private readonly int[] m_columnRows;
    private readonly Dictionary<int, int[]> m_codeDependents;
    private readonly Dictionary<int, int[]> m_dependents;
    private readonly ReadOnlyCollection<ArenaColumnRange> m_readOnlyColumns;
    private readonly struct CellRange(int start, int end, int row) {
        public readonly int Start = start;
        public readonly int End = end;
        public readonly int Row = row;
    }

    // The sorted [Start, End) cell-slot interval of each stored row with positive capacity, disjoint by construction.
    private CellRange[] m_cellRanges;
    private int m_cellRangeCount;
    private readonly int[] m_rowOfLaneSlot;
    private readonly int[] m_rowOfMaskWord;
    private readonly ArenaRowLayout[] m_rows;
    // Each stored row's room: the slots it holds from CellStart, at least its CellCapacity. A shrink keeps the room,
    // so the row grows back into it in place.
    private readonly int[] m_extents;
    private readonly StateSpace?[] m_spaces;
    private readonly int[] m_laneRosterBase;
    // What Bytes measures, kept so a placement change re-measures in work independent of the row count.
    private readonly long[] m_declaredPositions;
    private readonly long m_columnArrayBytes;
    private long m_textSlots;
    private long m_reservedCells;
    private long m_reservedVectorBytes;
    private object? m_owner;

    private ArenaLayout(
        ArenaRowLayout[] rows,
        ulong[] rowColumns,
        ArenaColumnRange[] columns,
        int[] columnRows,
        CellRange[] cellRanges,
        int cellRangeCount,
        int[] rowOfLaneSlot,
        int[] rowOfMaskWord,
        int[] laneRosterBase,
        Dictionary<int, int[]> dependents,
        Dictionary<int, int[]> codeDependents,
        int cellSlotCount,
        int vectorByteCount,
        int laneSlotCount,
        int laneRosterCount,
        int maskWordCount,
        int poolCount,
        int poolWordCount,
        StateSpace?[] spaces,
        ArenaOptions options
    ) {
        m_codeDependents = codeDependents;
        m_spaces = spaces;
        m_columnRows = columnRows;
        m_columns = columns;
        m_dependents = dependents;
        m_laneRosterBase = laneRosterBase;
        m_readOnlyColumns = Array.AsReadOnly(array: columns);
        m_cellRanges = cellRanges;
        m_cellRangeCount = cellRangeCount;
        m_rowOfLaneSlot = rowOfLaneSlot;
        m_rowOfMaskWord = rowOfMaskWord;
        m_rows = rows;
        m_rowColumns = rowColumns;
        m_poolCount = poolCount;
        m_poolWordCount = poolWordCount;

        CellSlotCount = cellSlotCount;
        LaneRosterCount = laneRosterCount;
        LaneSlotCount = laneSlotCount;
        MaskWordCount = maskWordCount;
        Options = options;
        VectorByteCount = vectorByteCount;
        m_extents = new int[rows.Length];
        m_declaredPositions = new long[ArenaColumns.All.Length];

        foreach (var row in rows) {
            Grows |= (row.IsStored && HasColumn(row: row.Ordinal, column: ArenaColumn.CellCapacity));
            m_extents[row.Ordinal] = row.CellCapacity;
            m_reservedCells += (row.IsStored ? row.CellCapacity : 0);
            m_reservedVectorBytes += ((long)row.CellCapacity * row.Dimensions);
            if (row.Kind == CellKind.Text) {
                m_textSlots += row.CellCapacity;
            }
            foreach (var column in ArenaColumns.All) {
                if (IsOptional(column: column) && HasColumn(row: row.Ordinal, column: column)) {
                    m_columnArrayBytes += (3L * ArrayOverheadBytes);
                    m_declaredPositions[(int)column] += ((ArenaColumns.Space(column: column) == ArenaIndexSpace.Cell) ? row.CellCapacity : 1);
                }
            }
        }
        Bytes = Measure(cellSlots: m_reservedCells, declaredPositions: m_declaredPositions, textSlots: m_textSlots, vectorBytes: m_reservedVectorBytes);
        IsCompact = true;
    }

    /// <summary>Gets the bytes an arena over this layout reserves for its columns, indexes, and fixed-ceiling text
    /// payloads, measured over each row's <see cref="ArenaRowLayout.CellCapacity"/>. <see cref="StateArena.Bytes"/>
    /// adds the bounded visibility payload and retained key storage currently in use.</summary>
    public long Bytes { get; private set; }
    /// <summary>Gets how many cell slots the cell section spans: every row's slots, and the gaps a row that moved
    /// left behind.</summary>
    public int CellSlotCount { get; private set; }
    /// <summary>Gets the columns in layout order.</summary>
    public IReadOnlyList<ArenaColumnRange> Columns => m_readOnlyColumns;
    /// <summary>Gets the row ordinals the columns carry, each column's run starting at its
    /// <see cref="ArenaColumnRange.FirstRow"/>.</summary>
    public ReadOnlySpan<int> ColumnRows => m_columnRows;
    /// <summary>Gets how many lane roster entries the two slot lanes reserve.</summary>
    public int LaneRosterCount { get; }
    /// <summary>Gets how many lane slots the two slot lanes reserve.</summary>
    public int LaneSlotCount { get; }
    /// <summary>Gets how many drawn-mask words the draw sites reserve.</summary>
    public int MaskWordCount { get; }
    /// <summary>Gets the lane widths this layout was built with.</summary>
    public ArenaOptions Options { get; }
    /// <summary>Gets how many rows the layout covers.</summary>
    public int RowCount => m_rows.Length;
    /// <summary>Gets how many component bytes the vector section spans: every vector row's components, and the gaps a
    /// vector row that moved left behind.</summary>
    public int VectorByteCount { get; private set; }

    /// <summary>Gets one row's place in the arena.</summary>
    /// <param name="ordinal">The row's catalog ordinal.</param>
    /// <returns>The row's layout.</returns>
    public ref readonly ArenaRowLayout this[int ordinal] => ref m_rows[ordinal];

    /// <summary>Gets the space a vector row's cells belong to, which says how they are admitted, compared and
    /// combined (<see cref="StateSpace.Metric"/>).</summary>
    /// <param name="ordinal">The row's catalog ordinal.</param>
    /// <returns>The row's space, or <see langword="null"/> for a row that is not a document vector row.</returns>
    public StateSpace? SpaceOf(int ordinal) => (((uint)ordinal < (uint)m_spaces.Length) ? m_spaces[ordinal] : null);

    private static StateSpace? SpaceOf(IStateSection? section, StateRow row) {
        if (row.Kind != CellKind.Vector) {
            return null;
        }

        var name = row.Space;
        var spaces = (section?.Spaces ?? []);

        // A vector row that names no space lives in the section's only one, the rule the validator and the rule
        // compiler read a row by.
        if (string.IsNullOrEmpty(value: name)) {
            return (((spaces.Count == 1) && (spaces[0] is { } only))
                ? only
                : throw new InvalidOperationException(message: $"State row '{row.Name.Value}' is a vector row naming no space, and the section declares {spaces.Count}; a row may leave its space out only when there is exactly one.")
            );
        }

        foreach (var space in spaces) {
            if (
                (space is not null) &&
                string.Equals(
                a: space.Name.Value,
                b: name,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return space;
            }
        }

        throw new InvalidOperationException(message: $"State row '{row.Name.Value}' names vector space '{name}', which the section does not declare.");
    }

    /// <summary>Returns whether a row or any of its cells declares a value-over-time trait or overrides its cell
    /// behavior, which is what makes a live write rebase the cell's clock lanes.</summary>
    /// <param name="row">The row.</param>
    /// <returns><see langword="true"/> when the row's layout carries traits.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public static bool HasTraits(StateRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if (
            (row.Advance is not null) ||
            (row.Cycle is not null) ||
            (row.Dynamics is not null)
        ) {
            return true;
        }

        var cells = row.Cells;

        for (var index = 0; (index < (cells?.Count ?? 0)); index++) {
            var cell = cells![index];

            if (
                (cell is not null) &&
                ((cell.Advance is not null) || (cell.Cycle is not null) || (cell.Dynamics is not null) || (cell.Behavior != StateCellBehavior.Inherit))
            ) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Returns whether a live read of a row (<see cref="StateArena.TryReadLive(int, CellKey, in ArenaTime, out CellValue)"/>) can answer differently at
    /// another tick with nothing written: the row or a cell declares an advance or a cycle. A dynamics trait alone does
    /// not, since a live read answers a dynamics cell's stored target and only the eased presentation read
    /// (<see cref="StateArena.TryReadEased"/>) follows the clock; a cell's behavior override only opts out. A read of a row
    /// this answers false for is proved unchanged by its version alone.</summary>
    /// <param name="row">The row.</param>
    /// <returns><see langword="true"/> when the row's live value is a function of the clocks.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="row"/> is <see langword="null"/>.</exception>
    public static bool VariesWithTime(StateRow row) {
        ArgumentNullException.ThrowIfNull(argument: row);

        if ((row.Advance is not null) || (row.Cycle is not null) || (row.EffectiveDomain is StateDomain.Window { Ticks: > 0L })) {
            return true;
        }
        foreach (var cell in (row.Cells ?? [])) {
            if ((cell is not null) && ((cell.Advance is not null) || (cell.Cycle is not null))) {
                return true;
            }
        }

        return false;
    }

    internal const ulong LinkColumns = (1UL << (int)ArenaColumn.NextSlot) | (1UL << (int)ArenaColumn.PreviousSlot) | (1UL << (int)ArenaColumn.HeadSlot) | (1UL << (int)ArenaColumn.TailSlot);

    /// <summary>Returns whether a column is reserved only by rows declaring its trait.</summary>
    /// <param name="column">The column.</param>
    public static bool IsOptional(ArenaColumn column) => column is ArenaColumn.CellCapacity or ArenaColumn.NextSlot or ArenaColumn.PreviousSlot or ArenaColumn.HeadSlot or ArenaColumn.TailSlot or ArenaColumn.Text or ArenaColumn.ClockEpochTick or ArenaColumn.ClockEpochEngineTick or ArenaColumn.ClockY0 or ArenaColumn.ClockV0 or ArenaColumn.ClockSubstepTicks or ArenaColumn.ClockSet or ArenaColumn.Behavior or ArenaColumn.Visibility or ArenaColumn.Observation or ArenaColumn.DrawCursor or ArenaColumn.PhaseSequence;

    /// <summary>Returns whether a declaration lets its cells carry their own audience restriction: the row declares
    /// cellVisibility or a seed cell declares a policy, and the row is not host-owned. The one answer behind
    /// <see cref="StateArena.DeclaresCellVisibility"/> for a loaded row and a validator's for a document row.</summary>
    /// <param name="row">The declaration.</param>
    /// <returns><see langword="true"/> when a cell of the row may carry its own audience restriction.</returns>
    public static bool DeclaresCellVisibility(StateRow row) => (((ColumnsOf(row: row) & (1UL << (int)ArenaColumn.Visibility)) != 0UL) &&
        !row.HostOwned);
    /// <summary>Returns the optional columns declared by a row and its seed cells.</summary>
    /// <param name="row">The declaration.</param>
    public static ulong ColumnsOf(StateRow row) {
        var clock = ((row.Advance is not null) || (row.Cycle is not null) || (row.Dynamics is not null));
        var behavior = clock;
        var visibility = row.CellVisibility;
        var observation = (row.Knowledge is not null);
        var cells = row.Cells;
        // Each cell's declaration contributes to the row's storage once. Interface enumeration here used to
        // allocate once per clock column, then again for behavior, visibility and observation on every value write.
        for (var index = 0; (index < (cells?.Count ?? 0)); index++) {
            var cell = cells![index];

            clock = (clock || (cell.Clock is not null) || (cell.Advance is not null) || (cell.Cycle is not null) || (cell.Dynamics is not null));
            behavior = (behavior || ((cell is not null) && ((cell.Advance is not null) || (cell.Cycle is not null) || (cell.Dynamics is not null) || (cell.Behavior != StateCellBehavior.Inherit))));
            visibility = (visibility || (cell!.Visibility is not null));
            observation = (observation || (cell!.Observation is not null));
        }
        var columns = 0UL;

        foreach (var column in ArenaColumns.All) {
            var held = column switch {
                ArenaColumn.CellCapacity => ((row.Capacity is null) && (row.Shape is RowShape.Keyed or RowShape.Ordered)),
                ArenaColumn.NextSlot or ArenaColumn.PreviousSlot or ArenaColumn.HeadSlot or ArenaColumn.TailSlot => (row.Shape is RowShape.Keyed or RowShape.Ordered),
                ArenaColumn.Text => (row.Kind == CellKind.Text),
                ArenaColumn.ClockEpochTick or ArenaColumn.ClockEpochEngineTick or ArenaColumn.ClockY0 or ArenaColumn.ClockV0 or ArenaColumn.ClockSubstepTicks or ArenaColumn.ClockSet => clock,
                ArenaColumn.Behavior => behavior,
                ArenaColumn.Visibility => visibility,
                ArenaColumn.Observation => observation,
                ArenaColumn.DrawCursor => (row.Draw is not null),
                ArenaColumn.PhaseSequence => (row.Phase is not null),
                _ => false,
            };

            if (held) { columns |= (1UL << ((int)column)); }
        }
        return columns;
    }
    /// <summary>Returns whether a row holds a column; optional columns require their declared trait.</summary>
    /// <param name="row">The catalog ordinal.</param>
    /// <param name="column">The column.</param>
    public bool HasColumn(int row, ArenaColumn column) => (((uint)row) < ((uint)m_rows.Length)) && (!IsOptional(column: column) || ((m_rowColumns[row] & (1UL << (int)column)) != 0UL));

    private long Measure(long cellSlots, long[] declaredPositions, long textSlots, long vectorBytes) => Measure(
        cellSlots: cellSlots,
        columnArrayBytes: m_columnArrayBytes,
        declaredPositions: declaredPositions,
        laneRoster: LaneRosterCount,
        laneSlots: LaneSlotCount,
        maskWords: MaskWordCount,
        poolCount: m_poolCount,
        poolWords: m_poolWordCount,
        rowCount: m_rows.Length,
        textSlots: textSlots,
        vectorBytes: vectorBytes
    );
    private static long Measure(long[] declaredPositions, long columnArrayBytes, long cellSlots, long textSlots, long rowCount, long maskWords, long laneSlots, long laneRoster, long poolCount, long poolWords, long vectorBytes) {
        var bytes = (vectorBytes + columnArrayBytes);

        bytes += (textSlots * TextBytesPerTextSlot);
        bytes += (declaredPositions[(int)ArenaColumn.NextSlot] * sizeof(int));

        foreach (var column in ArenaColumns.All) {
            var size = (IsOptional(column: column) ? declaredPositions[(int)column] : (ArenaColumns.Space(column: column) switch {
                ArenaIndexSpace.Cell => cellSlots,
                ArenaIndexSpace.Row => rowCount,
                ArenaIndexSpace.MaskWord => maskWords,
                ArenaIndexSpace.LaneSlot => laneSlots,
                _ => laneRoster,
            }));

            bytes += (ArenaColumns.StorageBytes(
                column: column,
                size: size
            ) + (size * ChangeBytesPerPosition));
        }

        bytes += (cellSlots * IndexBytesPerCellSlot);
        bytes += ((maskWords + laneSlots) * sizeof(int));
        bytes += (rowCount * BytesPerRow);
        if (poolCount > 0L) {
            // One row-to-pool array, one jagged occupancy array, and one ulong backing array per pool. Array headers
            // and the outer array's references are charged explicitly because these indexes scale independently of
            // cells. Catalogs without pools share empty arrays and pay none of this storage.
            bytes += (2L * ArrayOverheadBytes);
            bytes += (rowCount * sizeof(int));
            bytes += (poolCount * (sizeof(long) + ArrayOverheadBytes));
            bytes += (poolWords * sizeof(ulong));
        }

        return bytes;
    }
    private static void RequireFits(long[] declaredPositions, long columnArrayBytes, string what, long cellSlots, long textSlots, long rowCount, long maskWords, long laneSlots, long laneRoster, long poolCount, long poolWords, long vectorBytes) {
        var bytes = Measure(
            declaredPositions: declaredPositions,
            columnArrayBytes: columnArrayBytes,
            cellSlots: cellSlots,
            laneRoster: laneRoster,
            laneSlots: laneSlots,
            maskWords: maskWords,
            poolCount: poolCount,
            poolWords: poolWords,
            rowCount: rowCount,
            textSlots: textSlots,
            vectorBytes: vectorBytes
        );

        RequireFits(bytes: bytes, what: what);
    }
    private static void RequireFits(long bytes, string what) {
        if (bytes > ArenaCapacity.MaxBytes) {
            throw new InvalidOperationException(message: $"{what} brings the arena to {bytes} bytes, past the {ArenaCapacity.MaxBytes}-byte ceiling; lower a row's capacity, lay a board over a smaller topology, or drop a row.");
        }
    }
    private static int SlotCapacity(StateRow row, CompiledTopology? topology) => (row.Shape switch {
        RowShape.Slot => 1,
        RowShape.Ring => ((StateDomain.Ring)row.EffectiveDomain).Capacity,
        RowShape.Lattice => (topology
            ?? throw new InvalidOperationException(message: $"State row '{row.Name.Value}' lies over topology '{((StateDomain.CellsOf)row.EffectiveDomain).Topology}', which the section does not declare.")
        ).CellCount,
        _ => row.InitialCellCapacity,
    });

    /// <summary>Builds the column plan for one compiled catalog and the section it was compiled from.</summary>
    /// <param name="catalog">The compiled catalog whose descriptors the layout covers.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="options">The lane widths to build, or <see langword="null"/> for the defaults.</param>
    /// <returns>The layout.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A lattice row names a topology the section does not declare, a
    /// vector row names a space it does not declare, a draw site declares more masks than
    /// <see cref="ArenaCapacity.MaxDrawnMasks"/>, or the section lays out past
    /// <see cref="ArenaCapacity.MaxBytes"/>.</exception>
    public static ArenaLayout Build(StateCatalog catalog, IStateSection? section, ArenaOptions? options = null) {
        ArgumentNullException.ThrowIfNull(argument: catalog);

        var built = (options ?? ArenaOptions.Default);
        var rows = StateCatalog.ExpandRows(section: section);
        var layouts = new ArenaRowLayout[catalog.Count];
        var spaces = new StateSpace?[catalog.Count];
        var rowColumns = new ulong[catalog.Count];
        var declaredPositions = new long[ArenaColumns.All.Length];
        var columnArrayBytes = 0L;
        var columns = new List<ArenaColumnRange>();
        var columnRows = new List<int>();
        var cellSlots = 0;
        var vectorBytes = 0;
        var laneSlots = 0;
        var maskWords = 0;
        // The same extents in a width a hostile capacity cannot wrap, checked as each row is placed so nothing is
        // allocated for a section that does not fit.
        var cellTotal = 0L;
        var textTotal = 0L;
        var vectorTotal = 0L;
        var laneTotal = 0L;
        var maskTotal = 0L;
        var poolCount = catalog.Pools.Count;
        var poolWords = catalog.Pools.Sum(selector: static pool => ((long)pool.Capacity).CeilingDivide(divisor: 64L));
        var ordinalsByName = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

        for (var ordinal = 0; (ordinal < catalog.Count); ordinal++) {
            var descriptor = catalog.Descriptors[ordinal];

            if (descriptor.Lane == StateLane.Document) {
                ordinalsByName[descriptor.Name] = ordinal;
            }
        }

        var laneRosterBase = new int[Enum.GetValues<StateLane>().Length];
        var laneRosterCount = 0;
        var rosterTotal = 0L;

        // A lane may be zero wide, which admits no ordinal; it may not be negative. The roster is measured before
        // any row is placed, so widths alone can refuse a section that declares no row at all.
        foreach (var lane in Enum.GetValues<StateLane>()) {
            var width = built.Capacity(lane: lane);

            if (width < 0) {
                throw new InvalidOperationException(message: $"The {lane} lane is {width} ordinals wide; a lane's width is zero or more.");
            }

            rosterTotal += width;

            RequireFits(
                declaredPositions: declaredPositions,
            columnArrayBytes: columnArrayBytes,
                cellSlots: 0L,
                laneRoster: rosterTotal,
                laneSlots: 0L,
                maskWords: 0L,
                poolCount: poolCount,
                poolWords: poolWords,
                rowCount: catalog.Count,
                textSlots: 0L,
                vectorBytes: 0L,
                what: $"The {lane} lane's roster"
            );

            laneRosterBase[((int)lane)] = laneRosterCount;
            laneRosterCount = ((int)rosterTotal);
        }

        // Columns are visited lane-major, then shape, then kind, so every row sharing the triple occupies one
        // contiguous run of cell slots and a fold in layout order reads each column once.
        foreach (var lane in Enum.GetValues<StateLane>()) {
            foreach (var shape in Enum.GetValues<RowShape>()) {
                foreach (var kind in Enum.GetValues<CellKind>()) {
                    var firstRow = columnRows.Count;
                    var column = columns.Count;

                    for (var ordinal = 0; (ordinal < catalog.Count); ordinal++) {
                        var descriptor = catalog.Descriptors[ordinal];

                        if (
                            (descriptor.Lane != lane) ||
                            (descriptor.Shape != shape) ||
                            (descriptor.Kind != kind)
                        ) {
                            continue;
                        }

                        columnRows.Add(item: ordinal);

                        if (descriptor.Lane == StateLane.Document) {
                            var row = rows[descriptor.LaneOrdinal]!;
                            var topology = ((shape == RowShape.Lattice)
                                ? TopologyCompilation.Find(
                                    name: ((StateDomain.CellsOf)row.EffectiveDomain).Topology,
                                    section: section
                                )
                                : null);
                            var capacity = (descriptor.HostOwned
                                ? 0
                                : SlotCapacity(
                                    row: row,
                                    topology: topology
                                )
                            );
                            var space = SpaceOf(
                                row: row,
                                section: section
                            );
                            var dimensions = (space?.Identity.Dimensions ?? 0);

                            spaces[ordinal] = space;
                            var maskCount = 0;
                            var maskStart = -1;

                            if (row.Draw is { } draw) {
                                // An inline source says how many masks its draws persist; a named source lives in
                                // the generators section the arena does not read, so the site reserves the ceiling.
                                maskCount = ((draw.Generator is { } generator)
                                    ? StateGenerator.MaskCount(generator: generator)
                                    : ArenaCapacity.MaxDrawnMasks
                                );

                                if (maskCount > ArenaCapacity.MaxDrawnMasks) {
                                    throw new InvalidOperationException(message: $"State row '{row.Name.Value}' declares a source persisting {maskCount} drawn masks, past the {ArenaCapacity.MaxDrawnMasks}-mask limit.");
                                }
                                if ((row.DrawnMasks?.Count ?? 0) > maskCount) {
                                    throw new InvalidOperationException(message: $"State row '{row.Name.Value}' carries {row.DrawnMasks!.Count} drawn masks, more than the {maskCount} its declared source persists.");
                                }

                                maskStart = maskWords;
                                maskTotal += (maskCount * 4L);
                            }

                            rowColumns[ordinal] = ColumnsOf(row: row);
                            if (catalog.IsPoolRow(rowOrdinal: ordinal)) { rowColumns[ordinal] &= ~LinkColumns; }
                            foreach (var optional in ArenaColumns.All) {
                                if (IsOptional(column: optional) && ((rowColumns[ordinal] & (1UL << (int)optional)) != 0UL)) {
                                    columnArrayBytes += (3L * ArrayOverheadBytes);
                                    declaredPositions[(int)optional] += ((ArenaColumns.Space(column: optional) == ArenaIndexSpace.Cell) ? capacity : 1);
                                }
                            }
                            cellTotal += capacity;
                            textTotal += ((row.Kind == CellKind.Text)
                                ? capacity
                                : 0L
                            );
                            vectorTotal += (((long)dimensions) * capacity);

                            RequireFits(
                                declaredPositions: declaredPositions,
            columnArrayBytes: columnArrayBytes,
                                cellSlots: cellTotal,
                                laneRoster: laneRosterCount,
                                laneSlots: laneTotal,
                                maskWords: maskTotal,
                                poolCount: poolCount,
                                poolWords: poolWords,
                                rowCount: catalog.Count,
                                textSlots: textTotal,
                                what: $"State row '{row.Name.Value}'",
                                vectorBytes: vectorTotal
                            );

                            maskWords = ((int)maskTotal);

                            layouts[ordinal] = new ArenaRowLayout(
                                CellCapacity: capacity,
                                CellStart: (descriptor.HostOwned
                                    ? -1
                                    : cellSlots
                                ),
                                Column: column,
                                Dimensions: dimensions,
                                DomainOrdinal: (((row.EffectiveDomain is StateDomain.KeysOf keysOf) && ordinalsByName.TryGetValue(
                                    key: keysOf.Row.Value,
                                    value: out var domain
                                ))
                                    ? domain
                                    : -1
                                ),
                                Empty: (row.EffectiveDomain switch {
                                    StateDomain.CellsOf board => board.Empty,
                                    StateDomain.Ring ring => ring.Empty,
                                    _ => 0L,
                                }),
                                HasTraits: HasTraits(row: row),
                                VariesWithTime: VariesWithTime(row: row),
                                OptionalColumns: rowColumns[ordinal],
                                HostOwned: descriptor.HostOwned,
                                InverseCodesOrdinal: (((row.Inverse is { } codes) && ordinalsByName.TryGetValue(
                                    key: codes.Codes.Value,
                                    value: out var codesOrdinal
                                ))
                                    ? codesOrdinal
                                    : -1
                                ),
                                InverseTokensOrdinal: (((row.Inverse is { } tokens) && ordinalsByName.TryGetValue(
                                    key: tokens.Tokens.Value,
                                    value: out var tokensOrdinal
                                ))
                                    ? tokensOrdinal
                                    : -1
                                ),
                                Kind: kind,
                                Lane: lane,
                                LaneCapacity: 0,
                                LaneSlotStart: -1,
                                MaskCount: maskCount,
                                MaskWordStart: maskStart,
                                Ordinal: ordinal,
                                Shape: shape,
                                Topology: topology,
                                ValueTopology: row.ValuesFrom is { } valuesFrom ? TopologyCompilation.Find(section: section, name: valuesFrom) : null,
                                VectorByteStart: ((dimensions > 0)
                                    ? vectorBytes
                                    : 0
                                )
                            );

                            cellSlots += capacity;
                            vectorBytes += (dimensions * capacity);
                        } else {
                            var width = built.Capacity(lane: lane);

                            laneTotal += width;

                            RequireFits(
                                declaredPositions: declaredPositions,
            columnArrayBytes: columnArrayBytes,
                                cellSlots: cellTotal,
                                laneRoster: laneRosterCount,
                                laneSlots: laneTotal,
                                maskWords: maskTotal,
                                poolCount: poolCount,
                                poolWords: poolWords,
                                rowCount: catalog.Count,
                                textSlots: textTotal,
                                what: $"State row '{descriptor.Name}'",
                                vectorBytes: vectorTotal
                            );

                            layouts[ordinal] = new ArenaRowLayout(
                                CellCapacity: 0,
                                CellStart: -1,
                                Column: column,
                                Dimensions: 0,
                                DomainOrdinal: -1,
                                Empty: 0L,
                                HasTraits: false,
                                HostOwned: false,
                                InverseCodesOrdinal: -1,
                                InverseTokensOrdinal: -1,
                                Kind: kind,
                                Lane: lane,
                                LaneCapacity: width,
                                LaneSlotStart: laneSlots,
                                MaskCount: 0,
                                MaskWordStart: -1,
                                Ordinal: ordinal,
                                Shape: shape,
                                Topology: null,
                                VectorByteStart: 0
                            );

                            laneSlots += width;
                        }
                    }

                    if (columnRows.Count > firstRow) {
                        columns.Add(item: new ArenaColumnRange(
                            FirstRow: firstRow,
                            Kind: kind,
                            Lane: lane,
                            RowCount: (columnRows.Count - firstRow),
                            Shape: shape
                        ));
                    }
                }
            }
        }

        var rowOfLaneSlot = new int[laneSlots];
        var rowOfMaskWord = new int[maskWords];
        var dependents = new Dictionary<int, int[]>();
        var codeDependents = new Dictionary<int, int[]>();
        var byTokens = new Dictionary<int, List<int>>();
        var byCodes = new Dictionary<int, List<int>>();

        for (var ordinal = 0; (ordinal < layouts.Length); ordinal++) {
            var layout = layouts[ordinal];

            if (layout.LaneSlotStart >= 0) {
                rowOfLaneSlot.AsSpan(
                    length: layout.LaneCapacity,
                    start: layout.LaneSlotStart
                ).Fill(value: ordinal);
            }

            if (layout.MaskCount > 0) {
                rowOfMaskWord.AsSpan(
                    length: (layout.MaskCount * 4),
                    start: layout.MaskWordStart
                ).Fill(value: ordinal);
            }

            if (layout.IsDerivedBoard) {
                if (!byTokens.TryGetValue(
                    key: layout.InverseTokensOrdinal,
                    value: out var fed
                )) {
                    fed = [];
                    byTokens[layout.InverseTokensOrdinal] = fed;
                }

                fed.Add(item: ordinal);

                if (!byCodes.TryGetValue(
                    key: layout.InverseCodesOrdinal,
                    value: out var coded
                )) {
                    coded = [];
                    byCodes[layout.InverseCodesOrdinal] = coded;
                }

                coded.Add(item: ordinal);
            }
        }

        foreach (var (tokens, boards) in byTokens) {
            dependents[tokens] = [.. boards];
        }
        foreach (var (codes, boards) in byCodes) {
            codeDependents[codes] = [.. boards];
        }

        var cellRanges = BuildCellRanges(rows: layouts, count: out var cellRangeCount);

        return new ArenaLayout(
            cellRangeCount: cellRangeCount,
            cellRanges: cellRanges,
            cellSlotCount: cellSlots,
            codeDependents: codeDependents,
            columnRows: [.. columnRows],
            columns: [.. columns],
            dependents: dependents,
            laneRosterBase: laneRosterBase,
            laneRosterCount: laneRosterCount,
            laneSlotCount: laneSlots,
            maskWordCount: maskWords,
            options: built,
            poolCount: poolCount,
            poolWordCount: checked((int)poolWords),
            rowOfLaneSlot: rowOfLaneSlot,
            rowOfMaskWord: rowOfMaskWord,
            rows: layouts,
            rowColumns: rowColumns,
            spaces: spaces,
            vectorByteCount: vectorBytes
        );
    }
    /// <summary>Builds the column plan, answering a section the arena cannot lay out with the reason instead of
    /// an exception.</summary>
    /// <param name="catalog">The compiled catalog whose descriptors the layout covers.</param>
    /// <param name="section">The authored section the catalog was compiled from.</param>
    /// <param name="options">The lane widths to build, or <see langword="null"/> for the defaults.</param>
    /// <param name="layout">The layout, on success.</param>
    /// <param name="reason">Why the section does not lay out, or empty.</param>
    /// <returns><see langword="true"/> when the section lays out.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is <see langword="null"/>.</exception>
    public static bool TryBuild(StateCatalog catalog, IStateSection? section, ArenaOptions? options, [NotNullWhen(true)] out ArenaLayout? layout, out string reason) {
        try {
            layout = Build(
                catalog: catalog,
                options: options,
                section: section
            );
            reason = string.Empty;

            return true;
        } catch (InvalidOperationException exception) {
            layout = null;
            reason = exception.Message;

            return false;
        }
    }
    /// <summary>Returns the derived boards a codes row feeds, or <see langword="null"/> when it feeds none.</summary>
    /// <param name="codesOrdinal">The codes row's ordinal.</param>
    /// <returns>The dependent board ordinals.</returns>
    public int[]? DependentBoardsOfCodes(int codesOrdinal) => (m_codeDependents.TryGetValue(
        key: codesOrdinal,
        value: out var boards
    )
        ? boards
        : null
    );
    /// <summary>Returns the derived boards a tokens row feeds, or <see langword="null"/> when it feeds none.</summary>
    /// <param name="tokensOrdinal">The tokens row's ordinal.</param>
    /// <returns>The dependent board ordinals.</returns>
    public int[]? DependentBoardsOfTokens(int tokensOrdinal) => (m_dependents.TryGetValue(
        key: tokensOrdinal,
        value: out var boards
    )
        ? boards
        : null
    );
    /// <summary>Returns the first roster entry of one slot lane.</summary>
    /// <param name="lane">The lane to place.</param>
    /// <returns>The lane's first roster entry.</returns>
    public int LaneRosterBase(StateLane lane) => m_laneRosterBase[((int)lane)];
    /// <summary>Returns the row that owns one position of a column, or <c>-1</c> when the position belongs to a
    /// whole lane rather than to one row.</summary>
    /// <param name="column">The column the position is in.</param>
    /// <param name="index">The position within that column's index space.</param>
    /// <returns>The owning row's catalog ordinal, or <c>-1</c>.</returns>
    public int RowOf(ArenaColumn column, int index) => (ArenaColumns.Space(column: column) switch {
        ArenaIndexSpace.Cell => RowOfCellSlot(index: index),
        ArenaIndexSpace.Row => index,
        ArenaIndexSpace.MaskWord => m_rowOfMaskWord[index],
        ArenaIndexSpace.LaneSlot => m_rowOfLaneSlot[index],
        _ => -1,
    });
    private int RowOfCellSlot(int index) {
        var lo = 0;
        var hi = (m_cellRangeCount - 1);

        while (lo <= hi) {
            var mid = ((int)((((uint)lo) + ((uint)hi)) >> 1));
            ref readonly var range = ref m_cellRanges[mid];

            if (index < range.Start) {
                hi = (mid - 1);
            } else if (index >= range.End) {
                lo = (mid + 1);
            } else {
                return range.Row;
            }
        }
        return -1;
    }
    /// <summary>Returns how many positions one column addresses.</summary>
    /// <param name="column">The column to size.</param>
    /// <returns>The column's position count.</returns>
    public int Size(ArenaColumn column) => (ArenaColumns.Space(column: column) switch {
        ArenaIndexSpace.Cell => CellSlotCount,
        ArenaIndexSpace.Row => RowCount,
        ArenaIndexSpace.MaskWord => MaskWordCount,
        ArenaIndexSpace.LaneSlot => LaneSlotCount,
        _ => LaneRosterCount,
    });
}
