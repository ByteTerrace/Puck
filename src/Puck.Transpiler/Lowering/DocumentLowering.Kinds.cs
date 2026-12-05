using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.State;
using Puck.State.Rules;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Lowering;

// A compile-time number means what the same expression means written where it lands, and a document has one
// arithmetic: the rule evaluator's (ExpressionArithmetic), run at compile time by the rule compiler's constant folder
// (RuleCompiler.TryFoldConstant) in the kind of the place. A `let` therefore carries its expression, never a real: a
// cell's value in a row of kind Int or Fixed folds the expression in that kind, and a rule operand, whose kind the
// rule compiler decides, receives the expression itself. `7 / 2` is 3 in an Int place and 3.5 in a Fixed one
// whichever way it is spelled. Every place the document itself reads (a shape's size, a colour, a range bound, an
// index, a family size) holds a real and keeps the document's real arithmetic; one that needs a whole number refuses
// a fraction there rather than truncating it, so `floor(length / pitch) + 1` counts real geometry.
public static partial class DocumentLowering {
    /// <summary>Returns a compile-time number expression as the program of literals it stands for: its operators,
    /// choices and rule-language calls kept, each <c>let</c> it reads replaced by that let's own program, and every
    /// other operand (a loop variable, a compile-time function's result, a read through a record) replaced by the
    /// number it evaluates to. The program has no kind; the place it lands in gives it one.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The scope the expression is written in.</param>
    /// <returns>The program, or <see langword="null"/> when some operand is not a number.</returns>
    public static Syntax.SyntaxNode? ClosedArithmetic(ExpressionNode expr, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return Close(expr: expr, open: new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance), scope: scope);
    }
    // `open` holds the let expressions being closed, so a let that reads itself is left to the evaluator to refuse.
    private static Syntax.SyntaxNode? Close(ExpressionNode expr, DocumentScope scope, HashSet<ExpressionNode> open) {
        scope.Budget.Step(span: expr.Span);

        switch (expr) {
            case BinaryExpressionNode bin when ((bin.Operator != "??") && ExpressionOperators.TryFindSymbol(descriptor: out var row, symbol: bin.Operator) && (row!.Binding != 0)):
                return (((Close(expr: bin.Left, open: open, scope: scope) is { } left) && (Close(expr: bin.Right, open: open, scope: scope) is { } right))
                    ? new Syntax.Binary(Left: Grouped(node: left), Operator: bin.Operator, Right: Grouped(node: right))
                    : null);
            case UnaryExpressionNode { Operator: "+" } plus:
                return Close(expr: plus.Operand, open: open, scope: scope);
            case UnaryExpressionNode { Operator: "-" or "not" or "~" } unary:
                return ((Close(expr: unary.Operand, open: open, scope: scope) is { } operand)
                    ? new Syntax.Unary(Operand: Grouped(node: operand), Operator: unary.Operator)
                    : null);
            case ConditionalExpressionNode choice:
                return (((Close(expr: choice.Condition, open: open, scope: scope) is { } condition) &&
                    (Close(expr: choice.WhenTrue, open: open, scope: scope) is { } whenTrue) &&
                    (Close(expr: choice.WhenFalse, open: open, scope: scope) is { } whenFalse))
                    ? new Syntax.Ternary(Condition: Grouped(node: condition), WhenFalse: Grouped(node: whenFalse), WhenTrue: Grouped(node: whenTrue))
                    : null);
            // A let is its own expression closed where it was written, never its value read as a real first, so a let
            // that only an Int place reads (`let q = -7 / 2`) means there what it means in place. What the program
            // means rests on the let's expression, not only on its value (`7 / 2` and `3.5` read the same), so no
            // kept evaluation holds it. A let that is no arithmetic (`length(xs)`) is the number it evaluates to.
            case IdentifierExpressionNode ident when (!scope.Locals.ContainsKey(key: ident.Name) && !scope.TryGetRefusedBinding(name: ident.Name, refusal: out _) &&
                scope.TryGetExpression(expression: out var bound, lexical: out var lexical, name: ident.Name) && (bound is not null) && open.Add(item: bound)): {
                    if (DocumentKeptEvaluations.Recording) { DocumentKeptEvaluations.Taint(); }
                    // Anything but arithmetic is read through the binding, whose value the scope keeps.
                    var closed = (((bound is BinaryExpressionNode or UnaryExpressionNode or ConditionalExpressionNode or IdentifierExpressionNode) ||
                        ((bound is CallExpressionNode call) && ExpressionOperators.Calls.ContainsKey(key: ExpressionVocabulary.Canonical(name: call.Name))))
                        ? Close(expr: bound, open: open, scope: lexical)
                        : Leaf(value: EvaluateValue(expr: ident, scope: scope)));

                    open.Remove(item: bound);
                    return closed;
                }
            // A call the rule language spells is the rule's own function, so a kinded place reads it in its kind.
            case CallExpressionNode call when (ExpressionOperators.Calls.TryGetValue(key: ExpressionVocabulary.Canonical(name: call.Name), value: out var function) && (function.Arity == call.Arguments.Count) &&
                !scope.Constants.ContainsKey(key: call.Name) && call.Arguments.All(predicate: static argument => (argument.Name is null))): {
                    var arguments = new Syntax.SourceArgument[call.Arguments.Count];

                    for (var index = 0; (index < arguments.Length); index++) {
                        if (Close(expr: call.Arguments[index].Value, open: open, scope: scope) is not { } argument) { return null; }
                        arguments[index] = new Syntax.SourceArgument(Name: null, Value: argument);
                    }
                    return new Syntax.SourceCall(Arguments: arguments, Name: function.Name!);
                }
            default:
                return Leaf(value: EvaluateValue(expr: expr, scope: scope));
        }
    }
    /// <summary>Returns whether a program is made of literals, operators, choices and rule-language calls alone, so it
    /// has one value in each kind (<see cref="ClosedArithmetic"/>).</summary>
    /// <param name="node">The program.</param>
    /// <returns><see langword="true"/> when the program reads nothing.</returns>
    public static bool IsClosedArithmetic(Syntax.SyntaxNode node) => node switch {
        Syntax.Literal => true,
        Syntax.SourceGroup group => IsClosedArithmetic(node: group.Value),
        Syntax.Unary unary => IsClosedArithmetic(node: unary.Operand),
        Syntax.Binary binary => (IsClosedArithmetic(node: binary.Left) && IsClosedArithmetic(node: binary.Right)),
        Syntax.Ternary choice => (IsClosedArithmetic(node: choice.Condition) && IsClosedArithmetic(node: choice.WhenTrue) && IsClosedArithmetic(node: choice.WhenFalse)),
        Syntax.SourceCall call => (ExpressionOperators.Calls.ContainsKey(key: ExpressionVocabulary.Canonical(name: call.Name)) &&call.Arguments.All(predicate: static argument => ((argument.Name is null) && IsClosedArithmetic(node: argument.Value)))),
        _ => false,
    };
    /// <summary>Lowers a value landing in an Int or a Fixed place: an expression of numbers folds in the place's
    /// kind through the rule compiler's constant folder, and anything else lowers as it is written.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The scope the expression is written in.</param>
    /// <param name="kind">The place's kind, Int or Fixed.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <returns>The owned value: an Int as a whole number, a Fixed value as the exact decimal its Q48.16 bits
    /// encode; <see langword="null"/> after a refusal reported into the scope.</returns>
    public static JsonNode? LowerInKind(ExpressionNode expr, DocumentScope scope, CellKind kind, string? fieldKey = null) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        // A lone number has no arithmetic to fold, and its place refuses it in its own words when it does not fit.
        if (expr is LiteralExpressionNode or UnitAnnotationNode || (ClosedArithmetic(expr: expr, scope: scope) is not { } closed) || (Syntax.Ungrouped(node: closed) is Syntax.Literal)) {
            return LowerValue(expr: expr, fieldKey: fieldKey, scope: scope);
        }
        return FoldInKind(kind: kind, program: closed, scope: scope, span: expr.Span);
    }
    /// <summary>Folds a program of literals (<see cref="IsClosedArithmetic"/>) to its value in an Int or a Fixed
    /// place, through the rule compiler's constant folder.</summary>
    /// <param name="program">The program.</param>
    /// <param name="kind">The place's kind, Int or Fixed.</param>
    /// <param name="scope">The scope refusals are reported into.</param>
    /// <param name="span">Where a refusal is reported.</param>
    /// <returns>The owned value, or <see langword="null"/> after a refusal reported into the scope.</returns>
    public static JsonNode? FoldInKind(Syntax.SyntaxNode program, CellKind kind, DocumentScope scope, SourceSpan span) {
        ArgumentNullException.ThrowIfNull(argument: program);
        ArgumentNullException.ThrowIfNull(argument: scope);
        var text = Syntax.PrintSyntax(atom: static _ => "0", syntax: program);
        string refusal;

        if (!Syntax.TryParse(error: out var error, program: out var parsed, text: text)) {
            refusal = error;
        } else if (RuleCompiler.TryFoldConstant(expression: parsed, kind: kind, raw: out var raw, refusal: out refusal)) {
            return ((kind == CellKind.Fixed)
                ? DocumentNumberSpelling.ExactNode(number: (raw / 65536m))
                : JsonValue.Create(value: raw));
        }
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.InvalidValue,
            message: DiagnosticText.Compose(
                fix: $"Change the expression so it has a value where a {StateSpelling.Kind(kind: kind)} is read, or convert it explicitly (toInt, toFixed)",
                problem: $"'{text}' lands in a {StateSpelling.Kind(kind: kind)} place, and {refusal}"
            ),
            span: span
        );
        return null;
    }
    /// <summary>Returns the number a compile-time value stands for in an operand: a whole number exactly, an authored
    /// decimal exactly, a computed real as its JSON spelling reads back, and a truth value as one or zero.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The number, or <see langword="null"/> when the value is not a number or a truth value.</returns>
    public static decimal? OperandNumber(JsonNode? value) {
        if (value is not JsonValue scalar) {
            return null;
        }
        var text = (scalar.TryGetValue<string>(value: out var written) ? written : scalar.ToJsonString());

        return (scalar.TryGetValue<bool>(value: out var flag) ? (flag ? 1m : 0m)
            : (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : null));
    }
    // A number operand of a closed program; a negative one is grouped so no printed sign meets another.
    private static Syntax.SyntaxNode? Leaf(JsonNode? value) => (((value is JsonValue scalar) && !scalar.TryGetValue<string>(value: out _) && (OperandNumber(value: value) is { } number))
        ? Grouped(node: new Syntax.Literal(Value: number))
        : null);
    private static Syntax.SyntaxNode Grouped(Syntax.SyntaxNode node) =>
        ((node is Syntax.Literal { Value: >= 0m } or Syntax.SourceGroup or Syntax.SourceCall) ? node : new Syntax.SourceGroup(Value: node));
}
