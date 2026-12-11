namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // Every cell's fewest hops from one source (BoardJumpDistanceQuery.Hops), over the occupancy board's values, written
    // cell by cell through the journaled board door for the cells whose value changes, as a distance field is. The
    // written board and the occupancy board may each be a family member the firing binds.
    private static bool TryBoardHops(in ArenaTransformContext context, ArenaTransform.BoardHops hops, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) {
        moved = false;

        var arena = context.Arena;
        var rowOrdinal = binding.ToOr(own: hops.RowOrdinal);

        if (!TryBoardRow(
            code: TransformRefusal.BoardHopsBoard,
            context: in context,
            layout: out _,
            refusal: out refusal,
            rowOrdinal: rowOrdinal,
            topology: out var topology,
            verb: "boardHops"
        )) {
            return false;
        }

        var row = arena.Rows[rowOrdinal];

        if (row.Kind != CellKind.Int) {
            return Refuse(
                code: TransformRefusal.BoardHopsBoard,
                reason: $"boardHops writes integer board '{row.Name.Value}', which holds {row.Kind}",
                refusal: out refusal
            );
        }
        if (!TryBoardOrigin(arena, topology, in binding, hops.Origin, out var source)) {
            return Refuse(
                code: TransformRefusal.BoardHopsOrigin,
                reason: $"boardHops 'from' names no cell of the topology row '{row.Name.Value}' lies over",
                refusal: out refusal
            );
        }

        var count = topology.CellCount;
        using var valuesLease = arena.Scratch.Rent<long>(length: count);
        using var currentLease = arena.Scratch.Rent<long>(length: count);
        using var distancesLease = arena.Scratch.Rent<int>(length: count);
        var values = valuesLease.Span[..count];
        var current = currentLease.Span[..count];
        var distances = distancesLease.Span[..count];

        if (!TrySourceBoard(
            code: TransformRefusal.BoardHopsOperands,
            context: in context,
            empty: out var empty,
            refusal: out refusal,
            rowOrdinal: binding.FromOr(own: hops.BoardRowOrdinal),
            topology: topology,
            values: values,
            verb: "boardHops"
        )) {
            return false;
        }
        if (!arena.TryReadBoard(rowOrdinal: rowOrdinal, values: current)) {
            return Refuse(
                code: TransformRefusal.BoardHopsBoard,
                reason: $"row '{row.Name.Value}' holds no board the arena can read",
                refusal: out refusal
            );
        }

        // The row's upper bound limits the hops it can hold, so a cell farther reads unreached rather than being clamped
        // or refused; the compiler admits only an unreached value no hop count from 0 to that bound can equal.
        var (_, upper) = row.AdmittedRange(symbols: null);

        _ = BoardJumpDistanceQuery.Hops(distances: distances, empty: empty, scratch: arena.Scratch, source: source, topology: topology, values: values);
        for (var cell = 0; (cell < count); cell++) {
            var value = (((distances[cell] < 0) || (distances[cell] > upper)) ? hops.Unreached : distances[cell]);

            if (value == current[cell]) {
                continue;
            }
            if (!arena.TryWriteBoardCell(cell: cell, reason: out var reason, rowOrdinal: rowOrdinal, value: value, write: StateWriteKind.Set)) {
                return Refuse(code: TransformRefusal.BoardHopsBoard, reason: reason, refusal: out refusal);
            }
            moved = true;
        }

        return Applied(refusal: out refusal);
    }
}
