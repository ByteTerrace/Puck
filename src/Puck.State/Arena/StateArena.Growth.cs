using Puck.Maths;

namespace Puck.State;

// How a row's room changes after the arena is built. The invariant:
//
// - A step changes one row's placement (ArenaPlacementStep): its CellStart, CellCapacity, room and VectorByteStart,
//   and where the cell and vector sections end. Every other row keeps its slots, its generation and its storage.
// - A row grows in place into its own room, or past it when it ends where the sections end; otherwise it moves to the
//   ends of the sections and its old slots become a gap no row owns. A shrink keeps the room. A gap is reclaimed only
//   when a layout is built whole again (a checkpoint restore).
// - What reads a slot of the moved row follows it: the arena's cell, key, presence and vector storage is copied, and
//   the journal (below the entry being rewound), the change window and the undo groups holding the row re-address
//   only that row's entries through one IArenaEntryMap. Row-local column buffers are indexed from the row's own start
//   and only resize.
// - A shrink drops the positions past the row's new capacity, and each holder resolves an entry the map drops: the
//   journal never holds one (it throws), the change window reports the row opaque, and an undo group's turns can no
//   longer all be restored, so the group loses them (ArenaUndoGroup.Lose). No holder keeps a position no row owns.
// - Inside a scope a step is journalled with the placement it left (ArenaJournal.RecordPlacement), and a rewind puts
//   that placement back through the same step, so a rewind restores exactly: every later step was rewound first, so
//   the slots it left are still a gap or the section's end. A placement change outside a scope is never rewound by
//   the journal; an undo turn retains the capacity alone and resizes the row wherever it stands.
// - Nothing outside the storage reads a physical offset: the state hash folds rows logically and retained turns by
//   row and position, and checkpoints carry the compact placement (ArenaLayout.Compact).
//
// PlaceRow is the one door that enforces it: the only caller of ArenaLayout.Place on a layout an arena stores (a scope
// restore checks its image against a detached copy first), and the only code that moves a row's storage after the
// arena is built.
//
// Admission is a function of logical state and input only. A live arena whose rows grew in place and its compact
// restored twin hold the same state in different placements, so anything placement decides (whether a growth moves,
// the gaps, which row ends a section) must never decide what a tick admits, or replay from a checkpoint diverges. A
// reservation is therefore priced (ArenaReservation.Price, PriceOf) from the rows it changes, their capacities and
// declarations and the entries the arena records, as the dearest way the change can run wherever the rows sit, so
// the price is never below the work for any reservation (CommitReservation checks it in a debug build), and
// the host's budget reads only the committed prices (PriceCharged). The door that changes the room chooses the account
// the price is charged to (ArenaReservation.Account): play's growth, or the host's own work (a restore of a scope, a
// checkpoint or an undo turn, and play's doors inside Administer), so that work never draws on what play may spend in its
// tick. The work the storage actually performed
// (WorkOf, ReservationWorkCharged) is measurement for the calibration bench and is computed only where the storage
// moves, so the admission path cannot read it. CommitReservation is the one door a reservation changes the arena's room
// through, and it refuses one that was not admitted.
public sealed partial class StateArena {
    /// <summary>How many times the arena's backing storage is copied, at most, for each cell slot or vector byte a
    /// change of room adds to the end of a section. Storage grows by doubling from a construction slack of a quarter of
    /// the built sections, so the copies a resize makes are charged ahead, to the steps whose growth makes it due.</summary>
    public const int BackingCopiesPerSlot = 5;

    private int m_restoreJournalLimit = -1;
    // The component bytes of the vector rows that are not pool rows, which StateCapacity.MaxVectorSectionBytes bounds.
    private long m_vectorSectionBytes;

    /// <summary>Reserves room for a compound member operation before it changes membership.</summary>
    /// <param name="rowOrdinal">The row ordinal.</param>
    /// <param name="required">The required member count.</param>
    /// <param name="reason">The refusal reason.</param>
    public bool TryReserveCells(int rowOrdinal, int required, out string reason) {
        Admit(rowOrdinal: rowOrdinal);
        reason = string.Empty;
        if ((required < 0) || ((uint)rowOrdinal >= (uint)m_layout.RowCount)) { reason = "Invalid row reservation."; return false; }
        if (required <= m_layout[rowOrdinal].CellCapacity) { return true; }
        if (!m_layout[rowOrdinal].HasColumn(column: ArenaColumn.CellCapacity) || (required > DocumentRow(rowOrdinal: rowOrdinal).CellCeiling)) {
            reason = "destination zone is full";
            return false;
        }
        return TryGrowRow(rowOrdinal: rowOrdinal, required: required, name: default, reason: out reason);
    }
    /// <summary>Gets or sets the host's deterministic admission of a proposed storage reservation, which it holds
    /// against the ceiling of the reservation's account (<see cref="ArenaReservation.Account"/>). A null result admits
    /// it; a reason refuses it before keys, cells or the journal change. With no admission set, neither account has a
    /// ceiling beyond the arena's own memory and journal ceilings.</summary>
    public Func<ArenaReservation, string?>? GrowthAdmission { get; set; }
    /// <summary>Gets the growth units the arena's storage performed changing reservations, rewinds included: what the
    /// cells and components it copied, cleared and re-addressed cost where its rows actually sat. It depends on the
    /// arena's storage history, so it is measurement only (what <c>puck bench rules</c> times growth against) and never
    /// decides an admission; <see cref="PriceCharged"/> does.</summary>
    public long ReservationWorkCharged { get; private set; }
    // The committed prices, one total per ArenaAccount.
    private readonly long[] m_priceCharged = new long[(int)ArenaAccount.Administrative + 1];

    /// <summary>Returns the sum of the prices (<see cref="ArenaReservation.Price"/>) of every reservation this arena
    /// has committed to an account: what a host holds that account's admission against.</summary>
    /// <param name="account">The account to read.</param>
    /// <returns>The growth units charged to <paramref name="account"/>. It is a function of logical state and input
    /// alone, so an arena and its compact restored twin advance it alike for the same writes.</returns>
    public long PriceCharged(ArenaAccount account) => m_priceCharged[(int)account];

    // The account play's doors (a write or mint that grows a row, an import) charge: play's, unless a host administers.
    private ArenaAccount m_changeAccount = ArenaAccount.Play;

    /// <summary>Charges every change of room play's doors make (a write or mint that grows a row, a row load) to the
    /// administrative account until the returned scope is disposed. A host opens one while it does what is not a step of
    /// play: replaying a recovered journal tail, which play admitted once already over many ticks, or applying an edit
    /// while the world stands. Play's account, and what play may spend in its next tick, are then unchanged by it.</summary>
    /// <returns>The scope, whose disposal restores the account in force when it opened; scopes nest.</returns>
    public AdministrativeScope Administer() {
        var scope = new AdministrativeScope(arena: this, previous: m_changeAccount);

        m_changeAccount = ArenaAccount.Administrative;
        return scope;
    }

    /// <summary>A span during which play's changes of room are charged to the administrative account
    /// (<see cref="Administer"/>).</summary>
    public readonly struct AdministrativeScope : IDisposable {
        private readonly StateArena? m_arena;
        private readonly ArenaAccount m_previous;

        internal AdministrativeScope(StateArena arena, ArenaAccount previous) => (m_arena, m_previous) = (arena, previous);

        /// <summary>Restores the account that was in force when the scope opened.</summary>
        public void Dispose() {
            if (m_arena is not null) { m_arena.m_changeAccount = m_previous; }
        }
    }

    // The fixed work of one row's change of room: each column buffer resizes the row's own values, and the row's
    // record, generation and pool addresses move.
    private static long StepWork => (ArenaColumns.All.Length + 8L);

    private int GrowthCapacity(int rowOrdinal, int required) {
        var ceiling = DocumentRow(rowOrdinal: rowOrdinal).CellCeiling;
        if (required > ceiling) { throw new InvalidOperationException(message: $"row growth exceeds its {ceiling}-cell ceiling"); }
        var capacity = Math.Max(val1: 1, val2: m_layout[rowOrdinal].CellCapacity);
        while (capacity < required) { capacity = Math.Min(val1: ceiling, val2: capacity * 2); }
        return capacity;
    }

    private bool TryGrowRow(int rowOrdinal, int required, CellName name, out string reason) {
        try {
            var reservation = PlanReservation(changes: [(rowOrdinal, GrowthCapacity(rowOrdinal: rowOrdinal, required: required))]);
            var keyBytes = name == default || m_keys.ContainsLocal(name: name) ? 0L : CellKeyTable.EntryBytes(name: name);
            if (!AdmitReservation(reservation: reservation, additionalBytes: keyBytes, reason: out reason)) { return false; }
            CommitReservation(reservation: reservation);
            return true;
        } catch (InvalidOperationException exception) {
            reason = exception.Message;
            return false;
        }
    }

    // Plans changes of room against the layout as it stands, each step starting from where the steps before it left
    // the row and the sections. A restore is charged to the administrative account; play's change to the account in
    // force (Administer). A change to the capacity a row already has is no step.
    private ArenaReservation PlanReservation(ReadOnlySpan<(int Row, int Capacity)> changes, bool restores = false) {
        var steps = new List<ArenaPlacementStep>(capacity: changes.Length);
        var (cells, vectors) = (m_layout.CellSlotCount, m_layout.VectorByteCount);

        foreach (var (row, capacity) in changes) {
            var current = m_layout.PlacementOf(row: row);

            for (var index = (steps.Count - 1); (index >= 0); index--) {
                if (steps[index].Row == row) { current = steps[index].To; break; }
            }
            current = current with { CellSlotCount = cells, VectorByteCount = vectors };
            if (capacity == current.CellCapacity) { continue; }
            var step = m_layout.Plan(current: current, capacity: capacity);

            steps.Add(item: step);
            (cells, vectors) = (step.To.CellSlotCount, step.To.VectorByteCount);
        }
        var planned = steps.ToArray();

        return new ArenaReservation(layout: m_layout, steps: planned, bytes: m_layout.BytesAfter(steps: planned), price: PriceOf(steps: planned),
            account: (restores ? ArenaAccount.Administrative : m_changeAccount), restores: restores);
    }

    // The price of a reservation's steps (see the invariant above), priced together so it is never below the work
    // they perform (WorkOf) wherever the rows stand: each step at the dearest way it can run, whatever the steps
    // before it changed. A growth is priced as a move to the ends of the sections, which copies the kept cells, owns
    // and writes the new room, re-addresses every recorded entry and adds the whole new room to the sections; growing
    // in place, into the row's own room or at a section's end, costs less on every term. A shrink keeps the row's
    // room, so it never moves and is priced as itself. Each step re-addresses the entries recorded before it, and
    // every step leaves one more as it lands: its placement in the scope's journal, or outside a scope the entry an
    // executing undo pass retains. An undo group holding a step's row resizes its segments to the share it holds
    // then, which the steps before it may have raised, so every step is priced at the peak share the group holds
    // while the reservation lands (PeakUndoShares). Nothing here reads where a row's slots stand.
    private long PriceOf(ReadOnlySpan<ArenaPlacementStep> steps) {
        var shares = PeakUndoShares(steps: steps);
        var scoped = (m_journal.Scopes > 0);
        var price = 0L;

        for (var index = 0; (index < steps.Length); index++) {
            ref readonly var step = ref steps[index];
            var (row, from, to) = (step.Row, (long)step.From.CellCapacity, (long)step.To.CellCapacity);
            var grows = (to > from);
            var recorded = (index + 1L);
            var undo = UndoWorkOf(row: row, remaps: true, shares: shares, added: (scoped ? 0L : recorded));

            price = checked(price + StepCost(row: row, from: from, to: to, moves: grows, cellGain: (grows ? to : 0L), journal: (m_journal.Length + (scoped ? recorded : 0L)), undo: undo));
        }
        return price;
    }
    // The work one step performed where the row actually stood, charged as PlaceRow moves the storage: measurement only.
    private long WorkOf(in ArenaPlacementStep step) => StepCost(row: step.Row, from: step.From.CellCapacity, to: step.To.CellCapacity, moves: step.Moves,
        cellGain: Math.Max(val1: 0L, val2: ((long)step.To.CellSlotCount - step.From.CellSlotCount)), journal: JournalRemapLength,
        undo: UndoWorkOf(row: step.Row, remaps: Remaps(step: step)));

    // The growth units of one row's change of room from capacity `from` to `to`: what the row's cells and components
    // cost to copy or clear and to own, the reindex of a move, the entries a move or a shrink re-addresses (`journal`
    // of the scope's journal and the open change window's), the undo work of the groups holding the row (`undo`), and
    // the step's share of the backing copies its growth of the sections makes due (BackingCopiesPerSlot): `cellGain`
    // slots and as many components of each. PriceOf and WorkOf are the same cost read at two placements, so they
    // cannot drift.
    private long StepCost(int row, long from, long to, bool moves, long cellGain, long journal, long undo) {
        var dimensions = (long)m_layout[row].Dimensions;
        var remaps = (moves || (to < from));
        var entries = (undo + (remaps ? (journal + m_windowEntries.Count) : 0L));
        long cells;
        long components;

        if (moves) {
            // The old slots are released and the new ones owned, written and reindexed.
            cells = (from + (3L * to));
            components = (to * dimensions);
        } else {
            cells = (2L * Math.Abs(value: (to - from)));
            components = (Math.Max(val1: 0L, val2: (to - from)) * dimensions);
        }
        return checked((((StepWork + (8L * (cells + (BackingCopiesPerSlot * cellGain)))) + (2L * (components + (BackingCopiesPerSlot * cellGain * dimensions)))) + entries));
    }
    // The growth units of building a whole layout's storage anew, as a checkpoint restore does: every cell slot and
    // vector byte written, every row reindexed, and every recorded entry re-addressed. A replacement is compact, so its
    // slot and byte counts are its rows' capacities summed: its price and the work installing it performs are this
    // one figure.
    private long WholeCost(ArenaLayout layout) {
        var entries = (long)(JournalRemapLength + m_windowEntries.Count);

        if (m_undo is not null) {
            foreach (var group in m_undo.Values) { entries += group.EntryCount; }
        }
        return checked((((8L * layout.CellSlotCount) + (2L * layout.VectorByteCount)) + ((long)layout.RowCount * StepWork)) + entries);
    }

    // Every refusal here reads the arena's storage as a whole, so each reaches the headroom watch: the byte total
    // through FitsCeilings, the others through RefuseHeadroom. A planned reservation is judged by the rows it changes
    // and the totals the arena keeps; a whole layout (a checkpoint restore) by every row. The additional bytes and
    // names are what the change brings beside its room (a minted key, an import's or a checkpoint's final keys and
    // visibility less what the arena holds now), so the totals judged are the ones the arena will hold. Only an
    // admitted reservation commits (CommitReservation).
    private bool AdmitReservation(ArenaReservation reservation, long additionalBytes, out string reason, int additionalKeys = 0) {
        var fits = FitsCeilings(bytes: ((((reservation.Bytes + m_declarationVisibilityBytes) + m_visibilityBytes) + m_keys.Bytes) + additionalBytes), keys: (m_keys.Count + additionalKeys));
        var vectorBytes = ((reservation.Replacement is { } whole) ? VectorSectionBytes(layout: whole) : m_vectorSectionBytes);

        if (reservation.Replacement is not null) {
            for (var ordinal = 0; ordinal < reservation.Layout.RowCount; ordinal++) {
                if (!TryAdmitVectorRow(capacity: reservation.CellCapacity(rowOrdinal: ordinal), reason: out reason, row: ordinal)) { return false; }
            }
        } else {
            foreach (var step in reservation.Steps) {
                if (!TryAdmitVectorRow(capacity: step.To.CellCapacity, reason: out reason, row: step.Row)) { return false; }
                vectorBytes += VectorSectionShare(capacity: (step.To.CellCapacity - step.From.CellCapacity), row: step.Row);
            }
        }
        if (vectorBytes > StateCapacity.MaxVectorSectionBytes) {
            RefuseHeadroom();
            reason = $"Vector storage reaches {vectorBytes} bytes, past the {StateCapacity.MaxVectorSectionBytes}-byte section ceiling.";
            return false;
        }
        if (!fits) {
            reason = $"arena growth exceeds the {ArenaCapacity.MaxBytes}-byte ceiling";
            return false;
        }
        if ((m_undo is not null) && (UndoBytesAfter(reservation: reservation) > ArenaCapacity.MaxJournalBytes)) {
            RefuseHeadroom();
            reason = $"arena growth exceeds the {ArenaCapacity.MaxJournalBytes}-byte retained journal ceiling";
            return false;
        }
        // A reservation that changes no room costs nothing, so its host has nothing to judge; its totals still pass here.
        reason = (reservation.IsEmpty ? null : GrowthAdmission?.Invoke(reservation)) ?? string.Empty;
        if (reason.Length != 0) {
            RefuseHeadroom();
            return false;
        }
        reservation.Admit();
        return true;
    }
    private bool TryAdmitVectorRow(int row, int capacity, out string reason) {
        var bytes = VectorSectionShare(capacity: capacity, row: row);

        if (bytes > StateCapacity.MaxVectorRowBytes) {
            RefuseHeadroom();
            reason = $"State row '{row}' reserves {bytes} vector bytes, past the {StateCapacity.MaxVectorRowBytes}-byte row ceiling.";
            return false;
        }
        reason = string.Empty;
        return true;
    }
    // A row's part of the vector section at a capacity: its components, unless it stores none or is a pool row.
    private long VectorSectionShare(int row, long capacity) {
        ref readonly var layout = ref m_layout[row];

        return ((!layout.IsStored || (layout.Kind != CellKind.Vector) || m_catalog.IsPoolRow(rowOrdinal: row)) ? 0L : (capacity * layout.Dimensions));
    }
    private long VectorSectionBytes(ArenaLayout layout) {
        var bytes = 0L;

        for (var row = 0; (row < layout.RowCount); row++) { bytes += VectorSectionShare(capacity: layout[row].CellCapacity, row: row); }
        return bytes;
    }

    // The one door a reservation changes the arena's room through (see the invariant above): it lands only an admitted
    // reservation, once, on the layout it was planned against, and charges its price, which is never below the work
    // landing it performs, to its account. A whole replacement installs the new layout; a change's steps are journalled
    // inside a scope, or marked as a committed change outside one, whichever account pays; a restore's caller marks
    // every row it rewrites itself.
    private void CommitReservation(ArenaReservation reservation) {
        reservation.Consume(layout: m_layout);
        var work = ReservationWorkCharged;

        m_priceCharged[(int)reservation.Account] = checked(m_priceCharged[(int)reservation.Account] + reservation.Price);
        if (reservation.Replacement is { } whole) {
            InstallLayout(next: whole);
        } else {
            foreach (var step in reservation.Steps) {
                if (!reservation.Restores) {
                    if (m_journal.Scopes > 0) { m_journal.RecordPlacement(previous: step.From); }
                    else { MarkOutOfScope(previous: new ArenaJournalEntry(Column: ArenaColumn.CellCapacity, Index: step.Row, Number: step.From.CellCapacity, Reference: null)); }
                }
                PlaceRow(step: step);
            }
        }
        System.Diagnostics.Debug.Assert(condition: ((ReservationWorkCharged - work) <= reservation.Price), message: "A reservation's price fell below the work landing it performed.");
    }
    // A journalled change of room rewound: the row goes back to the placement it left.
    private void RestorePlacement(ArenaRowPlacement previous) => PlaceRow(step: new ArenaPlacementStep(From: m_layout.PlacementOf(row: previous.Row), To: previous));
    // The one door a row's placement changes through once the arena is built (see the invariant above). It charges
    // the work the step performs where the row stands (WorkOf), which is measurement and never admission.
    private void PlaceRow(in ArenaPlacementStep step) {
        var work = WorkOf(step: step);
        var (from, to) = (step.From, step.To);
        var row = step.Row;
        var dimensions = m_layout[row].Dimensions;
        var kept = Math.Min(val1: from.CellCapacity, val2: to.CellCapacity);
        var shareBefore = UndoRowShareOf(row: row);

        EnsureBacking(cells: to.CellSlotCount, vectorBytes: to.VectorByteCount);
        if (step.Moves) {
            m_numbers.AsSpan(start: from.CellStart, length: kept).CopyTo(destination: m_numbers.AsSpan(start: to.CellStart));
            m_memberKeys.AsSpan(start: from.CellStart, length: kept).CopyTo(destination: m_memberKeys.AsSpan(start: to.CellStart));
            for (var position = 0; (position < kept); position++) {
                SetBit(words: m_presence, index: (to.CellStart + position), value: BitWords.Contains(words: m_presence, index: (from.CellStart + position)));
            }
            if (dimensions > 0) {
                m_vectors.AsSpan(start: from.VectorByteStart, length: (kept * dimensions)).CopyTo(destination: m_vectors.AsSpan(start: to.VectorByteStart));
                for (var position = 0; (position < kept); position++) { InvalidateVectorNorm(slot: (to.CellStart + position)); }
            }
            ReleaseCells(start: from.CellStart, count: from.CellCapacity);
        } else if (to.CellCapacity < from.CellCapacity) {
            ReleaseCells(start: (to.CellStart + to.CellCapacity), count: (from.CellCapacity - to.CellCapacity));
        }
        if (Remaps(step: step)) { RemapRowEntries(row: row, map: new ArenaRowStepMap(from: from.CellStart, kept: kept, length: from.CellCapacity, to: to.CellStart)); }
        AcquireCells(count: (to.CellCapacity - kept), dimensions: dimensions, start: (to.CellStart + kept), vectorStart: (to.VectorByteStart + (kept * dimensions)));
        m_layout.Place(step: step);
        m_vectorSectionBytes += VectorSectionShare(capacity: (to.CellCapacity - from.CellCapacity), row: row);
        ChangeRowBuffers(row: row);
        ChangeUndoRow(row: row, before: shareBefore, after: UndoRowShareOf(row: row));
        if (step.Moves) { Reindex(rowOrdinal: row, layout: m_layout[row]); }
        if (m_catalog.IsPoolRow(rowOrdinal: row)) { m_poolAddresses = BuildPoolAddresses(catalog: m_catalog, layout: m_layout, occupancy: m_poolOccupancy); }
        BumpRowGeneration(row: row);
        ReservationWorkCharged += work;
        Visit(lanes: work);
    }
    // Slots a row takes hold nothing yet, whatever a row that held them before left there.
    private void AcquireCells(int start, int count, int dimensions, int vectorStart) {
        if (count <= 0) { return; }
        ReleaseCells(count: count, start: start);
        m_numbers.AsSpan(start: start, length: count).Clear();
        if (dimensions > 0) {
            m_vectors.AsSpan(start: vectorStart, length: (count * dimensions)).Clear();
            for (var position = 0; (position < count); position++) { InvalidateVectorNorm(slot: (start + position)); }
        }
    }
    // Slots a row gives up hold no member, so a read by slot finds nothing in a gap.
    private void ReleaseCells(int start, int count) {
        m_memberKeys.AsSpan(start: start, length: count).Fill(value: -1);
        for (var position = 0; (position < count); position++) { SetBit(words: m_presence, index: (start + position), value: false); }
    }
    // Backing storage grows by doubling, so its copies amortize to BackingCopiesPerSlot per added slot. A numeric
    // column's native block grows in place where the allocator can, its new slots zero as an array's would be.
    private void EnsureBacking(int cells, int vectorBytes) {
        if (cells > m_numbers.Length) {
            var length = (int)Math.Min(val1: Array.MaxLength, val2: Math.Max(val1: cells, val2: (2L * m_numbers.Length)));
            var keys = m_memberKeys.Length;

            m_numbers.Resize(length: length);
            m_memberKeys.Resize(length: length);
            m_memberKeys.AsSpan(start: keys).Fill(value: -1);
            m_presence.Resize(length: length.CeilingDivide(divisor: 64));
        }
        if (vectorBytes > m_vectors.Length) {
            Array.Resize(array: ref m_vectors, newSize: (int)Math.Min(val1: Array.MaxLength, val2: Math.Max(val1: vectorBytes, val2: (2L * m_vectors.Length))));
        }
    }
    // The slack a built arena's storage starts with when a row can grow, so the first resizes are paid ahead.
    private static int BackingLength(int used, bool grows) => (grows ? checked(used + Math.Max(val1: 64, val2: (used / 4))) : used);

    // Whether a step re-addresses or drops positions recorded against its row: a move or a shrink does, a growth in
    // place does not.
    private static bool Remaps(in ArenaPlacementStep step) => (step.Moves || (step.To.CellCapacity < step.From.CellCapacity));
    // The journal entries a change of room re-addresses: those below the entry a rewind is restoring, else all.
    private int JournalRemapLength => ((m_restoreJournalLimit >= 0) ? m_restoreJournalLimit : m_journal.Length);
    // A row's recorded entries follow its change of room: the journal below the entry being rewound, the change
    // window, and the retained turns of the undo groups holding the row.
    private void RemapRowEntries(int row, ArenaRowStepMap map) {
        m_journal.Remap(count: JournalRemapLength, map: map);
        RemapWindow(map: map);
        if (m_undo is not null) {
            foreach (var group in m_undo.Values) {
                if (group.Contains(row: row)) { group.Remap(map: map); }
            }
        }
    }
    // The change window's entries follow a change of placement read in the layout as it stood before. A position the
    // change drops leaves the window no record of what its row held, so the window reports the row opaque instead.
    private void RemapWindow<TMap>(TMap map) where TMap : struct, IArenaEntryMap {
        for (var index = (m_windowEntries.Count - 1); (index >= 0); index--) {
            var entry = m_windowEntries[index];

            if (map.TryMap(entry: entry, mapped: out var mapped)) {
                m_windowEntries[index] = mapped;
            } else {
                WindowOpaque(column: entry.Column, index: entry.Index);
                m_windowEntries.RemoveAt(index: index);
            }
        }
    }
    private void ChangeRowBuffers(int row) {
        m_clockSet.ChangeRow(row: row);
        m_nextSlots.ChangeRow(row: row);
        m_previousSlots.ChangeRow(row: row);
        m_headSlots.ChangeRow(row: row);
        m_tailSlots.ChangeRow(row: row);
        m_clockEpochTicks?.ChangeRow(row: row);
        m_clockEpochEngineTicks?.ChangeRow(row: row);
        m_clockY0?.ChangeRow(row: row);
        m_clockV0?.ChangeRow(row: row);
        m_clockSubstepTicks?.ChangeRow(row: row);
        m_behaviors?.ChangeRow(row: row);
        m_texts?.ChangeRow(row: row);
        m_visibilities?.ChangeRow(row: row);
        m_observations?.ChangeRow(row: row);
        m_drawCursors?.ChangeRow(row: row);
        m_phaseSequences?.ChangeRow(row: row);
        m_memberKeysBefore?.ChangeRow(row: row);
        foreach (var buffer in m_changeStamp) { buffer?.ChangeRow(row: row); }
        foreach (var buffer in m_changeDiffers) { buffer?.ChangeRow(row: row); }
        foreach (var buffer in m_windowStamp) { buffer?.ChangeRow(row: row); }
    }

    // Replaces the layout whole (a checkpoint restore, through CommitReservation): every row is placed afresh, gaps
    // reclaimed, and everything that addressed a slot is re-addressed, reset, or resolved as a shrink resolves a
    // dropped position.
    private void InstallLayout(ArenaLayout next) {
        var work = WholeCost(layout: next);
        var previous = m_layout;
        var numbers = m_storage.Buffer<long>(length: BackingLength(grows: next.Grows, used: next.CellSlotCount));
        var keys = m_storage.Buffer<int>(length: numbers.Length);
        keys.GetSpan().Fill(value: -1);
        var presence = m_storage.Buffer<ulong>(length: numbers.Length.CeilingDivide(divisor: 64));
        var vectors = new sbyte[BackingLength(grows: next.Grows, used: next.VectorByteCount)];
        foreach (var row in previous.ColumnRows) {
            ref readonly var source = ref previous[row];
            ref readonly var target = ref next[row];
            if (!source.IsStored) { continue; }
            var count = Math.Min(val1: source.CellCapacity, val2: target.CellCapacity);
            m_numbers.AsSpan(start: source.CellStart, length: count).CopyTo(destination: numbers.AsSpan(start: target.CellStart));
            m_memberKeys.AsSpan(start: source.CellStart, length: count).CopyTo(destination: keys.AsSpan(start: target.CellStart));
            for (var position = 0; position < count; position++) {
                SetBit(words: presence, index: target.CellStart + position, value: BitWords.Contains(words: m_presence, index: source.CellStart + position));
            }
            if (source.Dimensions > 0) {
                m_vectors.AsSpan(start: source.VectorByteStart, length: count * source.Dimensions).CopyTo(destination: vectors.AsSpan(start: target.VectorByteStart));
            }
            if (source.CellStart != target.CellStart) { BumpRowGeneration(row: row); }
        }
        var map = new ArenaLayoutMap(next: next, previous: previous);
        m_journal.Remap(count: JournalRemapLength, map: map);
        RemapWindow(map: map);
        if (m_undo is not null) {
            foreach (var group in m_undo.Values) {
                group.Remap(map: map);
                group.Resize(share: UndoShareOf(catalog: m_catalog, layout: next, rows: group.Rows));
            }
        }
        next.Claim(owner: this);
        m_layout = next;
        // The replaced columns are read for the last time above, so their native blocks are freed here.
        m_storage.Free(held: m_numbers);
        m_storage.Free(held: m_memberKeys);
        m_storage.Free(held: m_presence);
        m_numbers = numbers;
        m_memberKeys = keys;
        m_presence = presence;
        m_vectors = vectors;
        m_vectorNorms = null;
        m_vectorSectionBytes = VectorSectionBytes(layout: next);
        m_clockSet.ChangeLayout(next: next);
        m_nextSlots.ChangeLayout(next: next);
        m_previousSlots.ChangeLayout(next: next);
        m_headSlots.ChangeLayout(next: next);
        m_tailSlots.ChangeLayout(next: next);
        m_clockEpochTicks?.ChangeLayout(next: next);
        m_clockEpochEngineTicks?.ChangeLayout(next: next);
        m_clockY0?.ChangeLayout(next: next);
        m_clockV0?.ChangeLayout(next: next);
        m_clockSubstepTicks?.ChangeLayout(next: next);
        m_behaviors?.ChangeLayout(next: next);
        m_texts?.ChangeLayout(next: next);
        m_visibilities?.ChangeLayout(next: next);
        m_observations?.ChangeLayout(next: next);
        m_drawCursors?.ChangeLayout(next: next);
        m_phaseSequences?.ChangeLayout(next: next);
        foreach (var column in m_changeStamp) { m_storage.Free(held: column); }
        Array.Clear(array: m_changeStamp);
        foreach (var column in m_changeDiffers) { m_storage.Free(held: column); }
        Array.Clear(array: m_changeDiffers);
        m_storage.Free(held: m_memberKeysBefore);
        m_memberKeysBefore = null;
        foreach (var column in m_windowStamp) { m_storage.Free(held: column); }
        Array.Clear(array: m_windowStamp);
        foreach (var entry in m_windowEntries) {
            var stamps = m_windowStamp[(int)entry.Column] ??= ArenaNumberColumn<long>.Of(storage: m_storage, layout: next, column: entry.Column);
            stamps[entry.Index] = m_windowEpoch;
        }
        Array.Clear(array: m_positions);
        for (var row = 0; row < next.RowCount; row++) { Reindex(rowOrdinal: row, layout: next[row]); }
        if (m_catalog.Pools.Count != 0) { m_poolAddresses = BuildPoolAddresses(catalog: m_catalog, layout: next, occupancy: m_poolOccupancy); }
        ReservationWorkCharged += work;
        Visit(lanes: work);
    }
}
