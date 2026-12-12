namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A distance field (a board field, RuleCompiler.BoardFields) writes an integer board from an integer cost board over
    // the same lattice and a goal board or declared set: 0 for a goal, each distance up to the limit or the row's own
    // upper bound, and the unreached value.
    private static ArenaTransform.BoardDistance ResolveBoardDistance(RuleCompileContext context, StateTransform.BoardDistance distance, List<int> reads, List<int> writes,
        string ruleName, ref RuleWork sourceCost, out LiveRow? toRow, out LiveRow? fromRow) {
        RuleException Invalid(string detail) => FieldInvalid(detail: detail, ruleName: ruleName, verb: "boardDistance");

        if ((distance.Limit is { } authored) && (authored < 0L)) {
            throw Invalid(detail: $"'limit' is {authored}; a distance is zero or more");
        }

        var limit = (distance.Limit ?? long.MaxValue);
        var topology = ResolveFieldRow(context: context, count: "distance", latticeName: out var lattice, limit: limit, origin: "a goal",
            rowName: distance.Row.Spelling, rowOrdinal: out var rowOrdinal, ruleName: ruleName, toRow: out toRow, unreached: distance.Unreached, verb: "boardDistance");
        var costName = distance.Cost.Spelling;
        var cost = (context.FindRow(name: costName) ?? throw Invalid(detail: $"'cost' names unknown state row '{costName}'"));

        if ((cost.Kind != CellKind.Int) || !OverFieldLattice(context: context, lattice: topology, row: cost)) {
            throw Invalid(detail: $"'cost' must name an integer board over '{lattice}'; '{costName}' is not one");
        }
        reads.Add(item: ResolveRowOrdinal(context: context, name: cost.Name.Value));

        fromRow = null;

        var goalsSet = DeclaredSet(context: context, member: "goals", reference: distance.Goals, ruleName: ruleName, verb: "boardDistance");
        var goalsOrdinal = -1;

        if (goalsSet is not null) {
            sourceCost += CellSetReads(cells: topology.CellCount, context: context, reads: reads, ruleName: ruleName, set: goalsSet);
        } else {
            var goalsName = distance.Goals.Spelling;

            goalsOrdinal = ResolveFieldEnd(context: context, live: out fromRow, member: "goals", name: goalsName, ruleName: ruleName,
                unknown: $"'goals' names '{goalsName}', which is neither a state row nor a declared set", verb: "boardDistance");
            foreach (var candidate in EndRows(live: fromRow, own: goalsOrdinal)) {
                if ((context.FindRowAt(rowOrdinal: candidate) is not { } goals) || !OverFieldLattice(context: context, lattice: topology, row: goals)) {
                    throw Invalid(detail: $"'goals' must name boards over '{lattice}' or a declared set; '{goalsName}' is not one");
                }
            }
            if (fromRow is null) {
                reads.Add(item: goalsOrdinal);
            }
        }
        if (toRow is null) {
            writes.Add(item: rowOrdinal);
        }

        return new ArenaTransform.BoardDistance(
            CostRowOrdinal: ResolveRowOrdinal(context: context, name: cost.Name.Value),
            GoalsRowOrdinal: Fixed(live: fromRow, ordinal: goalsOrdinal),
            GoalsSet: goalsSet,
            Limit: limit,
            RowOrdinal: Fixed(live: toRow, ordinal: rowOrdinal),
            Unreached: distance.Unreached
        );
    }
    // The field's leases (the costs, the goals' words, the row's current values and the field), the cost board's read
    // and the row's, the goals' member cells (a board's planes, or a declared set's words beside the lowering the caller
    // prices), the search for the frontier the cost row's declared upper bound chooses, as the kernel chooses it
    // (BoardQueries.DistancesWork: its scratch in elements, its operations over that scratch as a solver's register
    // operations), a compare of every cell, and an arena cell store of each that can change: every cell on a first
    // firing.
    private static long BoardDistanceWork(RuleCompileContext context, ArenaTransform.BoardDistance distance, int rowOrdinal, int[] goals) {
        if (BoardTopology(context: context, rowOrdinal: rowOrdinal) is not { } topology) {
            return 0L;
        }

        var cells = (long)topology.CellCount;
        var words = (long)topology.CellWords;

        long Members(int rowOrdinal) {
            if (distance.GoalsSet is not null) {
                return words;
            }

            var empty = ((context.FindRowAt(rowOrdinal: rowOrdinal)?.EffectiveDomain is StateDomain.CellsOf source) ? source.Empty : 0L);

            return ((2L * words) + TransformWork.BoardRangeRead(cells: topology.CellCount, context: context, lower: empty, rowOrdinal: rowOrdinal, upper: empty));
        }

        var ceiling = (context.FindRowAt(rowOrdinal: distance.CostRowOrdinal)?.AdmittedRange(symbols: null).Upper ?? long.MaxValue);
        var search = BoardQueries.DistancesWork(costCeiling: ceiling, topology: topology);

        return (((((((3L * cells) + words) + (2L * cells)) + goals.Max(selector: Members)) + search.Leased)
            + TransformWork.SolverOperations(operations: (search.Operations + cells))) + (cells * TransformWork.BoardWrite));
    }
}
