using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Puck.Cli.Format.Rewriters;

// Only ordinary string literals have a context-independent concatenation. A sum of
// interpolations can be converted directly to a handler (including a ref argument).
// Casting even a prefix to string destroys that conversion. Merging the holes can
// also change which AppendLiteral and AppendFormatted calls the handler observes.
internal sealed class StringMergeRewriter : CSharpSyntaxRewriter {
    // A comment anywhere inside the expression (between the operands, inside grouping parens) would be
    // deleted by a merge; the node's own leading/trailing trivia survives on the merged literal.
    private static bool HasInteriorComment(BinaryExpressionSyntax node) {
        var leading = node.GetLeadingTrivia();
        var trailing = node.GetTrailingTrivia();

        foreach (var trivia in node.DescendantTrivia()) {
            if (
                (trivia.IsKind(kind: SyntaxKind.SingleLineCommentTrivia)
                || trivia.IsKind(kind: SyntaxKind.MultiLineCommentTrivia)
                || trivia.IsKind(kind: SyntaxKind.SingleLineDocumentationCommentTrivia)
                || trivia.IsKind(kind: SyntaxKind.MultiLineDocumentationCommentTrivia)) &&
                !leading.Contains(value: trivia) &&
                !trailing.Contains(value: trivia)
            ) {
                return true;
            }
        }

        return false;
    }
    private static bool IsStringLiteral(ExpressionSyntax expression) =>
        expression.IsKind(kind: SyntaxKind.StringLiteralExpression);

    public override SyntaxNode? VisitBinaryExpression(BinaryExpressionSyntax node) {
        var visited = ((BinaryExpressionSyntax)base.VisitBinaryExpression(node: node)!);

        if (!visited.IsKind(kind: SyntaxKind.AddExpression)
            || !IsStringLiteral(expression: visited.Left)
            || !IsStringLiteral(expression: visited.Right)
            || HasInteriorComment(node: visited)) {
            return visited;
        }

        var left = ((LiteralExpressionSyntax)visited.Left);
        var right = ((LiteralExpressionSyntax)visited.Right);

        return SyntaxFactory.LiteralExpression(
            kind: SyntaxKind.StringLiteralExpression,
            token: SyntaxFactory.Literal(value: (left.Token.ValueText + right.Token.ValueText))
        ).WithTriviaFrom(node: visited);
    }
    public override SyntaxNode? VisitParenthesizedExpression(ParenthesizedExpressionSyntax node) {
        var visited = ((ParenthesizedExpressionSyntax)base.VisitParenthesizedExpression(node: node)!);
        var inner = visited.Expression;

        if (IsStringLiteral(expression: inner) && !RewriteShaping.IsAnnotated(token: visited.OpenParenToken) && !RewriteShaping.IsAnnotated(token: visited.CloseParenToken)) {
            return inner
                .WithLeadingTrivia(trivia: visited.GetLeadingTrivia().AddRange(trivia: inner.GetLeadingTrivia()))
                .WithTrailingTrivia(trivia: inner.GetTrailingTrivia().AddRange(trivia: visited.GetTrailingTrivia()));
        }

        return visited;
    }
}
