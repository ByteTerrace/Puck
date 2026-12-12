namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A hop field (a board field, RuleCompiler.BoardFields) writes an integer board from an occupancy board over the same
    // lattice and one source cell: 0 for the source, each hop count up to the row's own upper bound, and the unreached
    // value. The source is a literal cell of the topology or a dynamic key (keyRef), as clearEnclosed's origin is.
    private static ArenaTransform.BoardHops ResolveBoardHops(RuleCompileContext context, StateTransform.BoardHops hops, List<int> reads, List<int> writes,
        string ruleName, out LiveRow? toRow, out LiveRow? fromRow, out CompiledCellRef? keyRef) {
        RuleException Invalid(string detail) => FieldInvalid(detail: detail, ruleName: ruleName, verb: "boardHops");

        var topology = ResolveFieldRow(context: context, count: "hop count", latticeName: out var lattice, limit: long.MaxValue, origin: "the source",
            rowName: hops.Row.Spelling, rowOrdinal: out var rowOrdinal, ruleName: ruleName, toRow: out toRow, unreached: hops.Unreached, verb: "boardHops");
        var boardName = hops.Board.Spelling;
        var boardOrdinal = ResolveFieldEnd(context: context, live: out fromRow, member: "board", name: boardName, ruleName: ruleName,
            unknown: $"'board' names unknown state row '{boardName}'", verb: "boardHops");

        foreach (var candidate in EndRows(live: fromRow, own: boardOrdinal)) {
            if ((context.FindRowAt(rowOrdinal: candidate) is not { } board) || !OverFieldLattice(context: context, lattice: topology, row: board)) {
                throw Invalid(detail: $"'board' must name boards over '{lattice}'; '{boardName}' is not one");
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
            throw Invalid(detail: $"'from' names no cell of '{lattice}' and spells no dynamic key");
        }

        return new ArenaTransform.BoardHops(
            BoardRowOrdinal: Fixed(live: fromRow, ordinal: boardOrdinal),
            From: ((keyRef is null) ? InternKey(context: context, name: hops.From.Spelling) : default),
            Origin: origin,
            RowOrdinal: Fixed(live: toRow, ordinal: rowOrdinal),
            Unreached: hops.Unreached
        );
    }
    // The search's leases (the occupancy board's values, the row's current values and the distances), the occupancy
    // board's read and the row's, the search itself as the jumpDistance query prices it (each cell queued once and every
    // direction's two neighbours read from it), a compare of every cell, and an arena cell store of each that can change:
    // every cell on a first firing.
    private static long BoardHopsWork(RuleCompileContext context, int rowOrdinal) {
        if (BoardTopology(context: context, rowOrdinal: rowOrdinal) is not { } topology) {
            return 0L;
        }

        var cells = (long)topology.CellCount;
        var search = (cells * ((2L * topology.DirectionCount) + 1L));

        return ((((3L * cells) + (2L * cells)) + search) + (cells * (1L + TransformWork.BoardWrite)));
    }
}
