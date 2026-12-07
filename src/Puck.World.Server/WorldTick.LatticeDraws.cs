using Puck.Physics.Fields;

namespace Puck.World.Server;

public sealed partial class WorldTick {
    // Paints every lattice row's draw fill at the pass its cursor/masks name — the whole-field counterpart of the
    // boot resolver's first fill for a state-row site. Runs once at construction (the lattice is allocated by then
    // and never reallocated for the server's life), and again for one row after a Generate on it advances that
    // row's pass. Reactions then evolve the drawn cells like any other paint.
    // At boot the lattice constructor has seeded ordinary paint. A cover needs the compiled solids that were
    // unavailable then, so seed those lattices again in paint order. Whole-state restarts seed every lattice.
    internal void SeedLatticeFields(WorldDefinition definition, bool atBoot = false) {
        var coverQuery = Host.Population.SolidField?.StaticQuery;
        var seed = (definition.Generation?.WorldSeed ?? 0UL);

        foreach (var region in Host.Population.FieldRegions) {
            if (!atBoot || region.Lattice.Input.Paint.Any(predicate: static fill => fill is FieldFillInput.Cover)) {
                region.Lattice.Reseed(worldSeed: seed, coverQuery: coverQuery);
            }
        }

        foreach (var row in (definition.State ?? [])) {
            if (WorldLatticeFill.FindDraw(trait: row.Field) is not null) {
                PaintLatticeDraw(
                    definition: definition,
                    row: row
                );
            }
        }
    }

    private void PaintLatticeDraw(WorldDefinition definition, WorldStateRow row) {
        if (
            !Host.Population.TryFieldForRow(row.Name.Value, out var region, out _) ||
            (WorldLatticeFill.FindDraw(trait: row.Field) is not { } fill) ||
            !region!.Lattice.TryFieldIndex(
            field: out var field,
            name: row.Name.Value
        )
        ) {
            return;
        }

        var lattice = region!.Lattice;

        if (!GeneratorEngine.TryResolveSource(
            generators: definition.Generators,
            draw: new Draw(
                Source: fill.Source,
                Generator: fill.Generator
            ),
            generator: out var generator,
            reason: out var resolveReason
        )) {
            throw new InvalidOperationException(message: $"state row '{row.Name}' draw fill {resolveReason} (a validated document must still resolve when it paints).");
        }

        var site = WorldDrawSites.StateRow(rowName: row.Name);
        var worldSeed = (definition.Generation?.WorldSeed ?? 0UL);
        var fireReason = string.Empty;

        // Boot admission (WorldDrawBootResolver.TryResolve) and the generate compose refuse a pass this source cannot
        // draw, by name, through the same TryAdvanceLatticePass; a refusal here is a pass neither of them ran.
        if (!lattice.TryFillFromDraw(
            field: field,
            draw: (Span<long> pass) => GeneratorEngine.TryFireBatch(
                generator: generator,
                targetKind: CellKind.Fixed,
                seed: GeneratorEngine.ComputeDrawSeed(
                    documentSeed: worldSeed,
                    instanceIdentity: Host.InstanceIdentity,
                    site: site
                ),
                cursor: row.DrawCursor,
                masks: row.DrawnMasks,
                values: pass,
                masksAfter: out _,
                advances: out _,
                reason: out fireReason
            ),
            worldSeed: worldSeed,
            coverQuery: Host.Population.SolidField?.StaticQuery
        )) {
            throw new InvalidOperationException(message: $"state row '{row.Name}' draw fill {fireReason} (a validated document must still draw when it paints).");
        }
    }

    // Every apply and every undo preserves the live lattice allocation and reaction state. Repaint only rows whose
    // persisted draw position or draw fill actually moved, so an unrelated mutation cannot erase evolved cells.
    // Pairs a current row with its previous self by array position (a name compare, not a scan) whenever both row
    // lists carry the same count — the common case, since almost every mutation kind that reaches here changes a
    // row's own cursor/masks/field rather than adding, removing, or reordering rows — and falls back to a name-keyed
    // map, built once and reused for the rest of this call, only for a row a position pairing did not resolve. Either
    // path is O(rows) total; a per-row WorldDefinitionRows.FindStateRow scan against the whole previous list would be
    // O(rows squared).
    internal void RepaintChangedLatticeDraws(WorldDefinition previous, WorldDefinition current) {
        if (ReferenceEquals(
            objA: previous.State,
            objB: current.State
        )) {
            return;
        }

        var previousRows = (previous.State ?? []);
        var currentRows = (current.State ?? []);
        var sameCount = (previousRows.Count == currentRows.Count);
        Dictionary<string, WorldStateRow>? previousByName = null;

        for (var index = 0; (index < currentRows.Count); index++) {
            var row = currentRows[index];

            if (WorldLatticeFill.FindDraw(trait: row.Field) is not { } fill) {
                continue;
            }

            WorldStateRow? oldRow = null;

            if (
                sameCount &&
                string.Equals(
                a: previousRows[index].Name.Value,
                b: row.Name.Value,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                oldRow = previousRows[index];
            } else {
                previousByName ??= BuildRowsByName(rows: previousRows);
                previousByName.TryGetValue(
                    key: row.Name.Value,
                    value: out oldRow
                );
            }

            if (
                (oldRow is { } found) &&
                (
                    (found.DrawCursor != row.DrawCursor) ||
                    !SameMasks(
                left: found.DrawnMasks,
                right: row.DrawnMasks
            ) ||
                    !Equals(
                objA: WorldLatticeFill.FindDraw(trait: found.Field),
                objB: fill
            )
                )
            ) {
                PaintLatticeDraw(
                    definition: current,
                    row: row
                );
            }
        }
    }

    private static Dictionary<string, WorldStateRow> BuildRowsByName(IReadOnlyList<WorldStateRow> rows) {
        var byName = new Dictionary<string, WorldStateRow>(
            capacity: rows.Count,
            comparer: StringComparer.Ordinal
        );

        for (var index = 0; (index < rows.Count); index++) {
            byName[rows[index].Name.Value] = rows[index];
        }

        return byName;
    }
    private static bool SameMasks(IReadOnlyList<ClosedBitset256>? left, IReadOnlyList<ClosedBitset256>? right) {
        var leftCount = (left?.Count ?? 0);

        if (leftCount != (right?.Count ?? 0)) {
            return false;
        }

        for (var index = 0; (index < leftCount); index++) {
            if (left![index] != right![index]) {
                return false;
            }
        }

        return true;
    }
}
