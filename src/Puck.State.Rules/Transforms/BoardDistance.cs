namespace Puck.State.Rules;

public static partial class ArenaTransforms {
    // Every cell's cheapest path cost to the nearest goal (BoardQueries.Distances), over the cost board's values and the
    // goals' member cells, written cell by cell through the journaled board door for the cells whose value changes. A
    // distance field changes most cells to values of their own, so one set write per distinct value would cost a door
    // and the board's words per value; a compare and one cell write per changed cell costs no more than the cells.
    private static bool TryBoardDistance(in ArenaTransformContext context, ArenaTransform.BoardDistance distance, in ArenaTransformBinding binding, out bool moved, out EffectRefusal refusal) {
        moved = false;

        var arena = context.Arena;
        var rowOrdinal = binding.ToOr(own: distance.RowOrdinal);

        if (!TryBoardRow(
            code: TransformRefusal.BoardDistanceBoard,
            context: in context,
            layout: out _,
            refusal: out refusal,
            rowOrdinal: rowOrdinal,
            topology: out var topology,
            verb: "boardDistance"
        )) {
            return false;
        }

        var row = arena.Rows[rowOrdinal];

        if (row.Kind != CellKind.Int) {
            return Refuse(
                code: TransformRefusal.BoardDistanceBoard,
                reason: $"boardDistance writes integer board '{row.Name.Value}', which holds {row.Kind}",
                refusal: out refusal
            );
        }

        var count = topology.CellCount;
        using var costsLease = arena.Scratch.Rent<long>(length: count);
        using var goalsLease = arena.Scratch.Rent<ulong>(length: topology.CellWords);
        using var currentLease = arena.Scratch.Rent<long>(length: count);
        using var fieldLease = arena.Scratch.Rent<long>(length: count);
        var costs = costsLease.Span;
        var goals = goalsLease.Span;
        var current = currentLease.Span;
        var field = fieldLease.Span;

        if (
            !TrySourceBoard(
                code: TransformRefusal.BoardDistanceOperands,
                context: in context,
                empty: out _,
                refusal: out refusal,
                rowOrdinal: distance.CostRowOrdinal,
                topology: topology,
                values: costs,
                verb: "boardDistance"
            ) ||
            !TryCombineMembers(
                code: TransformRefusal.BoardDistanceOperands,
                context: in context,
                members: goals,
                refusal: out refusal,
                rowOrdinal: binding.FromOr(own: distance.GoalsRowOrdinal),
                set: distance.GoalsSet,
                topology: topology,
                verb: "boardDistance"
            )
        ) {
            return false;
        }
        if (!arena.TryReadBoard(rowOrdinal: rowOrdinal, values: current)) {
            return Refuse(
                code: TransformRefusal.BoardDistanceBoard,
                reason: $"row '{row.Name.Value}' holds no board the arena can read",
                refusal: out refusal
            );
        }

        // The row's upper bound limits what it can hold as the authored limit does, so a distance it could not store
        // reads unreached rather than being clamped or refused; the compiler admits only an unreached value outside
        // 0..limit that every row the transform can select admits.
        var (_, upper) = row.AdmittedRange(symbols: null);
        var limit = Math.Min(val1: distance.Limit, val2: upper);

        if (limit < 0L) {
            return Refuse(
                code: TransformRefusal.BoardDistanceBoard,
                reason: $"boardDistance writes distances from 0 into '{row.Name.Value}', whose upper bound is {upper}",
                refusal: out refusal
            );
        }

        // Every stored cost lies inside the cost row's declared window, since every write is admitted against it, so its
        // upper bound sizes the search's frontier, as the compiler's price assumed (RuleCompiler.BoardDistanceWork).
        _ = BoardQueries.Distances(
            costCeiling: arena.Rows[distance.CostRowOrdinal].AdmittedRange(symbols: null).Upper,
            costs: costs,
            distances: field,
            goals: goals,
            limit: limit,
            scratch: arena.Scratch,
            topology: topology,
            unreached: distance.Unreached
        );
        for (var cell = 0; (cell < count); cell++) {
            if (field[cell] == current[cell]) {
                continue;
            }
            if (!arena.TryWriteBoardCell(cell: cell, reason: out var reason, rowOrdinal: rowOrdinal, value: field[cell], write: StateWriteKind.Set)) {
                return Refuse(code: TransformRefusal.BoardDistanceBoard, reason: reason, refusal: out refusal);
            }
            moved = true;
        }

        return Applied(refusal: out refusal);
    }
}
