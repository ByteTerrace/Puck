using System.Runtime.InteropServices;

using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics.Fields;

namespace Puck.World.Server;

public sealed partial class WorldTick {
    // Per-placement memo for the response sweep's skip: offsets into native observed-value slabs and the holding mask
    // the row carried after that sweep. Populated only for a placement whose every entry is a State condition — a Field
    // entry has no comparably cheap "did anything move" proof, so such a placement is swept in full every tick.
    private readonly NativeStorage m_responseStorage = new();
    private OwnedBuffer<long>? m_observedValuesSlab;
    private OwnedBuffer<byte>? m_observedPresentSlab;
    private readonly Dictionary<string, (int Offset, int Count, WorldResponseHolding Holding)> m_responseObservedValues = new(comparer: StringComparer.Ordinal);
    // The sweep's scratch, reused every tick: each moved row with its index, its new holding and the slice into
    // m_responseMoveValues/m_responseMovePresent that admits a skip (-1 when the row cannot be skipped).
    private readonly List<(WorldPlacement Placement, int Row, WorldResponseHolding Holding, int ObservedStart, int ObservedCount)> m_responseMoves = [];
    private readonly List<long> m_responseMoveValues = [];
    private readonly List<byte> m_responseMovePresent = [];
    // The cell values and the holding words one responder's evaluation reads and writes, grown to the widest row swept.
    private long[] m_responseValues = [];
    private byte[] m_responsePresent = [];
    private ulong[] m_responseWords = [];
    private readonly List<(int Row, WorldResponseHolding Holding)> m_responseSelection = [];
    private OwnedBuffer<int>? m_responseOrdinalsSlab;
    private OwnedBuffer<ulong>? m_responseVersionsSlab;
    private readonly List<Responder> m_responders = [];
    // The responders an index rebuild may keep, by the response list each was derived from (IndexResponders).
    private readonly Dictionary<IReadOnlyList<WorldPlacementResponse>, Responder> m_responderReuse = new(comparer: ReferenceEqualityComparer.Instance);
    private WorldDefinition? m_respondersOf;

    /// <summary>Describes every placement carrying a response trait: the prototype it shows, its authored one, and
    /// which entries the last sweep recorded as holding.</summary>
    internal string DescribeResponses() {
        var lines = new List<string>();
        var placements = Host.Document.Definition.Placements;

        for (var placementIndex = 0; (placementIndex < placements.Count); placementIndex++) {
            var placement = placements[placementIndex];

            if (placement.Respond is not { Count: > 0 } responses) {
                continue;
            }

            var holds = new List<string>();

            foreach (var index in placement.Holding) {
                if (index < responses.Count) {
                    holds.Add(item: $"[{index}] {DescribeCondition(condition: responses[index].When)} -> {responses[index].PrototypeId}");
                }
            }

            lines.Add(item: $"'{placement.Id}' prototype={placement.ShownPrototypeId} authored={placement.PrototypeId} holds={((holds.Count == 0)
                ? "none"
                : string.Join(
                    separator: ", ",
                    values: holds
                ))}");
        }

        return ((lines.Count == 0)
            ? "[world.responses: none declared]"
            : $"[world.responses: {string.Join(
                separator: "; ",
                values: lines
            )}]"
        );
    }

    private static string DescribeCondition(WorldPlacementResponseCondition condition) => (condition switch {
        WorldPlacementResponseCondition.FieldCondition field => $"{field.Field} {field.Comparison}",
        WorldPlacementResponseCondition.StateCondition state => $"state:{state.State}{((state.Key is { } key)
        ? $".{key}"
        : string.Empty)} {state.Comparison}",
        _ => "?",
    });
    // Runs after StepFields, so a Field entry reads this tick's own lattice writes. A State entry reads the installed
    // document directly (WorldStateReader, the same reader every other row-name comparand in this file goes
    // through), so it sees a rule's own write the moment EvaluateWorldRules' end-of-tick fold installs it, and a field
    // reaction's or the console's write the moment it installs, both within this same tick's sweep. Every row whose
    // holding moved this tick lands in one selection install (WorldDocument.InstallResponseSelection), so a switch
    // that flips several rows replaces the live rows once and delivers them once.
    // The one place a machine's RunsWhen is decided: after the rule frame folds, so a rule's write starts or stops its
    // machine on the tick it lands, and before the machines step (ResumeTick). The verdict is derived from the arena on
    // every tick, so a replay or a restored checkpoint gates exactly as the recorded run did. A machine's ContentBy title
    // is decided here too, on the same terms: the host mounts a title only on the tick its cell changes. So is whether
    // anyone attends a machine that authors an attention (MachineAttended), after the population's advance, so a body
    // that walked into reach or engaged this tick resumes its machine on this tick.
    private IReadOnlyList<WorldMachine>? m_gatedMachines;
    private bool m_gatesMachines;

    private void GateMachines(ulong tick) {
        var definition = Host.Document.Definition;
        var machines = definition.Machines;

        if (!m_gatesMachines && (m_gatedMachines == machines)) { return; }
        m_gatedMachines = machines;
        m_gatesMachines = false;

        var occupiedRead = false;

        // Every declared machine is told its verdicts, so a row that drops its condition or its attention, or a name
        // declared again without one, is never left held back by an earlier tick.
        for (var index = 0; (index < machines.Count); index++) {
            if (machines[index] is not { } machine) { continue; }
            m_gatesMachines |= ((machine.RunsWhen is not null) || (machine.ContentBy is not null) || (machine.Attention is not null));
            Host.Machines.SelectContent(
                instance: machine.Name,
                title: (machine.ContentBy?.Read(arena: Host.Arena, definition: definition, tick: tick, engineTick: CompletedEngineTicks) ?? 0)
            );
            var attended = ((machine.Attention is not { } attention) || MachineAttended(attention: attention, definition: definition, machine: machine.Name, occupiedRead: ref occupiedRead));
            var runs = (machine.RunsWhen?.Holds(arena: Host.Arena, definition: definition, tick: tick, engineTick: CompletedEngineTicks) ?? true);

            Host.MachineTape.Gate(attended: attended, instance: machine.Name, runs: runs);
            Host.Machines.GateRunning(attended: attended, instance: machine.Name, runs: runs);
        }
    }
    private void SweepPlacementResponses(ulong tick) {
        m_responseMoves.Clear();
        m_responseMoveValues.Clear();
        m_responseMovePresent.Clear();

        var definition = Host.Document.Definition;
        var placements = definition.Placements;
        var arena = Host.Arena;

        IndexResponders(definition: definition);
        foreach (var responder in m_responders) {
            var placementIndex = responder.Index;
            var placement = placements[placementIndex];
            var responses = placement.Respond!;
            // Two cells an entry at most: its primary and its comparand.
            var reads = (Math.Min(val1: responses.Count, val2: WorldResponseCapacity.MaxEntries) * 2);

            if (m_responseValues.Length < reads) {
                m_responseValues = new long[reads];
                m_responsePresent = new byte[reads];
            }

            var values = m_responseValues.AsSpan();
            var present = m_responsePresent.AsSpan();

            if (responder.RowsUnmoved(owner: this, arena: arena, holding: placement.Holding)) {
                continue;
            }
            responder.Forget();

            var skippable = TryReadResponseSnapshot(
                count: out var count,
                definition: Host.Document.Definition,
                present: present,
                responses: responses,
                tick: tick,
                engineTick: CompletedEngineTicks,
                values: values
            );

            if (
                skippable &&
                ObservedValuesUnchanged(
                holding: placement.Holding,
                placementId: placement.Id,
                values: values[..count],
                present: present[..count]
            )
            ) {
                responder.Observe(owner: this, arena: arena, holding: placement.Holding);
                continue;
            }

            var holding = ResolveHolding(
                position: responder.Position,
                responses: responses,
                tick: tick
            );

            if (holding == placement.Holding) {
                if (skippable) {
                    StoreObservedValues(placementId: placement.Id, holding: holding, values: values[..count], present: present[..count]);
                    responder.Observe(owner: this, arena: arena, holding: holding);
                } else if (m_responseObservedValues.Count > 0) {
                    m_responseObservedValues.Remove(key: placement.Id);
                }

                continue;
            }

            var moveStart = -1;
            var moveCount = 0;

            if (skippable) {
                moveStart = m_responseMoveValues.Count;
                moveCount = count;
                for (var index = 0; (index < count); index++) {
                    m_responseMoveValues.Add(item: values[index]);
                    m_responseMovePresent.Add(item: present[index]);
                }
            }
            m_responseMoves.Add(item: (placement, placementIndex, holding, moveStart, moveCount));
        }

        if (m_responseMoves.Count == 0) {
            return;
        }

        m_responseSelection.Clear();

        foreach (var move in m_responseMoves) {
            m_responseSelection.Add(item: (move.Row, move.Holding));
        }

        Host.Document.InstallResponseSelection(holdings: m_responseSelection);

        var moveValues = CollectionsMarshal.AsSpan(list: m_responseMoveValues);
        var movePresent = CollectionsMarshal.AsSpan(list: m_responseMovePresent);

        foreach (var (placement, _, holding, observedStart, observedCount) in m_responseMoves) {
            if (observedStart >= 0) {
                StoreObservedValues(
                    placementId: placement.Id,
                    holding: holding,
                    values: moveValues.Slice(start: observedStart, length: observedCount),
                    present: movePresent.Slice(start: observedStart, length: observedCount)
                );
            } else if (m_responseObservedValues.Count > 0) {
                m_responseObservedValues.Remove(key: placement.Id);
            }

            var responses = placement.Respond!;

            if (Host.Output.HasNarrationSink) {
                var respondId = placement.Id;
                var respondShown = (placement with { Holding = holding });
                var respondPrevious = placement.ShownPrototypeId;
                var respondTarget = respondShown.ShownPrototypeId;
                var respondEntry = WorldPlacementResponse.ShownEntry(placement: respondShown);

                if (!string.Equals(
                    a: respondPrevious,
                    b: respondTarget,
                    comparisonType: StringComparison.Ordinal
                )) {
                    Host.Output.Narrate(
                        channel: "world.respond",
                        text: ((respondEntry >= 0)
                            ? $"[world.respond: '{respondId}' {respondPrevious} -> {respondTarget} (entry {respondEntry}: {DescribeCondition(condition: responses[respondEntry].When)})]"
                            : $"[world.respond: '{respondId}' {respondPrevious} -> {respondTarget} (no entry holds)]")
                    );
                }
            }
        }
    }
    // The placements carrying a response trait in the installed definition, in placement order, each with what the
    // sweep derives from the definition alone: its resolved position and the arena rows its State entries read.
    // Rebuilt when the definition is replaced; a response or deal install replaces it.
    // A responder whose placement kept its index, position and response list (a lift's step installs a definition a tick
    // and moves only its own rows) is the same responder again, its rows derived once; it forgets what it observed, as a
    // fresh one would.
    private void IndexResponders(WorldDefinition definition) {
        if (ReferenceEquals(objA: m_respondersOf, objB: definition)) { return; }
        var previous = m_respondersOf;
        m_respondersOf = definition;
        if (previous is not null && !definition.HoldingsFrom(previous).IsEmpty) {
            // The position and the declared selectors stand. RowsUnmoved also
            // checks the mask, so a changed selector cannot reuse its verdict.
            return;
        }
        m_responderReuse.Clear();
        foreach (var held in m_responders) { m_responderReuse[held.Responses] = held; }
        m_responders.Clear();
        var count = 0;
        var placements = definition.Placements;

        foreach (var index in WorldPlacementIndex.Of(placements: placements).Responders) {
            var placement = placements[index];
            var responses = placement.Respond!;
            // Position is read only by FieldCondition entries; StateCondition responders never resolve placement frames.
            var position = (HasFieldCondition(responses: responses)
                ? FixedVector3.FromVector3(value: WorldDefinitionRows.ResolvedPosition(definition: definition, placement: placement))
                : default);

            var responder = ((m_responderReuse.TryGetValue(key: responses, value: out var kept) && (kept.Index == index) && (kept.Position == position))
                ? kept
                : new Responder(index: index, position: position, responses: responses, rows: ResponderRows(responses: responses)));
            count = responder.Reindex(offset: count);
            m_responders.Add(item: responder);
        }

        // A full reindex invalidates all observations, including those of reused responders.
        // Holding-only installs return above with their existing offsets and stamps intact.
        if (count > 0) {
            (m_responseOrdinalsSlab ??= m_responseStorage.Buffer<int>(length: 0)).Resize(length: count, clear: false, preserve: false);
            (m_responseVersionsSlab ??= m_responseStorage.Buffer<ulong>(length: 0)).Resize(length: count, clear: false, preserve: false);
        }
        m_responderReuse.Clear();
    }

    private static bool HasFieldCondition(IReadOnlyList<WorldPlacementResponse> responses) {
        for (var index = 0; (index < responses.Count); index++) {
            if (responses[index].When is not WorldPlacementResponseCondition.StateCondition) {
                return true;
            }
        }
        return false;
    }

    // The rows every State entry reads (its primary and its comparand), or null when an entry is a Field condition or
    // reads a row no arena version can vouch for: one that does not resolve, or one whose value moves with time.
    private static string[]? ResponderRows(IReadOnlyList<WorldPlacementResponse> responses) {
        var count = 0;

        for (var index = 0; (index < responses.Count); index++) {
            if (responses[index].When is not WorldPlacementResponseCondition.StateCondition state) {
                return null;
            }
            count += ((state.ComparandState is not null) ? 2 : 1);
        }
        if (count == 0) {
            return [];
        }

        var rows = new string[count];
        var write = 0;

        for (var index = 0; (index < responses.Count); index++) {
            var state = ((WorldPlacementResponseCondition.StateCondition)responses[index].When);

            rows[write++] = state.State;
            if (state.ComparandState is { } comparand) {
                rows[write++] = comparand;
            }
        }
        return rows;
    }

    // One responding placement's derived inputs, and the arena row versions its last full evaluation read under the
    // holding it confirmed. While the same arena and catalog hold every one of those rows at the same version, no row
    // it reads moved, so the value snapshot that evaluation recorded still matches and the sweep skips it unread. A row
    // with a value-over-time trait never vouches: its read moves with the clock while its version stands still.
    private sealed class Responder(int index, FixedVector3 position, IReadOnlyList<WorldPlacementResponse> responses, string[]? rows) {
        public IReadOnlyList<WorldPlacementResponse> Responses { get; } = responses;
        private int m_offset;
        private StateArena? m_arena;
        private StateCatalog? m_catalog;
        private WorldResponseHolding m_holding;
        private bool m_observed;

        public int Index { get; } = index;
        public FixedVector3 Position { get; } = position;

        public int Reindex(int offset) {
            Forget();
            m_offset = offset;
            return checked(offset + (rows?.Length ?? 0));
        }

        public bool RowsUnmoved(WorldTick owner, StateArena arena, WorldResponseHolding holding) {
            if (!m_observed || (m_holding != holding) || !ReferenceEquals(objA: m_arena, objB: arena) || !ReferenceEquals(objA: m_catalog, objB: arena.Catalog)) { return false; }
            for (var row = 0; (row < rows!.Length); row++) {
                if (arena.RowVersion(rowOrdinal: owner.m_responseOrdinalsSlab![m_offset + row]) != owner.m_responseVersionsSlab![m_offset + row]) { return false; }
            }
            return true;
        }
        public void Forget() => m_observed = false;
        public void Observe(WorldTick owner, StateArena arena, WorldResponseHolding holding) {
            if (rows is null) { return; }
            for (var row = 0; (row < rows.Length); row++) {
                if (!arena.Catalog.TryResolve(lane: StateLane.Document, name: rows[row], handle: out var handle) || arena.Layout[handle.Ordinal].VariesWithTime) { return; }
                owner.m_responseOrdinalsSlab![m_offset + row] = handle.Ordinal;
                owner.m_responseVersionsSlab![m_offset + row] = arena.RowVersion(rowOrdinal: handle.Ordinal);
            }
            m_arena = arena;
            m_catalog = arena.Catalog;
            m_holding = holding;
            m_observed = true;
        }
    }

    // One bit per authored entry whose condition holds, bit i for entry i. A Field condition reads the cell coupled to
    // the placement's resolved position; a State condition needs no cell at all.
    private WorldResponseHolding ResolveHolding(FixedVector3 position, IReadOnlyList<WorldPlacementResponse> responses, ulong tick) {
        var count = Math.Min(val1: responses.Count, val2: WorldResponseCapacity.MaxEntries);
        var wordCount = BitWords.WordsFor(members: count);

        if (m_responseWords.Length < wordCount) {
            m_responseWords = new ulong[wordCount];
        }

        var words = m_responseWords.AsSpan(start: 0, length: wordCount);

        words.Clear();
        for (var index = 0; (index < count); index++) {
            var holds = responses[index].When switch {
                WorldPlacementResponseCondition.FieldCondition field => (Host.Population.TryFieldForRow(field.Field, out var region, out _) &&
                    region!.Lattice.TryBodyCellOf(cell: out var cell, position: position) && FieldConditionHolds(field, region.Lattice, cell, tick)),
                WorldPlacementResponseCondition.StateCondition state => state.Holds(arena: Host.Arena, definition: Host.Document.Definition, tick: tick, engineTick: CompletedEngineTicks),
                _ => false,
            };

            if (holds) { BitWords.Add(index: index, words: words); }
        }
        return WorldResponseHolding.Of(words: words);
    }
    private bool FieldConditionHolds(WorldPlacementResponseCondition.FieldCondition condition, FieldLattice lattice, int cell, ulong tick) {
        if (!lattice.TryFieldIndex(
            name: condition.Field,
            field: out var field
        )) {
            return false;
        }

        var expected = ((condition.Value.Row is { } row)
            ? ReadScalarSlot(
                row: row,
                tick: tick
            )
            : FixedQ4816.FromDouble(value: (condition.Value.Literal ?? 0f))
        );

        return condition.Comparison.Holds(
            value: lattice.Value(
                cell: cell,
                field: field
            ),
            expected: expected
        );
    }
    // Reads every State entry's primary (and, when authored, comparand) cell straight off the installed document —
    // the snapshot the skip below compares tick to tick. Returns false (never skippable) the moment any entry is a
    // Field condition, so a mixed respond list is always swept in full.
    private bool TryReadResponseSnapshot(WorldDefinition definition, IReadOnlyList<WorldPlacementResponse> responses, ulong tick, ulong engineTick, Span<long> values, Span<byte> present, out int count) {
        count = 0;

        for (var responseIndex = 0; (responseIndex < responses.Count); responseIndex++) {
            if (responses[responseIndex].When is not WorldPlacementResponseCondition.StateCondition state) {
                return false;
            }

            ReadResponseSnapshotCell(
                definition: definition,
                row: state.State,
                key: state.Key,
                tick: tick,
                engineTick: engineTick,
                values: values,
                present: present,
                index: count
            );
            count++;

            if (state.ComparandState is { } comparandRow) {
                ReadResponseSnapshotCell(
                    definition: definition,
                    row: comparandRow,
                    key: state.ComparandKey,
                    tick: tick,
                    engineTick: engineTick,
                    values: values,
                    present: present,
                    index: count
                );
                count++;
            }
        }

        return true;
    }
    private void ReadResponseSnapshotCell(WorldDefinition definition, string row, string? key, ulong tick, ulong engineTick, Span<long> values, Span<byte> present, int index) {
        var found = (WorldStateReader.TryRead(arena: Host.Arena,
            definition: definition,
            engineTick: engineTick,
            key: key,
            rawValue: out var raw,
            row: out _,
            rowName: row,
            text: out _,
            tick: tick
        ) && (raw is not null));

        present[index] = ((byte)(found ? 1 : 0));
        values[index] = (raw ?? 0L);
    }
    private bool ObservedValuesUnchanged(string placementId, WorldResponseHolding holding, ReadOnlySpan<long> values, ReadOnlySpan<byte> present) {
        if (
            !m_responseObservedValues.TryGetValue(
            key: placementId,
            value: out var cached
        ) ||
            (cached.Holding != holding) ||
            (cached.Count != values.Length) ||
            (m_observedValuesSlab is null) ||
            (m_observedPresentSlab is null)
        ) {
            return false;
        }

        return (
            m_observedValuesSlab.AsSpan(start: cached.Offset, length: cached.Count).SequenceEqual(other: values) &&
            m_observedPresentSlab.AsSpan(start: cached.Offset, length: cached.Count).SequenceEqual(other: present)
        );
    }

    private void StoreObservedValues(string placementId, WorldResponseHolding holding, ReadOnlySpan<long> values, ReadOnlySpan<byte> present) {
        var count = values.Length;
        var valuesSlab = (m_observedValuesSlab ??= m_responseStorage.Buffer<long>(length: 0, capacity: Math.Max(val1: 256, val2: count)));
        var presentSlab = (m_observedPresentSlab ??= m_responseStorage.Buffer<byte>(length: 0, capacity: Math.Max(val1: 256, val2: count)));

        if (m_responseObservedValues.TryGetValue(key: placementId, value: out var existing) && (existing.Count >= count)) {
            values.CopyTo(destination: valuesSlab.AsSpan(start: existing.Offset, length: count));
            present.CopyTo(destination: presentSlab.AsSpan(start: existing.Offset, length: count));
            m_responseObservedValues[placementId] = (existing.Offset, count, holding);
            return;
        }

        var offset = valuesSlab.Length;

        values.CopyTo(destination: valuesSlab.Extend(count: count));
        present.CopyTo(destination: presentSlab.Extend(count: count));
        m_responseObservedValues[placementId] = (offset, count, holding);
    }
}
