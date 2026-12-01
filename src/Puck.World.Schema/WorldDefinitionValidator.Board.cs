namespace Puck.World;

public static partial class WorldDefinitionValidator {
    // A board names a declared discrete topology, its occupancy row, and any convenience state rows.
    // ValidatePlacementReservations enforces one carrier per topology.
    private static void ValidateBoardFacet(WorldPlacementBoard? board, WorldDefinition definition, string path,
        List<string> errors) {
        if (board is null) {
            return;
        }

        if (
            (WorldTopologyCompilation.Find(
            definition: definition,
            name: board.Topology
        ) is not { } topology) ||
            (topology.Kind is not (TopologyKind.Grid or TopologyKind.Hex or TopologyKind.Graph or TopologyKind.Tiling))
        ) {
            errors.Add(item: $"{path}.board.topology '{board.Topology}' must name a declared Grid, Hex, Graph, or Tiling topology in state.lattices.");
        }

        var occupancy = WorldDefinitionRows.FindStateRow(
            definition.State,
            board.Occupancy
        );

        if (
            (occupancy?.EffectiveDomain is not StateDomain.CellsOf occupancyDomain) ||
            (occupancyDomain.Topology != board.Topology)
        ) {
            errors.Add(item: $"{path}.board.occupancy '{board.Occupancy}' must name a board row over topology '{board.Topology}'.");
        }

        if (
            (board.Turn is { } turn) &&
            (WorldDefinitionRows.FindStateRow(
            definition.State,
            turn
        ) is null)
        ) {
            errors.Add(item: $"{path}.board.turn '{turn}' names no declared state row.");
        }

        if (
            (board.Verdict is { } verdict) &&
            (WorldDefinitionRows.FindStateRow(
            definition.State,
            verdict
        ) is null)
        ) {
            errors.Add(item: $"{path}.board.verdict '{verdict}' names no declared state row.");
        }

        if (
            (board.Move is { } move) &&
            (WorldDefinitionRows.FindStateRow(
            definition.State,
            move
        ) is null)
        ) {
            errors.Add(item: $"{path}.board.move '{move}' names no declared state row.");
        }

        if (board.Plan is { } plan) {
            var planRow = WorldDefinitionRows.FindStateRow(
                definition.State,
                plan
            );

            if (
                (planRow?.EffectiveDomain is not StateDomain.CellsOf planDomain) ||
                (planDomain.Topology != board.Topology)
            ) {
                errors.Add(item: $"{path}.board.plan '{plan}' must name a board row over topology '{board.Topology}'.");
            }
        }

        if (
            (board.Enforcement == WorldBoardEnforcement.Return) &&
            ((board.Move is null) || (board.Verdict is null))
        ) {
            errors.Add(item: $"{path}.board.enforcement 'Return' requires both board.move and board.verdict.");
        }

        if (board.Engage is { } engage) {
            ValidateTabletopEngage(
                definition: definition,
                engage: engage,
                errors: errors,
                path: $"{path}.board.engage"
            );
        }
    }
    // The engage channel is consumed by the context-button probe exactly like a screen route's, so it is held to the
    // same "names a declared channel" bar; the view and pointer numbers are refused where no camera or ray can use them.
    private static void ValidateTabletopEngage(WorldTabletopEngage engage, WorldDefinition definition, string path, List<string> errors) {
        ValidateRouteInteraction(engage.Interaction, engage.Distance, path,
            DeclaredNames(rows: definition.Channels, name: static channel => channel.Name), errors);

        if (!(double.IsFinite(d: engage.Radius) && (engage.Radius > 0d))) {
            errors.Add(item: $"{path}.radius must be a finite positive distance, not {engage.Radius.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        if (engage.Pitch is { } pitch && !(double.IsFinite(pitch) && pitch > 0d && pitch <= 90d)) {
            errors.Add(item: $"{path}.pitch must be in (0, 90] degrees, not {pitch.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        if (!(double.IsFinite(d: engage.Margin) && (engage.Margin >= 0d))) {
            errors.Add(item: $"{path}.margin must be a finite non-negative distance, not {engage.Margin.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        if (!(double.IsFinite(d: engage.Surface) && (engage.Surface >= 0d))) {
            errors.Add(item: $"{path}.surface must be a finite non-negative height, not {engage.Surface.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
        }

        if (engage.Seats is not { } seats) {
            return;
        }

        Span<bool> taken = stackalloc bool[4];

        for (var index = 0; (index < seats.Count); index++) {
            var yaw = seats[index].YawDegrees;

            if (seats[index].Setback is { } setback && !(double.IsFinite(d: setback) && (setback >= 0d))) {
                errors.Add(item: $"{path}.seats[{index}].setback must be a finite non-negative distance, not {setback.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
            }

            if (seats[index].Height is { } height && !double.IsFinite(d: height)) {
                errors.Add(item: $"{path}.seats[{index}].height must be finite, not {height.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}.");
            }

            if (WorldTabletopFrame.TrySideOfYaw(yawDegrees: yaw, side: out var side)) {
                if (taken[side]) {
                    errors.Add(item: $"{path}.seats[{index}] faces across the same edge as an earlier chair (yawDegrees {yaw.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}).");
                }

                taken[side] = true;
            } else {
                errors.Add(item: $"{path}.seats[{index}].yawDegrees must be a whole number of quarter turns (0, 90, 180 or 270 and their turns), not {yaw.ToString(provider: System.Globalization.CultureInfo.InvariantCulture)}: a chair faces across one of the board's four edges, in the board's own frame.");
            }
        }
    }
}
