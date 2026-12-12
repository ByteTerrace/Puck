namespace Puck.State.Rules;

public static partial class RuleCompiler {
    // A board field (boardDistance, boardHops) writes an integer board from source boards over the same lattice. Its
    // written row and its source boards may each be a live end (a family member the binding selects), as boardCombine's
    // row and left are; every row the written end can select must hold what the field writes: 0 at its origin, each
    // count up to its greatest (the field's limit, or the row's own upper bound), and the unreached value, which no count
    // may equal.
    private static RuleException FieldInvalid(string verb, string detail, string ruleName) =>
        new(detail: $"{verb} {detail}", refusal: RuleRefusal.EffectKindInadmissible, ruleName: ruleName);
    // One of a field's ends: a live end's first candidate, standing for every member's shape, or the named row.
    private static int ResolveFieldEnd(RuleCompileContext context, string verb, string member, string name, string unknown, string ruleName, out LiveRow? live) =>
        (TryResolveLiveRow(context: context, name: name, row: out live, ruleName: ruleName, where: $"{verb} '{member}'")
            ? FirstCandidate(row: live!)
            : ResolveRowOrdinal(context: context, name: (context.FindRow(name: name) ?? throw FieldInvalid(detail: unknown, ruleName: ruleName, verb: verb)).Name.Value));
    // Whether a row is a board over the field's lattice: the lattice itself, or an anchored copy of the same grid.
    private static bool OverFieldLattice(RuleCompileContext context, CompiledTopology lattice, StateRowDeclaration row) =>
        ((row.EffectiveDomain is StateDomain.CellsOf board) && (context.FindTopology(name: board.Topology) is { } other) &&
            CompiledTopology.SameShape(left: other, right: lattice));
    // The board a field writes and its lattice, refused unless every row the end can select holds what the field writes;
    // `origin` names what reads the 0 and `count` what each written value is, for the refusals.
    private static CompiledTopology ResolveFieldRow(RuleCompileContext context, string verb, string rowName, long limit, long unreached, string origin, string count,
        string ruleName, out int rowOrdinal, out string latticeName, out LiveRow? toRow) {
        RuleException Invalid(string detail) => FieldInvalid(detail: detail, ruleName: ruleName, verb: verb);
        StateRowDeclaration RowAt(int ordinal) => (context.FindRowAt(rowOrdinal: ordinal) ?? throw Invalid(detail: $"names unknown state row '{rowName}'"));

        rowOrdinal = ResolveFieldEnd(context: context, live: out toRow, member: "row", name: rowName, ruleName: ruleName, unknown: $"names unknown state row '{rowName}'", verb: verb);
        if ((RowAt(ordinal: rowOrdinal).EffectiveDomain is not StateDomain.CellsOf target) || (context.FindTopology(name: target.Topology) is not { } lattice)) {
            throw Invalid(detail: $"'row' names '{rowName}', which is not a board row");
        }
        foreach (var candidate in EndRows(live: toRow, own: rowOrdinal)) {
            var row = RowAt(ordinal: candidate);
            var (lower, upper) = row.AdmittedRange(symbols: null);
            var greatest = Math.Min(val1: limit, val2: upper);

            if ((row.Kind != CellKind.Int) || (row.Enum is not null) || !OverFieldLattice(context: context, lattice: lattice, row: row)) {
                throw Invalid(detail: $"'row' must name integer boards over '{target.Topology}' without an enum; '{row.Name.Value}' is not one");
            }
            if ((lower > 0L) || (upper < 0L)) {
                throw Invalid(detail: $"'row' board '{row.Name.Value}' admits {lower}..{upper}, which leaves out the 0 {origin} reads");
            }
            if ((unreached < lower) || (unreached > upper) || ((unreached >= 0L) && (unreached <= greatest))) {
                throw Invalid(detail: $"'unreached' is {unreached}, which board '{row.Name.Value}' must admit ({lower}..{upper}) and no {count} 0..{greatest} may equal");
            }
        }
        latticeName = target.Topology;

        return lattice;
    }
}
