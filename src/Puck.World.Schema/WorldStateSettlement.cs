using Puck.Maths;

namespace Puck.World;

/// <summary>Settles the rows an installed state section is born with: a clock on every cell whose effective behavior
/// is timed and whose record carries none, and the cells of every derived board. A booting document also settles
/// which state entries of its responsive placements hold (<see cref="SettleResponses"/>).</summary>
/// <remarks>An install is a birth, so a rotation, an accumulation, or an ease runs from the tick the cell was
/// installed at rather than from the origin, and a derived board holds what its own tokens and codes rows recompute.
/// Every other field of every row stays the document's own, and settling an already-settled document returns the
/// instance it was given — which is what lets a caller settle before admission and install the exact document its
/// receipt names.</remarks>
public static class WorldStateSettlement {
    /// <summary>Returns the time an unstepped world's arena is born at.</summary>
    /// <param name="definition">The world document.</param>
    /// <returns>The boot time.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static ArenaTime BootTime(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return new ArenaTime(
            Dynamics: definition.Dynamics,
            EngineTick: 0UL,
            Tick: 0UL,
            TicksPerSecond: definition.SimulationRateHz
        );
    }
    /// <summary>Settles a document against an arena seeded from it at <paramref name="time"/>.</summary>
    /// <param name="definition">The document to settle.</param>
    /// <param name="time">The tick pair and dynamics the seed is born at.</param>
    /// <returns>The settled document, or the same instance when nothing settled.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDefinition Settle(WorldDefinition definition, in ArenaTime time) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        if (definition.State.Count == 0) {
            return definition;
        }
        WorldBootWork.Count(kind: WorldBootWork.ArenaBuilds);
        WorldBootWork.Count(kind: WorldBootWork.ArenaScratchBuilds);
        if (!StateArena.TryCreate(
            arena: out var seeded,
            catalog: definition.StateCatalog,
            options: WorldSlotLanes.Options(definition: definition),
            reason: out _,
            section: definition.StateRaw,
            time: in time
        )) {
            return definition;
        }
        // The seeded arena is read here alone, and the rows it hands back are its exports' copies.
        using (seeded) {
            return SettleFrom(
                definition: definition,
                seeded: seeded
            );
        }
    }
    /// <summary>Settles a document ahead of the one admission that will validate it: its contributed state declared,
    /// its mounted placements posed by their mounts (<see cref="WorldSocketMount.PoseMounted"/>), and its state
    /// settled.</summary>
    /// <param name="definition">The drawn document a loader is about to admit.</param>
    /// <returns>The settled document, or the same instance when nothing settled or the section cannot be held.</returns>
    /// <remarks>This runs over a document admission has not yet proved, so a section no arena can hold is handed on
    /// unchanged and the admission names the refusal in its own words.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDefinition SettleBeforeAdmission(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        definition = WorldSocketMount.PoseMounted(definition: WorldContributionState.Declare(definition));
        try {
            var time = BootTime(definition: definition);

            return SettleResponses(
                definition: Settle(
                    definition: definition,
                    time: in time
                ),
                time: in time
            );
        } catch (Exception) {
            return definition;
        }
    }
    /// <summary>Settles which state entries of each responsive placement hold in the document's own state, so a
    /// document is born showing the prototypes its first response sweep would show and its first presented frame plans
    /// no mesh that sweep then drops. Each <see cref="WorldPlacementResponseCondition.StateCondition"/> entry's bit is
    /// its <see cref="WorldPlacementResponseCondition.StateCondition.Holds"/> reading; a field entry's bit stays as the
    /// document carries it, since the field lattice is the server's and steps before the first sweep reads it.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDefinition SettleResponses(WorldDefinition definition, in ArenaTime time) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var rows = definition.Placements;
        List<WorldPlacement>? settled = null;

        for (var index = 0; (index < rows.Count); index++) {
            var placement = rows[index];

            if (placement.Respond is not { Count: > 0 } responses) {
                continue;
            }

            // A field entry keeps the bit it holds; every state entry is settled from the document's cells.
            var count = Math.Min(val1: responses.Count, val2: WorldResponseCapacity.MaxEntries);
            var words = new ulong[BitWords.WordsFor(members: Math.Max(val1: count, val2: placement.Holding.Span))];

            placement.Holding.AsWords().CopyTo(destination: words);

            for (var entry = 0; (entry < count); entry++) {
                if (responses[entry]?.When is not WorldPlacementResponseCondition.StateCondition state) {
                    continue;
                }

                if (state.Holds(
                    definition: definition,
                    engineTick: time.EngineTick,
                    tick: time.Tick
                )) {
                    BitWords.Add(index: entry, words: words);
                } else {
                    BitWords.Remove(index: entry, words: words);
                }
            }

            var holding = WorldResponseHolding.Of(words: words);

            if (holding == placement.Holding) {
                continue;
            }

            settled ??= new List<WorldPlacement>(collection: rows);
            settled[index] = (placement with { Holding = holding });
        }

        return ((settled is null)
            ? definition
            : (definition with { PlacementRowsRaw = settled })
        );
    }
    /// <summary>Settles a document against an arena a caller already seeded from it.</summary>
    /// <param name="definition">The document to settle.</param>
    /// <param name="seeded">The arena seeded from that document's own state section.</param>
    /// <param name="bornRows">The names of the rows the arena was born with from the document, or <see langword="null"/>
    /// when every row was: a row outside it carries live values the document's seeds do not describe, so it is not
    /// settled.</param>
    /// <returns>The settled document, or the same instance when nothing settled.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="seeded"/> is
    /// <see langword="null"/>.</exception>
    public static WorldDefinition SettleFrom(WorldDefinition definition, StateArena seeded, IReadOnlySet<string>? bornRows = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: seeded);

        var rows = definition.AuthoredState;

        if (bornRows is { Count: 0 }) {
            return definition;
        }
        List<WorldStateRow>? settled = null;

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];

            if ((bornRows is not null) && !bornRows.Contains(item: row.Name.Value)) {
                continue;
            }
            if (!seeded.Catalog.TryResolve(StateLane.Document, row.Name, out var handle)) {
                continue;
            }
            // A derived board's cells are the arena's own recompute, never the document's — the board is never
            // authored, only derived. A board the recompute agrees with is left as the very object the caller
            // handed over, so a settlement that changed no board keeps the definition it was given and the
            // compilation receipt that names it.
            if (row.Inverse is not null) {
                var born = seeded.ToRow(handle.Ordinal);
                if (SameBoardCells(
                    left: row.Cells,
                    right: born.Cells
                )) {
                    continue;
                }

                settled ??= new List<WorldStateRow>(collection: rows);
                settled[index] = (row with { Cells = born.Cells });

                continue;
            }
            if (!seeded.Layout[handle.Ordinal].HasColumn(ArenaColumn.ClockSet) || row.Cells is not { Count: > 0 } cells) {
                continue;
            }

            List<StateCell>? bornCells = null;

            for (var cell = 0; (cell < cells.Count); cell++) {
                if (
                    (cells[cell].Clock is not null) ||
                    !seeded.Keys.TryResolve(cells[cell].Key, out var key) ||
                    seeded.ReadClock(handle.Ordinal, key) is not { } clock
                ) {
                    continue;
                }

                bornCells ??= new List<StateCell>(collection: cells);
                bornCells[cell] = (cells[cell] with { Clock = clock });
            }

            if (bornCells is null) {
                continue;
            }

            settled ??= new List<WorldStateRow>(collection: rows);
            settled[index] = (row with { Cells = bornCells });
        }

        return ((settled is null)
            ? definition
            : definition.WithWorldState(rows: settled)
        );
    }

    // A board is a key and a value per occupied cell; nothing else about its cells is derived, so nothing else
    // decides whether the recompute moved it.
    private static bool SameBoardCells(IReadOnlyList<StateCell>? left, IReadOnlyList<StateCell>? right) {
        var authored = (left ?? []);
        var derived = (right ?? []);

        if (authored.Count != derived.Count) {
            return false;
        }

        for (var index = 0; (index < authored.Count); index++) {
            if (
                (authored[index].Key != derived[index].Key) ||
                (authored[index].Value != derived[index].Value)
            ) {
                return false;
            }
        }

        return true;
    }
}
