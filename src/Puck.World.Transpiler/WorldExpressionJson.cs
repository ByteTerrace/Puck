using System.Text.Json.Nodes;
using Puck.State;

namespace Puck.World.Transpiler;

/// <summary>Prints expression programs from document JSON.</summary>
public static class WorldExpressionJson {
    private delegate bool TryPrintExpression(ExpressionProgram program, out string text);

    private static string PrintNode(JsonNode? node, TryPrintExpression printer) {
        if (node is null) {
            return string.Empty;
        }

        return (printer(
            program: ExpressionProgramJsonConverter.FromNode(node: node),
            text: out var text
        )
            ? text
            : string.Empty
        );
    }

    /// <summary>Returns the infix spelling an expression-valued document member prints back as.</summary>
    /// <param name="node">The member's IR tree.</param>
    /// <returns>The spelling, or an empty string when the tree is absent or not a well-formed program.</returns>
    public static string Text(JsonNode? node) =>
        PrintNode(
            node: node,
            printer: ExpressionSpelling.TryPrint
        );
    /// <summary>Returns the infix spelling a decompiler writes into unquoted <c>.puck</c> source for an
    /// expression-valued document member: a reserved channel as an author's call, and a plain row read one of the
    /// enclosing rule's locals shadow backquoted, so it still reads the row once the
    /// printed source is recompiled under those locals.</summary>
    /// <param name="node">The member's IR tree.</param>
    /// <returns>The spelling, or an empty string when the tree is absent or not a well-formed program.</returns>
    /// <param name="locals">The enclosing rule's local names.</param>
    /// <param name="comparisonOperand">Whether the enclosing comparison supplies the next operator.</param>
    public static string SourceText(JsonNode? node, IReadOnlySet<string>? locals = null, bool comparisonOperand = false) =>
        PrintNode(
            node: node,
            printer: (ExpressionProgram program, out string text) => ExpressionSpelling.TryPrintSource(program, locals, out text, comparisonOperand)
        );
}
