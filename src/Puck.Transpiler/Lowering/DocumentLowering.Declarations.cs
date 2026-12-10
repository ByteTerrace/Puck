using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Lowering;

// Row declarations (`table`, `slot`, `pile`, `grid`) whose name or cell keys are computed: the one place a computed
// name or key becomes the text a vocabulary lowers, so a declaration a loop or a template produced reads exactly as
// one written out.
public static partial class DocumentLowering {
    /// <summary>Returns a row declaration with its name settled: an interpolated name (<c>table $"hand{s}"</c>) is
    /// evaluated in <paramref name="scope"/>, and the declaration comes back carrying the text as its name and no
    /// expression. Any other statement, or a declaration whose name is written out, is returned as it is.</summary>
    /// <param name="statement">The statement as a section's expansion produced it.</param>
    /// <param name="scope">The scope its loop bindings and template arguments are live in.</param>
    /// <returns>The statement with a written-out name.</returns>
    /// <remarks>A name that evaluates to no text is refused as <see cref="PuckDiagnosticCodes.InvalidValue"/> and the
    /// declaration keeps an empty name, which the vocabulary's row-name check refuses again by name.</remarks>
    public static StatementNode ResolveDeclarationName(StatementNode statement, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(scope);

        var expression = (statement switch {
            StateTableDeclarationNode table => table.NameExpression,
            StateSlotDeclarationNode slot => slot.NameExpression,
            StatePileDeclarationNode pile => pile.NameExpression,
            StateGridDeclarationNode grid => grid.NameExpression,
            EnumDeclarationNode enumDecl => enumDecl.NameExpression,
            RecordDeclarationNode recordDecl => recordDecl.NameExpression,
            StatePoolDeclarationNode poolDecl => poolDecl.NameExpression,
            StatePairPoolDeclarationNode pairPoolDecl => pairPoolDecl.NameExpression,
            RuleScopeNode ruleScope => ruleScope.NameExpression,
            StabilizeGroupNode stabilize => stabilize.NameExpression,
            WorkflowNode workflow => workflow.NameExpression,
            WorkflowStepNode step => step.NameExpression,
            OptionBlockNode option => option.NameExpression,
            _ => null,
        });

        if (expression is null) {
            return statement;
        }

        var name = ComputedText(expression: expression, scope: scope, what: "A declaration's name");

        return NamedDeclaration(name: name, statement: statement);
    }
    /// <summary>Returns a construct's name, resolving an interpolated expression when present.</summary>
    /// <param name="nameExpression">The interpolated name expression, or <see langword="null"/>.</param>
    /// <param name="written">The literally written name.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The resolved construct name.</returns>
    public static string ResolveName(ExpressionNode? nameExpression, string written, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(scope);

        return ((nameExpression is null)
            ? written
            : ComputedText(expression: nameExpression, scope: scope, what: "A declaration's name"));
    }
    /// <summary>Returns a row or construct declaration under <paramref name="name"/>, its computed name spent; a family member's
    /// declaration also drops the family bracket and index binder it was declared with, so it lowers as one row.</summary>
    /// <param name="statement">The declaration; any other statement is returned as it is.</param>
    /// <param name="name">The name the declaration takes.</param>
    /// <param name="member">Whether the declaration becomes one member of the family it declares.</param>
    /// <returns>The renamed declaration.</returns>
    public static StatementNode NamedDeclaration(StatementNode statement, string name, bool member = false) => (statement switch {
        StateTableDeclarationNode table => (member
            ? (table with { FamilyMembers = null, FamilySize = null, MemberIndex = null, Name = name, NameExpression = null })
            : (table with { Name = name, NameExpression = null })),
        StateSlotDeclarationNode slot => (member
            ? (slot with { FamilyMembers = null, FamilySize = null, MemberIndex = null, Name = name, NameExpression = null })
            : (slot with { Name = name, NameExpression = null })),
        StatePileDeclarationNode pile => (member
            ? (pile with { FamilyMembers = null, FamilySize = null, MemberIndex = null, Name = name, NameExpression = null })
            : (pile with { Name = name, NameExpression = null })),
        StateGridDeclarationNode grid => (member
            ? (grid with { FamilyMembers = null, FamilySize = null, MemberIndex = null, Name = name, NameExpression = null })
            : (grid with { Name = name, NameExpression = null })),
        EnumDeclarationNode enumDecl => (enumDecl with { Name = name, NameExpression = null }),
        RecordDeclarationNode recordDecl => (recordDecl with { Name = name, NameExpression = null }),
        StatePoolDeclarationNode poolDecl => (poolDecl with { Name = name, NameExpression = null }),
        StatePairPoolDeclarationNode pairPoolDecl => (pairPoolDecl with { Name = name, NameExpression = null }),
        RuleScopeNode ruleScope => (ruleScope with { Name = name, NameExpression = null }),
        StabilizeGroupNode stabilize => (stabilize with { Name = name, NameExpression = null }),
        WorkflowNode workflow => (workflow with { Name = name, NameExpression = null }),
        WorkflowStepNode step => (step with { Name = name, NameExpression = null }),
        OptionBlockNode option => (option with { Name = name, NameExpression = null }),
        _ => statement,
    });
    /// <summary>Flattens a <c>table</c>'s or <c>grid</c>'s cell body into its cell entries, each with its key written
    /// out and paired with the scope its value and modifiers lower in: a <c>let</c> binds for the entries after it,
    /// a <c>for</c> repeats its body per element and an <c>if</c> keeps the branch its condition selects, nested to any
    /// depth, as a section's rows expand.</summary>
    /// <param name="body">The body as written.</param>
    /// <param name="scope">The declaration's scope.</param>
    /// <returns>The cell entries in order, every computed key (<c>$"…" = v</c>, <c>[expression] = v</c>) evaluated.</returns>
    /// <remarks>A computed key that evaluates to neither text nor a number is refused as
    /// <see cref="PuckDiagnosticCodes.InvalidValue"/> and its entry produces nothing.</remarks>
    public static IEnumerable<(StateCellEntryNode Cell, DocumentScope Scope)> ExpandCellBody(IReadOnlyList<StatementNode> body, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(scope);

        var active = scope;

        foreach (var statement in body) {
            switch (statement) {
                case LetNode binding:
                    active = BindLocalLet(binding: binding, scope: active);

                    break;
                case StateCellEntryNode { KeyExpression: null } cell:
                    yield return (cell, active);

                    break;
                case StateCellEntryNode { KeyExpression: { } computed } cell: {
                        var key = ComputedText(expression: computed, scope: active, what: "A computed cell key");

                        if (key.Length > 0) {
                            yield return ((cell with { Key = key, KeyExpression = null }), active);
                        }

                        break;
                    }
                case ForStatementNode loop:
                    foreach (var (produced, iteration) in ExpandForStatements(loop: loop, scope: active)) {
                        foreach (var expanded in ExpandCellBody(body: [produced], scope: iteration)) {
                            yield return expanded;
                        }
                    }

                    break;
                case ConditionalStatementNode branch:
                    foreach (var (produced, chosen) in ExpandConditionalStatements(branch: branch, scope: active)) {
                        foreach (var expanded in ExpandCellBody(body: [produced], scope: chosen)) {
                            yield return expanded;
                        }
                    }

                    break;
                case ErrorStatementNode:
                    break;
                default:
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.UnrecognizedSectionStatement,
                        message: DiagnosticText.Compose(
                            fix: "Write 'key = value' entries, or a 'let', 'for' or 'if' producing them",
                            problem: "A cell body holds a statement that is no cell entry"
                        ),
                        span: statement.Span
                    );

                    break;
            }
        }
    }
    /// <summary>Returns the row a declaration names as a reference (a pile's token row): an interpolated name evaluated
    /// in <paramref name="scope"/>, a bare name a template parameter, loop variable or <c>let</c> binds to text read as
    /// that text, as an effect's target reads it, and any other bare name as written.</summary>
    /// <param name="written">The name as written, empty when <paramref name="expression"/> computes it.</param>
    /// <param name="expression">The interpolated name, or <see langword="null"/> for a name written out.</param>
    /// <param name="scope">The scope the declaration lowers in.</param>
    /// <returns>The row's name; empty after a refusal reported into the scope's diagnostics.</returns>
    public static string ResolveRowReference(string written, ExpressionNode? expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(scope);

        if (expression is not null) {
            return ComputedText(expression: expression, scope: scope, what: "A row reference's name");
        }

        return (((written.Length > 0) && scope.TryReadBinding(written, out var bound) && (bound is JsonValue text) && text.TryGetValue<string>(value: out var named) && (named.Length > 0))
            ? named
            : written);
    }
    /// <summary>Resolves a computed name or key: the text an interpolation or bracketed expression evaluates to, a number
    /// by the spelling a document writes it in. Anything else is refused where it is written.</summary>
    /// <param name="expression">The computed name as written.</param>
    /// <param name="scope">The scope it is evaluated in.</param>
    /// <param name="what">What the name is, for the refusal (<c>A computed cell key</c>).</param>
    /// <returns>The name, or the empty text when it was refused.</returns>
    public static string ComputedText(ExpressionNode expression, DocumentScope scope, string what) {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(scope);

        if (KeyText(node: LowerValue(expr: expression, scope: scope)) is { Length: > 0 } text) {
            return text;
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.InvalidValue,
            message: DiagnosticText.Compose(
                fix: "Compute it from text or a whole number, as $\"pile{z}\" or [z + 1] does",
                problem: $"{what} evaluates to no text"
            ),
            span: expression.Span
        );

        return string.Empty;
    }
}
