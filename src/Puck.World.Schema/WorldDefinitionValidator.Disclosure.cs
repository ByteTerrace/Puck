using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World;

public static partial class WorldDefinitionValidator {
    private static void ValidateStateDisclosure(WorldDefinition definition, List<string> errors) {
        foreach (var row in definition.State) {
            if (row is null) {
                continue;
            }

            ValidateDisclosureRow(
                definition: definition,
                errors: errors,
                row: row
            );
        }
    }
    // One row's own disclosure shape: phaseOf, row/cell visibility and readersFrom, a secret draw site, each cell's
    // observation stamp, and a knowledge board's source/mask compatibility. Called once per row by the whole-
    // document walk above and by a state mutation's touched-row walk
    // (<see cref="WorldDefinitionValidator.TryValidateTouchedStateRows"/>).
    private static void ValidateDisclosureRow(WorldDefinition definition, WorldStateRow row, List<string> errors) {
        if (
            (row.PhaseOf is { } phaseOf) &&
            ((WorldDefinitionRows.FindStateRow(
            definition.State,
            phaseOf
        )?.Phase is null) || (row.Phase is not null))
        ) {
            errors.Add(item: $"state row '{row.Name}': phaseOf must name a distinct phase protocol row.");
        }

        ValidateVisibility(
            row.Visibility,
            row.Name.Value,
            errors
        );
        ValidateReadersFrom(
            definition,
            row.Visibility,
            row.Name.Value,
            errors
        );
        if (row.Draw is { } draw) {
            if (draw.Secret is not null && !draw.PrivateStream) {
                errors.Add(item: $"state row {row.Name}: an installed private sampler requires privateStream.");
            }
            if (draw.PrivateStream && (!GeneratorEngine.TryResolveSource(definition.Generators, draw, out var generator, out _) ||
                !GeneratorEngine.SupportsSecret(generator, row.Kind))) {
                errors.Add(item: $"state row {row.Name}: privateStream requires an integer streamDraw source with replacement.");
            }
        }
        foreach (var cell in (row.Cells ?? [])) {
            if (cell is null) {
                continue;
            }

            ValidateVisibility(
                cell.Visibility,
                row.Name.Value,
                errors
            );
            ValidateReadersFrom(
                definition,
                cell.Visibility,
                row.Name.Value,
                errors
            );
            if (
                row.IsSlot &&
                (cell.Visibility is not null)
            ) {
                errors.Add(item: $"state row '{row.Name}': slot visibility belongs on the row.");
            }

            if (
                (cell.Observation is { } observation) &&
                ((row.Knowledge is null) || (observation.Tick < 0))
            ) {
                errors.Add(item: $"state row '{row.Name}': observation stamps require a knowledge board and a bounded nonnegative tick.");
            }

            if (
                (row.Knowledge is not null) &&
                (cell.Observation is null)
            ) {
                errors.Add(item: $"state row '{row.Name}': every remembered cell requires an observation stamp.");
            }
        }
        if (row.Knowledge is not { } knowledge) {
            return;
        }

        var source = WorldDefinitionRows.FindStateRow(
            definition.State,
            knowledge.Source
        );
        var mask = WorldDefinitionRows.FindStateRow(
            definition.State,
            knowledge.Mask
        );
        const string KnowledgeShape = "knowledge requires an explicit audience and either compatible source/mask boards or compatible token-keyed source/positions rows plus a boolean mask board.";

        if (
            (row.Visibility is null) ||
            (source is null) ||
            (mask?.EffectiveDomain is not StateDomain.CellsOf maskBoard) ||
            (source.Knowledge is not null) ||
            (mask.Knowledge is not null) ||
            (source.Kind != row.Kind) ||
            (mask.Kind != CellKind.Bool) ||
            (row.Name.Value == knowledge.Source) ||
            (row.Name.Value == knowledge.Mask) ||
            (row.Min != source.Min) ||
            (row.Max != source.Max) ||
            (row.Overflow != source.Overflow)
        ) {
            errors.Add(item: $"state row '{row.Name}': {KnowledgeShape}");
            return;
        }
        var valid = false;

        if (knowledge.Positions is null) {
            valid = (
                (row.EffectiveDomain is StateDomain.CellsOf rowBoard) &&
                (source.EffectiveDomain is StateDomain.CellsOf sourceBoard) &&
                (sourceBoard.Topology == rowBoard.Topology) &&
                (maskBoard.Topology == rowBoard.Topology)
            );
        } else if (knowledge.Positions is { } positionName) {
            var positions = WorldDefinitionRows.FindStateRow(definition.State, positionName);

            valid = (
                (row.EffectiveDomain is StateDomain.KeysOf rowKeys) &&
                (source.EffectiveDomain is StateDomain.KeysOf sourceKeys) &&
                (positions?.EffectiveDomain is StateDomain.KeysOf positionKeys) &&
                (positions.Knowledge is null) &&
                (positions.Kind == CellKind.Int) &&
                (row.Name.Value != positionName) &&
                (sourceKeys.Row == rowKeys.Row) &&
                (positionKeys.Row == rowKeys.Row)
            );
        }
        if (!valid) {
            errors.Add(item: $"state row '{row.Name}': {KnowledgeShape}");
        }
    }
    // A field grid is disclosed whole or not at all (docs/decisions/state-and-language.md, Disclosure): a recipient's
    // document carries a field only when it reads the row whole (WorldStateDisclosure.FieldProjection), and a stream hands
    // on a field's cells only then (WorldFieldStream). A cell policy on a field row, or on an ordered zone keyed over it,
    // would withhold the whole field from every reader it restricts while reading as per-cell disclosure, so it is
    // refused here rather than closed silently. Read over the authored rows, whose field rows the compiled state section
    // composes again from the regions.
    private static void RefuseFieldCellVisibility(WorldDefinition definition, WorldStateRow row, List<string> errors) {
        if (row.Field is null) { return; }
        // A field row is host-owned, so its storage would not even hold the column (ArenaLayout.DeclaresCellVisibility):
        // the authored declaration is what is refused, rather than ignored.
        if (row.CellVisibility || (row.Cells?.Any(predicate: static cell => cell?.Visibility is not null) == true)) {
            errors.Add(item: $"state row '{row.Name}': a field row is disclosed whole or not at all, so it declares no cell visibility (cellVisibility or a cell's visibility); restrict the whole row with visibility instead.");
        }
        foreach (var zone in (definition.StateRaw?.World ?? [])) {
            if ((zone?.EffectiveDomain is StateDomain.KeysOf { Ordered: true } keys) && (keys.Row == row.Name) && ArenaLayout.DeclaresCellVisibility(row: zone)) {
                errors.Add(item: $"state row '{zone.Name}': an ordered zone over field row '{row.Name}' declares cell visibility, but a field row is disclosed whole or not at all; restrict the zone or the field row whole instead.");
            }
        }
    }
    // The live audience row is keyed text: each cell's text is one canonical token, and a rule rewrites it. Every
    // recipient reads it whole (no row, cell or containing-zone policy can withhold a member), since who it admits
    // is otherwise a function of cells some recipient cannot see. WorldStateDisclosure.Allows admits no one through
    // an audience that is not, so this refusal names a shape the runtime would silently close.
    private static void ValidateReadersFrom(WorldDefinition definition, StateVisibility? visibility, string name, List<string> errors) {
        if (visibility?.ReadersFrom is not { } source) {
            return;
        }
        var row = WorldDefinitionRows.FindStateRow(
            definition.State,
            source
        );

        if (
            (row is null) ||
            (row.Kind != CellKind.Text) ||
            !row.IsKeyed ||
            (row.Visibility is not null) ||
            ArenaLayout.DeclaresCellVisibility(row: row) ||
            WorldPlacementAudiences.RestrictedByZone(definition: definition, row: row) ||
            (row.Name.Value == name)
        ) {
            errors.Add(item: $"state row '{name}': visibility.readersFrom must name a distinct keyed text row every recipient reads whole (no row, cell or containing-zone visibility).");
        }
    }
    // A deal template whose dealt or variant row can withhold is re-dealt for every reader it withholds from, so the
    // template, its children and every placement authored under them carry only what that re-deal discloses
    // (WorldPlacementDeal.UndisclosingMembers names the rest). A child's transform is its displacement from its slot,
    // which the re-deal carries to the re-dealt slot unchanged, so a preserved transform discloses nothing of the
    // authority's slot. A child is checked as well as the template, since an edit between sweeps can give it a member.
    private static void RefuseUndisclosingMembers(WorldDefinition definition, WorldPlacement template, WorldPlacement placement, string path, List<string> errors) {
        if (WorldPlacementAudiences.WithholdingRow(definition: definition, template: template) is not { } withholding) { return; }
        var members = WorldPlacementDeal.UndisclosingMembers(placement: placement, template: ReferenceEquals(objA: placement, objB: template)).ToArray();

        if (members.Length > 0) {
            errors.Add(item: $"{path} carries {string.Join(separator: ", ", value: members)}, but it stands under deal template '{template.Id}', which deals from '{withholding}', a row that can withhold cells: a reader the row withholds from is shown each card re-dealt, so whatever acts or shows at the authority's own slot would tell what the reader is not shown; remove {string.Join(separator: " and ", value: members)}.");
        }
    }
    // A tilted row, and every row under one, turns by a rotation only some readers compose: each member outside
    // WorldPlacement.TiltedMembers reads a level frame's yaw, so a tilted frame would place it wrong.
    private static void RefuseUntiltedMembers(WorldPlacement placement, IReadOnlyDictionary<string, WorldPlacement> placementsById, string path, List<string> errors) {
        if (TiltedAncestorOrSelf(placement: placement, placementsById: placementsById) is not { } tilted) { return; }
        var members = WorldPlacementDeal.CarriedMembers(placement: placement, allowed: WorldPlacement.TiltedMembers).ToArray();

        if (members.Length > 0) {
            errors.Add(item: $"{path} carries {string.Join(separator: ", ", value: members)}, but {(ReferenceEquals(objA: tilted, objB: placement) ? "it tilts" : $"it stands under '{tilted.Id}', which tilts")} (pitchDegrees or rollDegrees): only {string.Join(separator: ", ", values: WorldPlacement.TiltedMembers)} compose a tilted frame; remove {string.Join(separator: " and ", value: members)} or the tilt.");
        }
    }
    // The row itself when it tilts, else the nearest tilted row on its parent chain, bounded by the row count against a
    // cycle the frame validation refuses.
    private static WorldPlacement? TiltedAncestorOrSelf(WorldPlacement placement, IReadOnlyDictionary<string, WorldPlacement> placementsById) {
        var current = placement;

        for (var steps = 0; (steps <= placementsById.Count); steps++) {
            if (current.IsTilted) { return current; }
            if ((current.Parent is not { } parentId) || !placementsById.TryGetValue(key: parentId, value: out var parent)) { return null; }
            current = parent;
        }
        return null;
    }
    private static void ValidateVisibility(StateVisibility? visibility, string name, List<string> errors) {
        if (visibility?.Readers is not { } readers) {
            return;
        }

        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (readers.Count > StateCapacity.MaxVisibilityReaders) {
            errors.Add(item: $"state row '{name}': visibility admits at most {StateCapacity.MaxVisibilityReaders} readers.");
        }

        foreach (var reader in readers) {
            if (
                !PrincipalTokens.TryParseCanonical(
                principal: out var actor,
                token: reader
            ) ||
                (actor.Kind is PrincipalKind.World or PrincipalKind.Session) ||
                !seen.Add(item: reader)
            ) {
                errors.Add(item: $"state row '{name}': visibility readers must be distinct canonical authenticated principals.");
            }
        }
    }
}
