namespace Puck.State;

/// <summary>One retained numeric column position.</summary>
public readonly record struct ArenaNumberImage(ArenaColumn Column, int Index, long Value);
/// <summary>One retained text position.</summary>
public readonly record struct ArenaTextImage(int Index, string Value);
/// <summary>One retained audience position.</summary>
public readonly record struct ArenaVisibilityImage(int Index, StateVisibility Value);
/// <summary>One retained observation position.</summary>
public readonly record struct ArenaObservationImage(int Index, StateObservation Value);
/// <summary>The arena's own continuation, independent of document row serialization.</summary>
public sealed record ArenaSnapshot(int[] Capacities, CellName[] Keys, ArenaNumberImage[] Numbers, ArenaTextImage[] Text,
    ArenaVisibilityImage[] Visibility, ArenaObservationImage[] Observations, sbyte[] Vectors);

public sealed partial class StateArena {
    /// <summary>Captures columns, admitted reservations and key identities at a settled boundary.</summary>
    /// <remarks>Cell positions and vector components are addressed as a freshly built layout over the rows' current
    /// capacities places them, whatever placement the arena's growth left, so a checkpoint carries its state and
    /// never the arena's storage history.</remarks>
    public ArenaSnapshot CaptureSnapshot() {
        AdmitStore();
        if (Journal.Scopes != 0) { throw new InvalidOperationException(message: "Cannot checkpoint an open state transaction."); }
        var capacities = new int[m_layout.RowCount];
        for (var row = 0; row < capacities.Length; row++) { capacities[row] = m_layout[row].CellCapacity; }
        var compact = (m_layout.IsCompact ? m_layout : m_layout.Compact());
        var image = CaptureImage(positions: ImagePositions(layout: m_layout, rows: null), omitDefaults: true).Translate(from: m_layout, to: compact);
        var vectors = new sbyte[compact.VectorByteCount];
        foreach (var row in m_layout.ColumnRows) {
            ref readonly var source = ref m_layout[row];
            if (source.IsStored && (source.Dimensions > 0)) {
                m_vectors.AsSpan(start: source.VectorByteStart, length: (source.CellCapacity * source.Dimensions)).CopyTo(destination: vectors.AsSpan(start: compact[row].VectorByteStart));
            }
        }
        return new ArenaSnapshot(Capacities: capacities, Keys: m_keys.Names.ToArray(), Numbers: image.Numbers,
            Text: image.Text, Visibility: image.Visibility, Observations: image.Observations, Vectors: vectors);
    }

    /// <summary>Restores a captured image over every row of this arena.</summary>
    /// <param name="snapshot">The image <see cref="CaptureSnapshot"/> took of an arena over the same declarations.</param>
    /// <exception cref="InvalidOperationException">A scope is open, or the image does not fit the arena's declarations,
    /// its admission, its values' validation or its relations; the arena is then unchanged.</exception>
    /// <remarks>The restore runs in three phases, so a refusal leaves this arena exactly as it was. First this arena
    /// judges what only it can: the whole compact layout the snapshot restores into, the snapshot's key ledger and its
    /// visibility payloads, together against the totals the arena will hold, and its retained undo and its host's
    /// growth admission (<see cref="GrowthAdmission"/>). Then the image is restored into a detached twin of this arena
    /// and judged there, by the checks every load passes
    /// (<see cref="TryValidateLoad(IReadOnlyList{StateRow}?, out string)"/> and
    /// <see cref="TryValidateRelations(out string)"/>). Only then is it written here, over the same layout and key table
    /// the twin judged, so the write refuses nothing. Every restore installs its compact layout and is charged its price
    /// to the administrative account (<see cref="ArenaAccount.Administrative"/>, <see cref="PriceCharged"/>), whether
    /// or not the arena's rows already sat compactly. A load-time restore into a fresh arena
    /// (<c>WorldStateReader.Restore</c>, as a checkpoint load prepares) happens before any tick and before a host
    /// installs its admission, so there is nothing to admit it against: only the arena's own ceilings judge it. The
    /// restore
    /// rewrites every row as one committed change outside any scope, through the door every such change passes
    /// (<c>MarkOutOfScope</c>): each row is delivered and versioned, an open change window reads it as opaque, and
    /// every undo group loses the turns it holds, since none could be rewound over the replaced state. A caller that
    /// keeps retained turns imports them after the restore (<see cref="TryImportUndoSnapshot"/>).</remarks>
    public void RestoreSnapshot(ArenaSnapshot snapshot) {
        AdmitStore();
        ArgumentNullException.ThrowIfNull(argument: snapshot);
        if ((Journal.Scopes != 0) || (snapshot.Capacities.Length != m_layout.RowCount)) { throw new InvalidOperationException(message: "The checkpoint's arena shape differs from its declarations."); }
        var replacement = AdmitSnapshot(snapshot: snapshot);
        // The twin is judged and dropped here, so its native storage is freed here too.
        using (var twin = new StateArena(catalog: m_catalog, layout: m_layout, section: null, time: default, reason: out var reason, seeded: NoSeeds, declared: m_rows)) {
            if (reason.Length != 0) { throw new InvalidOperationException(message: reason); }
            foreach (var name in m_keys.Names) { _ = twin.m_keys.Intern(name: name); }
            twin.WriteSnapshot(snapshot: snapshot, replacement: twin.AdmitSnapshot(snapshot: snapshot));
            twin.m_poolMutationDepth++;
            try {
                if (!twin.TryValidateLoad(rows: twin.ExportRows(includeGenerated: true), reason: out reason) || !twin.TryValidateRelations(out reason)) { throw new InvalidOperationException(message: reason); }
            } finally { twin.m_poolMutationDepth--; }
        }
        WriteSnapshot(snapshot: snapshot, replacement: replacement);
        var change = BeginOutOfScope();
        for (var row = 0; row < m_layout.RowCount; row++) {
            BumpRowGeneration(row: row);
            MarkOutOfScope(change: change, restored: null, row: row);
        }
    }

    private static readonly HashSet<string> NoSeeds = [];

    // Plans and admits the whole layout a full snapshot restores into: every row placed compactly at the snapshot's
    // capacities, judged with the snapshot's key ledger and visibility payloads against the totals the arena will hold
    // once it is written, never against the payloads it holds now. A restore always installs its replacement, so its
    // admission and price are the same whether the arena's rows sat compactly or not. Nothing changes here.
    private ArenaReservation AdmitSnapshot(ArenaSnapshot snapshot) {
        for (var row = 0; row < snapshot.Capacities.Length; row++) {
            if (snapshot.Capacities[row] != m_layout[row].CellCapacity) { RequireSnapshotCapacity(capacity: snapshot.Capacities[row], row: row); }
        }
        if (!TryJudgeKeys(names: snapshot.Keys, missing: out var missing, keyBytes: out var keyBytes, reason: out var reason)) { throw new InvalidOperationException(message: reason); }
        if ((m_keys.Count + missing) != snapshot.Keys.Length) { throw new InvalidOperationException(message: "The checkpoint's key ledger omits a name the arena holds."); }
        var whole = m_layout.Compact(capacities: snapshot.Capacities);
        if (snapshot.Vectors.Length != whole.VectorByteCount) { throw new InvalidOperationException(message: "The checkpoint's vectors do not fit its reservations."); }
        var reservation = new ArenaReservation(layout: m_layout, steps: [], bytes: whole.Bytes, price: WholeCost(layout: whole), account: ArenaAccount.Administrative, restores: true, replacement: whole);
        if (!AdmitReservation(reservation: reservation, additionalBytes: ((keyBytes - m_keys.Bytes) + (SnapshotVisibilityBytes(snapshot: snapshot) - m_visibilityBytes)), reason: out reason, additionalKeys: missing)) {
            throw new InvalidOperationException(message: reason);
        }
        return reservation;
    }
    // The visibility payload a snapshot leaves the arena holding.
    private static long SnapshotVisibilityBytes(ArenaSnapshot snapshot) {
        var bytes = 0L;

        foreach (var entry in snapshot.Visibility) { bytes += StateVisibilityStorage.RetainedBytes(value: entry.Value); }
        return bytes;
    }

    // The raw write of a snapshot's rows, keys and vectors over its admitted replacement, each position checked
    // against the layout as it is written. Nothing here judges the values together, and on the live arena nothing here
    // refuses: RestoreSnapshot runs this same write on a twin over the same compact layout and key table first, and
    // judged the totals the write leaves before either arena changed.
    private void WriteSnapshot(ArenaSnapshot snapshot, ArenaReservation replacement) {
        // References are cleared where they stand, so a payload in a position the replacement drops is uncharged.
        foreach (var (column, index) in ImagePositions(layout: m_layout, rows: null)) {
            if ((column is ArenaColumn.Text or ArenaColumn.Visibility or ArenaColumn.Observation) && (ReadReferenceRaw(column: column, index: index) is not null)) {
                WriteReferenceRaw(column: column, index: index, value: null);
            }
        }
        CommitReservation(reservation: replacement);
        // The ledger is judged beside the visibility the snapshot leaves, which the write below stores.
        m_importVisibilityBytes = SnapshotVisibilityBytes(snapshot: snapshot);
        try {
            if (!TryRestoreKeys(names: snapshot.Keys, reason: out var reason)) { throw new InvalidOperationException(message: reason); }
        } finally { m_importVisibilityBytes = -1L; }
        foreach (var (column, index) in ImagePositions(layout: m_layout, rows: null)) {
            var row = m_layout.RowOf(column: column, index: index);
            if ((column is not (ArenaColumn.Text or ArenaColumn.Visibility or ArenaColumn.Observation)) && (!ArenaLayout.IsOptional(column: column) || ((row >= 0) && IsMaterialized(column: column, row: row)))) {
                WriteNumberRaw(column: column, index: index, value: column == ArenaColumn.MemberKey ? -1L : 0L);
            }
        }
        foreach (var entry in snapshot.Numbers) {
            RequireSnapshotPosition(column: entry.Column, index: entry.Index);
            if (entry.Column is ArenaColumn.CellCapacity or ArenaColumn.Vector or ArenaColumn.Text or ArenaColumn.Visibility or ArenaColumn.Observation) { throw new InvalidOperationException(message: "The checkpoint carries a nonnumeric column as a number."); }
            RequireImagePosition(layout: m_layout, column: entry.Column, index: entry.Index, number: entry.Value, reference: null, what: "checkpoint");
            var value = entry.Value;
            if (entry.Column == ArenaColumn.MemberKey && value >= 0L) {
                if (!m_keys.TryResolve(snapshot.Keys[(int)value], out var key)) { throw new InvalidOperationException("The checkpoint key did not bind."); }
                value = key.Ordinal;
            }
            WriteNumberRaw(column: entry.Column, index: entry.Index, value: value);
        }
        foreach (var entry in snapshot.Text) {
            RequireSnapshotPosition(column: ArenaColumn.Text, index: entry.Index);
            RequireImagePosition(layout: m_layout, column: ArenaColumn.Text, index: entry.Index, number: 0L, reference: entry.Value, what: "checkpoint");
            WriteReferenceRaw(column: ArenaColumn.Text, index: entry.Index, value: entry.Value);
        }
        foreach (var entry in snapshot.Visibility) {
            RequireSnapshotPosition(column: ArenaColumn.Visibility, index: entry.Index);
            RequireImagePosition(layout: m_layout, column: ArenaColumn.Visibility, index: entry.Index, number: 0L, reference: entry.Value, what: "checkpoint");
            WriteReferenceRaw(column: ArenaColumn.Visibility, index: entry.Index, value: entry.Value);
        }
        foreach (var entry in snapshot.Observations) {
            RequireSnapshotPosition(column: ArenaColumn.Observation, index: entry.Index);
            RequireImagePosition(layout: m_layout, column: ArenaColumn.Observation, index: entry.Index, number: 0L, reference: entry.Value, what: "checkpoint");
            WriteReferenceRaw(column: ArenaColumn.Observation, index: entry.Index, value: entry.Value);
        }
        if (snapshot.Vectors.Length != m_layout.VectorByteCount || Bytes > ArenaCapacity.MaxBytes) { throw new InvalidOperationException(message: "The checkpoint exceeds the admitted arena."); }
        snapshot.Vectors.CopyTo(m_vectors, 0);
        m_vectorNorms = null;
        for (var row = 0; row < m_layout.RowCount; row++) {
            if (m_layout[row].IsStored) { Reindex(rowOrdinal: row, layout: m_layout[row]); }
        }
    }

    // The changes of room a scope restore makes: only its rows' reservations, every other row keeping its room, its
    // slots and its contents. Planned only: the restore itself admits it (RestoreScope).
    private ArenaReservation ScopeReservation(IReadOnlyList<int> capacities, IReadOnlyList<int> rows) {
        var changes = new List<(int Row, int Capacity)>();
        for (var index = 0; index < capacities.Count; index++) {
            var row = rows[index];
            if ((uint)row >= (uint)m_layout.RowCount) { throw new InvalidOperationException("The snapshot names an undeclared row."); }
            if (capacities[index] == m_layout[row].CellCapacity) { continue; }
            RequireSnapshotCapacity(capacity: capacities[index], row: row);
            changes.Add(item: (row, capacities[index]));
        }
        return PlanReservation(changes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: changes), restores: true);
    }
    private void RequireSnapshotCapacity(int row, int capacity) {
        if ((capacity < 0) || (capacity > m_rows[row].CellCeiling) || !m_layout.HasColumn(row: row, column: ArenaColumn.CellCapacity)) {
            throw new InvalidOperationException(message: "The snapshot carries an inadmissible reservation.");
        }
    }

    // The column positions a snapshot carries: with no row set, every position a declared, arena-owned column of a
    // row (or no row) holds; with one, the positions of those rows' declared columns. The full and the scoped
    // snapshot both walk this, for capture and for restore. A cell column is walked row by row in column order, so a
    // gap no row owns is never carried.
    private static IEnumerable<(ArenaColumn Column, int Index)> ImagePositions(ArenaLayout layout, IReadOnlySet<int>? rows) {
        for (var ordinal = 0; (ordinal < ArenaColumns.All.Length); ordinal++) {
            var column = ArenaColumns.All[ordinal];
            if (column is ArenaColumn.CellCapacity or ArenaColumn.Vector) { continue; }
            if (ArenaColumns.Space(column: column) == ArenaIndexSpace.Cell) {
                for (var at = 0; (at < layout.ColumnRows.Length); at++) {
                    var row = layout.ColumnRows[at];
                    var placed = layout[row];
                    if (!placed.IsStored || !Carried(layout: layout, column: column, row: row, rows: rows)) { continue; }
                    for (var position = 0; (position < placed.CellCapacity); position++) { yield return (column, (placed.CellStart + position)); }
                }
                continue;
            }
            for (var index = 0; (index < layout.Size(column: column)); index++) {
                var row = layout.RowOf(column: column, index: index);
                if (((rows is null) && (row < 0)) || ((row >= 0) && Carried(layout: layout, column: column, row: row, rows: rows))) { yield return (column, index); }
            }
        }
    }
    private static bool Carried(ArenaLayout layout, ArenaColumn column, int row, IReadOnlySet<int>? rows) => ((rows is null)
        ? (layout.HasColumn(row: row, column: column) && !layout[row].HostOwned)
        : (rows.Contains(item: row) && layout.HasColumn(row: row, column: column)));

    private readonly record struct ArenaImage(ArenaNumberImage[] Numbers, ArenaTextImage[] Text, ArenaVisibilityImage[] Visibility, ArenaObservationImage[] Observations) {
        // The same image addressed in another placement of the same rows.
        public ArenaImage Translate(ArenaLayout from, ArenaLayout to) => (ReferenceEquals(objA: from, objB: to) ? this : new(
            Numbers: Array.ConvertAll(array: Numbers, converter: entry => (entry with { Index = from.Translate(column: entry.Column, index: entry.Index, next: to) })),
            Text: Array.ConvertAll(array: Text, converter: entry => (entry with { Index = from.Translate(column: ArenaColumn.Text, index: entry.Index, next: to) })),
            Visibility: Array.ConvertAll(array: Visibility, converter: entry => (entry with { Index = from.Translate(column: ArenaColumn.Visibility, index: entry.Index, next: to) })),
            Observations: Array.ConvertAll(array: Observations, converter: entry => (entry with { Index = from.Translate(column: ArenaColumn.Observation, index: entry.Index, next: to) }))
        ));
    }

    // Reads each position into its typed list. A full snapshot omits a number at its column's default, which its
    // restore writes before the image; a scope keeps every number, since its restore checks a complete inventory.
    private ArenaImage CaptureImage(IEnumerable<(ArenaColumn Column, int Index)> positions, bool omitDefaults) {
        var numbers = new List<ArenaNumberImage>();
        var text = new List<ArenaTextImage>();
        var visibility = new List<ArenaVisibilityImage>();
        var observations = new List<ArenaObservationImage>();
        foreach (var (column, index) in positions) {
            switch (column) {
                case ArenaColumn.Text:
                    if (ReadReferenceRaw(column: column, index: index) is string value) { text.Add(item: new(Index: index, Value: value)); }
                    break;
                case ArenaColumn.Visibility:
                    if (ReadReferenceRaw(column: column, index: index) is StateVisibility policy) { visibility.Add(item: new(Index: index, Value: policy)); }
                    break;
                case ArenaColumn.Observation:
                    if (ReadReferenceRaw(column: column, index: index) is StateObservation observation) { observations.Add(item: new(Index: index, Value: observation)); }
                    break;
                default:
                    var raw = ReadNumberRaw(column: column, index: index);
                    if (!omitDefaults || (raw != (column == ArenaColumn.MemberKey ? -1L : 0L))) { numbers.Add(item: new(Column: column, Index: index, Value: raw)); }
                    break;
            }
        }
        return new(Numbers: numbers.ToArray(), Text: text.ToArray(), Visibility: visibility.ToArray(), Observations: observations.ToArray());
    }

    private void RequireSnapshotPosition(ArenaColumn column, int index) {
        if (!Enum.IsDefined(column) || (index < 0) || (index >= m_layout.Size(column: column))) { throw new InvalidOperationException(message: "The checkpoint carries an invalid column position."); }
        var row = m_layout.RowOf(column: column, index: index);
        if ((row >= 0) && (!m_layout.HasColumn(row: row, column: column) || m_layout[row].HostOwned)) { throw new InvalidOperationException(message: "The checkpoint writes an undeclared column."); }
    }

    private void RequireImagePosition(ArenaLayout layout, ArenaColumn column, int index, long number, object? reference, string what) {
        if (!TryAdmitImagePosition(layout: layout, column: column, row: layout.RowOf(column: column, index: index), number: number, reference: reference, reason: out var reason)) {
            throw new InvalidOperationException(message: $"The {what} {reason}.");
        }
    }

    // The one value admission of a raw column position crossing a snapshot boundary. A checkpoint's arena, a replay
    // scope's starting image and a retained undo turn each pass every position here before writing one, so no restore
    // writes a value another refuses. It checks what the position can hold under the layout it lands in (a member
    // key names an interned key, a link stays inside its row, a bit is a bit); a cell value's admission by its row's
    // declaration stays with the importer each door runs. A member key is the arena's own ordinal here: a door that
    // carries it by name resolves it first.
    private bool TryAdmitImagePosition(ArenaLayout layout, ArenaColumn column, int row, long number, object? reference, out string reason) {
        reason = string.Empty;
        if ((column is (ArenaColumn.Vector or ArenaColumn.Text or ArenaColumn.Visibility or ArenaColumn.Observation)) && (number != 0L)) {
            reason = $"carries a noncanonical number for column '{column}'";
            return false;
        }
        var payloadMatches = column switch {
            ArenaColumn.Text => (reference is (null or string)),
            ArenaColumn.Visibility => (reference is (null or StateVisibility)),
            ArenaColumn.Observation => (reference is (null or StateObservation)),
            _ => (reference is null),
        };
        if (!payloadMatches) {
            reason = $"carries a payload incompatible with column '{column}'";
            return false;
        }
        switch (column) {
            case ArenaColumn.Text when ((((string?)reference)?.Length ?? 0) > StateCapacity.MaxTextValueLength):
                reason = "carries text past the state text ceiling";
                return false;
            case ArenaColumn.Visibility:
                return StateVisibilityStorage.TryMeasure(value: (StateVisibility?)reference, bytes: out _, reason: out reason);
            case ArenaColumn.MemberKey when ((number < -1L) || (number >= m_keys.Count)):
                reason = "carries an invalid key ordinal";
                return false;
            case (ArenaColumn.Presence or ArenaColumn.ClockSet or ArenaColumn.LaneRoster) when (number is not (0L or 1L)):
                reason = "carries a non-bit value in a bit column";
                return false;
            case ArenaColumn.Behavior when ((number < byte.MinValue) || (number > byte.MaxValue) || !Enum.IsDefined(value: ((StateCellBehavior)((byte)number)))):
                reason = "carries an unknown cell behavior";
                return false;
        }
        if (row < 0) {
            return true;
        }
        if (IsLinkColumn(column: column) && ((number < 0L) || (number > layout[row].CellCapacity))) {
            reason = "carries a member link outside its row";
            return false;
        }
        if ((column == ArenaColumn.CellCapacity) && ((number < 0L) || (number > m_rows[row].CellCeiling))) {
            reason = "carries a reservation outside its row ceiling";
            return false;
        }
        if ((column == ArenaColumn.MemberCount) && ((number < 0L) || (number > layout[row].CellCapacity))) {
            reason = "carries a member count outside its row capacity";
            return false;
        }
        return true;
    }
}
