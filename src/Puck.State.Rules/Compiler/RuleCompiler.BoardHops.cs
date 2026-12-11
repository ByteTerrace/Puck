namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A hop field writes an integer board from an occupancy board over the same lattice and one source cell. The written
    // row and the occupancy board may each be a live end (a family member the binding selects), as boardDistance's row
    // and goals may; every row the written end can select must hold what the field writes: 0 for the source, each hop
    // count up to its own upper bound, and the unreached value, which no hop count may equal. The source is a literal
    // cell of the topology or a dynamic key (keyRef), as clearEnclosed's origin is.
    private static ArenaTransform.BoardHops ResolveBoardHops(RuleCompileContext context, StateTransform.BoardHops hops, List<int> reads, List<int> writes,
        string ruleName, out LiveRow? toRow, out LiveRow? fromRow, out CompiledCellRef? keyRef) {
        RuleException Invalid(string detail) => new(detail: $"boardHops {detail}", refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
        StateRowDeclaration RowAt(int ordinal, string name) => (context.FindRowAt(rowOrdinal: ordinal) ?? throw Invalid(detail: $"names unknown state row '{name}'"));
        int[] Candidates(LiveRow? live, int own) {
            if (live is null) {
                return [own];
            }

            var rows = new List<CellAccess>();

            live.CollectRows(into: rows, isSet: false);

            return [.. rows.Select(selector: static access => access.RowOrdinal).Distinct()];
        }

        var rowName = hops.Row.Spelling;
        var rowOrdinal = (TryResolveLiveRow(context: context, name: rowName, row: out toRow, ruleName: ruleName, where: "boardHops 'row'")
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

            if ((row.Kind != CellKind.Int) || (row.Enum is not null) || !OverTarget(row: row)) {
                throw Invalid(detail: $"'row' must name integer boards over '{targetBoard.Topology}' without an enum; '{row.Name.Value}' is not one");
            }
            if ((lower > 0L) || (upper < 0L)) {
                throw Invalid(detail: $"'row' board '{row.Name.Value}' admits {lower}..{upper}, which leaves out the 0 the source reads");
            }
            if ((hops.Unreached < lower) || (hops.Unreached > upper) || ((hops.Unreached >= 0L) && (hops.Unreached <= upper))) {
                throw Invalid(detail: $"'unreached' is {hops.Unreached}, which board '{row.Name.Value}' must admit ({lower}..{upper}) and no hop count 0..{upper} may equal");
            }
        }

        var boardName = hops.Board.Spelling;
        var boardOrdinal = (TryResolveLiveRow(context: context, name: boardName, row: out fromRow, ruleName: ruleName, where: "boardHops 'board'")
            ? FirstCandidate(row: fromRow!)
            : ResolveRowOrdinal(context: context, name: (context.FindRow(name: boardName) ?? throw Invalid(detail: $"'board' names unknown state row '{boardName}'")).Name.Value));

        foreach (var candidate in Candidates(live: fromRow, own: boardOrdinal)) {
            if (!OverTarget(row: RowAt(ordinal: candidate, name: boardName))) {
                throw Invalid(detail: $"'board' must name boards over '{targetBoard.Topology}'; '{boardName}' is not one");
            }
        }
        if (fromRow is null) {
            reads.Add(item: boardOrdinal);
        }
        if (toRow is null) {
            writes.Add(item: rowOrdinal);
        }

        var origin = -1;

        keyRef = null;
        if (TryResolveDynamicKey(
            cell: out var dynamic,
            context: context,
            keyFieldLabel: "from",
            reference: hops.From,
            ruleName: ruleName,
            verb: "boardHops"
        )) {
            keyRef = dynamic;
        } else if (!topology.TryCell(cell: out origin, key: hops.From.Spelling)) {
            throw Invalid(detail: $"'from' names no cell of '{targetBoard.Topology}' and spells no dynamic key");
        }

        return new ArenaTransform.BoardHops(
            BoardRowOrdinal: boardOrdinal,
            From: ((keyRef is null) ? InternKey(context: context, name: hops.From.Spelling) : default),
            Origin: origin,
            RowOrdinal: rowOrdinal,
            Unreached: hops.Unreached
        );
    }
    // The search's leases (the occupancy board's values, the row's current values and the distances), the occupancy
    // board's read and the row's, the search itself as the jumpDistance query prices it (each cell queued once and every
    // direction's two neighbours read from it), a compare of every cell, and an arena cell store of each that can change:
    // every cell on a first firing.
    private static long BoardHopsWork(ArenaTransform.BoardHops hops, RuleCompileContext context) {
        if (BoardTopology(context: context, rowOrdinal: hops.RowOrdinal) is not { } topology) {
            return 0L;
        }

        var cells = (long)topology.CellCount;
        var search = (cells * ((2L * topology.DirectionCount) + 1L));

        return ((((3L * cells) + (2L * cells)) + search) + (cells * (1L + TransformWork.BoardWrite)));
    }
}
