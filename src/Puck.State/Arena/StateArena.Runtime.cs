using Puck.Maths;
namespace Puck.State;

public sealed partial class StateArena {
    /// <summary>Returns a draw site's cursor: how many samples it has ever consumed.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The draw cursor.</returns>
    public long DrawCursor(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return ((m_drawCursors is null)
            ? 0L
            : m_drawCursors[rowOrdinal]
        );
    }
    /// <summary>Returns a ring row's history cursor: how many values have ever been pushed into it.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The history cursor.</returns>
    public long HistoryCursor(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return m_historyCursors[rowOrdinal];
    }
    /// <summary>Returns a phase row's persisted progression sequence.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The phase sequence.</returns>
    public long PhaseSequence(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return ((m_phaseSequences is null)
            ? 0L
            : m_phaseSequences[rowOrdinal]
        );
    }
    /// <summary>Reads one drawn mask of a draw site.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="index">The mask's context ordinal.</param>
    /// <returns>The mask, or the empty set when the site carries none there or the ordinal names no row.</returns>
    public ClosedBitset256 DrawnMask(int rowOrdinal, int index) {
        Admit(rowOrdinal: rowOrdinal);
        if (((uint)rowOrdinal) >= ((uint)m_layout.RowCount)) {
            return default;
        }

        ref readonly var layout = ref m_layout[rowOrdinal];

        return (((layout.MaskWordStart < 0) || (((uint)index) >= ((uint)layout.MaskCount)))
            ? default
            : DrawnMaskAt(
                index: index,
                layout: in layout
            )
        );
    }
    /// <summary>Reads one cell's <see cref="StateCellBehavior"/> override.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <returns>The override, or <see cref="StateCellBehavior.Inherit"/> when the cell declares none.</returns>
    public StateCellBehavior Behavior(int rowOrdinal, CellKey key) => ((TryCellSlot(
        key: key,
        rowOrdinal: rowOrdinal,
        slot: out var slot
    ) && (m_behaviors is not null))
        ? ((StateCellBehavior)m_behaviors[slot])
        : StateCellBehavior.Inherit
    );
    /// <summary>Reads one cell's persisted last-seen stamp.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <returns>The stamp, or <see langword="null"/> when the cell carries none.</returns>
    public StateObservation? Observation(int rowOrdinal, CellKey key) => ((TryCellSlot(
        key: key,
        rowOrdinal: rowOrdinal,
        slot: out var slot
    ) && (m_observations is not null))
        ? m_observations[slot]
        : null
    );
    /// <summary>Reads one cell's own audience restriction.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <returns>The restriction, or <see langword="null"/> when the cell declares none.</returns>
    public StateVisibility? Visibility(int rowOrdinal, CellKey key) => ((TryCellSlot(
        key: key,
        rowOrdinal: rowOrdinal,
        slot: out var slot
    ) && (m_visibilities is not null))
        ? m_visibilities[slot]
        : null
    );
    /// <summary>Returns whether a row has materialized cell audience restrictions. When false every cell's own
    /// visibility is null, so a reader need not enumerate the row to discover policy dependencies. This is a fact
    /// about current members, an enumeration shortcut only: a disclosure decision reads
    /// <see cref="DeclaresCellVisibility"/>.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    public bool HasCellVisibility(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);

        return (m_visibilities?.HasRow(row: rowOrdinal) == true);
    }
    /// <summary>Returns whether a row's declaration lets its cells carry their own audience restriction: the row
    /// declares cellVisibility, or a seed cell declares a visibility policy, so its storage holds the visibility column. A row that does
    /// not, and a host-owned row, which has no cell slots, can never hold a restricted cell. The answer depends on the
    /// declaration alone, never on which members are present or restricted now.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> when a cell of the row may carry its own audience restriction.</returns>
    public bool DeclaresCellVisibility(int rowOrdinal) => (m_layout.HasColumn(row: rowOrdinal, column: ArenaColumn.Visibility) &&
        !m_layout[rowOrdinal].HostOwned);
    /// <summary>Attempts to read one cell's clock without materializing a record.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="epochTick">The simulation-tick epoch.</param>
    /// <param name="epochEngineTick">The engine-tick epoch.</param>
    /// <param name="y0">The follower's sampled position, as raw <c>FixedQ4816</c> bits.</param>
    /// <param name="v0">The follower's sampled velocity per second, as raw <c>FixedQ4816</c> bits.</param>
    /// <param name="substepTicks">The rotation's carried substep remainder, in ticks.</param>
    /// <param name="set">Whether a clock has ever been settled here; the columns read zero either way, so a cell
    /// under no trait and a cell whose clock settled at the origin are told apart by this alone.</param>
    /// <returns><see langword="true"/> when the cell address resolves.</returns>
    public bool TryReadClock(int rowOrdinal, CellKey key, out long epochTick, out long epochEngineTick, out long y0, out long v0, out long substepTicks, out bool set) {
        Admit(rowOrdinal: rowOrdinal);
        if (TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            set = HasClock(slot: slot);
            epochEngineTick = ((m_clockEpochEngineTicks is null) ? 0L : m_clockEpochEngineTicks[slot]);
            epochTick = ((m_clockEpochTicks is null) ? 0L : m_clockEpochTicks[slot]);
            substepTicks = ((m_clockSubstepTicks is null) ? 0L : m_clockSubstepTicks[slot]);
            v0 = ((m_clockV0 is null) ? 0L : m_clockV0[slot]);
            y0 = ((m_clockY0 is null) ? 0L : m_clockY0[slot]);

            return true;
        }

        epochEngineTick = 0L;
        epochTick = 0L;
        set = false;
        substepTicks = 0L;
        v0 = 0L;
        y0 = 0L;

        return false;
    }
    /// <summary>Returns the settled clock at this address, or null for a missing cell or unset clock.</summary>
    public StateCellClock? ReadClock(int rowOrdinal, CellKey key) =>
        TryCellSlot(rowOrdinal, key, out var slot) ? ClockAt(slot) : null;

    private StateCellClock? ClockAt(int slot, StateCellClock? previous = null) {
        if (!HasClock(slot)) { return null; }
        var tick = ReadNumberRaw(ArenaColumn.ClockEpochTick, slot);
        var engine = ReadNumberRaw(ArenaColumn.ClockEpochEngineTick, slot);
        var y0 = ReadNumberRaw(ArenaColumn.ClockY0, slot);
        var v0 = ReadNumberRaw(ArenaColumn.ClockV0, slot);
        var substep = ReadNumberRaw(ArenaColumn.ClockSubstepTicks, slot);
        return previous is not null && previous.EpochTick == tick && previous.EpochEngineTick == engine &&
            previous.Y0 == y0 && previous.V0 == v0 && previous.SubstepTicks == substep
            ? previous : new StateCellClock(tick, engine, y0, v0, substep);
    }
    /// <summary>Attempts to write one cell's clock.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="epochTick">The simulation-tick epoch; never negative.</param>
    /// <param name="epochEngineTick">The engine-tick epoch; never negative.</param>
    /// <param name="y0">The follower's sampled position, as raw <c>FixedQ4816</c> bits.</param>
    /// <param name="v0">The follower's sampled velocity per second, as raw <c>FixedQ4816</c> bits.</param>
    /// <param name="substepTicks">The rotation's carried substep remainder, in ticks; never negative.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the clock was stored.</returns>
    public bool TryWriteClock(int rowOrdinal, CellKey key, long epochTick, long epochEngineTick, long y0, long v0, long substepTicks, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (!WritesRuntimeColumn(column: ArenaColumn.ClockSet, rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' declares no writable clock";
            return false;
        }
        if (!TryPresentSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' holds no cell to clock";

            return false;
        }
        if (
            (epochTick < 0L) ||
            (epochEngineTick < 0L) ||
            (substepTicks < 0L)
        ) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' cell clock carries a negative epoch or substep";

            return false;
        }

        WriteClockAt(
            epochEngineTick: epochEngineTick,
            epochTick: epochTick,
            slot: slot,
            substepTicks: substepTicks,
            v0: v0,
            y0: y0
        );

        reason = string.Empty;

        return true;
    }
    /// <summary>Writes one cell's <see cref="StateCellBehavior"/> override.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="behavior">The override to store.</param>
    /// <returns><see langword="true"/> when the cell address resolves.</returns>
    public bool TryWriteBehavior(int rowOrdinal, CellKey key, StateCellBehavior behavior) {
        Admit(rowOrdinal: rowOrdinal);

        return TryWriteCellNumber(
            column: ArenaColumn.Behavior,
            key: key,
            rowOrdinal: rowOrdinal,
            value: ((long)behavior)
        );
    }
    /// <summary>Writes one draw site's cursor.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="cursor">The cursor to store; never negative.</param>
    /// <returns><see langword="true"/> when the row is a draw site and the cursor is not negative.</returns>
    public bool TryWriteDrawCursor(int rowOrdinal, long cursor) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            (cursor < 0L) ||
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.MaskWordStart < 0)
        ) {
            return false;
        }

        WriteNumber(
            column: ArenaColumn.DrawCursor,
            index: rowOrdinal,
            value: cursor
        );

        return true;
    }
    /// <summary>Writes one drawn mask of a draw site.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="index">The mask's context ordinal.</param>
    /// <param name="mask">The mask to store.</param>
    /// <returns><see langword="true"/> when the row is a draw site with room for that context.</returns>
    public bool TryWriteDrawnMask(int rowOrdinal, int index, ClosedBitset256 mask) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.MaskWordStart < 0) ||
            (((uint)index) >= ((uint)layout.MaskCount))
        ) {
            return false;
        }

        WriteDrawnMaskAt(
            index: index,
            layout: in layout,
            mask: in mask
        );

        return true;
    }
    // The four words of one drawn mask, the one layout every mask read and write shares. The caller has admitted
    // the row as a draw site and the index as one of its contexts.
    private ClosedBitset256 DrawnMaskAt(in ArenaRowLayout layout, int index) {
        if (m_maskWords is not { } words) {
            return default;
        }

        var word = (layout.MaskWordStart + (index * 4));

        return new ClosedBitset256(
            Word0: ((ulong)words[word]),
            Word1: ((ulong)words[(word + 1)]),
            Word2: ((ulong)words[(word + 2)]),
            Word3: ((ulong)words[(word + 3)])
        );
    }
    private void WriteDrawnMaskAt(in ArenaRowLayout layout, int index, in ClosedBitset256 mask) {
        var word = (layout.MaskWordStart + (index * 4));

        WriteNumber(
            column: ArenaColumn.DrawnMaskWord,
            index: word,
            value: ((long)mask.Word0)
        );
        WriteNumber(
            column: ArenaColumn.DrawnMaskWord,
            index: (word + 1),
            value: ((long)mask.Word1)
        );
        WriteNumber(
            column: ArenaColumn.DrawnMaskWord,
            index: (word + 2),
            value: ((long)mask.Word2)
        );
        WriteNumber(
            column: ArenaColumn.DrawnMaskWord,
            index: (word + 3),
            value: ((long)mask.Word3)
        );
    }
    /// <summary>Writes a ring row's history cursor.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="cursor">The cursor to store; never negative.</param>
    /// <returns><see langword="true"/> when the row is a ring and the cursor is not negative.</returns>
    /// <remarks>The cursor counts every value ever pushed, so the slot a push lands on is the cursor modulo the
    /// ring's capacity and the cursor itself never wraps.</remarks>
    public bool TryWriteHistoryCursor(int rowOrdinal, long cursor) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            (cursor < 0L) ||
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.Shape != RowShape.Ring)
        ) {
            return false;
        }

        WriteNumber(
            column: ArenaColumn.HistoryCursor,
            index: rowOrdinal,
            value: cursor
        );

        return true;
    }
    /// <summary>Writes one cell's persisted last-seen stamp.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="observation">The stamp to store.</param>
    /// <returns><see langword="true"/> when the cell address resolves.</returns>
    public bool TryWriteObservation(int rowOrdinal, CellKey key, StateObservation? observation) {
        Admit(rowOrdinal: rowOrdinal);

        return TryWriteCellReference(
            column: ArenaColumn.Observation,
            key: key,
            rowOrdinal: rowOrdinal,
            value: observation
        );
    }
    /// <summary>Writes one cell's persisted last-seen stamp, addressed by position.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="position">The position within the row — a lattice cell ordinal, a pile position, a ring slot,
    /// or a declaration position on a keyed row.</param>
    /// <param name="observation">The stamp to store.</param>
    /// <returns><see langword="true"/> when the position holds a cell.</returns>
    /// <remarks>A lattice row's cells are addressed by topology cell ordinal without interning a key per cell,
    /// which is what a whole-board sweep needs.</remarks>
    public bool TryWriteObservationAt(int rowOrdinal, int position, StateObservation? observation) {
        Admit(rowOrdinal: rowOrdinal);
        if (!WritesRuntimeColumn(column: ArenaColumn.Observation, rowOrdinal: rowOrdinal)) {
            return false;
        }
        if (!TryPresentSlotAt(
            position: position,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            return false;
        }

        WriteReference(
            column: ArenaColumn.Observation,
            index: slot,
            value: observation
        );

        return true;
    }
    /// <summary>Reads one cell's persisted last-seen stamp, addressed by position.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="position">The position within the row.</param>
    /// <returns>The stamp, or <see langword="null"/> when the position holds no cell or carries none.</returns>
    public StateObservation? ObservationAt(int rowOrdinal, int position) {
        Admit(rowOrdinal: rowOrdinal);

        return ((TryPresentSlotAt(
            position: position,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        ) && (m_observations is not null))
            ? m_observations[slot]
            : null
        );
    }
    /// <summary>Writes a phase row's persisted progression sequence.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="sequence">The sequence to store; never negative.</param>
    /// <returns><see langword="true"/> when the row declares a <see cref="StatePhase"/> and the sequence is not
    /// negative.</returns>
    /// <remarks>A sequence belongs to the row that declares the phase, which is also the only row an export
    /// carries one back out of.</remarks>
    public bool TryWritePhaseSequence(int rowOrdinal, long sequence) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            (sequence < 0L) ||
            !TryRowLayout(
            layout: out _,
            rowOrdinal: rowOrdinal
        ) ||
            (DocumentRow(rowOrdinal: rowOrdinal).Phase is null)
        ) {
            return false;
        }

        WriteNumber(
            column: ArenaColumn.PhaseSequence,
            index: rowOrdinal,
            value: sequence
        );

        return true;
    }
    /// <summary>Writes one cell's own audience restriction.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="visibility">The restriction to store.</param>
    /// <returns><see langword="true"/> when the cell address resolves, the restriction fits the visibility limits,
    /// and its retained payload fits the arena byte ceiling.</returns>
    /// <remarks>The arena copies an arbitrary reader list into its immutable, tightly sized representation. Passing
    /// back a visibility read from the arena reuses that representation.</remarks>
    public bool TryWriteVisibility(int rowOrdinal, CellKey key, StateVisibility? visibility) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryRuntimeSlot(column: ArenaColumn.Visibility, key: key, rowOrdinal: rowOrdinal, slot: out var slot) ||
            !StateVisibilityStorage.TryNormalize(
            bytes: out var bytes,
            normalized: out var normalized,
            reason: out _,
            value: visibility
        ) ||
            !FitsCeilings(bytes: (((Bytes - StateVisibilityStorage.RetainedBytes(value: m_visibilities?[slot])) + bytes)), keys: m_keys.Count)
        ) {
            return false;
        }

        WriteReference(
            column: ArenaColumn.Visibility,
            index: slot,
            value: normalized
        );

        return true;
    }

    // A cell's runtime state rides its value: export, import, and relayout carry a cell only while it holds one, so
    // a cell that is addressable but holds nothing takes no runtime state that those would then drop.
    private bool TryPresentSlot(int rowOrdinal, CellKey key, out int slot) => (TryCellSlot(
        key: key,
        rowOrdinal: rowOrdinal,
        slot: out slot
    ) && BitWords.Contains(
        index: slot,
        words: m_presence
    ));
    private bool TryPresentSlotAt(int rowOrdinal, int position, out int slot) {
        slot = -1;

        if (
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (((uint)position) >= ((uint)HashCellExtent(layout: layout)))
        ) {
            return false;
        }

        slot = CellSlotAt(layout: layout, position: position);

        return BitWords.Contains(
            index: slot,
            words: m_presence
        );
    }
    // Whether a runtime-state column of this row takes a write here: the row stores the column, and a pool's row is
    // written only inside a pool mutation.
    private bool WritesRuntimeColumn(ArenaColumn column, int rowOrdinal) => (
        m_layout.HasColumn(
        column: column,
        row: rowOrdinal
    ) &&
        ((m_poolMutationDepth != 0) || !m_catalog.IsPoolRow(rowOrdinal: rowOrdinal))
    );
    // The slot a key-addressed runtime-state write lands in: the column takes a write and the cell holds a value.
    private bool TryRuntimeSlot(ArenaColumn column, int rowOrdinal, CellKey key, out int slot) {
        slot = -1;

        return (
            WritesRuntimeColumn(
            column: column,
            rowOrdinal: rowOrdinal
        ) &&
            TryPresentSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out slot
        )
        );
    }
    private bool TryWriteCellNumber(int rowOrdinal, CellKey key, ArenaColumn column, long value) {
        if (!TryRuntimeSlot(column: column, key: key, rowOrdinal: rowOrdinal, slot: out var slot)) {
            return false;
        }

        WriteNumber(
            column: column,
            index: slot,
            value: value
        );

        return true;
    }
    private bool TryWriteCellReference(int rowOrdinal, CellKey key, ArenaColumn column, object? value) {
        if (!TryRuntimeSlot(column: column, key: key, rowOrdinal: rowOrdinal, slot: out var slot)) {
            return false;
        }

        WriteReference(
            column: column,
            index: slot,
            value: value
        );

        return true;
    }
}
