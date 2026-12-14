using Puck.Maths;
namespace Puck.State;

public sealed partial class StateArena {
    // Every column addressed by cell slot. A cell that moves within its row moves through this list, so no
    // runtime-state field can be left behind by a compaction or a transfer.
    private static ReadOnlySpan<ArenaColumn> CellColumns => [
        ArenaColumn.Number,
        ArenaColumn.Text,
        ArenaColumn.Presence,
        ArenaColumn.MemberKey,
        ArenaColumn.ClockEpochTick,
        ArenaColumn.ClockEpochEngineTick,
        ArenaColumn.ClockY0,
        ArenaColumn.ClockV0,
        ArenaColumn.ClockSubstepTicks,
        ArenaColumn.ClockSet,
        ArenaColumn.Behavior,
        ArenaColumn.Visibility,
        ArenaColumn.Observation,
    ];

    /// <summary>Attempts to mint a new cell at the tail of a keyed or ordered row, interning its name in mint
    /// order.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="name">The cell key name to mint.</param>
    /// <param name="value">The value the new cell carries.</param>
    /// <param name="key">The interned key on success; otherwise the invalid default.</param>
    /// <param name="reason">Why the mint was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the cell was minted.</returns>
    public bool TryMint(int rowOrdinal, CellName name, CellValue value, out CellKey key, out string reason) => TryInsert(
        key: out key,
        name: name,
        position: -1,
        reason: out reason,
        rowOrdinal: rowOrdinal,
        value: value
    );
    /// <summary>Attempts to mint a new cell at one position of a keyed or ordered row.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="name">The cell key name to mint.</param>
    /// <param name="value">The value the new cell carries.</param>
    /// <param name="position">The position to insert at, or <c>-1</c> for the tail.</param>
    /// <param name="key">The interned key on success; otherwise the invalid default.</param>
    /// <param name="reason">Why the insert was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the cell was inserted.</returns>
    /// <remarks>The minted value is admitted through <see cref="StateRowShape.TryAdmitWrite"/> against the row's
    /// envelope, overflow policy, and symbolic domain, exactly as a write to the same cell would be, and a refused
    /// insert leaves the row untouched. A carrier holding no case is refused by row and cell name, so a member
    /// never exists without a value.</remarks>
    public bool TryInsert(int rowOrdinal, CellName name, CellValue value, int position, out CellKey key, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        key = default;

        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }

        // Every refusal, including the value's admission, is decided before one byte moves, so a refused insert
        // leaves the row exactly as it was.
        if (!TryAdmitMember(
            admitted: out var admitted,
            layout: out var layout,
            name: name,
            position: position,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            value: value
        )) {
            return false;
        }

        // The key table's room is decided here, before an eviction moves a byte; the intern itself lands after
        // the eviction so a refusal at either step leaves the row and the table as they were.
        if (!m_keys.TryAdmitIntern(name: name, reason: out reason)) {
            return false;
        }

        var count = ((int)m_memberCounts[rowOrdinal]);
        if ((count >= layout.CellCapacity) && (DocumentRow(rowOrdinal: rowOrdinal).Capacity is null) && (layout.CellCapacity < DocumentRow(rowOrdinal: rowOrdinal).CellCeiling)) {
            if (!TryGrowRow(rowOrdinal: rowOrdinal, required: count + 1, name: name, reason: out reason)) { return false; }
            layout = m_layout[rowOrdinal];
        }
        var at = ((position < 0)
            ? count
            : position
        );

        var reusableSlot = -1;
        if (count >= layout.CellCapacity) {
            reusableSlot = CellSlotAt(layout: layout, position: 0);
            if (!TryRemoveAt(
                position: 0,
                reason: out reason,
                rowOrdinal: rowOrdinal
            )) {
                return false;
            }

            count--;
            at = Math.Min(
                val1: at,
                val2: count
            );
        }
        if (!m_keys.TryIntern(
            key: out key,
            name: name,
            reason: out reason
        )) {
            return false;
        }

        var slot = InsertMemberSlot(rowOrdinal: rowOrdinal, position: at, reusableSlot: reusableSlot);

        ClearCell(
            rowOrdinal: rowOrdinal,
            slot: slot
        );
        WriteNumber(
            column: ArenaColumn.MemberKey,
            index: slot,
            value: key.Ordinal
        );
        WriteNumber(
            column: ArenaColumn.MemberCount,
            index: rowOrdinal,
            value: (count + 1)
        );
        StoreValueRaw(
            layout: layout,
            slot: slot,
            value: admitted
        );
        m_slotOfKey[rowOrdinal][key.Ordinal] = slot;
        RecomputeMembership(rowOrdinal: rowOrdinal);

        reason = string.Empty;

        return true;
    }
    /// <summary>Attempts to name the cell a mint into this row would drop to make room.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The victim's key on success; otherwise the invalid default.</param>
    /// <returns><see langword="true"/> when the row is full, evicts, and holds a cell to drop.</returns>
    /// <remarks>KEEP IN SYNC with <see cref="TryInsert"/>: the row is full at the same count, and position 0 is the
    /// position that call removes, so a caller reporting a victim and the insert that drops one can never name
    /// different cells.</remarks>
    public bool TryEvictionVictim(int rowOrdinal, out CellKey key) {
        Admit(rowOrdinal: rowOrdinal);
        key = default;

        return (TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) &&
            (((int)m_memberCounts[rowOrdinal]) >= layout.CellCapacity) &&
            (layout.CellCapacity > 0) &&
            ((DocumentRow(rowOrdinal: rowOrdinal).Capacity is not null) || (layout.CellCapacity == DocumentRow(rowOrdinal: rowOrdinal).CellCeiling)) &&
            DocumentRow(rowOrdinal: rowOrdinal).Evicts &&
            TryKeyAt(
            key: out key,
            position: 0,
            rowOrdinal: rowOrdinal
        ));
    }
    /// <summary>Attempts to mint a new cell at the tail of a keyed or ordered row, naming the cell the mint dropped
    /// to make room.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="name">The cell key name to mint.</param>
    /// <param name="value">The value the new cell carries.</param>
    /// <param name="key">The interned key on success; otherwise the invalid default.</param>
    /// <param name="evicted">The name of the cell a full evicting row dropped for this one, or
    /// <see langword="null"/> when nothing was dropped or the mint was refused.</param>
    /// <param name="reason">Why the mint was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the cell was minted.</returns>
    public bool TryMintEvicting(int rowOrdinal, CellName name, CellValue value, out CellKey key, out CellName? evicted, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        evicted = (TryEvictionVictim(
            key: out var victim,
            rowOrdinal: rowOrdinal
        )
            ? m_keys[victim]
            : null
        );

        if (TryMint(
            key: out key,
            name: name,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            value: value
        )) {
            return true;
        }

        evicted = null;

        return false;
    }
    /// <summary>Attempts to set one cell to a carried value through the stored door, minting the cell when a keyed
    /// or ordered row holds none under the key.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="value">The value to store; its case must be the row's declared kind.</param>
    /// <param name="evicted">The name of the cell a mint dropped from a full evicting row, or
    /// <see langword="null"/>.</param>
    /// <param name="reason">Why the write or the mint was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the value was stored.</returns>
    /// <remarks>Only a missing cell mints, so a refusal of a cell the row holds reports the write's own reason.
    /// Every other shape's addresses are its own — a lattice's topology keys, a ring's slot indices, a slot row's
    /// reserved key — so a write naming an address such a row does not hold is refused by the write door, never
    /// minted beside them. A value of a kind the row does not store is refused by the write door too. Any kind
    /// passes this door, a text or vector value included. The stored door sets a traited cell's base and leaves
    /// its clock where it is; <see cref="TryWriteLiveOrMint"/> is the door that rebases it.</remarks>
    public bool TryWriteOrMint(int rowOrdinal, CellKey key, CellValue value, out CellName? evicted, out string reason) => (
        TryMintAbsent(
            door: WriteDoor.Stored,
            evicted: out evicted,
            key: key,
            minted: out var minted,
            operand: 0L,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            value: in value
        )
            ? minted
            : TryWrite(
                key: key,
                reason: out reason,
                rowOrdinal: rowOrdinal,
                value: value
            )
    );
    /// <summary>Attempts an explicit numeric write through the live door — rebasing a traited cell's clock, as
    /// <see cref="TryWriteLive(int, CellKey, long, StateWriteKind, in ArenaTime, out string)"/> does — minting
    /// the cell when a keyed or ordered row holds none under the key.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="operand">The replacement for a set, or the addend for an add; a mint carries it as the new
    /// cell's value, since an add to a cell the row does not hold adds to nothing.</param>
    /// <param name="write">Set or add.</param>
    /// <param name="time">The clocks the write settles the cell's clock to.</param>
    /// <param name="evicted">The name of the cell a mint dropped from a full evicting row, or
    /// <see langword="null"/>.</param>
    /// <param name="reason">Why the write or the mint was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the value was stored.</returns>
    /// <remarks>Mints on exactly the terms <see cref="TryWriteOrMint"/> does. A text or vector row takes no numeric
    /// write and is refused by the write door.</remarks>
    public bool TryWriteLiveOrMint(int rowOrdinal, CellKey key, long operand, StateWriteKind write, in ArenaTime time, out CellName? evicted, out string reason) => (
        TryMintAbsent(
            door: WriteDoor.Live,
            evicted: out evicted,
            key: key,
            minted: out var minted,
            operand: operand,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            value: default
        )
            ? minted
            : TryWriteLive(
                key: key,
                operand: operand,
                reason: out reason,
                rowOrdinal: rowOrdinal,
                time: in time,
                write: write
            )
    );

    // The mint arm both write-or-mint doors share. It answers true when the address mints, with the mint's own
    // answer in `minted`, and false when the door's own write decides: a held cell, any address of a shape other
    // than keyed or ordered, and a value of a kind the row does not store all reach the write door, which admits
    // or refuses them by name. The stored door mints its value; the live door mints its operand on a numeric row.
    private bool TryMintAbsent(WriteDoor door, int rowOrdinal, CellKey key, in CellValue value, long operand, out bool minted, out CellName? evicted, out string reason) {
        minted = false;
        evicted = null;
        reason = string.Empty;

        if (
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.Shape is not (RowShape.Keyed or RowShape.Ordered)) ||
            !m_keys.TryGetName(
            key: key,
            name: out var name
        ) ||
            TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out _
        )
        ) {
            return false;
        }

        var carried = (door switch {
            WriteDoor.Stored => value,
            _ when (layout.Kind is not (CellKind.Text or CellKind.Vector)) => CellValue.FromNumber(
                kind: layout.Kind,
                raw: operand
            ),
            _ => default,
        });

        if (
            !carried.HasValue ||
            (carried.Kind != layout.Kind)
        ) {
            return false;
        }

        minted = TryMintEvicting(
            evicted: out evicted,
            key: out _,
            name: name,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            value: carried
        );

        return true;
    }

    // Which write a write-or-mint door runs on a cell the row holds: the stored door's carried value, or the live
    // door's numeric operand, which rebases a traited cell's clock.
    private enum WriteDoor : byte {
        Stored,
        Live,
    }

    /// <summary>Attempts to push one value onto a ring row, overwriting the oldest slot once the ring is
    /// full.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="value">The value to push.</param>
    /// <param name="reason">Why the push was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the value was pushed.</returns>
    /// <remarks>The pushed value is admitted through <see cref="StateRowShape.TryAdmitWrite"/> against the ring's
    /// envelope, overflow policy, and symbolic domain.
    /// <para>The slot the cursor lands on is cleared before the value is stored, so a ring's contents are decided
    /// by what has been pushed into it and never by what the overwritten slot carried.</para></remarks>
    public bool TryPush(int rowOrdinal, long value, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.Shape != RowShape.Ring)
        ) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is not a ring";

            return false;
        }

        var row = DocumentRow(rowOrdinal: rowOrdinal);

        _ = m_catalog.TryGetEnum(
            handle: m_catalog.Descriptors[rowOrdinal].Handle,
            symbols: out var symbols
        );

        if (!row.TryAdmitWrite(
            current: 0L,
            operand: value,
            reason: out reason,
            stored: out var admitted,
            symbols: symbols,
            write: StateWriteKind.Set
        )) {
            reason = $"row '{row.Name.Value}' refuses a pushed value that {reason}";

            return false;
        }

        var cursor = m_historyCursors[rowOrdinal];
        var slot = (layout.CellStart + ((int)(cursor % layout.CellCapacity)));

        ClearCell(
            rowOrdinal: rowOrdinal,
            slot: slot
        );
        WriteNumber(
            column: ArenaColumn.Number,
            index: slot,
            value: admitted
        );
        WriteNumber(
            column: ArenaColumn.Presence,
            index: slot,
            value: 1L
        );
        WriteNumber(
            column: ArenaColumn.HistoryCursor,
            index: rowOrdinal,
            value: (cursor + 1)
        );

        reason = string.Empty;

        return true;
    }
    /// <summary>Attempts to remove one cell from a keyed or ordered row, closing the gap it leaves.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key to remove.</param>
    /// <param name="reason">Why the removal was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the cell was removed.</returns>
    public bool TryRemove(int rowOrdinal, CellKey key, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }
        if (!TryMemberRow(
            layout: out var layout,
            reason: out reason,
            rowOrdinal: rowOrdinal
        )) {
            return false;
        }

        if (!m_keys.TryGetAddress(
            key: key,
            name: out _,
            ordinal: out var keyOrdinal
        )) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is addressed by a key this arena does not resolve";

            return false;
        }
        if (!m_slotOfKey[rowOrdinal].TryGetValue(
            key: keyOrdinal,
            value: out var slot
        )) {
            reason = MissingCellReason(row: RowName(rowOrdinal: rowOrdinal), key: (m_keys.TryGetName(key: key, name: out var name) ? name.Value : "?"));

            return false;
        }

        return RemoveMemberSlot(
            slot: slot,
            reason: out reason,
            rowOrdinal: rowOrdinal
        );
    }
    /// <summary>Attempts to move one member between two ordered rows, carrying its value and nothing else.</summary>
    /// <param name="fromOrdinal">The source row's catalog ordinal.</param>
    /// <param name="toOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="key">The member to move.</param>
    /// <param name="insertFirst">Whether the member enters the destination at its head rather than its tail.</param>
    /// <param name="reason">Why the transfer was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the member moved.</returns>
    /// <remarks>The destination decides every refusal — its kind, its room, its duplicate-key rule, and its
    /// envelope — before the source gives the member up, so a refused transfer leaves both rows as they were.
    /// <para>The member arrives at the destination as a freshly minted cell carrying the value alone: its cell
    /// clock, visibility, observation, and behavior override stay behind with the slot it
    /// left.</para></remarks>
    public bool TryTransfer(int fromOrdinal, int toOrdinal, CellKey key, bool insertFirst, out string reason) {
        Admit(first: fromOrdinal, second: toOrdinal);
        if ((m_poolMutationDepth == 0) && (m_catalog.IsPoolRow(rowOrdinal: fromOrdinal) || m_catalog.IsPoolRow(rowOrdinal: toOrdinal))) {
            reason = "A state pool row cannot participate in a generic member transfer.";
            return false;
        }
        if (
            !TryMemberRow(
            layout: out var from,
            reason: out reason,
            rowOrdinal: fromOrdinal
        ) ||
            !TryMemberRow(
            layout: out var to,
            reason: out reason,
            rowOrdinal: toOrdinal
        )
        ) {
            return false;
        }

        if (!m_keys.TryGetAddress(
            key: key,
            name: out _,
            ordinal: out var keyOrdinal
        )) {
            reason = $"row '{RowName(rowOrdinal: fromOrdinal)}' is addressed by a key this arena does not resolve";

            return false;
        }
        if (!m_slotOfKey[fromOrdinal].TryGetValue(
            key: keyOrdinal,
            value: out var slot
        )) {
            reason = $"row '{RowName(rowOrdinal: fromOrdinal)}' holds no member '{m_keys[key].Value}'";

            return false;
        }
        if (from.Kind != to.Kind) {
            reason = $"row '{RowName(rowOrdinal: fromOrdinal)}' stores {from.Kind} and row '{RowName(rowOrdinal: toOrdinal)}' stores {to.Kind}, so a member cannot move between them";

            return false;
        }
        if (m_memberCounts[toOrdinal] >= to.CellCapacity) {
            reason = $"row '{RowName(rowOrdinal: toOrdinal)}' holds its {to.CellCapacity} declared cells, so member '{m_keys[key].Value}' has no room";

            return false;
        }

        Visit(lanes: (2L + from.Dimensions));

        var carried = (BitWords.Contains(
            index: slot,
            words: m_presence
        )
            ? ValueAt(
                layout: from,
                slot: slot
            )
            : default
        );

        // A vector value is a view over the source's own bytes, which the removal below compacts away, so the
        // bytes are carried in the arena's own scratch until the destination stores them.
        if (
            carried.HasValue &&
            (from.Dimensions > 0)
        ) {
            if (m_carried.Length < from.Dimensions) {
                m_carried = new sbyte[from.Dimensions];
            }

            carried.AsVector.Span.CopyTo(destination: m_carried);
            carried = CellValue.Vector(components: new ReadOnlyMemory<sbyte>(
                array: m_carried,
                length: from.Dimensions,
                start: 0
            ));
        }

        var name = m_keys[key];

        // The landing is decided before the source gives the member up, so a destination that refuses leaves the
        // member where it was rather than in neither row.
        if (!TryAdmitMember(
            admitted: out _,
            layout: out _,
            name: name,
            position: (insertFirst
                ? 0
                : -1
            ),
            reason: out reason,
            rowOrdinal: toOrdinal,
            value: carried
        )) {
            return false;
        }
        if (!TryReserveCells(rowOrdinal: toOrdinal, required: CellCount(rowOrdinal: toOrdinal) + 1, reason: out reason)) { return false; }
        _ = TryCellSlot(rowOrdinal: fromOrdinal, key: key, slot: out slot);
        if (!RemoveMemberSlot(
            slot: slot,
            reason: out reason,
            rowOrdinal: fromOrdinal
        )) {
            return false;
        }

        return TryInsert(
            key: out _,
            name: name,
            position: (insertFirst
                ? 0
                : -1
            ),
            reason: out reason,
            rowOrdinal: toOrdinal,
            value: carried
        );
    }
    /// <summary>Attempts to move one end member between two ordered rows.</summary>
    /// <param name="fromOrdinal">The source row's catalog ordinal.</param>
    /// <param name="toOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="takeFirst">Whether the member leaves the source's head rather than its tail.</param>
    /// <param name="insertFirst">Whether the member enters the destination at its head rather than its tail.</param>
    /// <param name="key">The member moved, on success.</param>
    /// <param name="reason">Why the transfer was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the member moved.</returns>
    public bool TryTransferEnd(int fromOrdinal, int toOrdinal, bool takeFirst, bool insertFirst, out CellKey key, out string reason) {
        Admit(first: fromOrdinal, second: toOrdinal);
        key = default;

        if (!TryMemberRow(
            layout: out _,
            reason: out reason,
            rowOrdinal: fromOrdinal
        )) {
            return false;
        }

        var count = ((int)m_memberCounts[fromOrdinal]);

        if (count == 0) {
            reason = $"row '{RowName(rowOrdinal: fromOrdinal)}' is empty, so it has no end member to move";

            return false;
        }
        if (!TryKeyAt(
            key: out key,
            position: (takeFirst
                ? 0
                : (count - 1)
            ),
            rowOrdinal: fromOrdinal
        )) {
            reason = $"row '{RowName(rowOrdinal: fromOrdinal)}' holds no end member";

            return false;
        }

        return TryTransfer(
            fromOrdinal: fromOrdinal,
            insertFirst: insertFirst,
            key: key,
            reason: out reason,
            toOrdinal: toOrdinal
        );
    }
    /// <summary>Attempts to reorder a keyed or ordered row's members into a given permutation.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="order">One entry per member: the current position of the member that ends at that
    /// position.</param>
    /// <param name="reason">Why the reorder was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the row was reordered.</returns>
    /// <remarks>A member carries every column it owns to its new position — value, cell clock,
    /// visibility, observation, and behavior override — so a reorder changes order and nothing else. The
    /// permutation is checked whole before one byte moves, so a refused reorder leaves the row as it was.
    /// <para>A board derived from the row is recomputed, because two members naming one cell are resolved by their
    /// order.</para></remarks>
    public bool TryReorder(int rowOrdinal, ReadOnlySpan<int> order, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }
        if (!TryMemberRow(
            layout: out var layout,
            reason: out reason,
            rowOrdinal: rowOrdinal
        )) {
            return false;
        }

        var count = ((int)m_memberCounts[rowOrdinal]);

        if (order.Length != count) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' holds {count} cells, so a reorder of {order.Length} positions does not address it";

            return false;
        }
        if (count < 2) {
            return true;
        }
        if (m_reorderAt.Length < count) {
            m_reorderAt = new int[count];
            m_reorderWhich = new int[count];
        }

        var at = m_reorderAt.AsSpan(
            length: count,
            start: 0
        );
        var which = m_reorderWhich.AsSpan(
            length: count,
            start: 0
        );

        which.Fill(value: -1);
        for (var position = 0; (position < count); position++) {
            var source = order[position];

            if (
                (((uint)source) >= ((uint)count)) ||
                (which[source] >= 0)
            ) {
                reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' takes a reorder that is a permutation of its {count} positions";

                return false;
            }

            which[source] = position;
        }

        for (var position = 0; position < count; position++) {
            at[position] = CellSlotAt(layout: layout, position: position) - layout.CellStart;
        }
        for (var position = 0; position < count; position++) {
            var slot = layout.CellStart + at[order[position]];
            WriteNumber(column: ArenaColumn.PreviousSlot, index: slot, value: (position == 0 ? 0 : at[order[position - 1]] + 1));
            WriteNumber(column: ArenaColumn.NextSlot, index: slot, value: (position + 1 == count ? 0 : at[order[position + 1]] + 1));
        }
        WriteNumber(column: ArenaColumn.HeadSlot, index: rowOrdinal, value: (count == 0 ? 0 : at[order[0]] + 1));
        WriteNumber(column: ArenaColumn.TailSlot, index: rowOrdinal, value: (count == 0 ? 0 : at[order[count - 1]] + 1));

        RecomputeMembership(rowOrdinal: rowOrdinal);

        reason = string.Empty;

        return true;
    }

    private void ClearCell(int rowOrdinal, int slot) {
        foreach (var column in CellColumns) {
            if (!IsMaterialized(column: column, row: rowOrdinal)) {
                continue;
            }
            if (ArenaColumns.IsReference(column: column)) {
                WriteReference(
                    column: column,
                    index: slot,
                    value: null
                );
            } else {
                WriteNumber(
                    column: column,
                    index: slot,
                    value: ((column == ArenaColumn.MemberKey)
                        ? -1L
                        : 0L
                    )
                );
            }
        }

        ref readonly var layout = ref m_layout[rowOrdinal];

        if (layout.Dimensions > 0) {
            WriteVectorSlot(
                components: default,
                layout: layout,
                slot: slot
            );
        }
    }
    private void Reindex(int rowOrdinal, in ArenaRowLayout layout) {
        var resolved = m_slotOfKey[rowOrdinal];

        resolved.Clear();
        if (!layout.IsStored || m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            // Unstored rows and numeric pool keys have no per-row key index.
            return;
        }
        // A snapshot relayout can shrink storage before it installs the captured member count. Index only
        // positions the new reservation owns during that transition; restoration reindexes the final contents.
        var extent = ((layout.Shape == RowShape.Slot) ? layout.CellCapacity : Math.Min(layout.CellCapacity, m_memberCounts[rowOrdinal]));

        if ((extent > 1) && resolved.NeedsInitialSpan && !UsesLinks(layout: layout)) {
            var first = int.MaxValue;
            var last = -1;
            var count = 0;
            for (var position = 0; (position < extent); position++) {
                var ordinal = m_memberKeys[layout.CellStart + position];
                if (ordinal < 0) { continue; }
                first = Math.Min(val1: first, val2: ordinal);
                last = Math.Max(val1: last, val2: ordinal);
                count++;
            }
            resolved.Prepare(first: first, last: last, count: count);
        }
        Visit(lanes: extent);
        if (UsesLinks(layout: layout)) {
            // Restore and reservation apply can call this while the old position view still stands.
            // Index the live chain itself; an intermediate shrink can have clipped the chain.
            var local = m_headSlots[rowOrdinal];
            for (var position = 0; position < extent && (uint)(local - 1) < (uint)layout.CellCapacity; position++) {
                var slot = layout.CellStart + local - 1;
                Add(slot);
                local = m_nextSlots[slot];
            }
        } else {
            for (var position = 0; position < extent; position++) { Add(layout.CellStart + position); }
        }

        void Add(int slot) {
            var ordinal = m_memberKeys[slot];
            if (ordinal >= 0) { resolved[ordinal] = slot; }
        }
    }
    private bool TryAdmitMember(int rowOrdinal, CellName name, CellValue value, int position, out ArenaRowLayout layout, out CellValue admitted, out string reason) {
        admitted = default;

        if (!TryMemberRow(
            layout: out layout,
            reason: out reason,
            rowOrdinal: rowOrdinal
        )) {
            return false;
        }

        var row = DocumentRow(rowOrdinal: rowOrdinal);
        var count = ((int)m_memberCounts[rowOrdinal]);
        var at = ((position < 0)
            ? count
            : position
        );

        // A member holds a value by construction, so the one carrier holding no case is refused here rather than
        // stored as a keyed cell nothing can read back.
        if (!value.HasValue) {
            reason = $"row '{row.Name.Value}' cell '{name.Value}' carries no value, and every member of a keyed or ordered row holds one";

            return false;
        }
        if (((uint)at) > ((uint)count)) {
            reason = $"row '{row.Name.Value}' holds {count} cells, so position {position} names no insertion point";

            return false;
        }
        if (
            m_keys.ContainsLocal(name: name) && m_keys.TryResolve(
            key: out var existing,
            name: name
        ) &&
            m_slotOfKey[rowOrdinal].ContainsKey(key: existing.Ordinal)
        ) {
            reason = $"row '{row.Name.Value}' already holds cell '{name.Value}'";

            return false;
        }
        if (
            (count >= layout.CellCapacity) &&
            !((row.Capacity is null) && (count < row.CellCeiling)) &&
            (
                !row.Evicts ||
                (layout.CellCapacity == 0)
            )
        ) {
            reason = $"row '{row.Name.Value}' holds its {layout.CellCapacity} declared cells, so cell '{name.Value}' would mint past capacity";

            return false;
        }
        if (!StateReservedCells.TryValidateReservedCell(
            key: name,
            reason: out reason,
            row: row
        )) {
            reason = $"row '{row.Name.Value}' cell '{name.Value}' {reason}";

            return false;
        }

        return TryAdmitValue(
            admitted: out admitted,
            layout: layout,
            name: name,
            reason: out reason,
            row: row,
            rowOrdinal: rowOrdinal,
            value: value
        );
    }
    private bool TryAdmitValue(int rowOrdinal, StateRow row, in ArenaRowLayout layout, CellName name, CellValue value, out CellValue admitted, out string reason) {
        admitted = value;
        reason = string.Empty;

        if (!value.HasValue) {
            return true;
        }
        if (value.Kind != layout.Kind) {
            reason = $"row '{row.Name.Value}' stores {layout.Kind}, which a {value.Kind} cell does not carry";

            return false;
        }

        switch (layout.Kind) {
            case CellKind.Text: {
                    var text = value.AsText;

                    if ((text?.Length ?? 0) > StateCapacity.MaxTextValueLength) {
                        reason = $"row '{row.Name.Value}' cell '{name.Value}' would store {text!.Length} characters, past the {StateCapacity.MaxTextValueLength}-character limit";

                        return false;
                    }

                    return true;
                }
            case CellKind.Vector: {
                    var components = value.AsVector.Span;

                    if (components.Length != layout.Dimensions) {
                        reason = $"row '{row.Name.Value}' stores {layout.Dimensions}-dimensional vectors, so a {components.Length}-component cell does not fit";

                        return false;
                    }

                    return true;
                }
            default: {
                    var operand = value.Raw;

                    _ = m_catalog.TryGetEnum(
                        handle: m_catalog.Descriptors[rowOrdinal].Handle,
                        symbols: out var symbols
                    );

                    if (!row.TryAdmitWrite(
                        current: 0L,
                        operand: operand,
                        reason: out reason,
                        stored: out var stored,
                        symbols: symbols,
                        write: StateWriteKind.Set
                    )) {
                        reason = $"row '{row.Name.Value}' cell '{name.Value}' {reason}";

                        return false;
                    }
                    if (
                        (layout.Kind == CellKind.Bool) &&
                        (stored is not (0L or 1L))
                    ) {
                        reason = $"row '{row.Name.Value}' cell '{name.Value}' would leave the row's envelope";

                        return false;
                    }

                    admitted = CellValue.FromNumber(
                        kind: layout.Kind,
                        raw: stored
                    );

                    return true;
                }
        }
    }
    private bool TryMemberRow(int rowOrdinal, out ArenaRowLayout layout, out string reason) {
        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            layout = default;
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is storage owned by a state pool";
            return false;
        }
        if (
            !TryRowLayout(
            layout: out layout,
            rowOrdinal: rowOrdinal
        ) ||
            (layout.Shape is not (RowShape.Keyed or RowShape.Ordered))
        ) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is not a keyed or ordered row";

            return false;
        }
        if (layout.IsDerivedBoard) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is a derived board — change its token row instead";

            return false;
        }

        reason = string.Empty;

        return true;
    }
    private bool TryRemoveAt(int rowOrdinal, int position, out string reason) {
        ref readonly var layout = ref m_layout[rowOrdinal];
        var count = ((int)m_memberCounts[rowOrdinal]);

        if (((uint)position) >= ((uint)count)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' holds {count} cells, so position {position} names none";

            return false;
        }

        return RemoveMemberSlot(rowOrdinal: rowOrdinal, slot: CellSlotAt(layout: layout, position: position), reason: out reason);
    }
    private bool RemoveMemberSlot(int rowOrdinal, int slot, out string reason) {
        ref readonly var layout = ref m_layout[rowOrdinal];
        var previous = m_previousSlots[slot];
        var next = m_nextSlots[slot];
        if (previous == 0) { WriteNumber(column: ArenaColumn.HeadSlot, index: rowOrdinal, value: next); }
        else { WriteNumber(column: ArenaColumn.NextSlot, index: layout.CellStart + previous - 1, value: next); }
        if (next == 0) { WriteNumber(column: ArenaColumn.TailSlot, index: rowOrdinal, value: previous); }
        else { WriteNumber(column: ArenaColumn.PreviousSlot, index: layout.CellStart + next - 1, value: previous); }
        var key = m_memberKeys[slot];
        m_slotOfKey[rowOrdinal].Remove(key: key);
        ClearCell(rowOrdinal: rowOrdinal, slot: slot);
        WriteNumber(column: ArenaColumn.PreviousSlot, index: slot, value: 0);
        WriteNumber(column: ArenaColumn.NextSlot, index: slot, value: 0);
        WriteNumber(column: ArenaColumn.MemberCount, index: rowOrdinal, value: m_memberCounts[rowOrdinal] - 1);
        RecomputeMembership(rowOrdinal: rowOrdinal);

        reason = string.Empty;

        return true;
    }
    private void StoreValueRaw(in ArenaRowLayout layout, int slot, CellValue value) {
        if (!value.HasValue) {
            return;
        }

        switch (layout.Kind) {
            case CellKind.Text:
                WriteReference(
                    column: ArenaColumn.Text,
                    index: slot,
                    value: value.AsText
                );

                break;
            case CellKind.Vector:
                WriteVectorSlot(
                    components: value.AsVector.Span,
                    layout: layout,
                    slot: slot
                );

                break;
            default:
                WriteNumber(
                    column: ArenaColumn.Number,
                    index: slot,
                    value: (layout.Kind switch {
                        CellKind.Bool => (value.AsBool
                            ? 1L
                            : 0L
                        ),
                        CellKind.Fixed => value.AsFixed,
                        _ => value.AsInt,
                    })
                );

                break;
        }

        WriteNumber(
            column: ArenaColumn.Presence,
            index: slot,
            value: 1L
        );
    }
}
