using System.Text.Json.Nodes;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

// A `table`, `slot` or `grid` declaration that writes no `: Kind` has its kind read from what the declaration spells.
// A `space(...)` modifier or an `embed`/`vector` call is Vector. Otherwise every value decides together: a string is
// Text, `true`/`false` is Bool, and among numbers a fraction, a unit or a `toFixed(...)` call makes the row Fixed where
// whole numbers alone leave it Int. A name bound by `let` reads as the value it is bound to. Fractional `bounds` or
// `advance` arguments also widen a numeric row to Fixed; with no signal at all the row is Int, the default of the
// document member.
public static partial class WorldDocumentEmitter {
    // A table's cells decide its kind wherever they came from: each written cell in the scope its loop left it, and
    // each value of its `= value` initializer as the initializer evaluated it. An initializer's element written as its
    // own expression is judged by that expression's arithmetic too (InferredValueKind); any other cell's source is the
    // whole initializer, a collection and never arithmetic, so its value alone says its kind, and the initializer is
    // not evaluated again for each of its cells.
    private static string InferTableKind(StateTableDeclarationNode table, IReadOnlyList<(StateCellEntryNode Cell, DocumentScope Scope)> written, List<InitialCell> initial, DocumentScope scope) {
        return InferRowKind(
            kinds: [
                .. written.Select(selector: static cell => ValueKind(scope: cell.Scope, value: cell.Cell.Value)),
                .. initial.Select(selector: static cell => (cell.Written
                    ? InferredValueKind(expr: cell.Source, scope: cell.SourceScope, value: cell.Value)
                    : ResolvedValueKind(expr: cell.Source, value: cell.Value))),
                // A loop over an empty list writes no cell, so a cell its body spells Fixed (a fraction or a
                // `toFixed` call) counts as written.
                .. (table.Cells.Any(predicate: SpellsFractionalCell) ? ["Fixed"] : Array.Empty<string?>()),
            ],
            modifiers: table.Modifiers,
            scope: scope
        );
    }
    private static bool SpellsFractionalCell(SyntaxNode node) => node switch {
        StateCellEntryNode cell => cell.Value is LiteralExpressionNode { RawText: not null, Value: double },
        _ => node.Children().Any(predicate: SpellsFractionalCell),
    };
    private static string InferSlotKind(StateSlotDeclarationNode slot, DocumentScope scope) => InferRowKind(
        kinds: [ValueKind(scope: scope, value: slot.Value)],
        modifiers: slot.Modifiers,
        scope: scope
    );
    private static string InferGridKind(StateGridDeclarationNode grid, IReadOnlyList<(StateCellEntryNode Cell, DocumentScope Scope)> written, DocumentScope scope) => InferRowKind(
        kinds: [.. written.Select(selector: static cell => ValueKind(scope: cell.Scope, value: cell.Cell.Value))],
        modifiers: grid.Modifiers,
        scope: scope
    );
    private static string InferRowKind(IReadOnlyList<StateModifierNode> modifiers, IEnumerable<string?> kinds, DocumentScope scope) {
        if (modifiers.Any(predicate: static modifier => string.Equals(a: modifier.Name, b: "space", comparisonType: StringComparison.OrdinalIgnoreCase))) {
            return "Vector";
        }

        string? decided = null;

        foreach (var kind in kinds) {

            // A whole number sits in a Fixed row as well as an Int one, so a fraction anywhere widens the row. Any
            // other disagreement keeps the first kind, and the cell that disagrees is refused where it is lowered.
            if ((decided is null) || ((decided == "Int") && (kind == "Fixed"))) {
                decided = (kind ?? decided);
            }
        }

        string? modifierKind = null;

        foreach (var modifier in modifiers) {
            if (modifier.Name is not ("bounds" or "advance")) {
                continue;
            }

            foreach (var argument in modifier.Arguments) {
                // A `bounds` range carries its two ends as one argument, so each end is read on its own.
                ExpressionNode?[] ends = ((argument.Value is RangeExpressionNode range)
                    ? [range.Start, range.End]
                    : [argument.Value]);

                if (ends.Any(predicate: end => (ValueKind(scope: scope, value: end) == "Fixed"))) {
                    modifierKind = "Fixed";
                }
            }
        }

        if ((decided == "Int") && (modifierKind == "Fixed")) {
            return "Fixed";
        }

        return (decided ?? (modifierKind ?? "Int"));
    }
    // Reads the kind of a literal or resolved compile-time value. An absent value or an unbound row name gives no
    // signal; vector constructors retain their kind before their specialized lowering runs.
    private static string? ValueKind(ExpressionNode? value, DocumentScope scope) {
        switch (value) {
            case null:
                return null;
            case CallExpressionNode { Name: "embed" or "vector" }:
                return "Vector";
            // A computed value's whole numbers would leave the row Int, so `toFixed(...)` says Fixed whatever it
            // evaluates to: a template's position cells are Fixed even when its caller writes whole metres.
            case CallExpressionNode { Name: "toFixed" }:
                return "Fixed";
            case LiteralExpressionNode { Unit: not null }:
                return "Fixed";
            case LiteralExpressionNode literal:
                return (literal.Value switch {
                    bool => "Bool",
                    string => "Text",
                    null => null,
                    // `RawText` holds the authored digits only for a fractional or exponent literal, so its presence
                    // is the fraction signal; the parsed CLR type is not.
                    _ => ((literal.RawText is not null) ? "Fixed" : "Int"),
                });
            case IdentifierExpressionNode identifier:
                return (IsBound(name: identifier.Name, scope: scope)
                    ? LoweredValueKind(expr: value, scope: scope)
                    : null
                );
            case MemberAccessExpressionNode { Target: IdentifierExpressionNode } member:
                return (IsBound(name: QualifiedName.From(expression: member)!.ToString(), scope: scope)
                    ? LoweredValueKind(expr: value, scope: scope)
                    : null
                );
            default:
                return LoweredValueKind(expr: value, scope: scope);
        }
    }
    // A name is a compile-time value when the scope binds it, or when it is a member of a bound record (a template
    // parameter's, a loop item's, `look.rowLit`); any other name is a row or a row's key, which gives no signal.
    private static bool IsBound(string name, DocumentScope scope) =>
        (scope.TryReadBinding(fieldKey: null, name: name, value: out _) ||
        ((QualifiedName.Parse(text: name) is { IsQualified: true } qualified) && scope.TryReadBinding(fieldKey: null, name: qualified.Head, value: out _)));
    private static string? LoweredValueKind(ExpressionNode expr, DocumentScope scope) => InferredValueKind(expr: expr, scope: scope, value: DocumentLowering.LowerValue(
        expr: expr,
        scope: scope
    ));
    private static string? ResolvedValueKind(ExpressionNode expr, JsonNode? value) =>
        (expr is LiteralExpressionNode { Unit: not null } or LiteralExpressionNode { RawText: not null, Value: double } ? "Fixed" : JsonValueKind(value: value));
    // The kind a value infers for a row that writes none. A whole value infers Int only where an Int place holds it:
    // arithmetic whose Int fold differs from its real value (`floor(-7 / 2)`, `0.5 * 4`) infers Fixed, which holds it,
    // so the kind inferred gives the value it was inferred from (DocumentLowering.HoldsInInt).
    private static string? InferredValueKind(ExpressionNode expr, DocumentScope scope, JsonNode? value) =>
        (((ResolvedValueKind(expr: expr, value: value) is "Int") && Puck.Assets.Documents.DocumentNumbers.TryInteger(node: value, number: out var whole) &&
            !DocumentLowering.HoldsInInt(expr: expr, scope: scope, whole: whole))
            ? "Fixed"
            : ResolvedValueKind(expr: expr, value: value));
    private static string? JsonValueKind(JsonNode? value) => value switch {
        JsonValue bound when bound.TryGetValue<bool>(value: out _) => "Bool",
        JsonValue bound when bound.TryGetValue<string>(value: out _) => "Text",
        JsonValue bound when bound.TryGetValue<decimal>(value: out _) => "Fixed",
        JsonValue bound when bound.TryGetValue<double>(value: out var real) => ((Math.Truncate(d: real) != real) ? "Fixed" : "Int"),
        JsonValue bound when bound.TryGetValue<long>(value: out _) || bound.TryGetValue<int>(value: out _) => "Int",
        JsonValue bound when bound.TryGetValue<ulong>(value: out _) => "Int",
        _ => null,
    };
}
