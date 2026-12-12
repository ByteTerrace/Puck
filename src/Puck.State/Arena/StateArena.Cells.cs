using Puck.Maths;

namespace Puck.State;

public sealed partial class StateArena {
    /// <summary>Returns how many cells a row currently holds.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The live cell count; zero for a host-owned row.</returns>
    public int CellCount(int rowOrdinal) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        )) {
            return 0;
        }

        switch (layout.Shape) {
            case RowShape.Keyed:
            case RowShape.Ordered:
                return ((int)m_memberCounts[rowOrdinal]);
            case RowShape.Slot:
                return (BitWords.Contains(
                    index: layout.CellStart,
                    words: m_presence
                )
                    ? 1
                    : 0
                );
            default: {
                    var present = 0;
                    var end = (layout.CellStart + layout.CellCapacity);

                    for (var start = layout.CellStart; (start < end);) {
                        var bits = Math.Min(val1: (64 - (start & 63)), val2: (end - start));
                        var mask = bits.LowMask<ulong>();

                        present += System.Numerics.BitOperations.PopCount(value: (m_presence[(start >> 6)] >> (start & 63)) & mask);
                        start += bits;
                    }

                    return present;
                }
        }
    }
    /// <summary>Reads one cell, or the carrier holding no case when the row holds no such cell.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <returns>The cell's value, or <see langword="null"/> when the cell is absent, the row is host-owned, or the
    /// address does not resolve.</returns>
    public CellValue? Read(int rowOrdinal, CellKey key) => (TryRead(
        key: key,
        rowOrdinal: rowOrdinal,
        value: out var value
    )
        ? value
        : null
    );
    /// <summary>Attempts to read one cell.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="value">The cell's value on success; otherwise the carrier holding no case.</param>
    /// <returns><see langword="true"/> when the row holds the cell.</returns>
    public bool TryRead(int rowOrdinal, CellKey key, out CellValue value) {
        Admit(rowOrdinal: rowOrdinal);
        if (
            TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        ) &&
            BitWords.Contains(
            index: slot,
            words: m_presence
        )
        ) {
            value = ValueAt(
                layout: m_layout[rowOrdinal],
                slot: slot
            );

            return true;
        }

        value = default;

        return false;
    }
    /// <summary>Attempts to read the cell at one position of a row — a pile position on an ordered row, a cell
    /// ordinal on a lattice, a ring slot, or a declaration position on an ordinary keyed row.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="position">The position within the row.</param>
    /// <param name="value">The cell's value on success; otherwise the carrier holding no case.</param>
    /// <returns><see langword="true"/> when the position holds a cell.</returns>
    /// <exception cref="InvalidOperationException">The row belongs to a pool; use a handle or held-cell cursor.</exception>
    public bool TryReadAt(int rowOrdinal, int position, out CellValue value) {
        Admit(rowOrdinal: rowOrdinal);
        RequirePositionalRow(rowOrdinal: rowOrdinal);
        if (
            TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) &&
            (((uint)position) < ((uint)HashCellExtent(layout: layout))) &&
            BitWords.Contains(
            index: CellSlotAt(layout: layout, position: position),
            words: m_presence
        )
        ) {
            value = ValueAt(
                layout: layout,
                slot: CellSlotAt(layout: layout, position: position)
            );

            return true;
        }

        value = default;

        return false;
    }
    /// <summary>Visits the next held cell in ascending storage-slot order, skipping absent cells.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="cursor">Start at zero. On success, advances past the returned cell; on exhaustion, stays at the scan extent.</param>
    /// <param name="key">The held cell's key, or the invalid default on exhaustion or an invalid row.</param>
    /// <returns><see langword="true"/> when another held cell exists.</returns>
    /// <remarks>Visits every stored row shape without allocating or minting names. Ring traversal uses physical
    /// slot order; <see cref="ReadWord(int, in ArenaTime, Span{long}, int)"/> supplies chronological history instead.
    /// Structural edits and relayout invalidate an active cursor; snapshot keys before changing membership.</remarks>
    public bool TryNextCell(int rowOrdinal, ref int cursor, out CellKey key) {
        Admit(rowOrdinal: rowOrdinal);

        return TryNextSlot(
            cursor: ref cursor,
            key: out key,
            rowOrdinal: rowOrdinal,
            slot: out _
        );
    }
    /// <summary>Visits the next held cell exactly as <see cref="TryNextCell"/> does and reads its live number from the
    /// slot the walk found, the answer <see cref="TryReadLiveNumber"/> gives for the returned key without resolving
    /// that key back to its slot.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="cursor">Start at zero; advances as <see cref="TryNextCell"/>'s does.</param>
    /// <param name="time">The clocks the traits are evaluated against.</param>
    /// <param name="key">The held cell's key, or the invalid default on exhaustion.</param>
    /// <param name="value">The held cell's live raw value, or zero on exhaustion.</param>
    /// <returns><see langword="true"/> when another held cell exists; a <see cref="CellKind.Text"/> or
    /// <see cref="CellKind.Vector"/> row holds no number and answers <see langword="false"/> at once.</returns>
    public bool TryNextLiveNumber(int rowOrdinal, ref int cursor, in ArenaTime time, out CellKey key, out long value) {
        Admit(rowOrdinal: rowOrdinal);
        value = 0L;
        if ((((uint)rowOrdinal) < ((uint)m_layout.RowCount)) && (m_layout[rowOrdinal].Kind is (CellKind.Text or CellKind.Vector))) {
            key = default;
            return false;
        }
        if (!TryNextSlot(cursor: ref cursor, key: out key, rowOrdinal: rowOrdinal, slot: out var slot)) {
            return false;
        }
        value = LiveNumberAt(key: key, rowOrdinal: rowOrdinal, slot: slot, time: in time);
        return true;
    }
    // How many positions of a stored row the held-cell walk reaches: a member row's members, else its capacity.
    private int HeldExtent(int rowOrdinal) => (((m_layout[rowOrdinal].Shape is RowShape.Keyed or RowShape.Ordered) && !m_catalog.IsPoolRow(rowOrdinal: rowOrdinal))
        ? (int)m_memberCounts[rowOrdinal] : m_layout[rowOrdinal].CellCapacity);
    // The one held-cell walk: the next held slot of a row and the key it answers to.
    private bool TryNextSlot(int rowOrdinal, ref int cursor, out CellKey key, out int slot) {
        key = default;
        slot = -1;
        if ((((uint)rowOrdinal) >= ((uint)m_layout.RowCount)) || !m_layout[rowOrdinal].IsStored) {
            cursor = 0;
            return false;
        }
        ref readonly var layout = ref m_layout[rowOrdinal];
        var extent = HeldExtent(rowOrdinal: rowOrdinal);
        if (UsesLinks(layout: layout)) {
            if ((cursor < 0) || (cursor >= extent)) { cursor = extent; return false; }
            slot = CellSlotAt(layout: layout, position: cursor++);
            key = KeyAtSlot(layout: layout, slot: slot);
            return key.IsValid;
        }
        var position = Math.Max(val1: 0, val2: cursor);
        var end = (layout.CellStart + extent);

        while (position < extent) {
            slot = BitWords.NextMember(end: end, from: CellSlotAt(layout: layout, position: position), words: m_presence);
            if (slot < 0) {
                break;
            }
            position = (slot - layout.CellStart);
            key = KeyAtSlot(layout: in layout, slot: slot);
            position++;
            if (key.IsValid) {
                cursor = position;
                return true;
            }
        }
        cursor = extent;
        slot = -1;
        return false;
    }

    // The key a stored slot answers to: a lattice cell's key (its ordinal's decimal spelling), a ring slot's
    // positional key, or the member key a keyed, ordered, or pool row holds there — the invalid default for a slot no
    // member holds.
    /// <summary>Appends every key whose cell in any of <paramref name="rows"/> the open scopes touched: a cell whose
    /// value, clock or presence was written, and a key that joined or left one of those rows. A key touched more
    /// than once is appended more than once, in journal order. The keyed-row form of
    /// <see cref="CollectOpenLaneOrdinals"/>.</summary>
    /// <param name="rows">The keyed rows' catalog ordinals.</param>
    /// <param name="keys">The list the touched keys are appended to.</param>
    /// <param name="ignoreOrder">Whether the caller follows only the rows' numbers by key, not their order: a write to a
    /// member's links or a row's ends names nothing then, since every key that joined or left wrote its own slot's
    /// member key.</param>
    /// <returns><see langword="false"/> when the open scopes changed one of those rows in a way no key describes (its
    /// order unless <paramref name="ignoreOrder"/> holds, a cursor, its reservation, a drawn mask), so every cell of
    /// them is taken as touched; what was appended before the answer is then incomplete.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keys"/> is <see langword="null"/>.</exception>
    public bool TryCollectOpenKeys(ReadOnlySpan<int> rows, List<CellKey> keys, bool ignoreOrder = false) {
        Admit(rows: rows);
        ArgumentNullException.ThrowIfNull(argument: keys);
        if (rows.IsEmpty) { return true; }

        for (var index = 0; (index < m_journal.Length); index++) {
            var entry = m_journal[index];
            var space = ArenaColumns.Space(column: entry.Column);

            if (space is (ArenaIndexSpace.LaneSlot or ArenaIndexSpace.LaneRoster)) { continue; }
            var owner = m_layout.RowOf(column: entry.Column, index: entry.Index);

            if ((owner < 0) || !rows.Contains(value: owner)) { continue; }
            // A member count moves with a member key, whose own entry names the key that joined or left.
            if (entry.Column == ArenaColumn.MemberCount) { continue; }
            if (ignoreOrder && (entry.Column is (ArenaColumn.NextSlot or ArenaColumn.PreviousSlot or ArenaColumn.HeadSlot or ArenaColumn.TailSlot))) { continue; }
            if ((space != ArenaIndexSpace.Cell) || (m_layout[owner].Shape != RowShape.Keyed) ||
                (entry.Column is (ArenaColumn.NextSlot or ArenaColumn.PreviousSlot))) { return false; }
            // A slot whose key was replaced or cleared held the recorded key before the write.
            if ((entry.Column == ArenaColumn.MemberKey) && (entry.Number >= 0L)) { keys.Add(item: m_keys.KeyAt(ordinal: ((int)entry.Number))); }
            if (KeyAtSlot(layout: in m_layout[owner], slot: entry.Index) is { IsValid: true } held) { keys.Add(item: held); }
        }
        return true;
    }
    private CellKey KeyAtSlot(in ArenaRowLayout layout, int slot) {
        var position = (slot - layout.CellStart);

        if (layout.Shape == RowShape.Lattice) {
            _ = m_keys.TryResolveIndex(index: position, key: out var key);

            return key;
        }
        if (layout.Shape == RowShape.Ring) {
            return m_catalog.IndexKey(position: position);
        }

        return ((m_memberKeys[slot] >= 0)
            ? m_keys.KeyAt(ordinal: m_memberKeys[slot])
            : default
        );
    }
    private void RequirePositionalRow(int rowOrdinal) {
        if (m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            throw new InvalidOperationException(message: "Pool rows have identities, not member positions; use a pool handle or TryNextCell.");
        }
    }

    /// <summary>Attempts to read the key at one position of a row — a member position on a slot, keyed, or ordered
    /// row, or a topology cell ordinal on a lattice.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="position">The position within the row.</param>
    /// <param name="key">The key on success; otherwise the invalid default.</param>
    /// <returns><see langword="true"/> when the position carries a key.</returns>
    /// <exception cref="InvalidOperationException">The row belongs to a pool; use a handle or held-cell cursor.</exception>
    public bool TryKeyAt(int rowOrdinal, int position, out CellKey key) {
        Admit(rowOrdinal: rowOrdinal);
        RequirePositionalRow(rowOrdinal: rowOrdinal);
        Visit(lanes: 1L);
        if (TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        )) {
            if (
                (layout.Shape is (RowShape.Slot or RowShape.Keyed or RowShape.Ordered)) &&
                (((uint)position) < ((uint)((layout.Shape == RowShape.Slot)
                ? 1
                : m_memberCounts[rowOrdinal]
            ))) &&
                (m_memberKeys[CellSlotAt(layout: layout, position: position)] is >= 0 and var ordinal)
            ) {
                key = m_keys.KeyAt(ordinal: ordinal);
                return true;
            }
            // A lattice cell's key is its ordinal's decimal spelling, and a cell the row does not hold addresses
            // nothing, exactly as an absent keyed member does.
            if (
                (layout.Shape == RowShape.Lattice) &&
                (((uint)position) < ((uint)HashCellExtent(layout: layout))) &&
                BitWords.Contains(
                index: CellSlotAt(layout: layout, position: position),
                words: m_presence
            )
            ) {
                key = KeyAtSlot(layout: in layout, slot: CellSlotAt(layout: layout, position: position));
                return key.IsValid;
            }
        }

        key = default;

        return false;
    }
    /// <summary>Attempts to resolve a cell key to its cell slot — the offset every interned key of a stored row
    /// has.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="slot">The cell slot on success; otherwise <c>-1</c>.</param>
    /// <returns><see langword="true"/> when the key addresses a slot of the row.</returns>
    public bool TryCellSlot(int rowOrdinal, CellKey key, out int slot) {
        Admit(rowOrdinal: rowOrdinal);
        slot = -1;

        if (((uint)rowOrdinal) >= ((uint)m_layout.RowCount)) {
            return false;
        }

        // Read in place: a row's layout is wide, and this is the path every cell read and write takes.
        ref readonly var layout = ref m_layout[rowOrdinal];

        if (
            !layout.IsStored ||
            !m_keys.TryGetAddress(
            key: key,
            name: out _,
            ordinal: out var ordinal
        )
        ) {
            return false;
        }

        var resolved = m_slotOfKey[rowOrdinal];

        if (resolved.TryGetValue(
            key: ordinal,
            value: out slot
        )) {
            return true;
        }

        if (m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            if (!m_catalog.TryGetPoolSlot(keyOrdinal: ordinal, slot: out var poolSlot) || (((uint)poolSlot) >= ((uint)layout.CellCapacity))) {
                return false;
            }
            slot = (layout.CellStart + poolSlot);
            return true;
        }

        // Positional addresses are derived from their integer and the current layout. Reads leave the member index
        // alone so concurrent readers can resolve a positional key without racing to populate a map.
        var extent = (layout.Shape switch {
            RowShape.Lattice => layout.Topology!.CellCount,
            RowShape.Ring => layout.CellCapacity,
            _ => 0,
        });

        if ((extent == 0) || !m_keys.TryKeyInteger(key: key, integer: out var position) || (((ulong)position) >= ((ulong)extent))) {
            slot = -1;

            return false;
        }

        slot = CellSlotAt(layout: layout, position: ((int)position));
        return true;
    }
    /// <summary>Attempts a numeric write against a row's declared envelope, overflow policy, and symbolic
    /// domain.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="operand">The replacement for a set, or the addend for an add.</param>
    /// <param name="write">Set or add.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write was admitted and stored.</returns>
    public bool TryWrite(int rowOrdinal, CellKey key, long operand, StateWriteKind write, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }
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
        var present = BitWords.Contains(
            index: slot,
            words: m_presence
        );
        var current = (present
            ? m_numbers[slot]
            : ((layout.Shape is (RowShape.Lattice or RowShape.Ring))
                ? layout.Empty
                : 0L
            )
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
            reason = $"row '{row.Name.Value}' cell '{m_keys[key].Value}' {reason}";

            return false;
        }
        if (
            (layout.Kind == CellKind.Bool) &&
            (next is not (0L or 1L))
        ) {
            reason = $"row '{row.Name.Value}' cell '{m_keys[key].Value}' would leave the row's envelope";

            return false;
        }

        StoreNumber(
            next: next,
            previous: current,
            rowOrdinal: rowOrdinal,
            slot: slot
        );

        reason = string.Empty;

        return true;
    }
    /// <summary>Attempts to set one cell to a carried value, whatever its kind.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="value">The value to store; its case must be the row's declared kind.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write was admitted and stored.</returns>
    public bool TryWrite(int rowOrdinal, CellKey key, CellValue value, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }
        if (
            !value.HasValue ||
            !TryRowLayout(
            layout: out var layout,
            rowOrdinal: rowOrdinal
        ) ||
            (value.Kind != layout.Kind)
        ) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' stores {(TryRowLayout(
                layout: out var declared,
                rowOrdinal: rowOrdinal
            )
                ? declared.Kind.ToString()
                : "nothing"
            )}, which a {(value.HasValue
                ? value.Kind.ToString()
                : "valueless"
            )} write does not carry";

            return false;
        }

        return (layout.Kind switch {
            CellKind.Text => TryWriteText(
            key: key,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            text: value.AsText
        ),
            CellKind.Vector => TryWriteVector(
            components: value.AsVector.Span,
            key: key,
            reason: out reason,
            rowOrdinal: rowOrdinal
        ),
            CellKind.Bool => TryWrite(
            key: key,
            operand: (value.AsBool
                    ? 1L
                    : 0L
                ),
            reason: out reason,
            rowOrdinal: rowOrdinal,
            write: StateWriteKind.Set
        ),
            CellKind.Fixed => TryWrite(
            key: key,
            operand: value.AsFixed,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            write: StateWriteKind.Set
        ),
            _ => TryWrite(
            key: key,
            operand: value.AsInt,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            write: StateWriteKind.Set
        ),
        });
    }
    /// <summary>Attempts to set one text cell.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="key">The cell key, resolved by this arena's key table.</param>
    /// <param name="text">The text to store.</param>
    /// <param name="reason">Why the write was refused, or empty on success.</param>
    /// <returns><see langword="true"/> when the write was admitted and stored.</returns>
    public bool TryWriteText(int rowOrdinal, CellKey key, string text, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        if (!TryWritableSlot(
            key: key,
            reason: out reason,
            rowOrdinal: rowOrdinal,
            slot: out var slot
        )) {
            return false;
        }

        if (m_layout[rowOrdinal].Kind != CellKind.Text) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is not a Text row";

            return false;
        }
        if ((text?.Length ?? 0) > StateCapacity.MaxTextValueLength) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' cell '{m_keys[key].Value}' would store {text!.Length} characters, past the {StateCapacity.MaxTextValueLength}-character limit";

            return false;
        }

        WriteReference(
            column: ArenaColumn.Text,
            index: slot,
            value: (text ?? string.Empty)
        );
        WriteNumber(
            column: ArenaColumn.Presence,
            index: slot,
            value: 1L
        );

        reason = string.Empty;

        return true;
    }

    private StateRow DocumentRow(int rowOrdinal) => m_rows[m_catalog.Descriptors[rowOrdinal].LaneOrdinal];
    private string RowName(int rowOrdinal) => ((((uint)rowOrdinal) < ((uint)m_layout.RowCount))
        ? m_catalog.Descriptors[rowOrdinal].Name
        : rowOrdinal.ToString()
    );
    private bool TryRowLayout(int rowOrdinal, out ArenaRowLayout layout) {
        if (((uint)rowOrdinal) < ((uint)m_layout.RowCount)) {
            layout = m_layout[rowOrdinal];

            return layout.IsStored;
        }

        layout = default;

        return false;
    }
    private bool TryWritableSlot(int rowOrdinal, CellKey key, out int slot, out string reason) {
        slot = -1;

        if (((uint)rowOrdinal) >= ((uint)m_layout.RowCount)) {
            reason = $"row ordinal '{rowOrdinal}' is not in the arena";

            return false;
        }

        ref readonly var layout = ref m_layout[rowOrdinal];

        if ((m_poolMutationDepth == 0) && m_catalog.IsPoolRow(rowOrdinal: rowOrdinal)) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is owned by a state pool";
            return false;
        }

        if (layout.HostOwned) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is host-owned; its facet serves it and no rule writes it";

            return false;
        }
        if (layout.Lane != StateLane.Document) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is a {layout.Lane} lane slot, which is written by participant ordinal";

            return false;
        }
        if (layout.IsDerivedBoard) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is a derived board — write its token row instead";

            return false;
        }
        if (layout.Shape == RowShape.Ring) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' is a ring, which is only pushed";

            return false;
        }
        if (!TryCellSlot(
            key: key,
            rowOrdinal: rowOrdinal,
            slot: out slot
        )) {
            reason = MissingCellReason(row: RowName(rowOrdinal: rowOrdinal), key: (m_keys.TryGetName(key: key, name: out var missing) ? missing.Value : "?"));

            return false;
        }
        if (
            m_keys.TryGetName(
            key: key,
            name: out var name
        ) &&
            !StateReservedCells.TryValidateReservedCell(
            key: name,
            reason: out var reservedReason,
            row: DocumentRow(rowOrdinal: rowOrdinal)
        )
        ) {
            reason = $"row '{RowName(rowOrdinal: rowOrdinal)}' cell '{name.Value}' {reservedReason}";
            slot = -1;

            return false;
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Returns the refusal for removing a cell a row does not hold. The key table is shared by every row,
    /// so a door that cannot resolve a key name answers with this same text rather than one that says whether any
    /// row ever minted the name.</summary>
    /// <param name="row">The row's name.</param>
    /// <param name="key">The key as the caller spelled it.</param>
    /// <returns>The refusal text.</returns>
    public static string MissingCellReason(string row, string key) => $"row '{row}' holds no cell '{key}'; a write never mints a key";
    // The one slot reader. A vector case aliases the arena's own storage; ArenaExport copies it instead, because an
    // exported row outlives the arena it was read from.
    private CellValue ValueAt(in ArenaRowLayout layout, int slot) => (layout.Kind switch {
        CellKind.Text => CellValue.Text(value: m_texts?[slot]),
        CellKind.Vector => CellValue.Vector(components: VectorMemory(
            layout: layout,
            slot: slot
        )),
        _ => CellValue.FromNumber(
            kind: layout.Kind,
            raw: m_numbers[slot]
        ),
    });
    private void StoreNumber(int rowOrdinal, int slot, long previous, long next) {
        WriteNumber(
            column: ArenaColumn.Number,
            index: slot,
            value: next
        );
        WriteNumber(
            column: ArenaColumn.Presence,
            index: slot,
            value: 1L
        );
        RecomputeDependents(
            next: next,
            previous: previous,
            rowOrdinal: rowOrdinal,
            slot: slot
        );
    }
}
