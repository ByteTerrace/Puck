using Puck.Maths;

namespace Puck.State;

/// <summary>The clocks and the declared dynamics rows one live arena read or write evaluates against.</summary>
/// <remarks>The two clocks are independent and neither is derived from the other: <see cref="StateAdvance"/> reads
/// <see cref="EngineTick"/> alone, <see cref="StateCycle"/> and <see cref="StateDynamics"/> read
/// <see cref="Tick"/>. A trait-free read needs neither <see cref="TicksPerSecond"/> nor
/// <see cref="Dynamics"/>.</remarks>
/// <param name="Tick">The simulation tick the read answers as of.</param>
/// <param name="EngineTick">The engine tick the read answers as of, at
/// <see cref="FixedTickConversion.TicksPerSecond"/> per second.</param>
/// <param name="TicksPerSecond">The simulation rate a dynamics follower is stepped at when a write re-seeds it; at
/// zero or below a write stores the new target and leaves the follower's clock where it is. No read consults it: a
/// dynamics cell always reads its stored target here, and <see cref="StateArena.TryReadEased"/> is the eased
/// read.</param>
/// <param name="Dynamics">The declared dynamics rows a <see cref="StateDynamics"/> trait's reference resolves
/// against.</param>
public readonly record struct ArenaTime(ulong Tick, ulong EngineTick, int TicksPerSecond, IReadOnlyList<DynamicsRow>? Dynamics) {
    /// <summary>Gets both clocks at zero — the coordinate a boot load settles a born clock to.</summary>
    public static ArenaTime Origin => At(
        engineTick: 0UL,
        tick: 0UL
    );

    /// <summary>Returns the time pair a row carrying no dynamics trait needs.</summary>
    /// <param name="tick">The simulation tick.</param>
    /// <param name="engineTick">The engine tick.</param>
    /// <returns>The time.</returns>
    public static ArenaTime At(ulong tick, ulong engineTick) => new(
        Dynamics: null,
        EngineTick: engineTick,
        Tick: tick,
        TicksPerSecond: 0
    );
}
public sealed partial class StateArena {
    /// <summary>Samples an eased follower directly from its stored clock and compiled trait.</summary>
    public bool TryReadDynamics(int rowOrdinal, CellKey key, in ArenaTime time, out SecondOrderSample sample) {
        Admit(rowOrdinal: rowOrdinal);
        sample = default;
        return TryCellSlot(rowOrdinal: rowOrdinal, key: key, slot: out var slot) && BitWords.Contains(index: slot, words: m_presence) &&
            (LiveBehavior(rowOrdinal: rowOrdinal, key: key).Dynamics is { } dynamics) &&
            TrySampleDynamics(row: m_catalog.Rows[rowOrdinal], dynamics: dynamics, baseValue: m_numbers[slot], slot: slot, time: in time, sample: out sample);
    }

    /// <summary>Reads a presentation value, sampling dynamics while sharing the ordinary live read for every other trait.</summary>
    public bool TryReadEased(int rowOrdinal, CellKey key, in ArenaTime time, out CellValue value) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryReadLive(rowOrdinal: rowOrdinal, key: key, time: in time, value: out value)) { return false; }
        if (TryReadDynamics(rowOrdinal: rowOrdinal, key: key, time: in time, sample: out var sample)) {
            var row = m_catalog.Rows[rowOrdinal];
            value = CellValue.FromNumber(kind: row.Kind, raw: row.ClampToEnvelope(value: StateReader.DynamicsFixedToRowRaw(row: row, value: sample.Value)));
        }
        return true;
    }
    /// <summary>Resolves which value-over-time trait governs one cell — the cell's own authored trait, its row's
    /// default, or none when the cell's stored <see cref="StateCellBehavior"/> opts out.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <returns>The effective behavior, or <see cref="EffectiveBehavior.None"/> when no trait applies.</returns>
    /// <remarks>A row whose layout declares no trait anywhere (<see cref="ArenaRowLayout.HasTraits"/>) answers
    /// none without resolving anything.</remarks>
    public EffectiveBehavior LiveBehavior(int rowOrdinal, CellKey key) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            !layout.HasTraits ||
            !m_keys.TryGetName(
            key: key,
            name: out var name
        ) ||
            !TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )
        ) {
            return EffectiveBehavior.None;
        }

        return BehaviorAt(
            name: name,
            rowOrdinal: rowOrdinal,
            slot: slot
        );
    }
    /// <summary>Reads one cell's live value: its stored value advanced or rotated by the trait that governs it, at
    /// <paramref name="time"/>. A cell carrying <see cref="StateDynamics"/> reads its stored target — the truth a
    /// rule, a write's operand, a disclosure and a hash all take; only <see cref="StateArena.TryReadEased"/>
    /// eases, for a presentation binding.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="value">The live value on success; otherwise the carrier holding no case.</param>
    /// <returns><see langword="true"/> when the row holds the cell.</returns>
    /// <remarks>A cell under no trait, and every <see cref="CellKind.Text"/> or <see cref="CellKind.Vector"/>
    /// cell, reads exactly what <see cref="StateArena.TryRead(int, CellKey, out CellValue)"/> answers.</remarks>
    public bool TryReadLive(int rowOrdinal, CellKey key, in ArenaTime time, out CellValue value) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryCellSlot(key: key, rowOrdinal: rowOrdinal, slot: out var slot) || !BitWords.Contains(index: slot, words: m_presence)) {
            value = default;
            return false;
        }
        ref readonly var layout = ref m_layout[rowOrdinal];

        if (!layout.HasTraits || (layout.Kind is CellKind.Text or CellKind.Vector)) {
            value = ValueAt(layout: in layout, slot: slot);
        } else {
            value = CellValue.FromNumber(kind: layout.Kind, raw: LiveNumberAt(key: key, rowOrdinal: rowOrdinal, slot: slot, time: in time));
        }
        return true;
    }
    /// <summary>Reads one numeric cell's live value without materializing a carrier.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="value">The live raw value on success; otherwise zero.</param>
    /// <returns><see langword="true"/> when the row holds a numeric cell there.</returns>
    public bool TryReadLiveNumber(int rowOrdinal, CellKey key, in ArenaTime time, out long value) {
        Admit(rowOrdinal: rowOrdinal);
        if (TryCellSlot(key: key, rowOrdinal: rowOrdinal, slot: out var slot) &&
            BitWords.Contains(index: slot, words: m_presence) && (m_layout[rowOrdinal].Kind is not (CellKind.Text or CellKind.Vector))) {
            value = LiveNumberAt(key: key, rowOrdinal: rowOrdinal, slot: slot, time: in time);
            return true;
        }
        value = 0L;
        return false;
    }
    /// <summary>Reads one key's live number exactly as <see cref="TryNextLiveNumber"/> visits it: a member of a linked
    /// row is held whether or not its value is present (an absent value reads as its stored zero), where
    /// <see cref="TryReadLiveNumber"/> answers only a present value.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="value">The live raw value on success; otherwise zero.</param>
    /// <returns><see langword="true"/> when the held-cell walk visits the key.</returns>
    public bool TryReadHeldNumber(int rowOrdinal, CellKey key, in ArenaTime time, out long value) {
        Admit(rowOrdinal: rowOrdinal);
        value = 0L;
        if ((((uint)rowOrdinal) >= ((uint)m_layout.RowCount)) || !m_layout[rowOrdinal].IsStored || (m_layout[rowOrdinal].Kind is (CellKind.Text or CellKind.Vector)) ||
            !TryCellSlot(key: key, rowOrdinal: rowOrdinal, slot: out var slot) || (KeyAtSlot(layout: in m_layout[rowOrdinal], slot: slot) != key) ||
            (!UsesLinks(layout: in m_layout[rowOrdinal]) && (!BitWords.Contains(index: slot, words: m_presence) || ((slot - m_layout[rowOrdinal].CellStart) >= HeldExtent(rowOrdinal: rowOrdinal))))) {
            return false;
        }
        value = LiveNumberAt(key: key, rowOrdinal: rowOrdinal, slot: slot, time: in time);
        return true;
    }
    /// <summary>Reads the live number at one position of a row — a pile position on an ordered row, a cell ordinal
    /// on a lattice, a ring slot, or a declaration position on an ordinary keyed row — without materializing a
    /// carrier.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="position">The position within the row.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="value">The live raw value on success; otherwise zero.</param>
    /// <returns><see langword="true"/> when the position holds a numeric cell.</returns>
    /// <exception cref="InvalidOperationException">The row belongs to a pool; use a handle or held-cell cursor.</exception>
    public bool TryReadLiveNumberAt(int rowOrdinal, int position, in ArenaTime time, out long value) {
        Admit(rowOrdinal: rowOrdinal);
        RequirePositionalRow(rowOrdinal: rowOrdinal);
        if (((uint)rowOrdinal) < ((uint)m_layout.RowCount)) {
            // Read in place: a row's layout is wide, and a positional read is a rule's per-cell path.
            ref readonly var layout = ref m_layout[rowOrdinal];

            if (
                layout.IsStored &&
                (((uint)position) < ((uint)HashCellExtent(layout: in layout))) &&
                (layout.Kind is not (CellKind.Text or CellKind.Vector))
            ) {
                var slot = CellSlotAt(layout: in layout, position: position);

                if (BitWords.Contains(index: slot, words: m_presence)) {
                    value = LiveNumberAtSlot(rowOrdinal: rowOrdinal, slot: slot, time: in time);
                    return true;
                }
            }
        }
        value = 0L;
        return false;
    }

    /// <summary>Reads the turn a <see cref="CellKind.Fixed"/> cell's live value stands at, one whole unit a turn: the
    /// fractional part as a fraction of a turn scaled by 2^64, exact for an advancing cell
    /// (<see cref="StateAdvance.TurnAt"/>) and the live value's sixteen fractional bits for any other.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="turn">The turn on success; otherwise zero.</param>
    /// <returns><see langword="true"/> when the row holds a <see cref="CellKind.Fixed"/> cell there.</returns>
    public bool TryReadLiveTurn(int rowOrdinal, CellKey key, in ArenaTime time, out ulong turn) {
        Admit(rowOrdinal: rowOrdinal);
        turn = 0UL;
        if (!TryCellSlot(key: key, rowOrdinal: rowOrdinal, slot: out var slot) || !BitWords.Contains(index: slot, words: m_presence) || (m_layout[rowOrdinal].Kind != CellKind.Fixed)) {
            return false;
        }
        if (m_layout[rowOrdinal].HasTraits && m_keys.TryGetName(key: key, name: out var name) && (BehaviorAt(name: name, rowOrdinal: rowOrdinal, slot: slot).Advance is { } advance)) {
            turn = advance.TurnAt(baseValue: m_numbers[slot], cells: this, currentEngineTick: time.EngineTick,
                epochEngineTick: ReadNumberRaw(column: ArenaColumn.ClockEpochEngineTick, index: slot), row: DocumentRow(rowOrdinal: rowOrdinal));
            return true;
        }
        turn = (unchecked((ulong)LiveNumberAt(key: key, rowOrdinal: rowOrdinal, slot: slot, time: in time)) << (64 - FixedQ4816.FractionBitCount));
        return true;
    }
    // Every public live read form shares this numeric evaluator after resolving storage exactly once.
    // Boolean normalization matches CellValue.Bool even when an advancing trait produces a nonzero integer.
    private long LiveNumberAt(int rowOrdinal, int slot, CellKey key, in ArenaTime time) {
        ref readonly var layout = ref m_layout[rowOrdinal];
        var raw = m_numbers[slot];

        if (layout.HasTraits && m_keys.TryGetName(key: key, name: out var name)) {
            var row = DocumentRow(rowOrdinal: rowOrdinal);
            var behavior = BehaviorAt(name: name, rowOrdinal: rowOrdinal, slot: slot);

            if (!behavior.IsNone) {
                raw = LiveNumber(baseValue: raw, behavior: in behavior, row: row, slot: slot, time: in time);
            }
        }
        return ((layout.Kind == CellKind.Bool) ? ((raw != 0L) ? 1L : 0L) : raw);
    }
    // A present numeric slot's live value, resolving the slot's key only when the row declares a trait to resolve.
    private long LiveNumberAtSlot(int rowOrdinal, int slot, in ArenaTime time) {
        ref readonly var layout = ref m_layout[rowOrdinal];

        return LiveNumberAt(
            key: (layout.HasTraits
                ? KeyAtSlot(layout: in layout, slot: slot)
                : default
            ),
            rowOrdinal: rowOrdinal,
            slot: slot,
            time: in time
        );
    }

    /// <summary>Attempts an explicit numeric write against a cell's live value, rebasing the clock the trait reads
    /// from.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="operand">The replacement for a set, or the addend for an add.</param>
    /// <param name="write">Set or add.</param>
    /// <param name="time">The clocks the write settles the cell's clock to.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write was admitted and stored.</returns>
    /// <remarks>
    /// An add lands on what a reader sees rather than on the stored base: an accumulating cell holding 10 at engine
    /// tick 0 and advancing 60 per second reads 70 one second later, and an add of three there stores 73 and moves
    /// the cell's epoch to that engine tick. An easing cell keeps chasing from its live sample, with a velocity
    /// kick for its target's jump. A rotating cell adds to its stored phase and keeps its clock where it is — the
    /// phase write is the operation.
    /// A cell under no trait takes the write exactly as <see cref="TryWrite(int, CellKey, long, StateWriteKind, out string)"/>
    /// would.
    /// </remarks>
    public bool TryWriteLive(int rowOrdinal, CellKey key, long operand, StateWriteKind write, in ArenaTime time, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryWritableSlot(
            key: key,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            return false;
        }

        ref readonly var layout = ref m_layout[rowOrdinal];

        if (layout.Kind is (CellKind.Text or CellKind.Vector)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is a {layout.Kind} row, which takes no numeric write";

            return false;
        }

        var row = DocumentRow(rowOrdinal: rowOrdinal);
        var name = m_keys[key];
        var behavior = (layout.HasTraits
            ? BehaviorAt(
                name: name,
                rowOrdinal: rowOrdinal,
                slot: slot
            )
            : EffectiveBehavior.None
        );

        if (behavior.IsNone) {
            return TryWrite(
                key: key,
                operand: operand,
                reason: out reason,
                rowOrdinal: rowOrdinal,
                write: write
            );
        }

        var stored = (BitWords.Contains(
            index: slot,
            words: m_presence
        )
            ? m_numbers[slot]
            : ((layout.Shape is (RowShape.Lattice or RowShape.Ring))
                ? layout.Empty
                : 0L
            )
        );
        // An add lands on what a reader sees — except on a rotating cell, whose stored value is a phase and whose
        // live value is the rotation the trait carried that phase to. Adding to the rotation would bake this tick's
        // turn into the phase and leave the clock where it is, so the next read would turn it again.
        var current = ((behavior.Cycle is null)
            ? LiveNumber(
                baseValue: stored,
                behavior: behavior,
                row: row,
                slot: slot,
                time: time
            )
            : stored
        );

        _ = m_catalog.TryGetEnum(
            handle: m_catalog.Descriptors[rowOrdinal].Handle,
            symbols: out var symbols
        );

        if (!row.TryAdmitWrite(
            current: current,
            operand: operand,
            reason: out reason,
            stored: out var next,
            symbols: symbols,
            write: write
        )) {
            reason = $"row '{row.Name.Value}' cell '{name.Value}' {reason}";

            return false;
        }
        if (
            (layout.Kind == CellKind.Bool) &&
            (next is not (0L or 1L))
        ) {
            reason = $"row '{row.Name.Value}' cell '{name.Value}' would leave the row's envelope";

            return false;
        }

        // The follower is sampled against the target it is still chasing, so the sample is taken before the write
        // installs the new one.
        var kickedV0 = 0L;
        var kickedY0 = 0L;
        var kicked = ((behavior.Dynamics is { } dynamics) && TryKick(
            dynamics: dynamics,
            newTarget: next,
            row: row,
            slot: slot,
            target: stored,
            time: time,
            v0: out kickedV0,
            y0: out kickedY0
        ));

        // The rows nested on this one read its line from their own epochs, so they settle on its old line before the
        // write moves it.
        if ((name == StateRow.SlotKey) && !m_catalog.NestedClocks(rowOrdinal: rowOrdinal).IsEmpty) {
            SettleNested(cells: this, parentOrdinal: rowOrdinal, time: in time);
        }

        StoreNumber(
            next: next,
            previous: stored,
            rowOrdinal: rowOrdinal,
            slot: slot
        );

        if (behavior.Advance is not null) {
            WriteClockAt(
                epochEngineTick: unchecked((long)time.EngineTick),
                epochTick: unchecked((long)time.Tick),
                slot: slot,
                substepTicks: 0L,
                v0: 0L,
                y0: 0L
            );
        } else if (kicked) {
            WriteClockAt(
                epochEngineTick: unchecked((long)time.EngineTick),
                epochTick: unchecked((long)time.Tick),
                slot: slot,
                substepTicks: 0L,
                v0: kickedV0,
                y0: kickedY0
            );
        }

        reason = string.Empty;

        return true;
    }

    /// <summary>Attempts to set an advancing cell's whole line: its base and the engine tick its accumulation is
    /// measured from, which may stand before the write. It is a set
    /// (<see cref="TryWriteLive(int, CellKey, long, StateWriteKind, in ArenaTime, out string)"/>) whose clock then
    /// stands at <paramref name="epochEngineTick"/> instead of <paramref name="time"/>, so the cell reads the line a
    /// caller carried from elsewhere (<see cref="StateAdvance.TryCarry"/>) rather than one restarted at the write; the
    /// rows nested on it settle at <paramref name="time"/> as they do for any write.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="baseValue">The line's raw base.</param>
    /// <param name="epochEngineTick">The engine tick the base stands at; never after <paramref name="time"/>'s.</param>
    /// <param name="time">The clocks the write applies at.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the line was stored; <see langword="false"/> for a cell under no advance,
    /// an epoch after the write, or a base the row refuses.</returns>
    public bool TryWriteLine(int rowOrdinal, CellKey key, long baseValue, ulong epochEngineTick, in ArenaTime time, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (epochEngineTick > time.EngineTick) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' line epoch {epochEngineTick} stands after the write's engine tick {time.EngineTick}";
            return false;
        }
        if ((LiveBehavior(key: key, rowOrdinal: rowOrdinal).Advance is not { IsNested: false }) ||
            !TryWritableSlot(key: key, reason: out reason, rowOrdinal: rowOrdinal, slot: out var slot)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' holds no cell under an advance of its own to stand a line on";
            return false;
        }
        if (!TryWriteLive(key: key, operand: baseValue, reason: out reason, rowOrdinal: rowOrdinal, time: in time, write: StateWriteKind.Set)) {
            return false;
        }
        WriteClockAt(epochEngineTick: unchecked((long)epochEngineTick), epochTick: unchecked((long)time.Tick), slot: slot, substepTicks: 0L, v0: 0L, y0: 0L);

        return true;
    }
    private EffectiveBehavior BehaviorAt(int rowOrdinal, CellName name, int slot) => m_catalog.Behavior(
        rowOrdinal: rowOrdinal,
        key: name,
        behavior: (m_behaviors is null ? StateCellBehavior.Inherit : (StateCellBehavior)m_behaviors[slot]));
    private bool HasClock(int slot) => (ReadNumberRaw(
        column: ArenaColumn.ClockSet,
        index: slot
    ) != 0L);
    private bool TryKick(StateRow row, StateDynamics dynamics, int slot, long target, long newTarget, in ArenaTime time, out long y0, out long v0) {
        if (!TrySampleDynamics(
            baseValue: target,
            dynamics: dynamics,
            row: row,
            sample: out var sample,
            slot: slot,
            time: time
        )) {
            v0 = 0L;
            y0 = 0L;

            return false;
        }

        var dynamicsRow = StateRows.FindDynamics(
            dynamics: time.Dynamics,
            name: dynamics.Row
        )!;
        var retargeted = dynamicsRow.Compiled.Retarget(
            current: sample,
            newTarget: StateReader.DynamicsRowRawToFixed(
                raw: newTarget,
                row: row
            ),
            oldTarget: StateReader.DynamicsRowRawToFixed(
                raw: target,
                row: row
            )
        );

        v0 = StateReader.DynamicsFixedToTraitRaw(value: retargeted.Velocity);
        y0 = StateReader.DynamicsFixedToTraitRaw(value: sample.Value);

        return true;
    }
    /// <summary>Returns the first engine tick after <paramref name="time"/>'s at which a live read of any cell of a row
    /// can answer differently with nothing written: each advancing cell's next change (<see cref="StateAdvance.TryNextChange"/>),
    /// the least of them, or a timed window's next expiry (<see cref="StateWindow.NextExpiry"/>). A write moves the
    /// row's version, so a reader that captured the version and this tick may stand until whichever comes first.</summary>
    /// <remarks>A window expires on the simulation clock. Each simulation step spans at least one engine tick, so an
    /// expiry <c>k</c> simulation ticks on lies at least <c>k</c> engine ticks on, and that is the tick answered: never
    /// later than the change.</remarks>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="time">The clocks the row was read at.</param>
    /// <returns>The engine tick; <see cref="ulong.MaxValue"/> for a row whose live read never moves by itself; the next
    /// engine tick for a cycling cell or an advance whose change cannot be bounded.</returns>
    public ulong NextLiveChange(int rowOrdinal, in ArenaTime time) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryRowLayout(layout: out var layout, rowOrdinal: rowOrdinal) || !layout.VariesWithTime || (layout.Kind is CellKind.Text or CellKind.Vector)) {
            return ulong.MaxValue;
        }

        var row = DocumentRow(rowOrdinal: rowOrdinal);

        if (row.EffectiveDomain is StateDomain.Window { Ticks: > 0L } window) {
            return ((StateWindow.NextExpiry(arena: this, rowOrdinal: rowOrdinal, time: in time, window: window) is { } expiry)
                ? (time.EngineTick + Math.Max(val1: 1UL, val2: (ulong)Math.Max(val1: 0L, val2: (expiry - (long)time.Tick))))
                : ulong.MaxValue);
        }

        var earliest = ulong.MaxValue;
        var cursor = 0;

        while (TryNextCellSlot(cursor: ref cursor, key: out var key, rowOrdinal: rowOrdinal, slot: out var slot)) {
            if (!m_keys.TryGetName(key: key, name: out var name)) {
                continue;
            }

            var behavior = BehaviorAt(name: name, rowOrdinal: rowOrdinal, slot: slot);

            if (behavior.Cycle is not null) {
                return (time.EngineTick + 1UL);
            }
            if (behavior.Advance is { } advance) {
                _ = advance.TryNextChange(
                    baseValue: m_numbers[slot],
                    currentEngineTick: time.EngineTick,
                    engineTick: out var next,
                    epochEngineTick: ReadNumberRaw(column: ArenaColumn.ClockEpochEngineTick, index: slot),
                    row: row
                );
                earliest = Math.Min(val1: earliest, val2: next);
            }
        }

        return earliest;
    }
    private long LiveNumber(StateRow row, in EffectiveBehavior behavior, long baseValue, int slot, in ArenaTime time) {
        if (behavior.Advance is { } advance) {
            return advance.ComputeCurrentValue(
                baseValue: baseValue,
                cells: this,
                currentEngineTick: time.EngineTick,
                epochEngineTick: ReadNumberRaw(
                    column: ArenaColumn.ClockEpochEngineTick,
                    index: slot
                ),
                row: row
            );
        }
        if (behavior.Cycle is { } cycle) {
            return cycle.ComputeCurrentValue(
                baseValue: baseValue,
                currentTick: time.Tick,
                epochTick: ReadNumberRaw(
                    column: ArenaColumn.ClockEpochTick,
                    index: slot
                ),
                row: row,
                substepTicks: ReadNumberRaw(
                    column: ArenaColumn.ClockSubstepTicks,
                    index: slot
                )
            );
        }

        return baseValue;
    }
    private bool TrySampleDynamics(StateRow row, StateDynamics dynamics, long baseValue, int slot, in ArenaTime time, out SecondOrderSample sample) {
        sample = default;

        if (
            (time.TicksPerSecond <= 0) ||
            (StateRows.FindDynamics(
            dynamics: time.Dynamics,
            name: dynamics.Row
        ) is not { } dynamicsRow)
        ) {
            return false;
        }

        var epochTick = ReadNumberRaw(
            column: ArenaColumn.ClockEpochTick,
            index: slot
        );
        var epoch = ((epochTick < 0L)
            ? 0UL
            : ((ulong)epochTick)
        );
        var target = StateReader.DynamicsRowRawToFixed(
            raw: baseValue,
            row: row
        );

        // A cell whose clock has never settled anywhere starts the follower at its own stored target, at rest,
        // rather than easing in from zero.
        sample = dynamicsRow.Compiled.Evaluate(
            elapsedTicks: ((time.Tick > epoch)
                ? (time.Tick - epoch)
                : 0UL
            ),
            initialValue: (HasClock(slot: slot)
                ? StateReader.DynamicsTraitRawToFixed(raw: ReadNumberRaw(
                    column: ArenaColumn.ClockY0,
                    index: slot
                ))
                : target
            ),
            initialVelocity: StateReader.DynamicsTraitRawToFixed(raw: ReadNumberRaw(
                column: ArenaColumn.ClockV0,
                index: slot
            )),
            target: target,
            ticksPerSecond: ((ulong)time.TicksPerSecond)
        );

        return true;
    }
    private void WriteClockAt(int slot, long epochTick, long epochEngineTick, long y0, long v0, long substepTicks) {
        WriteNumber(
            column: ArenaColumn.ClockEpochTick,
            index: slot,
            value: epochTick
        );
        WriteNumber(
            column: ArenaColumn.ClockEpochEngineTick,
            index: slot,
            value: epochEngineTick
        );
        WriteNumber(
            column: ArenaColumn.ClockY0,
            index: slot,
            value: y0
        );
        WriteNumber(
            column: ArenaColumn.ClockV0,
            index: slot,
            value: v0
        );
        WriteNumber(
            column: ArenaColumn.ClockSubstepTicks,
            index: slot,
            value: substepTicks
        );
        WriteNumber(
            column: ArenaColumn.ClockSet,
            index: slot,
            value: 1L
        );
    }
}
