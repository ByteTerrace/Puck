using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

// One edit against the original tree. Rank by source coordinates, never enumeration order, checkout or process hash.
internal sealed record Mutation(SyntaxTree Tree, TextChange Edit, string Site, string Change) {
    public Compilation Apply(Compilation original) => original.ReplaceSyntaxTree(
        oldTree: Tree,
        newTree: Tree.WithChangedText(newText: Tree.GetText().WithChanges(Edit))
    );

    public static IEnumerable<Mutation> Sample(IEnumerable<SyntaxTree> trees, string root, int seed, int sample, int? line) =>
        trees.SelectMany(selector: tree => Candidates(path: CliPaths.ToDisplay(fullPath: tree.FilePath, relativeTo: root), tree: tree))
            .Where(predicate: fault => ((line is null) || ((fault.Tree.GetLineSpan(span: fault.Edit.Span).StartLinePosition.Line + 1) == line)))
            .OrderBy(comparer: StringComparer.Ordinal, keySelector: fault => Convert.ToHexString(inArray: SHA256.HashData(source: Encoding.UTF8.GetBytes(
                s: FormattableString.Invariant($"{seed}/{fault.Site}/{fault.Change}")
            ))))
            .Take(count: sample);

    public static string? Emit(Compilation compilation, string assembly, CancellationToken cancellationToken) {
        using var image = new MemoryStream();
        var result = compilation.Emit(cancellationToken: cancellationToken, peStream: image);

        if (!result.Success) {
            return result.Diagnostics.First(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)).ToString();
        }
        AtomicFile.WriteAllBytes(bytes: image.GetBuffer().AsSpan(start: 0, length: (int)image.Length), path: assembly);

        return null;
    }

    private static IEnumerable<Mutation> Candidates(SyntaxTree tree, string path) {
        Mutation At(TextSpan span, string replacement, string change) {
            var start = tree.GetLineSpan(span: span).StartLinePosition;

            return new Mutation(
                Change: change,
                Edit: new TextChange(span: span, newText: replacement),
                Site: FormattableString.Invariant($"{path}:{start.Line + 1}:{start.Character + 1}"),
                Tree: tree
            );
        }

        foreach (var node in tree.GetRoot().DescendantNodes()) {
            switch (node) {
                case IfStatementSyntax branch:
                    yield return At(branch.Condition.Span, $"!({branch.Condition})", "negate if");
                    break;
                case BinaryExpressionSyntax expression:
                    var op = expression.OperatorToken;
                    var other = op.Text switch {
                        "<" => "<=",
                        ">" => ">=",
                        "<=" => "<",
                        ">=" => ">",
                        "==" => "!=",
                        "!=" => "==",
                        "&&" => "||",
                        "||" => "&&",
                        _ => null,
                    };

                    if (other is not null) { yield return At(op.Span, other, $"{op.Text} -> {other}"); }
                    break;
                case LiteralExpressionSyntax literal when (literal.FirstAncestorOrSelf<StatementSyntax>() is not null):
                    var changed = literal.Token.Value switch {
                        bool flag => (flag ? "false" : "true"),
                        int number => ((number == 0) ? "1" : (number - 1).ToString(provider: CultureInfo.InvariantCulture)),
                        _ => null,
                    };

                    if (changed is not null) { yield return At(literal.Span, changed, $"{literal} -> {changed}"); }
                    break;
                case ExpressionStatementSyntax { Parent: BlockSyntax, Expression: InvocationExpressionSyntax } call:
                    yield return At(call.Span, "", "omit call");
                    break;
                case MethodDeclarationSyntax { Body: { Statements.Count: > 0 } body } method
                    when !method.Modifiers.Any(SyntaxKind.AsyncKeyword):
                    var isVoid = (method.ReturnType is PredefinedTypeSyntax type && type.Keyword.IsKind(SyntaxKind.VoidKeyword));

                    yield return At(body.Span, (isVoid ? "{ return; }" : "{ return default!; }"), $"return early from {method.Identifier}");
                    break;
            }
        }
    }
}
