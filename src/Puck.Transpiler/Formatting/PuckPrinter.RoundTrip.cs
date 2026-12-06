using Puck.Transpiler.Ast;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Formatting;

public static partial class PuckPrinter {
    /// <summary>Returns whether <paramref name="left"/> and <paramref name="right"/> are one document, whatever their
    /// layout, comments and spans.</summary>
    /// <param name="left">The first tree.</param>
    /// <param name="right">The second tree.</param>
    /// <returns><see langword="true"/> when the two trees print the same after removing comments and line breaks and
    /// spelling each operand from its parsed tree without its outermost grouping.</returns>
    /// <remarks>The printer writes a tree so that parsing the text gives that tree back, so two trees with one
    /// canonical print are one document. A format compares its output's tree with its source's this way.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is
    /// <see langword="null"/>.</exception>
    public static bool SameDocument(DocumentNode left, DocumentNode right) {
        ArgumentNullException.ThrowIfNull(argument: left);
        ArgumentNullException.ThrowIfNull(argument: right);

        return string.Equals(a: CanonicalText(document: left), b: CanonicalText(document: right), comparisonType: StringComparison.Ordinal);
    }
    private static string CanonicalText(DocumentNode document) {
        var writer = new Writer(wraps: false);

        writer.Document(document: (DocumentNode)Canonical.Instance.Of(node: document));

        return writer.ToString();
    }

    // Strips what a format may change without changing the document: trivia, an operand's
    // spacing and line breaks, and the parentheses a format wraps around a whole operand.
    private sealed class Canonical : ISyntaxMap {
        public static readonly Canonical Instance = new();

        public SyntaxNode Of(SyntaxNode node) {
            var mapped = node.MapChildren(map: this);

            mapped = (mapped switch {
                OperandExpressionNode { Syntax: { } syntax } operand => (operand with {
                    Syntax = Syntax.Ungrouped(node: syntax),
                    Text = Syntax.PrintSyntax(atom: index => PrintExpression(expression: operand.Atoms[index].Value), syntax: Syntax.Ungrouped(node: syntax)),
                }),
                // A run's operators carry their comments apart from its own trivia.
                ChainExpressionNode { Links.Count: > 0 } chain => (chain with { Links = [] }),
                _ => mapped,
            });

            return (mapped.Trivia.IsEmpty && (mapped.Trivia.Header.Count == 0) && !mapped.Trivia.OnNewLine)
                ? mapped
                : mapped.WithTrivia(trivia: SyntaxTrivia.None);
        }
        public TNode One<TNode>(SyntaxNode parent, TNode child) where TNode : SyntaxNode => (TNode)Of(node: child);
        public TNode? Optional<TNode>(SyntaxNode parent, TNode? child) where TNode : SyntaxNode => ((child is null) ? null : (TNode)Of(node: child));
        public IReadOnlyList<TNode> Many<TNode>(SyntaxNode parent, IReadOnlyList<TNode> children) where TNode : SyntaxNode => [.. children.Select(selector: child => (TNode)Of(node: child))];
    }
}
