namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A distance field writes an integer board from an integer cost board over the same lattice and a goal board or
    // declared set. The written row may be a live end (a family member the binding selects), and so may the goal board,
    // as boardCombine's row and left are; every row the end can select must hold what the field writes: 0 for a goal,
    // each distance up to the limit its own upper bound sets, and the unreached value, which no distance may equal.
    private static ArenaTransform.BoardDistance ResolveBoardDistance(RuleCompileContext context, StateTransform.BoardDistance distance, List<int> reads, List<int> writes,
        string ruleName, ref RuleWork sourceCost, out LiveRow? toRow, out LiveRow? fromRow) {
        RuleException Invalid(string detail) => new(detail: $"boardDistance {detail}", refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        StateRowDeclaration RowAt(int ordinal, string name) => (context.FindRowAt(rowOrdinal: ordinal) ?? throw Invalid(detail: $"names unknown state row '{name}'"));
        int[] Candidates(LiveRow? live, int own) {
            if (live is null) {
                return [own];
            }

            var rows = new List<CellAccess>();

            live.CollectRows(into: rows, isSet: false);

            return [.. rows.Select(selector: static access => access.RowOrdinal).Distinct()];
        }

        if ((distance.Limit is { } authored) && (authored < 0L)) {
            throw Invalid(detail: $"'limit' is {authored}; a distance is zero or more");
        }

        var limit = (distance.Limit ?? long.MaxValue);
        var rowName = distance.Row.Spelling;
        var rowOrdinal = (TryResolveLiveRow(context: context, name: rowName, row: out toRow, ruleName: ruleName, where: "boardDistance 'row'")
            ? FirstCandidate(row: toRow!)
            : ResolveRowOrdinal(context: context, name: (context.FindRow(name: rowName) ?? throw Invalid(detail: $"names unknown state row '{rowName}'")).Name.Value));
        var target = RowAt(ordinal: rowOrdinal, name: rowName);

        if ((target.EffectiveDomain is not StateDomain.CellsOf targetBoard) || (context.FindTopology(name: targetBoard.Topology) is not { } topology)) {
            throw Invalid(detail: $"'row' names '{rowName}', which is not a board row");
        }

        bool OverTarget(StateRowDeclaration row) => ((row.EffectiveDomain is StateDomain.CellsOf board) && (context.FindTopology(name: board.Topology) is { } other) &&
            CompiledTopology.SameShape(left: other, right: topology));

        foreach (var candidate in Candidates(live: toRow, own: rowOrdinal)) {
            var row = RowAt(ordinal: candidate, name: rowName);
            var (lower, upper) = row.AdmittedRange(symbols: null);
            var greatest = Math.Min(val1: limit, val2: upper);

            if ((row.Kind != CellKind.Int) || (row.Enum is not null) || !OverTarget(row: row)) {
                throw Invalid(detail: $"'row' must name integer boards over '{targetBoard.Topology}' without an enum; '{row.Name.Value}' is not one");
            }
            if ((lower > 0L) || (upper < 0L)) {
                throw Invalid(detail: $"'row' board '{row.Name.Value}' admits {lower}..{upper}, which leaves out the 0 a goal reads");
            }
            if ((distance.Unreached < lower) || (distance.Unreached > upper) || ((distance.Unreached >= 0L) && (distance.Unreached <= greatest))) {
                throw Invalid(detail: $"'unreached' is {distance.Unreached}, which board '{row.Name.Value}' must admit ({lower}..{upper}) and no distance 0..{greatest} may equal");
            }
        }

        var costName = distance.Cost.Spelling;
        var cost = (context.FindRow(name: costName) ?? throw Invalid(detail: $"'cost' names unknown state row '{costName}'"));

        if ((cost.Kind != CellKind.Int) || !OverTarget(row: cost)) {
            throw Invalid(detail: $"'cost' must name an integer board over '{targetBoard.Topology}'; '{costName}' is not one");
        }
        reads.Add(item: ResolveRowOrdinal(context: context, name: cost.Name.Value));

        fromRow = null;

        var goalsSet = DeclaredSet(context: context, member: "goals", reference: distance.Goals, ruleName: ruleName, verb: "boardDistance");
        var goalsOrdinal = -1;

        if (goalsSet is not null) {
            sourceCost += CellSetReads(cells: topology.CellCount, context: context, reads: reads, ruleName: ruleName, set: goalsSet);
        } else {
            var goalsName = distance.Goals.Spelling;

            goalsOrdinal = (TryResolveLiveRow(context: context, name: goalsName, row: out fromRow, ruleName: ruleName, where: "boardDistance 'goals'")
                ? FirstCandidate(row: fromRow!)
                : ResolveRowOrdinal(context: context, name: (context.FindRow(name: goalsName) ?? throw Invalid(detail: $"'goals' names '{goalsName}', which is neither a state row nor a declared set")).Name.Value));
            foreach (var candidate in Candidates(live: fromRow, own: goalsOrdinal)) {
                if (!OverTarget(row: RowAt(ordinal: candidate, name: goalsName))) {
                    throw Invalid(detail: $"'goals' must name boards over '{targetBoard.Topology}' or a declared set; '{goalsName}' is not one");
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
            GoalsRowOrdinal: goalsOrdinal,
            GoalsSet: goalsSet,
            Limit: limit,
            RowOrdinal: rowOrdinal,
            Unreached: distance.Unreached
        );
    }
    // The field's leases (the costs, the goals' words, the row's current values and the field), the cost board's read
    // and the row's, the goals' member cells (a board's planes, or a declared set's words beside the lowering the caller
    // prices), the search for the frontier the cost row's declared upper bound chooses, as the kernel chooses it
    // (BoardQueries.DistancesWork: its scratch in elements, its operations over that scratch as a solver's register
    // operations), a compare of every cell, and an arena cell store of each that can change: every cell on a first
    // firing.
    private static long BoardDistanceWork(RuleCompileContext context, ArenaTransform.BoardDistance distance, int[] goals) {
        if (BoardTopology(context: context, rowOrdinal: distance.RowOrdinal) is not { } topology) {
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
