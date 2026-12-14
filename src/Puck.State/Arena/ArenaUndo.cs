using Puck.Maths;

namespace Puck.State;

/// <summary>One retained undo group's load-time plan.</summary>
/// <param name="Name">The stable rule-group name.</param>
/// <param name="Rows">The complete catalog row closure the group may rewind.</param>
/// <param name="Depth">The most committed turns retained.</param>
public sealed record ArenaUndoPlan(string Name, int[] Rows, int Depth);
/// <summary>A typed, checkpoint-safe snapshot of an arena's retained undo history.</summary>
/// <param name="Groups">The configured groups in declaration order.</param>
public sealed record ArenaUndoSnapshot(IReadOnlyList<ArenaUndoGroupSnapshot> Groups);
/// <summary>One undo group's retained ring and optional turn still spanning ticks.</summary>
public sealed record ArenaUndoGroupSnapshot(string Name, int Depth, int[] Rows, IReadOnlyList<ArenaUndoSegmentSnapshot> Segments, ArenaUndoSegmentSnapshot? Pending);
/// <summary>One closed or pending retained turn.</summary>
public sealed record ArenaUndoSegmentSnapshot(bool Rewindable, IReadOnlyList<ArenaUndoEntrySnapshot> Entries);
/// <summary>One retained overwritten arena position.</summary>
public sealed record ArenaUndoEntrySnapshot(ArenaColumn Column, int Index, long Number, string? Text, StateVisibility? Visibility, StateObservation? Observation, string? MemberKey, sbyte[]? Components);
public sealed partial class StateArena {
    private Dictionary<string, ArenaUndoGroup>? m_undo;
    private ArenaUndoGroup? m_undoWriter;

    /// <summary>Configures retained turn journals. Repeating the same plan preserves history; a changed plan replaces
    /// that group's history. An empty plan releases all undo storage.</summary>
    public void ConfigureUndo(IReadOnlyList<ArenaUndoPlan>? plans) {
        if (m_undoWriter is not null) {
            throw new InvalidOperationException(message: "Undo plans cannot change while a group pass is executing.");
        }
        if (plans is not { Count: > 0 }) {
            m_undo = null;
            m_undoWriter = null;
            return;
        }

        var next = new Dictionary<string, ArenaUndoGroup>(capacity: plans.Count, comparer: StringComparer.Ordinal);
        var retainedBytes = 0L;

        foreach (var plan in plans) {
            ArgumentNullException.ThrowIfNull(plan);
            if (string.IsNullOrWhiteSpace(value: plan.Name) || (plan.Depth < 1) || (plan.Rows.Length == 0)) {
                throw new ArgumentException(message: "An undo plan requires a name, at least one row, and positive depth.", paramName: nameof(plans));
            }
            var rows = plan.Rows.Distinct().Order().ToArray();

            if (rows.Any(predicate: row => (((uint)row) >= ((uint)m_layout.RowCount)))) {
                throw new ArgumentException(message: $"Undo group '{plan.Name}' names a row outside the arena.", paramName: nameof(plans));
            }
            if (rows.Any(predicate: row => m_layout[row].HostOwned)) {
                throw new ArgumentException(message: $"Undo group '{plan.Name}' names host-owned state, which the arena cannot rewind.", paramName: nameof(plans));
            }
            retainedBytes = checked((retainedBytes + EstimateUndoGroupBytes(catalog: m_catalog, depth: plan.Depth, layout: m_layout, rows: rows)));
            if (retainedBytes > ArenaCapacity.MaxJournalBytes) {
                throw new ArgumentException(message: $"Undo group '{plan.Name}' depth {plan.Depth} exceeds the {ArenaCapacity.MaxJournalBytes}-byte journal ceiling at its worst case.", paramName: nameof(plans));
            }
            if (next.ContainsKey(key: plan.Name)) {
                throw new ArgumentException(message: $"Undo group '{plan.Name}' is configured more than once.", paramName: nameof(plans));
            }
            if ((m_undo is not null) && m_undo.TryGetValue(key: plan.Name, value: out var existing) && existing.Matches(rows, plan.Depth)) {
                next.Add(key: plan.Name, value: existing);
            } else {
                next.Add(key: plan.Name, value: new ArenaUndoGroup(plan.Name, rows, plan.Depth, UndoShareOf(catalog: m_catalog, layout: m_layout, rows: rows)));
            }
        }
        m_undo = next;
    }
    /// <summary>Begins a logical turn which may span ordinary journal scopes and simulation ticks.</summary>
    public void BeginUndoTurn(string group) {
        var state = RequireUndo(group: group);

        if (state.Pending is not null) {
            throw new InvalidOperationException(message: $"Undo group '{group}' already has a turn in progress.");
        }
        state.Begin();
    }
    /// <summary>Gets whether the named group has a logical turn spanning scopes or ticks.</summary>
    public bool UndoTurnPending(string group) => (RequireUndo(group: group).Pending is not null);
    /// <summary>Attributes committed writes to one undo group's current pass.</summary>
    public void BeginUndoPass(string group) {
        if (m_undoWriter is not null) {
            throw new InvalidOperationException(message: "An undo group pass is already executing.");
        }
        m_undoWriter = RequirePendingUndo(group: group);
    }
    /// <summary>Ends the current undo-group write attribution.</summary>
    public void EndUndoPass(string group) {
        if (!ReferenceEquals(objA: m_undoWriter, objB: RequireUndo(group: group))) {
            throw new InvalidOperationException(message: $"Undo group '{group}' is not the executing pass.");
        }
        m_undoWriter = null;
    }
    /// <summary>Closes and retains the logical turn in the group's bounded ring. A turn that leaves every position it
    /// wrote holding what it held when the turn began changed nothing, so it takes no retained slot, the same as a
    /// turn that wrote nothing.</summary>
    public void CommitUndoTurn(string group) {
        var state = RequirePendingUndo(group: group);

        if (state.Pending!.Rewindable && !PendingChangedAnything(segment: state.Pending)) {
            state.DiscardPendingEntries();
        }
        state.CommitPending();
    }

    // Whether a retained turn left any position different from the value it recorded for it: each entry holds the
    // first value its position held in the turn.
    private bool PendingChangedAnything(ArenaUndoSegment segment) {
        for (var index = 0; (index < segment.Count); index++) {
            var retained = segment[index];
            var entry = retained.Entry;
            var differs = (entry.Column switch {
                ArenaColumn.Vector => !segment.Components(entry: retained).SequenceEqual(other: VectorSpan(slot: entry.Index)),
                ArenaColumn.MemberKey => !string.Equals(
                    a: retained.MemberKey,
                    b: ((ReadNumberRaw(column: ArenaColumn.MemberKey, index: entry.Index) is var ordinal and >= 0L) ? m_keys.Names[((int)ordinal)].Value : null),
                    comparisonType: StringComparison.Ordinal
                ),
                _ => Differs(entry: entry),
            });

            if (differs) {
                return true;
            }
        }
        return false;
    }

    /// <summary>Abandons a logical turn's retained record while keeping its already committed state writes.</summary>
    public void CancelUndoTurn(string group) {
        var state = RequirePendingUndo(group: group);

        if (ReferenceEquals(objA: state, objB: m_undoWriter)) {
            throw new InvalidOperationException(message: $"Undo group '{group}' cannot cancel while its pass is executing.");
        }
        state.CancelPending();
    }
    /// <summary>Restores and removes the newest rewindable turn.</summary>
    public bool TryRewindGroup(string group, out string reason) {
        if (m_journal.Scopes != 0) {
            reason = $"undo group '{group}' cannot rewind inside an open arena scope";
            return false;
        }
        if (m_undoWriter is not null) {
            reason = $"undo group '{group}' cannot rewind while another undo pass is executing";
            return false;
        }
        var state = RequireUndo(group: group);

        if (state.Pending is not null) {
            reason = $"undo group '{group}' has an unsettled turn";
            return false;
        }
        if (!state.TryPeek(segment: out var segment)) {
            reason = $"undo group '{group}' has no retained turn";
            return false;
        }
        if (!segment.Rewindable) {
            reason = $"undo group '{group}' newest turn wrote outside its declared rows";
            return false;
        }
        ArenaReservation? room;

        try {
            room = RewindReservation(segment: segment);
        } catch (InvalidOperationException exception) {
            reason = exception.Message;
            return false;
        }
        if ((room is not null) && !AdmitReservation(reservation: room, additionalBytes: 0L, reason: out reason)) { return false; }
        RestoreUndo(owner: state, segment: segment, room: room);
        state.Pop();
        reason = string.Empty;
        return true;
    }
    /// <summary>Exports all retained and in-progress turn records for a typed checkpoint.</summary>
    /// <remarks>Cell positions are addressed as a freshly built layout over the rows' current capacities places them,
    /// as <see cref="CaptureSnapshot"/> addresses its cells.</remarks>
    public ArenaUndoSnapshot ExportUndoSnapshot() {
        AdmitStore();

        return TranslateUndo(
            from: m_layout,
            snapshot: new(Groups: ((m_undo is null) ? [] : m_undo.Values.Select(selector: group => group.Snapshot()).ToArray())),
            to: (m_layout.IsCompact ? m_layout : m_layout.Compact())
        );
    }
    /// <summary>Restores a typed undo checkpoint against the already configured plans.</summary>
    public bool TryImportUndoSnapshot(ArenaUndoSnapshot snapshot, out string reason) {
        AdmitStore();
        ArgumentNullException.ThrowIfNull(snapshot);
        if (m_journal.Scopes != 0) {
            throw new InvalidOperationException(message: "Undo history is imported only between ordinary arena scopes.");
        }
        snapshot = LiveUndo(snapshot: snapshot);
        if (!ValidateLiveUndo(reason: out reason, snapshot: snapshot)) {
            return false;
        }
        if (snapshot.Groups.Count == 0) {
            return true;
        }
        foreach (var item in snapshot.Groups) {
            m_undo![item.Name].Restore(keys: m_keys, snapshot: item);
        }
        reason = string.Empty;
        return true;
    }
    /// <summary>Checks a typed undo checkpoint against the configured plans without changing the arena.</summary>
    public bool ValidateUndoSnapshot(ArenaUndoSnapshot snapshot, out string reason) {
        AdmitStore();
        ArgumentNullException.ThrowIfNull(snapshot);
        return ValidateLiveUndo(reason: out reason, snapshot: LiveUndo(snapshot: snapshot));
    }
    // A checkpoint's cell positions, which address the compact placement, read in the arena's own.
    private ArenaUndoSnapshot LiveUndo(ArenaUndoSnapshot snapshot) => (m_layout.IsCompact ? snapshot : TranslateUndo(from: m_layout.Compact(), snapshot: snapshot, to: m_layout));
    // Re-addresses every cell position of an undo checkpoint from one placement of the arena's rows to another. A
    // live group retains only positions its rows hold, so an export always translates; on import a position no row
    // holds in the first becomes -1, which validation refuses, and a malformed checkpoint is left for validation to
    // name.
    private static ArenaUndoSnapshot TranslateUndo(ArenaUndoSnapshot snapshot, ArenaLayout from, ArenaLayout to) {
        if (ReferenceEquals(objA: from, objB: to) || (snapshot.Groups is null) || snapshot.Groups.Any(predicate: group => (group?.Segments is null) || group.Segments.Any(predicate: segment => segment?.Entries is null) || ((group.Pending is { } pending) && (pending.Entries is null)))) {
            return snapshot;
        }
        ArenaUndoSegmentSnapshot? Segment(ArenaUndoSegmentSnapshot? segment) => ((segment is null)
            ? null
            : (segment with { Entries = segment.Entries.Select(selector: entry => ((entry is null) ? entry! : (entry with { Index = TranslateCell(column: entry.Column, from: from, index: entry.Index, to: to) }))).ToArray() }));

        return new ArenaUndoSnapshot(Groups: snapshot.Groups.Select(selector: group => ((group is null)
            ? group!
            : (group with { Segments = group.Segments.Select(selector: segment => Segment(segment: segment)!).ToArray(), Pending = Segment(segment: group.Pending) }))).ToArray());
    }
    private static int TranslateCell(ArenaLayout from, ArenaColumn column, int index, ArenaLayout to) {
        if (!Enum.IsDefined(value: column) || (ArenaColumns.Space(column: column) != ArenaIndexSpace.Cell)) { return index; }
        return ((((uint)index) < ((uint)from.CellSlotCount)) && (from.RowOf(column: column, index: index) >= 0)) ? from.Translate(column: column, index: index, next: to) : -1;
    }
    private bool ValidateLiveUndo(ArenaUndoSnapshot snapshot, out string reason) {
        if (snapshot.Groups is null) {
            reason = "undo checkpoint contains a null group list";
            return false;
        }
        if ((snapshot.Groups.Count == 0) && (m_undo is null)) {
            reason = string.Empty;
            return true;
        }
        if ((m_undo is null) || (snapshot.Groups.Count != m_undo.Count)) {
            reason = "undo checkpoint does not match the arena's configured groups";
            return false;
        }
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var group in snapshot.Groups) {
            if ((group is null) || (group.Name is null) || (group.Rows is null) || (group.Segments is null)) {
                reason = "undo checkpoint contains a null group, row list, or segment list";
                return false;
            }
            if (!names.Add(item: group.Name) || !m_undo.TryGetValue(key: group.Name, value: out var configured) || !configured.Matches(group.Rows, group.Depth) || (group.Segments.Count > group.Depth)) {
                reason = $"undo checkpoint group '{group.Name}' does not match its configured plan";
                return false;
            }
            if (group.Segments.Any(predicate: segment => (segment is null))) {
                reason = $"undo checkpoint group '{group.Name}' contains a null retained segment";
                return false;
            }
            foreach (var segment in group.Segments.Append(element: group.Pending).Where(predicate: segment => (segment is not null))) {
                if (segment!.Entries is null) {
                    reason = $"undo checkpoint group '{group.Name}' contains a null entry list";
                    return false;
                }
                var positions = new HashSet<long>(comparer: PackedIntPairComparer.Instance);

                foreach (var entry in segment.Entries) {
                    if (entry is null) {
                        reason = $"undo checkpoint group '{group.Name}' contains a null journal entry";
                        return false;
                    }
                    if (!Enum.IsDefined(value: entry.Column) || (entry.Index < 0) || (entry.Index >= m_layout.Size(column: entry.Column))) {
                        reason = $"undo checkpoint group '{group.Name}' carries an out-of-range journal position";
                        return false;
                    }
                    var row = m_layout.RowOf(column: entry.Column, index: entry.Index);
                    var identity = EntryIdentity(column: entry.Column, index: entry.Index);

                    if ((row < 0) || !configured.Contains(row: row) || !positions.Add(item: identity)) {
                        reason = $"undo checkpoint group '{group.Name}' carries an undeclared or duplicate journal position";
                        return false;
                    }
                    if (entry.Column == ArenaColumn.Vector) {
                        if ((row < 0) || (entry.Components?.Length != m_layout[row].Dimensions)) {
                            reason = $"undo checkpoint group '{group.Name}' carries a vector snapshot of the wrong width";
                            return false;
                        }
                    } else if (entry.Components is not null) {
                        reason = $"undo checkpoint group '{group.Name}' carries vector components for a non-vector column";
                        return false;
                    }
                    var payloads = ((((entry.Text is null) ? 0 : 1) + ((entry.Visibility is null) ? 0 : 1)) + ((entry.Observation is null) ? 0 : 1));

                    if (payloads > 1) {
                        reason = $"undo checkpoint group '{group.Name}' carries a payload incompatible with its column";
                        return false;
                    }
                    if (((entry.Column == ArenaColumn.MemberKey) && ((entry.MemberKey is null) != (entry.Number == -1L))) || ((entry.Column != ArenaColumn.MemberKey) && (entry.MemberKey is not null))) {
                        reason = $"undo checkpoint group '{group.Name}' carries a member-key payload on the wrong column";
                        return false;
                    }
                    var memberOrdinal = -1L;

                    if (entry.MemberKey is not null) {
                        if (!CellName.TryParse(candidate: entry.MemberKey, name: out var memberName, reason: out _) || !m_keys.TryResolve(key: out var memberKey, name: memberName)) {
                            reason = $"undo checkpoint group '{group.Name}' names an unknown retained member key '{entry.MemberKey}'";
                            return false;
                        }
                        memberOrdinal = memberKey.Ordinal;
                    }
                    if (!ValidateUndoEntry(entry: entry, memberOrdinal: memberOrdinal, reason: out var entryReason, row: row)) {
                        reason = $"undo checkpoint group '{group.Name}' {entryReason}";
                        return false;
                    }
                }
            }
            // A rewind stops at the newest turn that is not rewindable, so that turn and every older one are past
            // restoring, and a live group retains nothing in them (ArenaUndoGroup.Lose).
            var reachable = true;

            foreach (var segment in ((group.Pending is null) ? group.Segments.Reverse() : group.Segments.Reverse().Prepend(element: group.Pending))) {
                reachable &= segment.Rewindable;
                if (!reachable && (segment.Entries.Count != 0)) {
                    reason = $"undo checkpoint group '{group.Name}' retains entries in a turn no rewind can reach";
                    return false;
                }
            }
            if (!ValidateUndoChain(configured: configured, reason: out var chainReason, snapshot: group)) {
                reason = $"undo checkpoint group '{group.Name}' {chainReason}";
                return false;
            }
        }
        reason = string.Empty;
        return true;
    }

    private bool ValidateUndoChain(ArenaUndoGroup configured, ArenaUndoGroupSnapshot snapshot, out string reason) {
        var projected = new Dictionary<long, ArenaUndoEntrySnapshot>(comparer: PackedIntPairComparer.Instance);
        var segments = ((snapshot.Pending is null) ? snapshot.Segments.ToArray() : snapshot.Segments.Append(element: snapshot.Pending).ToArray());
        // The room each row holds as the rewinds reach a turn: a turn's writes only grow rows, so it never rises.
        var room = configured.Rows.ToDictionary(keySelector: row => row, elementSelector: row => (long)m_layout[row].CellCapacity);

        for (var segmentIndex = (segments.Length - 1); (segmentIndex >= 0); segmentIndex--) {
            foreach (var entry in segments[segmentIndex].Entries) {
                projected[EntryIdentity(column: entry.Column, index: entry.Index)] = entry;
            }
            foreach (var row in configured.Rows) {
                ref readonly var layout = ref m_layout[row];
                var capacity = ProjectedNumber(column: ArenaColumn.CellCapacity, index: row, projected: projected);

                if (capacity > room[row]) {
                    reason = $"would restore row '{m_rows[row].Name.Value}' to more room than a later turn held";
                    return false;
                }
                room[row] = capacity;
                if (layout.Shape is not (RowShape.Keyed or RowShape.Ordered)) {
                    continue;
                }
                var names = new HashSet<string>(comparer: StringComparer.Ordinal);
                var occupied = 0L;

                for (var position = 0; (position < layout.CellCapacity); position++) {
                    var slot = (layout.CellStart + position);
                    var member = ProjectedMemberName(projected: projected, slot: slot);
                    var present = (ProjectedNumber(column: ArenaColumn.Presence, index: slot, projected: projected) != 0L);

                    if ((member is null) != !present) {
                        reason = $"would restore row '{m_rows[row].Name.Value}' with membership and presence disagreeing";
                        return false;
                    }
                    if (present && (position >= capacity)) {
                        reason = $"would restore row '{m_rows[row].Name.Value}' with a member past its room";
                        return false;
                    }
                    if (member is not null) {
                        if (m_catalog.IsPoolRow(rowOrdinal: row) && (!TryPoolKey(key: out var poolKey, slot: position) || !string.Equals(a: member, b: m_keys[poolKey].Value, comparisonType: StringComparison.Ordinal))) {
                            reason = $"would restore pool row '{m_rows[row].Name.Value}' with a member outside its fixed identity slot";
                            return false;
                        }
                        occupied++;
                        if (!names.Add(item: member)) {
                            reason = $"would restore duplicate member '{member}' in row '{m_rows[row].Name.Value}'";
                            return false;
                        }
                    }
                }
                if (ProjectedNumber(column: ArenaColumn.MemberCount, index: row, projected: projected) != occupied) {
                    reason = $"would restore row '{m_rows[row].Name.Value}' with a member count inconsistent with its slots";
                    return false;
                }
            }
            foreach (var pool in m_catalog.Pools) {
                if (!configured.Contains(row: pool.GenerationRowOrdinal)) {
                    continue;
                }
                var live = ProjectedRowNumbers(row: pool.DomainRowOrdinal, projected: projected);
                var generations = ProjectedRowNumbers(row: pool.GenerationRowOrdinal, projected: projected);

                foreach (var pair in generations) {
                    if (pair.Value < 0L) {
                        reason = $"would restore pool '{pool.Name.Value}' with a negative generation";
                        return false;
                    }
                }
                foreach (var pair in live) {
                    if (!generations.TryGetValue(key: pair.Key, value: out var generation) || (generation != pair.Value)) {
                        reason = $"would restore pool '{pool.Name.Value}' with a live lifetime different from its generation row";
                        return false;
                    }
                }
                foreach (var field in pool.Fields) {
                    var fields = ProjectedRowNumbers(row: field.RowOrdinal, projected: projected);

                    if ((fields.Count != live.Count) || fields.Keys.Any(predicate: key => !live.ContainsKey(key: key))) {
                        reason = $"would restore pool '{pool.Name.Value}' with field '{field.Name.Value}' live keys different from its domain";
                        return false;
                    }
                }
            }
        }
        reason = string.Empty;
        return true;
    }
    // A cell's identity within one journal: its column over its position, hashed by PackedIntPairComparer.
    private static long EntryIdentity(ArenaColumn column, int index) => PackedIntPair.Pack(high: ((byte)column), low: index);
    private long ProjectedNumber(ArenaColumn column, int index, IReadOnlyDictionary<long, ArenaUndoEntrySnapshot> projected) => (projected.TryGetValue(key: EntryIdentity(column: column, index: index), value: out var entry)
        ? entry.Number
        : ReadNumberRaw(column: column, index: index));
    private string? ProjectedMemberName(IReadOnlyDictionary<long, ArenaUndoEntrySnapshot> projected, int slot) {
        if (projected.TryGetValue(key: EntryIdentity(column: ArenaColumn.MemberKey, index: slot), value: out var entry)) {
            return entry.MemberKey;
        }
        var ordinal = ReadNumberRaw(column: ArenaColumn.MemberKey, index: slot);

        return ((ordinal < 0L) ? null : m_keys.Names[((int)ordinal)].Value);
    }
    private Dictionary<string, long> ProjectedRowNumbers(int row, IReadOnlyDictionary<long, ArenaUndoEntrySnapshot> projected) {
        ref readonly var layout = ref m_layout[row];
        var values = new Dictionary<string, long>(capacity: layout.CellCapacity, comparer: StringComparer.Ordinal);

        for (var position = 0; (position < layout.CellCapacity); position++) {
            var slot = (layout.CellStart + position);
            var name = ProjectedMemberName(projected: projected, slot: slot);

            if ((name is not null) && (ProjectedNumber(column: ArenaColumn.Presence, index: slot, projected: projected) != 0L)) {
                values.Add(key: name, value: ProjectedNumber(column: ArenaColumn.Number, index: slot, projected: projected));
            }
        }
        return values;
    }
    // The undo format carries a member key by name with a -1/0 placeholder number; the position itself is admitted
    // by the arena's one image admission, under the key ordinal that name resolved to.
    private bool ValidateUndoEntry(ArenaUndoEntrySnapshot entry, long memberOrdinal, int row, out string reason) {
        if (UndoPositionCount(catalog: m_catalog, column: entry.Column, layout: m_layout[row], row: row) == 0) {
            reason = $"carries column '{entry.Column}' which row '{m_rows[row].Name.Value}' cannot store";
            return false;
        }
        if ((entry.Column == ArenaColumn.MemberKey) && (entry.Number is not (-1L or 0L))) {
            reason = $"carries a noncanonical number for column '{entry.Column}'";
            return false;
        }
        // The caller admitted at most one payload; the image admission refuses it unless it is this column's kind.
        var reference = (((object?)entry.Text) ?? (((object?)entry.Visibility) ?? entry.Observation));

        if (!TryAdmitImagePosition(layout: m_layout, column: entry.Column, row: row, number: ((entry.Column == ArenaColumn.MemberKey) ? memberOrdinal : entry.Number), reference: reference, reason: out reason)) {
            return false;
        }
        if (entry.Column == ArenaColumn.Number) {
            var declaration = m_rows[row];
            StateEnum? symbols = null;

            if (declaration.Enum is { } enumName) {
                _ = m_catalog.TryGetEnum(name: enumName, symbols: out symbols);
            }
            if (!declaration.TryAdmitWrite(current: 0L, operand: entry.Number, write: StateWriteKind.Set, stored: out var admitted, reason: out _, symbols: symbols) || (admitted != entry.Number)) {
                reason = $"carries a number outside row '{declaration.Name.Value}' admission";
                return false;
            }
        }
        reason = string.Empty;
        return true;
    }

    internal void RetainCommittedEntries(int mark) {
        if (m_undo is null) {
            return;
        }
        for (var index = mark; (index < m_journal.Length); index++) {
            var entry = m_journal[index];

            RetainWrite(entry, ((entry.Column == ArenaColumn.Vector) ? m_journal.Components(entry: entry) : default), differs: TouchedDiffers(column: entry.Column, index: entry.Index));
        }
    }

    // A committed write of one position: the executing pass's group retains what it overwrote (or loses its turn's
    // rewind when the position is outside its rows), and every other group holding the row is invalidated.
    private void RetainWrite(ArenaJournalEntry entry, ReadOnlySpan<sbyte> components, bool? differs) {
        if (m_undo is null) {
            return;
        }
        var row = m_layout.RowOf(column: entry.Column, index: entry.Index);

        // A turn keeps the room a row had, not where it stood: its rewind resizes the row wherever it stands then.
        if (entry.Column == ArenaColumn.CellCapacity) { entry = (entry with { Reference = null }); }
        if (m_undoWriter is { } writer) {
            if ((row < 0) || !writer.Contains(row: row)) {
                writer.Lose();
            } else if (UndoPositionCount(catalog: m_catalog, column: entry.Column, layout: m_layout[row], row: row) == 0) {
                // The compact plan admits only mutation columns reachable for this row. If a future write door
                // reaches another one, preserve the hard storage bound and refuse this turn's rewind. Member
                // insertion and compaction reset every materialized cell column, including irrelevant zero
                // metadata. Compare the first pre-scope value with the final value so those resets remain a
                // no-op, while a real excluded-column change still makes the turn unrewindable.
                if (differs ?? Differs(entry: entry)) {
                    writer.Lose();
                }
            } else {
                var memberKey = (((entry.Column == ArenaColumn.MemberKey) && (entry.Number >= 0)) ? m_keys.Names[((int)entry.Number)].Value : null);

                writer.Add(components: components, entry: entry, memberKey: memberKey);
            }
        }
        InvalidateUndo(row: row, except: m_undoWriter);
    }
    // A row changed by something other than the turn that holds it: a group's open turn can no longer be rewound, and
    // its newest closed turn would write stale values over the change, so the group loses its turns.
    private void InvalidateUndo(int row, ArenaUndoGroup? except) {
        if ((m_undo is null) || (row < 0)) {
            return;
        }
        foreach (var group in m_undo.Values) {
            if (!ReferenceEquals(objA: group, objB: except) && group.Contains(row: row)) { group.Lose(); }
        }
    }

    internal void ClearUndo() {
        m_undo = null;
        m_undoWriter = null;
    }

    /// <summary>Returns the retained journal reservation for all configured groups, including one pending segment
    /// per group beside its closed ring.</summary>
    public static long EstimateUndoBytes(StateCatalog catalog, ArenaLayout layout, IReadOnlyList<ArenaUndoPlan> plans) {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(plans);
        var bytes = 0L;

        foreach (var plan in plans) {
            var rows = plan.Rows.Distinct().Order().ToArray();

            bytes = checked((bytes + EstimateUndoGroupBytes(catalog: catalog, depth: plan.Depth, layout: layout, rows: rows)));
        }
        return bytes;
    }
    /// <summary>Returns the work rewinding one retained turn of <paramref name="plan"/> costs at its widest, in the
    /// element operations every other price is written in: finding the group by name, then for every position a turn
    /// can retain its restore, its generation and version, its reindex mark and a containment test against every
    /// configured group, then each vector component copied back and cleared, each keyed or ordered row's key index
    /// rebuilt, and the popped segment cleared.</summary>
    /// <param name="catalog">The catalog the plans' rows address.</param>
    /// <param name="layout">The arena layout the plans' rows are laid out in.</param>
    /// <param name="plans">Every undo plan the arena is configured with; a restored position is tested against each.</param>
    /// <param name="plan">The plan whose newest turn is rewound.</param>
    /// <param name="room">The declared room a price reads for every growable row (a keyed or ordered row the arena
    /// may grow), or <see langword="null"/> to read the room <paramref name="layout"/> has reserved.</param>
    /// <returns>The work units.</returns>
    /// <exception cref="ArgumentNullException">An argument other than <paramref name="room"/> is <see langword="null"/>.</exception>
    /// <exception cref="OverflowException">The work does not fit a 64-bit count.</exception>
    /// <remarks>A turn retains each position at most once, so a segment holds at most one entry per position the
    /// plan's rows can store, less the clock lanes of a row no trait rebases. The rewind's own <see cref="ArenaWork.Visits"/>
    /// count one per entry, its components, and each rebuilt row's members.</remarks>
    public static long EstimateRewindWork(StateCatalog catalog, ArenaLayout layout, IReadOnlyList<ArenaUndoPlan> plans, ArenaUndoPlan plan, IRuleCostContext? room = null) {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(plans);
        ArgumentNullException.ThrowIfNull(plan);

        var rows = plan.Rows.Distinct().Order().ToArray();
        var entries = 0L;
        var components = 0L;

        ArenaRowLayout At(int row) => (((room is not null) && layout.HasColumn(column: ArenaColumn.CellCapacity, row: row))
            ? (layout[row] with { CellCapacity = ((int)Math.Min(val1: StateCapacity.MaxCellsPerRow, val2: room.RowCapacity(rowOrdinal: row))) })
            : layout[row]);

        foreach (var row in rows) {
            var rowLayout = At(row: row);

            components = checked((components + (((long)rowLayout.CellCapacity) * rowLayout.Dimensions)));
        }
        foreach (var row in rows) {
            // The reservation keeps every document row's clock lanes, but only a traited row's live write rebases
            // them, so an untraited row's turn never retains one.
            var clocks = (catalog.IsPoolRow(rowOrdinal: row)
                ? catalog.IsPoolFieldRow(rowOrdinal: row)
                : ArenaLayout.HasTraits(row: catalog.Rows[row])
            );

            foreach (var column in ArenaColumns.All) {
                if (clocks || (column is not (ArenaColumn.ClockEpochTick or ArenaColumn.ClockEpochEngineTick or ArenaColumn.ClockY0 or ArenaColumn.ClockV0 or ArenaColumn.ClockSubstepTicks or ArenaColumn.ClockSet))) {
                    entries = checked((entries + UndoPositionCount(catalog: catalog, column: column, layout: At(row: row), row: row)));
                }
            }
        }
        var containment = 0L;
        var reindex = 0L;

        foreach (var other in plans) {
            // The identity test, then a binary search of the group's sorted rows.
            containment = checked((containment + (2L + System.Numerics.BitOperations.Log2(value: (((uint)other.Rows.Length) + 1U)))));
        }
        foreach (var row in rows) {
            var rowLayout = At(row: row);

            if ((rowLayout.Shape is (RowShape.Keyed or RowShape.Ordered)) && !catalog.IsPoolRow(rowOrdinal: row)) {
                reindex = checked((reindex + (2L * rowLayout.CellCapacity)));
            }
        }

        return checked(((((4L + (3L * plan.Name.Length)) + (entries * (6L + containment))) + (2L * components)) + reindex));
    }

    private static long EstimateUndoGroupBytes(StateCatalog catalog, ArenaLayout layout, int[] rows, int depth) =>
        UndoGroupBytes(depth: depth, rowCount: rows.Length, share: UndoShareOf(catalog: catalog, layout: layout, rows: rows));
    // A group's retained reservation is linear in its rows' shares, so one row's change of room moves it by that row's
    // share alone (ArenaUndoGroup.Share, kept by PlaceRow).
    private static long UndoGroupBytes(int rowCount, int depth, UndoShare share) {
        // The group owns its rows and segment-reference array, plus one dictionary reused for whichever segment is
        // currently pending. Its bucket and entry slack is charged once, not once per retained segment.
        var sharedBytes = checked((((256L + (sizeof(int) * ((long)rowCount))) + (sizeof(long) * (depth + 1L))) + (64L * share.Entries)));
        var segmentBytes = checked((((96L + (48L * share.Entries)) + share.Components) + share.Payload));

        return checked((sharedBytes + (segmentBytes * (depth + 1L))));
    }
    private static UndoShare UndoShareOf(StateCatalog catalog, ArenaLayout layout, int[] rows) {
        var share = default(UndoShare);

        foreach (var row in rows) { share += UndoRowShare(catalog: catalog, layout: layout[row], row: row); }
        return share;
    }
    // One row's share of a group's retained reservation: the positions a turn can retain, the vector components they
    // copy, and the reference payloads they can hold at their ceilings.
    private static UndoShare UndoRowShare(StateCatalog catalog, in ArenaRowLayout layout, int row) {
        const long VisibilityBytes = ((((64L + 32L) + (2L * SafeName.MaxLength)) + 64L) + (((long)StateCapacity.MaxVisibilityReaders) * ((sizeof(long) + 32L) + (2L * StateCapacity.MaxVisibilityReaderLength))));
        var entries = 0L;
        var payload = 0L;

        foreach (var column in ArenaColumns.All) {
            var positions = (long)UndoPositionCount(catalog: catalog, column: column, layout: layout, row: row);

            entries += positions;
            payload += (column switch {
                ArenaColumn.Text => (positions * (32L + (2L * StateCapacity.MaxTextValueLength))),
                ArenaColumn.Visibility => (positions * VisibilityBytes),
                ArenaColumn.Observation => (positions * 32L),
                _ => 0L,
            });
        }
        return new UndoShare(Entries: entries, Components: ((long)layout.CellCapacity * layout.Dimensions), Payload: payload);
    }
    private readonly record struct UndoShare(long Entries, long Components, long Payload) {
        public static UndoShare operator +(UndoShare left, UndoShare right) => new(Entries: checked(left.Entries + right.Entries), Components: checked(left.Components + right.Components), Payload: checked(left.Payload + right.Payload));
        public static UndoShare operator -(UndoShare left, UndoShare right) => new(Entries: (left.Entries - right.Entries), Components: (left.Components - right.Components), Payload: (left.Payload - right.Payload));
        public static UndoShare Max(UndoShare left, UndoShare right) => new(Entries: Math.Max(val1: left.Entries, val2: right.Entries), Components: Math.Max(val1: left.Components, val2: right.Components), Payload: Math.Max(val1: left.Payload, val2: right.Payload));
    }
    private static int UndoPositionCount(StateCatalog catalog, ArenaColumn column, ArenaRowLayout layout, int row) {
        if (!layout.HasColumn(column: column)) { return 0; }
        var poolRow = catalog.IsPoolRow(rowOrdinal: row);
        var poolFieldRow = catalog.IsPoolFieldRow(rowOrdinal: row);

        return (column switch {
            ArenaColumn.CellCapacity => 1,
            ArenaColumn.NextSlot or ArenaColumn.PreviousSlot => layout.CellCapacity,
            ArenaColumn.HeadSlot or ArenaColumn.TailSlot => 1,
            ArenaColumn.Number => ((layout.Kind is (CellKind.Int or CellKind.Fixed or CellKind.Bool)) ? layout.CellCapacity : 0),
            ArenaColumn.Text => ((layout.Kind == CellKind.Text) ? layout.CellCapacity : 0),
            ArenaColumn.Vector => ((layout.Kind == CellKind.Vector) ? layout.CellCapacity : 0),
            ArenaColumn.Presence => layout.CellCapacity,
            ArenaColumn.MemberKey => ((layout.Shape is (RowShape.Keyed or RowShape.Ordered)) ? layout.CellCapacity : 0),
            ArenaColumn.MemberCount => ((layout.Shape is (RowShape.Keyed or RowShape.Ordered)) ? 1 : 0),
            // A pool snapshot may carry a persisted clock even when its field declares no advancing trait, and a
            // later load may introduce one without changing the layout. Reserve every pool field's clock columns.
            ArenaColumn.ClockEpochTick or ArenaColumn.ClockEpochEngineTick or ArenaColumn.ClockY0 or ArenaColumn.ClockV0 or ArenaColumn.ClockSubstepTicks or ArenaColumn.ClockSet => ((!poolRow || poolFieldRow) ? layout.CellCapacity : 0),
            // A turn is written by its group's rules, and no rule writes a cell's behavior, or audience
            // restriction: those arrive only through an import, which never runs inside a pass. Only a knowledge
            // row's observe transform stamps a last-seen observation. Reserving the unreachable columns would price
            // every board cell at kilobytes and keep a board out of any useful depth; a write that does reach one
            // makes its turn unrewindable instead (RetainWrite).
            ArenaColumn.Behavior or ArenaColumn.Visibility => 0,
            ArenaColumn.Observation => ((!poolRow && (catalog.Rows[row].Knowledge is not null)) ? layout.CellCapacity : 0),
            ArenaColumn.HistoryCursor => ((layout.Shape == RowShape.Ring) ? 1 : 0),
            ArenaColumn.DrawCursor => ((layout.MaskWordStart >= 0) ? 1 : 0),
            ArenaColumn.DrawnMaskWord => (layout.MaskCount * 4),
            ArenaColumn.PhaseSequence => ((catalog.Rows[row].Phase is not null) ? 1 : 0),
            ArenaColumn.LaneNumber => layout.LaneCapacity,
            ArenaColumn.LaneRoster => 0,
            _ => 0,
        });
    }
    private UndoShare UndoRowShareOf(int row) => ((m_undo is null) ? default : UndoRowShare(catalog: m_catalog, layout: m_layout[row], row: row));
    // A row's change of room moves the reservation of each group holding it by the row's share alone.
    private void ChangeUndoRow(int row, UndoShare before, UndoShare after) {
        if ((m_undo is null) || (before == after)) { return; }
        foreach (var group in m_undo.Values) {
            if (group.Contains(row: row)) { group.Resize(share: ((group.Share - before) + after)); }
        }
    }
    // The undo work of a change of the row's room: each group holding it resizes its segments to its share (the one it
    // holds, or the share `shares` gives it in m_undo's order), and a move or a shrink re-addresses the entries they
    // retain, and `added` more each (or sheds them, which costs no more).
    private long UndoWorkOf(int row, bool remaps, UndoShare[]? shares = null, long added = 0L) {
        var work = 0L;

        if (m_undo is not null) {
            var index = 0;

            foreach (var group in m_undo.Values) {
                if (group.Contains(row: row)) {
                    var share = ((shares is null) ? group.Share : shares[index]);

                    work = checked(work + (((group.Depth + 1L) * (share.Entries + share.Components)) + (remaps ? (group.EntryCount + added) : 0L)));
                }
                index++;
            }
        }
        return work;
    }
    // The peak share each group (in m_undo's order) holds while a reservation's steps land in order, each component at
    // its largest: before the first step, and after each step of one of its rows (ChangeUndoRow resizes the group's
    // segments to every one of these as PlaceRow lands the step).
    private UndoShare[]? PeakUndoShares(ReadOnlySpan<ArenaPlacementStep> steps) {
        if (m_undo is null) { return null; }
        var shares = new UndoShare[m_undo.Count];
        var index = 0;

        foreach (var group in m_undo.Values) {
            var (share, peak) = (group.Share, group.Share);

            foreach (var step in steps) {
                if (group.Contains(row: step.Row)) {
                    share = ((share - UndoRowShareAt(row: step.Row, capacity: step.From.CellCapacity)) + UndoRowShareAt(row: step.Row, capacity: step.To.CellCapacity));
                    peak = UndoShare.Max(left: peak, right: share);
                }
            }
            shares[index++] = peak;
        }
        return shares;
    }
    // The retained journal's worst case while a reservation applies: each group at the peak share the reservation's
    // steps leave it holding on the way (a transient overshoot of the ceiling is an overshoot), or at the share a whole
    // replacement installs at once.
    private long UndoBytesAfter(ArenaReservation reservation) {
        var peaks = ((reservation.Replacement is null) ? PeakUndoShares(steps: reservation.Steps) : null);
        var bytes = 0L;
        var index = 0;

        foreach (var group in m_undo!.Values) {
            var share = ((reservation.Replacement is { } whole) ? UndoShareOf(catalog: m_catalog, layout: whole, rows: group.Rows) : peaks![index]);

            bytes = checked((bytes + UndoGroupBytes(depth: group.Depth, rowCount: group.Rows.Length, share: share)));
            index++;
        }
        return bytes;
    }
    // One row's share at a capacity it may take.
    private UndoShare UndoRowShareAt(int row, int capacity) => UndoRowShare(catalog: m_catalog, layout: (m_layout[row] with { CellCapacity = capacity }), row: row);
    // The one accessor every group-named member reaches its group through, so the fence judges the group here: its
    // turns hold what its rows held, and whether one is retained, pending or rewindable is those rows' history.
    private ArenaUndoGroup RequireUndo(string group) {
        if ((m_undo is null) || !m_undo.TryGetValue(key: group, value: out var state)) {
            throw new InvalidOperationException(message: $"Arena has no undo group '{group}'.");
        }
        Admit(rows: state.Rows);

        return state;
    }
    private ArenaUndoGroup RequirePendingUndo(string group) {
        var state = RequireUndo(group: group);

        return ((state.Pending is not null) ? state : throw new InvalidOperationException(message: $"Undo group '{group}' has no turn in progress."));
    }
    // The room a rewind leaves its rows: each takes the capacity its oldest retained entry held, which a turn retains
    // once per row (a turn's writes only grow rows, so a rewind only gives room back). One restore reservation lands it;
    // a turn that changed no room plans none.
    private ArenaReservation? RewindReservation(ArenaUndoSegment segment) {
        List<(int Row, int Capacity)>? changes = null;

        for (var index = 0; (index < segment.Count); index++) {
            if (segment[index].Entry is { Column: ArenaColumn.CellCapacity } entry) { (changes ??= []).Add(item: (entry.Index, ((int)entry.Number))); }
        }
        return ((changes is null) ? null : PlanReservation(changes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: changes), restores: true));
    }
    // Rewinds a turn's retained writes, newest first, then lands its admitted change of room (RewindReservation). A
    // row keeps its larger room while the writes land, so every position they name stands; the slots the room gives
    // back hold the values those writes restored, which no row reads once it is released.
    private void RestoreUndo(ArenaUndoGroup owner, ArenaUndoSegment segment, ArenaReservation? room) {
        var epoch = ++m_reindexEpoch;
        var change = BeginOutOfScope();

        m_reindexCount = 0;
        for (var index = (segment.Count - 1); (index >= 0); index--) {
            var retained = segment[index];
            var entry = retained.Entry;

            segment.RestoreLimit = index;

            // A retained member-key entry carries its key's ledger ordinal: the ledger only ever sheds keys a rewound
            // scope minted, and a retained turn holds committed writes, so the ordinal still names the same key.
            Visit(lanes: (1L + retained.ComponentLength));
            if (entry.Column != ArenaColumn.CellCapacity) { Restore(entry: entry, components: segment.Components(entry: retained)); }
            BumpGeneration(column: entry.Column, index: entry.Index);
            MarkReindex(column: entry.Column, epoch: epoch, index: entry.Index);
            MarkOutOfScope(change: change, restored: owner, row: m_layout.RowOf(column: entry.Column, index: entry.Index));
        }
        if (room is not null) { CommitReservation(reservation: room); }
        for (var index = 0; (index < m_reindexCount); index++) {
            var row = m_reindexRow[index];

            Reindex(layout: m_layout[row], rowOrdinal: row);
        }
        m_reindexCount = 0;
    }

    internal void AddUndoTo(ref ProbeHash hash) {
        if (m_undo is null) {
            return;
        }
        hash.Add(value: ((ulong)m_undo.Count));
        foreach (var group in m_undo.Values) {
            group.AddTo(hash: ref hash, layout: m_layout);
        }
    }

    private sealed class ArenaUndoGroup {
        private readonly ArenaUndoSegment[] m_segments;
        private readonly Dictionary<long, int> m_seen;

        private int m_count;
        private int m_head;
        private bool m_pending;

        public ArenaUndoGroup(string name, int[] rows, int depth, UndoShare share) {
            Name = name;
            Rows = rows;
            Depth = depth;
            Share = share;
            m_segments = new ArenaUndoSegment[(depth + 1)];
            m_seen = new Dictionary<long, int>(capacity: checked((int)share.Entries), comparer: PackedIntPairComparer.Instance);
            for (var index = 0; (index < m_segments.Length); index++) {
                m_segments[index] = new ArenaUndoSegment(componentCapacity: checked((int)share.Components), entryCapacity: checked((int)share.Entries));
            }
        }

        public int Depth { get; }
        // What the group's rows can retain in one turn at their current rooms, which its segments are sized to.
        public UndoShare Share { get; private set; }
        public long EntryCount {
            get {
                var count = 0L;

                foreach (var segment in m_segments) { count += segment.Count; }
                return count;
            }
        }
        public string Name { get; }
        public ArenaUndoSegment? Pending => (m_pending ? m_segments[Depth] : null);
        public int[] Rows { get; }

        public bool Contains(int row) => (Array.BinarySearch(array: Rows, value: row) >= 0);
        public bool Matches(int[] rows, int depth) => ((Depth == depth) && Rows.AsSpan().SequenceEqual(other: rows));
        public void Begin() {
            m_segments[Depth].Reset(rewindable: true);
            m_seen.Clear();
            m_pending = true;
        }
        public void Add(ArenaJournalEntry entry, ReadOnlySpan<sbyte> components, string? memberKey) {
            var identity = EntryIdentity(column: entry.Column, index: entry.Index);

            // A turn that can no longer be rewound retains nothing (Lose).
            if (!Pending!.Rewindable || m_seen.ContainsKey(key: identity)) {
                return;
            }
            m_seen.Add(key: identity, value: m_seen.Count);
            Pending!.Add(components: components, entry: entry, memberKey: memberKey);
        }
        public void DiscardPendingEntries() {
            m_segments[Depth].Reset(rewindable: Pending!.Rewindable);
            m_seen.Clear();
        }
        public void CommitPending() {
            if ((Pending!.Count == 0) && Pending.Rewindable) {
                CancelPending();
                return;
            }
            var target = ((m_head + m_count) % Depth);

            if (m_count == Depth) {
                target = m_head;
                m_head = ((m_head + 1) % Depth);
            } else {
                m_count++;
            }
            (m_segments[target], m_segments[Depth]) = (m_segments[Depth], m_segments[target]);
            m_segments[Depth].Reset(rewindable: true);
            m_seen.Clear();
            m_pending = false;
        }
        // An abandoned turn keeps the writes it committed, so a turn that wrote anything leaves the closed turns
        // unrestorable over it.
        public void CancelPending() {
            var wrote = ((Pending!.Count > 0) || !Pending.Rewindable);

            m_segments[Depth].Reset(rewindable: true);
            m_seen.Clear();
            m_pending = false;
            if (wrote) {
                Lose();
            }
        }
        // The group's newest turn (its pending one, else its newest closed one) can no longer be rewound. A rewind
        // stops at the newest turn that is not rewindable, and nothing makes a turn rewindable again, so no turn the
        // group holds can ever be restored: each is marked so and sheds what it retained, and a pending turn retains
        // nothing more (Add). The ring keeps its count, so the group answers every later rewind and refusal as it
        // would have. This is the one door a turn stops being rewindable through, which keeps the invariant: a group
        // retains entries only in turns a rewind can still reach, so a later change of a row's room or members never
        // leaves an entry addressing a position or holding a value the row can no longer take.
        public void Lose() {
            if (m_pending ? !Pending!.Rewindable : ((m_count == 0) || !m_segments[(((m_head + m_count) - 1) % Depth)].Rewindable)) {
                return;
            }
            for (var index = 0; (index < m_count); index++) {
                m_segments[((m_head + index) % Depth)].Reset(rewindable: false);
            }
            if (m_pending) {
                m_segments[Depth].Reset(rewindable: false);
            }
            m_seen.Clear();
        }
        public bool TryPeek(out ArenaUndoSegment segment) {
            if (m_count == 0) {
                segment = null!;
                return false;
            }
            segment = m_segments[(((m_head + m_count) - 1) % Depth)];
            return true;
        }
        public void Pop() {
            m_segments[(((m_head + m_count) - 1) % Depth)].Reset(rewindable: true);
            m_count--;
        }
        public ArenaUndoGroupSnapshot Snapshot() {
            var snapshots = new ArenaUndoSegmentSnapshot[m_count];

            for (var index = 0; (index < m_count); index++) {
                snapshots[index] = m_segments[((m_head + index) % Depth)].Snapshot();
            }
            return new ArenaUndoGroupSnapshot(Name, Depth, Rows.ToArray(), snapshots, Pending?.Snapshot());
        }
        public void Restore(ArenaUndoGroupSnapshot snapshot, CellKeyTable keys) {
            m_head = 0;
            m_count = snapshot.Segments.Count;
            for (var index = 0; (index < m_segments.Length); index++) {
                m_segments[index].Reset(rewindable: true);
            }
            for (var index = 0; (index < m_count); index++) {
                m_segments[index].Restore(snapshot: snapshot.Segments[index], keys: keys);
            }
            m_pending = (snapshot.Pending is not null);
            if (snapshot.Pending is not null) {
                m_segments[Depth].Restore(snapshot: snapshot.Pending, keys: keys);
                m_seen.Clear();
                for (var index = 0; (index < m_segments[Depth].Count); index++) {
                    var entry = m_segments[Depth][index].Entry;

                    m_seen.Add(key: EntryIdentity(column: entry.Column, index: entry.Index), value: index);
                }
            } else {
                m_seen.Clear();
            }
        }
        public void AddTo(ref ProbeHash hash, ArenaLayout layout) {
            hash.Add(value: ProbeHash.Compute(values: Name.AsSpan()));
            hash.Add(value: ((ulong)Depth));
            hash.Add(value: ((ulong)Rows.Length));
            foreach (var row in Rows) {
                hash.Add(value: ((ulong)row));
            }
            hash.Add(value: ((ulong)m_count));
            for (var index = 0; (index < m_count); index++) {
                m_segments[((m_head + index) % Depth)].AddTo(hash: ref hash, layout: layout);
            }
            hash.Add(value: ((Pending is null) ? 0UL : 1UL));
            Pending?.AddTo(hash: ref hash, layout: layout);
        }
        // A row of the group changed its room: its retained entries follow it, and the pending turn's seen positions
        // with them. A turn that retained a position the change drops could no longer restore it, so the group loses
        // its turns. Its own rewind never drops one: a turn's entries for a row it grew follow the growth and are
        // restored before it, and every older turn's were retained at a room no larger.
        public void Remap<TMap>(TMap map) where TMap : struct, IArenaEntryMap {
            var kept = true;

            foreach (var segment in m_segments) { kept &= segment.TryRemap(map: map); }
            if (!kept) {
                if (TryPeek(segment: out var newest) && (newest.RestoreLimit >= 0)) {
                    throw new InvalidOperationException(message: $"Undo group '{Name}' rewinds a turn whose change of room drops a position it has yet to restore.");
                }
                Lose();
            }
            ReseePending();
        }
        // The group's rows changed their room: the segments hold what one turn can retain at the new rooms, and never
        // less than they already hold.
        public void Resize(UndoShare share) {
            Share = share;
            foreach (var segment in m_segments) { segment.Resize(componentCapacity: checked((int)share.Components), entryCapacity: checked((int)share.Entries)); }
        }
        private void ReseePending() {
            m_seen.Clear();
            if (Pending is { } pending) {
                for (var index = 0; (index < pending.Count); index++) {
                    var entry = pending[index].Entry;

                    m_seen.Add(key: EntryIdentity(column: entry.Column, index: entry.Index), value: index);
                }
            }
        }
    }
    private sealed class ArenaUndoSegment {
        private sbyte[] m_components;
        private ArenaUndoEntry[] m_entries;
        private int m_componentCount;
        private int m_count;

        public int RestoreLimit { get; set; } = -1;

        public ArenaUndoSegment(int entryCapacity, int componentCapacity) {
            m_entries = new ArenaUndoEntry[entryCapacity];
            m_components = new sbyte[componentCapacity];
        }

        public int Count => m_count;
        // Set only by Reset, so a turn stops being rewindable only through its group's Lose.
        public bool Rewindable { get; private set; }

        public ArenaUndoEntry this[int index] => m_entries[index];

        // A restore in progress re-addresses only the entries it has not restored yet. Answers false when the change
        // drops a position an entry retains; that entry is left as it was, for the group to shed.
        public bool TryRemap<TMap>(TMap map) where TMap : struct, IArenaEntryMap {
            var count = ((RestoreLimit >= 0) ? RestoreLimit : m_count);
            var kept = true;

            for (var index = 0; (index < count); index++) {
                if (map.TryMap(entry: m_entries[index].Entry, mapped: out var mapped)) {
                    m_entries[index] = (m_entries[index] with { Entry = mapped });
                } else {
                    kept = false;
                }
            }
            return kept;
        }
        public void Resize(int entryCapacity, int componentCapacity) {
            Array.Resize(array: ref m_entries, newSize: Math.Max(val1: m_count, val2: entryCapacity));
            Array.Resize(array: ref m_components, newSize: Math.Max(val1: m_componentCount, val2: componentCapacity));
        }
        public ReadOnlySpan<sbyte> Components(ArenaUndoEntry entry) => m_components.AsSpan(entry.ComponentOffset, entry.ComponentLength);
        public void Reset(bool rewindable) {
            RestoreLimit = -1;
            Array.Clear(array: m_entries, index: 0, length: m_count);
            m_count = 0;
            m_componentCount = 0;
            Rewindable = rewindable;
        }
        public void Add(ArenaJournalEntry entry, ReadOnlySpan<sbyte> components, string? memberKey = null) {
            components.CopyTo(destination: m_components.AsSpan(start: m_componentCount));
            m_entries[m_count++] = new ArenaUndoEntry(entry, m_componentCount, components.Length, memberKey);
            m_componentCount += components.Length;
        }
        public ArenaUndoSegmentSnapshot Snapshot() {
            var entries = new ArenaUndoEntrySnapshot[m_count];

            for (var index = 0; (index < m_count); index++) {
                var value = m_entries[index];
                var number = value.Entry.Column switch {
                    ArenaColumn.MemberKey => ((value.MemberKey is null) ? -1L : 0L),
                    ArenaColumn.Vector => 0L,
                    _ => value.Entry.Number,
                };

                entries[index] = new ArenaUndoEntrySnapshot(value.Entry.Column, value.Entry.Index, number, (value.Entry.Reference as string), (value.Entry.Reference as StateVisibility), (value.Entry.Reference as StateObservation), value.MemberKey, ((value.ComponentLength == 0) ? null : Components(entry: value).ToArray()));
            }
            return new ArenaUndoSegmentSnapshot(Rewindable, entries);
        }
        public void Restore(ArenaUndoSegmentSnapshot snapshot, CellKeyTable keys) {
            Reset(rewindable: snapshot.Rewindable);
            foreach (var entry in snapshot.Entries) {
                object? reference = entry.Column switch {
                    ArenaColumn.Text => entry.Text,
                    ArenaColumn.Visibility => entry.Visibility,
                    ArenaColumn.Observation => entry.Observation,
                    _ => null,
                };

                // Retain the ledger-owned name, not a separate decoded string per historical entry.
                // Validation already proved the key exists; this keeps import within the same reservation.
                string? memberName = null;
                var number = entry.Number;

                if (entry.MemberKey is { } spelling) {
                    if (!keys.TryResolve(CellName.Parse(candidate: spelling), out var key)) {
                        throw new InvalidOperationException(message: "Validated retained member key disappeared during import.");
                    }
                    memberName = keys.Names[key.Ordinal].Value;
                    number = key.Ordinal;
                }
                Add(new ArenaJournalEntry(Column: entry.Column, Index: entry.Index, Number: number, Reference: reference), (entry.Components ?? []), memberName);
            }
        }
        // A cell position folds as its row and its offset in the row, so the hash reads what was retained and never
        // where the row's storage stands.
        public void AddTo(ref ProbeHash hash, ArenaLayout layout) {
            hash.Add(value: (Rewindable ? 1UL : 0UL));
            hash.Add(value: ((ulong)m_count));
            for (var index = 0; (index < m_count); index++) {
                var value = m_entries[index];

                hash.Add(value: ((ulong)value.Entry.Column));
                if ((ArenaColumns.Space(column: value.Entry.Column) == ArenaIndexSpace.Cell) && (layout.RowOf(column: value.Entry.Column, index: value.Entry.Index) is var row and >= 0)) {
                    hash.Add(value: ((ulong)row));
                    hash.Add(value: ((ulong)(value.Entry.Index - layout[row].CellStart)));
                } else {
                    hash.Add(value: ((ulong)value.Entry.Index));
                }
                var number = value.Entry.Column switch {
                    ArenaColumn.MemberKey => ((value.MemberKey is null) ? -1L : 0L),
                    ArenaColumn.Vector => 0L,
                    _ => value.Entry.Number,
                };

                hash.Add(value: ((ulong)number));
                hash.Add(value: value.MemberKey);
                if (value.ComponentLength > 0) {
                    hash.Add(values: System.Runtime.InteropServices.MemoryMarshal.Cast<sbyte, byte>(span: Components(entry: value)));
                } else if (value.Entry.Reference is StateVisibility visibility) {
                    StateVisibilityHash.Append(hash: ref hash, visibility: visibility);
                } else if (value.Entry.Reference is StateObservation observation) {
                    hash.Add(value: ((ulong)observation.Tick));
                    hash.Add(value: (observation.Visible ? 1UL : 0UL));
                } else {
                    hash.Add(value: (value.Entry.Reference as string));
                }
            }
        }
    }
    private readonly record struct ArenaUndoEntry(ArenaJournalEntry Entry, int ComponentOffset, int ComponentLength, string? MemberKey);
}
