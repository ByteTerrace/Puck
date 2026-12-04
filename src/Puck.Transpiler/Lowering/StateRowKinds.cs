using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Lowering;

/// <summary>Canonical source for a row whose kind is written on a cell value.</summary>
public static class StateRowKinds {
    /// <summary>Moves a direct Fixed conversion from a table cell or slot value to the row header.</summary>
    /// <param name="statement">The authored statement.</param>
    /// <returns>The statement with the same kind and values written as an annotated row.</returns>
    public static StatementNode Canonical(StatementNode statement) => statement switch {
        StateSlotDeclarationNode { Kind: "" or "Fixed", Enum: null, Value: { } value } slot when (FixedArgument(value) is { } argument) =>
            slot with { Kind = "Fixed", Value = argument },
        StateTableDeclarationNode { Kind: "" or "Fixed", Enum: null } table => CanonicalTable(table),
        _ => statement,
    };

    private static StateTableDeclarationNode CanonicalTable(StateTableDeclarationNode table) {
        var fixedCell = false;
        var cells = Rewrite(table.Cells);
        var initializer = table.Initializer switch {
            ArrayExpressionNode array => array with { Elements = [.. array.Elements.Select(RewriteValue)] },
            ObjectExpressionNode obj => obj with { Properties = [.. obj.Properties.Select(property => property with { Value = RewriteValue(property.Value) })] },
            _ => table.Initializer,
        };

        return (fixedCell ? table with { Kind = "Fixed", Cells = cells, Initializer = initializer } : table);

        IReadOnlyList<StatementNode> Rewrite(IReadOnlyList<StatementNode> body) => [.. body.Select(cell => cell switch {
            StateCellEntryNode entry => entry with { Value = RewriteValue(entry.Value) },
            ForStatementNode loop => loop with { Body = Rewrite(loop.Body) },
            ConditionalStatementNode branch => branch with { Then = Rewrite(branch.Then), Else = (branch.Else is null ? null : Rewrite(branch.Else)) },
            _ => cell,
        })];

        ExpressionNode RewriteValue(ExpressionNode value) {
            if (FixedArgument(value) is not { } argument) {
                return value;
            }

            fixedCell = true;
            return argument;
        }
    }

    private static ExpressionNode? FixedArgument(ExpressionNode value) {
        if ((value is not CallExpressionNode { Name: "toFixed", Arguments: [{ Name: null } argument] }) ||
            HasComments(value.Trivia) || HasComments(argument.Trivia)) {
            return null;
        }

        return (ExpressionNode)argument.Value.WithTrivia(argument.Value.Trivia with {
            OnNewLine = value.Trivia.OnNewLine,
            Separated = value.Trivia.Separated,
        });
    }

    private static bool HasComments(SyntaxTrivia trivia) =>
        (trivia.Leading.Count != 0 || trivia.Inner.Count != 0 || trivia.Alternate.Count != 0 || trivia.Header.Count != 0 ||
            trivia.Trailing is not null || trivia.Opening is not null);
}
