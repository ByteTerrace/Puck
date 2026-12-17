using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Puck.Cli.Analysis;

/// <summary>How the schema switches one edit on: by flipping a Boolean, choosing another expression, swapping a
/// short-circuit operator, skipping a statement or leaving a method at its first statement.</summary>
public enum MutationForm {
    Flip,
    Choose,
    Swap,
    Skip,
    Leave,
}

/// <summary>One single edit of a source tree. <see cref="Edit"/> spells it as text against the original tree, and
/// <see cref="Node"/>, <see cref="Form"/> and <see cref="Alternative"/> place the same edit in the schema, where it is
/// active only while the run names <see cref="Id"/>.</summary>
public sealed record Mutation(int Id, SyntaxTree Tree, SyntaxNode Node, MutationForm Form, SyntaxNode? Alternative, TextChange Edit, string Site, string Change) {
    /// <summary>The source file and one-based line of the edit.</summary>
    public string File => Tree.FilePath;
    /// <summary>The one-based line where the edit starts.</summary>
    public int Line => (Tree.GetLineSpan(span: Edit.Span).StartLinePosition.Line + 1);
    /// <summary>Whether the edit runs during type initialization, where a cached result outlives the test that
    /// computed it, so only the whole suite can judge it.</summary>
    public bool Static => Node.AncestorsAndSelf().TakeWhile(predicate: static node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
        .Any(predicate: static node => node switch {
            ConstructorDeclarationSyntax constructor => constructor.Modifiers.Any(kind: SyntaxKind.StaticKeyword),
            EqualsValueClauseSyntax { Parent: VariableDeclaratorSyntax { Parent.Parent: FieldDeclarationSyntax declaration } } => declaration.Modifiers.Any(kind: SyntaxKind.StaticKeyword),
            EqualsValueClauseSyntax { Parent: PropertyDeclarationSyntax property } => property.Modifiers.Any(kind: SyntaxKind.StaticKeyword),
            _ => false,
        });

    /// <summary>The original compilation with only this edit applied as text.</summary>
    public Compilation Apply(Compilation original) => original.ReplaceSyntaxTree(
        newTree: Tree.WithChangedText(newText: Tree.GetText().WithChanges(changes: Edit)),
        oldTree: Tree
    );

    /// <summary>Lists every edit of <paramref name="trees"/>, numbered by path and position so the same sources number
    /// the same edits on any machine.</summary>
    public static Mutation[] Enumerate(Compilation compilation, IEnumerable<SyntaxTree> trees, string root) {
        var found = new List<Mutation>();

        foreach (var tree in trees.OrderBy(comparer: StringComparer.Ordinal, keySelector: static tree => tree.FilePath)) {
            found.AddRange(collection: Candidates(model: compilation.GetSemanticModel(syntaxTree: tree), path: CliPaths.ToDisplay(fullPath: tree.FilePath, relativeTo: root), tree: tree));
        }

        return [.. found.Select(selector: static (mutation, index) => (mutation with { Id = index }))];
    }
    /// <summary>Orders edits by a hash of the seed and each edit's coordinates, never by enumeration order, checkout or
    /// process hash, and takes the first <paramref name="sample"/>.</summary>
    public static IEnumerable<Mutation> Sample(IEnumerable<Mutation> mutations, int seed, int sample) =>
        mutations.OrderBy(comparer: StringComparer.Ordinal, keySelector: mutation => Convert.ToHexString(inArray: SHA256.HashData(source: Encoding.UTF8.GetBytes(
            s: FormattableString.Invariant($"{seed}/{mutation.Site}/{mutation.Change}")
        )))).Take(count: sample);

    private static readonly SyntaxKind[] ConstantContexts = [
        SyntaxKind.Attribute, SyntaxKind.CaseSwitchLabel, SyntaxKind.ConstantPattern, SyntaxKind.EnumMemberDeclaration,
        SyntaxKind.InterpolationAlignmentClause, SyntaxKind.Parameter, SyntaxKind.RelationalPattern,
    ];

    private static IEnumerable<Mutation> Candidates(SyntaxTree tree, SemanticModel model, string path) {
        Mutation At(SyntaxNode node, MutationForm form, SyntaxNode? alternative, TextSpan span, string replacement, string change) {
            var start = tree.GetLineSpan(span: span).StartLinePosition;

            return new Mutation(
                Alternative: alternative,
                Change: change,
                Edit: new TextChange(newText: replacement, span: span),
                Form: form,
                Id: -1,
                Node: node,
                Site: FormattableString.Invariant($"{path}:{start.Line + 1}:{start.Character + 1}"),
                Tree: tree
            );
        }

        foreach (var node in tree.GetRoot().DescendantNodes()) {
            switch (node) {
                case IfStatementSyntax branch:
                    yield return At(alternative: null, change: "negate if", form: MutationForm.Flip, node: branch.Condition, replacement: $"!({branch.Condition})", span: branch.Condition.Span);
                    break;
                case WhileStatementSyntax loop:
                    yield return At(alternative: null, change: "negate while", form: MutationForm.Flip, node: loop.Condition, replacement: $"!({loop.Condition})", span: loop.Condition.Span);
                    break;
                case ConditionalExpressionSyntax choice:
                    yield return At(alternative: null, change: "negate ?:", form: MutationForm.Flip, node: choice.Condition, replacement: $"!({choice.Condition})", span: choice.Condition.Span);
                    break;
                case BinaryExpressionSyntax expression when (Swap(kind: expression.Kind()) is { } swap):
                    var (kind, operatorKind, text) = swap;
                    var token = expression.OperatorToken;
                    var change = $"{token.Text} -> {text}";

                    // An equality is its own negation, so it flips; a short-circuit operator swaps without repeating its
                    // operands; a comparison chooses the expression with the other operator.
                    yield return expression.Kind() switch {
                        SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression => At(alternative: null, change: change, form: MutationForm.Flip, node: expression, replacement: text, span: token.Span),
                        SyntaxKind.LogicalAndExpression or SyntaxKind.LogicalOrExpression => At(alternative: null, change: change, form: MutationForm.Swap, node: expression, replacement: text, span: token.Span),
                        _ => At(
                            alternative: SyntaxFactory.BinaryExpression(kind: kind, left: expression.Left, operatorToken: SyntaxFactory.Token(kind: operatorKind).WithTriviaFrom(token: token), right: expression.Right),
                            change: change,
                            form: MutationForm.Choose,
                            node: expression,
                            replacement: text,
                            span: token.Span
                        ),
                    };
                    break;
                case LiteralExpressionSyntax literal when IsVariable(literal: literal):
                    switch (literal.Token.Value) {
                        case bool flag:
                            yield return At(alternative: null, change: $"{literal} -> {!flag}".ToLowerInvariant(), form: MutationForm.Flip, node: literal, replacement: (flag ? "false" : "true"), span: literal.Span);
                            break;
                        case int number:
                            var changed = ((number == 0) ? "1" : (number - 1).ToString(provider: CultureInfo.InvariantCulture));
                            var type = model.GetTypeInfo(expression: literal).ConvertedType;

                            if ((type is null) || (type.TypeKind == TypeKind.Enum)) { break; }
                            var value = SyntaxFactory.ParseExpression(text: changed);

                            // A constant converts implicitly to the narrower type it initializes; a chosen value needs the cast.
                            yield return At(
                                alternative: ((type.SpecialType is SpecialType.System_Int32 or SpecialType.System_Object or SpecialType.None)
                                    ? value
                                    : SyntaxFactory.CastExpression(expression: SyntaxFactory.ParenthesizedExpression(expression: value), type: SyntaxFactory.ParseTypeName(text: type.ToDisplayString(format: SymbolDisplayFormat.FullyQualifiedFormat)))),
                                change: $"{literal} -> {changed}",
                                form: MutationForm.Choose,
                                node: literal,
                                replacement: changed,
                                span: literal.Span
                            );
                            break;
                    }
                    break;
                case ExpressionStatementSyntax { Parent: BlockSyntax, Expression: InvocationExpressionSyntax } call:
                    yield return At(alternative: null, change: "omit call", form: MutationForm.Skip, node: call, replacement: "", span: call.Span);
                    break;
                case MethodDeclarationSyntax { Body: { Statements.Count: > 0 } body } method when (Exit(method: method) is { } exit):
                    yield return At(alternative: exit, change: $"return early from {method.Identifier}", form: MutationForm.Leave, node: body, replacement: $"{{ {exit} }}", span: body.Span);
                    break;
            }
        }
    }
    // The statement that leaves a method at once with a neutral result: nothing, a completed task, a default value.
    private static BlockSyntax? Exit(MethodDeclarationSyntax method) {
        var returns = method.ReturnType.ToString();
        var async = method.Modifiers.Any(kind: SyntaxKind.AsyncKeyword);
        var iterator = method.Body!.DescendantNodes(descendIntoChildren: static node => node is not (AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax))
            .OfType<YieldStatementSyntax>().Any();
        var result = method.ReturnType switch {
            RefTypeSyntax => null,
            _ when iterator => "yield break;",
            PredefinedTypeSyntax type when type.Keyword.IsKind(kind: SyntaxKind.VoidKeyword) => "return;",
            _ when (async && (returns is "Task" or "ValueTask")) => "return;",
            _ when async => "return default!;",
            _ when (returns is "Task") => "return global::System.Threading.Tasks.Task.CompletedTask;",
            GenericNameSyntax { Identifier.Text: "Task", TypeArgumentList.Arguments: [var value] } => $"return global::System.Threading.Tasks.Task.FromResult<{value}>(default!);",
            _ when (returns is "ValueTask" || returns.StartsWith(value: "ValueTask<", comparisonType: StringComparison.Ordinal)) => "return default;",
            _ => "return default!;",
        };

        if (result is null) { return null; }
        var outputs = method.ParameterList.Parameters.Where(predicate: static parameter => parameter.Modifiers.Any(kind: SyntaxKind.OutKeyword))
            .Select(selector: static parameter => $"{parameter.Identifier.Text} = default!; ");

        return (BlockSyntax)SyntaxFactory.ParseStatement(text: $"{{ {string.Concat(values: outputs)}{result} }}");
    }
    // A literal the compiler need not fold: inside a statement, outside every position that demands a constant, and not
    // the continueOnCapturedContext of ConfigureAwait, which no host without a synchronization context can observe.
    private static bool IsVariable(LiteralExpressionSyntax literal) =>
        (literal.FirstAncestorOrSelf<StatementSyntax>() is { } statement) &&
        !(statement is LocalDeclarationStatementSyntax { IsConst: true }) &&
        !literal.Ancestors().Any(predicate: static node => (ConstantContexts.Contains(value: node.Kind()) || (node is PatternSyntax))) &&
        !((literal.Parent is ArgumentSyntax { Parent: ArgumentListSyntax { Parent: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.Text: "ConfigureAwait" } } } }));
    private static (SyntaxKind Kind, SyntaxKind Operator, string Text)? Swap(SyntaxKind kind) => kind switch {
        SyntaxKind.LessThanExpression => (SyntaxKind.LessThanOrEqualExpression, SyntaxKind.LessThanEqualsToken, "<="),
        SyntaxKind.GreaterThanExpression => (SyntaxKind.GreaterThanOrEqualExpression, SyntaxKind.GreaterThanEqualsToken, ">="),
        SyntaxKind.LessThanOrEqualExpression => (SyntaxKind.LessThanExpression, SyntaxKind.LessThanToken, "<"),
        SyntaxKind.GreaterThanOrEqualExpression => (SyntaxKind.GreaterThanExpression, SyntaxKind.GreaterThanToken, ">"),
        SyntaxKind.EqualsExpression => (SyntaxKind.NotEqualsExpression, SyntaxKind.ExclamationEqualsToken, "!="),
        SyntaxKind.NotEqualsExpression => (SyntaxKind.EqualsExpression, SyntaxKind.EqualsEqualsToken, "=="),
        SyntaxKind.LogicalAndExpression => (SyntaxKind.LogicalOrExpression, SyntaxKind.BarBarToken, "||"),
        SyntaxKind.LogicalOrExpression => (SyntaxKind.LogicalAndExpression, SyntaxKind.AmpersandAmpersandToken, "&&"),
        _ => null,
    };
}
