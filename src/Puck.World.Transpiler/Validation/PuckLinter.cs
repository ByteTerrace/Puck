using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.World.Transpiler.Validation;

/// <summary>Static analysis linter for Puck authoring source files.</summary>
public static partial class PuckLinter {
    /// <summary>Lints an authored <see cref="DocumentNode"/>, reporting code quality warnings and suggestions. Only
    /// the source's own statements are linted: a declaration an import brought in (one carrying a
    /// <c>DefinitionPath</c>) is read for the names it uses and nothing else, since linting its own source reports
    /// its findings once, wherever it is imported.</summary>
    /// <param name="document">The parsed AST document, with the declarations its imports brought in.</param>
    /// <param name="diagnostics">The diagnostic bag to record linter findings into.</param>
    /// <param name="library">Whether the source is a module library (<see cref="WorldSourceDeclaration.EmitsDocument"/>
    /// is <see langword="false"/>). Every top-level <c>let</c> and <c>template</c> of a library is what it hands to
    /// its importers, so none is reported unused for want of a use inside the library itself.</param>
    public static void Lint(DocumentNode document, DiagnosticBag diagnostics, bool library = false) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var declaredLets = new Dictionary<string, LetNode>(comparer: StringComparer.Ordinal);
        var declaredTemplates = new Dictionary<string, TemplateNode>(comparer: StringComparer.Ordinal);
        var referencedIdentifiers = new HashSet<string>(comparer: StringComparer.Ordinal);

        // 1. Pass 1: Collect declarations. A name declared twice in one scope is the compiler's duplicate error
        // (PuckDiagnosticCodes.DuplicateName), reported once there; the linter adds neither a shadow warning, where
        // nothing is shadowed, nor an unused note on the declaration the error leaves standing.
        var duplicated = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var statement in document.Statements) {
            if (statement is LetNode letNode) {
                if (!declaredLets.TryAdd(key: letNode.Name, value: letNode)) {
                    duplicated.Add(item: letNode.Name);
                }
            } else if (statement is TemplateNode templateNode) {
                if (!declaredTemplates.TryAdd(key: templateNode.Name, value: templateNode)) {
                    duplicated.Add(item: templateNode.Name);
                }
            }
        }

        // 2. Pass 2: Collect all referenced identifiers across statements and expressions. An imported
        // declaration's own findings belong to its source, so they are read into a bag nobody reports.
        var imported = new DiagnosticBag();

        foreach (var statement in document.Statements) {
            CollectReferences(
                statement,
                referencedIdentifiers,
                (IsImported(statement: statement) ? imported : diagnostics)
            );
        }

        // 3. Pass 3: Check for unused declarations: the source's own, and none of a library's, whose every
        // declaration is for its importers. A statement the parser could not read may hold the use, so nothing is
        // reported unused until the source parses whole.
        if (library || (diagnostics.HasErrors && SyntaxWalk.Holds<ErrorStatementNode>(node: document))) {
            return;
        }

        foreach (var (name, node) in declaredLets) {
            if ((node.DefinitionPath is null) && !duplicated.Contains(item: name) && !referencedIdentifiers.Contains(item: name)) {
                diagnostics.ReportInformation(
                    code: PuckDiagnosticCodes.LintUnusedLet,
                    message: DiagnosticText.Compose(fix: "Delete the 'let', or use it", problem: $"The constant '{name}' is declared but never read"),
                    span: node.Span
                );
            }
        }

        foreach (var (name, node) in declaredTemplates) {
            if ((node.DefinitionPath is null) && !duplicated.Contains(item: name) && !referencedIdentifiers.Contains(item: name)) {
                diagnostics.ReportInformation(
                    code: PuckDiagnosticCodes.LintUnusedLet,
                    message: DiagnosticText.Compose(fix: "Delete the template, or call it", problem: $"The template '{name}' is declared but never called"),
                    span: node.Span
                );
            }
        }
    }
    // Every name the document's statements read, as the unused-declaration pass counts them.
    internal static HashSet<string> ReferencedNames(DocumentNode document) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var unreported = new DiagnosticBag();

        foreach (var statement in document.Statements) {
            CollectReferences(diagnostics: unreported, node: statement, references: names);
        }

        return names;
    }
    private static bool IsImported(StatementNode statement) => (statement is LetNode { DefinitionPath: not null } or TemplateNode { DefinitionPath: not null });

    // Every node is walked through its own children; the arms below are only the nodes that name something, report
    // something, or read a key as text. A colour literal written directly into a `let`'s value — through calls,
    // indexing, lambdas and interpolation, but not inside an array, object or arithmetic — is the constant it names,
    // so it is not reported.
    private static void CollectReferences(SyntaxNode node, HashSet<string> references, DiagnosticBag diagnostics, bool inLet = false) {
        switch (node) {
            case IdentifierExpressionNode ident:
                references.Add(item: ident.Name);
                if (QualifiedName.Parse(text: ident.Name) is { IsQualified: true, Head.Length: > 0 } dotted) {
                    references.Add(item: dotted.Head);
                }
                break;

            case CallExpressionNode call:
                references.Add(item: call.Name);
                if (QualifiedName.Parse(text: call.Name) is { IsQualified: true, Head.Length: > 0 } qualified) {
                    references.Add(item: qualified.Head);
                }
                if (string.Equals(a: call.Name, b: "mix", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    LintVectorMix(call: call, diagnostics: diagnostics);
                }
                break;

            case OperandExpressionNode operand:
                if (operand.Syntax is { } syntax && CollectOperandReferences(syntax, references)) {
                    diagnostics.ReportWarning(
                        code: PuckDiagnosticCodes.EagerConditionalArithmetic,
                        message: DiagnosticText.Compose(fix: "Guard the operation with an 'if'/'else' effect or a short-circuit gate ('and', 'or'), so the divisor is checked before it is used", problem: "A choice ('?:') evaluates both arms, so a division or remainder here can fault on a zero divisor even when its arm is not the one selected"),
                        span: operand.Span
                    );
                }
                break;

            // A key is read as its text, which already holds every identifier an atom inside it names.
            case RowRefNode target:
                if (!string.IsNullOrEmpty(value: target.Name)) {
                    _ = references.Add(item: target.Name);
                }
                CollectKeyReferences(references: references, target: target);
                break;

            case ExportNode export:
                references.UnionWith(other: export.Names);
                break;

            // A test's given values and expectations read the same constants the document's own rows do, and a world
            // block names a world the composition declares — each is a use of what it names.
            case TestDeclarationNode test:
                foreach (var (world, _) in (((IEnumerable<(string? World, TestGivenNode Cell)>?)test.Given?.Lines) ?? [])) {
                    if (world is { } named) { references.Add(item: named); }
                }
                foreach (var (world, _) in (((IEnumerable<(string? World, TestStepNode Step)>?)test.When?.Lines) ?? [])) {
                    if (world is { } named) { references.Add(item: named); }
                }
                foreach (var (world, _) in (((IEnumerable<(string? World, TestExpectationNode Expectation)>?)test.Expect?.Lines) ?? [])) {
                    if (world is { } named) { references.Add(item: named); }
                }
                break;

            case ColorExpressionNode color:
                // Check if hardcoded color literal could be hoisted to a constant
                if (!inLet) {
                    diagnostics.ReportInformation(
                        code: PuckDiagnosticCodes.LintInlineColor,
                        message: DiagnosticText.Compose(fix: "Declare it once as 'let name = ...' and use the name, so a colour is changed in one place", problem: $"The colour '{color.Hex}' is written inline"),
                        span: color.Span
                    );
                }
                break;

            case LiteralExpressionNode { Value: string strVal } lit when (!inLet && IsHexColor(text: strVal)):
                diagnostics.ReportInformation(
                    code: PuckDiagnosticCodes.LintInlineColor,
                    message: DiagnosticText.Compose(fix: "Declare it once as 'let name = ...' and use the name, so a colour is changed in one place", problem: $"The colour '{strVal}' is written inline"),
                    span: lit.Span
                );
                break;
        }

        var childInLet = ((node is LetNode) || (inLet && (node is CallExpressionNode or ArgumentNode or IndexExpressionNode or LambdaExpressionNode or OperandExpressionNode or InterpolatedStringNode)));

        foreach (var child in node.Children()) {
            CollectReferences(
                diagnostics: diagnostics,
                inLet: childInLet,
                node: child,
                references: references
            );
        }
    }
    private static bool IsHexColor(string text) {
        if ((text.Length is not (7 or 9)) || (text[0] != '#')) {
            return false;
        }

        for (var index = 1; (index < text.Length); index++) {
            if (!char.IsAsciiHexDigit(c: text[index])) {
                return false;
            }
        }

        return true;
    }
    // An assignment target's key is held as source text, so every identifier in it is counted as a use; a key naming
    // a row or a local only keeps a same-named constant from being reported.
    private static void CollectKeyReferences(RowRefNode target, HashSet<string> references) {
        if (target.Key is not { } key) {
            return;
        }

        var start = -1;

        for (var index = 0; (index <= key.Length); index++) {
            var identifier = ((index < key.Length) && IdentifierSpelling.IsPart(character: key[index]));

            if (identifier && (start < 0)) {
                start = index;
            } else if (!identifier && (start >= 0)) {
                if (!char.IsDigit(c: key[start])) {
                    _ = references.Add(item: key[start..index]);
                }
                start = -1;
            }
        }
    }
    private static void LintVectorMix(CallExpressionNode call, DiagnosticBag diagnostics) {
        ExpressionNode? termsExpr = null;

        foreach (var arg in call.Arguments) {
            if (string.Equals(a: arg.Name, b: "terms", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                termsExpr = arg.Value;
                break;
            }
        }

        if ((termsExpr is null) && (call.Arguments.Count > 1)) {
            termsExpr = call.Arguments[1].Value;
        } else if ((termsExpr is null) && (call.Arguments.Count == 1) && (call.Arguments[0].Value is ArrayExpressionNode)) {
            termsExpr = call.Arguments[0].Value;
        }

        if (termsExpr is not ArrayExpressionNode arr) {
            return;
        }

        var weights = new List<(long Weight, SourceSpan Span)>();

        foreach (var elem in arr.Elements) {
            if (elem is ObjectExpressionNode obj) {
                foreach (var prop in obj.Properties) {
                    if (string.Equals(a: prop.Name, b: "weight", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        if (prop.Value is LiteralExpressionNode { Value: long wVal }) {
                            weights.Add(item: (wVal, prop.Span));
                        } else if (prop.Value is UnaryExpressionNode { Operator: "-", Operand: LiteralExpressionNode { Value: long posW } }) {
                            weights.Add(item: (-posW, prop.Span));
                        }
                    }
                }
            }
        }

        if (weights.Count == 0) {
            return;
        }

        var sumAbs = 0L;

        foreach (var (weight, _) in weights) {
            sumAbs += Math.Abs(value: weight);
        }

        if (sumAbs <= 0) {
            return;
        }

        foreach (var (weight, span) in weights) {
            var absW = Math.Abs(value: weight);

            if ((64L * absW) < sumAbs) {
                diagnostics.ReportWarning(
                    code: PuckDiagnosticCodes.VectorMixStall,
                    message: DiagnosticText.Compose(fix: "Raise the weight, drop the term, or average over a history table instead", problem: $"The mix term with weight {weight} contributes less than 1/64 of the total weight, so it barely changes the result"),
                    span: span
                );
            }
        }
    }
}
