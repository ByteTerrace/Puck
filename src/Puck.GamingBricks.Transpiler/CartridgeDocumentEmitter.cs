using Puck.Assets.Documents;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions.Documents;
using Puck.Transpiler;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;

using Puck.GamingBricks.Forge;
using Puck.State;

namespace Puck.GamingBricks.Transpiler;

/// <summary>Lowers a parsed Puck DSL document into canonical <c>puck.cartridge.v1</c> JSON.</summary>
public static class CartridgeDocumentEmitter {
    // The compound-assignment spellings, and the engine opcode each stands for. A plain `=` carries no opcode.
    private static readonly Dictionary<string, string> Operations = new(comparer: StringComparer.Ordinal) {
        ["&"] = nameof(ExpressionOp.BitAnd),
        ["-"] = nameof(ExpressionOp.Subtract),
        ["*"] = nameof(ExpressionOp.Multiply),
        ["/"] = nameof(ExpressionOp.Divide),
        ["%"] = nameof(ExpressionOp.Remainder),
        ["^"] = nameof(ExpressionOp.BitXor),
        ["|"] = nameof(ExpressionOp.BitOr),
        ["<<"] = nameof(ExpressionOp.ShiftLeft),
        [">>"] = nameof(ExpressionOp.ShiftRight),
    };
    // Which call-form action arguments carry an expression rather than a plain string. A field named here is
    // converted; everything else is written through as the lowered value.
    private static readonly HashSet<string> OperandArguments = new(comparer: StringComparer.Ordinal) {
        "amount", "colour", "column", "palette", "rate", "row", "tile", "weight",
    };
    // The rule-body actions written as a call. `save`, `load`, `stop` and `break` take no arguments at all.
    private static readonly HashSet<string> CallActions = new(comparer: StringComparer.Ordinal) {
        "blend", "blit", "clock", "fade", "load", "map", "play", "plot", "save", "stop",
    };

    private static void Append(JsonObject target, string section, JsonNode item) {
        if (target[section] is not JsonArray arr) {
            arr = [];
            target[section] = arr;
        }

        arr.AppendNode(item: item);
    }
    // An argument written as a bare word (`held`, `left`) parses as an identifier; its name is the word itself.
    private static string ArgumentWord(ArgumentNode argument) => argument.Value switch {
        IdentifierExpressionNode ident => ident.Name,
        LiteralExpressionNode { Value: string text } => text,
        _ => string.Empty,
    };
    private static JsonObject Compare(JsonNode? left, string comparison, JsonNode? right) => new() {
        ["$type"] = "compareValue",
        ["left"] = left,
        ["comparison"] = comparison,
        ["right"] = right,
        ["kind"] = nameof(CellKind.Int),
    };
    private static JsonNode? Composite(string discriminator, IReadOnlyList<PredicateNode> operands, DocumentScope scope) {
        var predicates = new JsonArray();

        foreach (var operand in operands) {
            var inner = LowerGate(
                predicate: operand,
                scope: scope
            );

            if (inner is null) {
                return null;
            }

            predicates.AppendNode(item: inner);
        }

        // One arm needs no wrapper: a single-element conjunction and the comparison itself are the same gate, and the
        // flatter shape is what a guard is recognised by.
        return ((predicates.Count == 1)
            ? predicates[0]!.DeepClone()
            : new JsonObject { ["$type"] = discriminator, ["predicates"] = predicates }
        );
    }
    private static JsonNode? LowerAction(StatementNode statement, DocumentScope scope) {
        switch (statement) {
            case SetCellStatementNode set:
                return LowerAssignment(
                    target: set.Target,
                    operation: null,
                    rhs: set.Rhs,
                    span: set.Span,
                    scope: scope
                );

            case AddCellStatementNode add:
                return LowerAssignment(
                    target: add.Target,
                    operation: nameof(ExpressionOp.Add),
                    rhs: add.Rhs,
                    span: add.Span,
                    scope: scope
                );

            case CompoundAssignStatementNode compound: {
                    if (!Operations.TryGetValue(
                        key: compound.Operator,
                        value: out var operation
                    )) {
                        Refuse(
                            scope: scope,
                            span: compound.Span,
                            message: $"'{compound.Operator}=' is not a cartridge operation"
                        );

                        return null;
                    }

                    return LowerAssignment(
                        target: compound.Target,
                        operation: operation,
                        rhs: compound.Rhs,
                        span: compound.Span,
                        scope: scope
                    );
                }

            case IfStatementNode branch: {
                    var result = new JsonObject { ["kind"] = "if" };

                    if (LowerGate(
                        predicate: branch.Condition,
                        scope: scope
                    ) is { } gate) {
                        result["when"] = gate;
                    }

                    result["then"] = LowerActions(
                        statements: branch.Then,
                        scope: scope
                    );

                    if (branch.Else is not null) {
                        result["else"] = LowerActions(
                            statements: branch.Else,
                            scope: scope
                        );
                    }

                    return result;
                }

            case RepeatStatementNode loop: {
                    var count = DocumentLowering.LowerValue(
                        expr: loop.Count,
                        scope: scope
                    );

                    if (
                        !DocumentLowering.TryReadNumber(
                        node: count,
                        number: out var iterations
                    ) ||
                        (iterations != Math.Truncate(d: iterations)) ||
                        (iterations < 1) ||
                        (iterations > 255)
                    ) {
                        Refuse(
                            scope: scope,
                            span: loop.Span,
                            message: "a repeat count is a whole number in 1..255 known at compile time"
                        );

                        return null;
                    }

                    return new JsonObject {
                        ["kind"] = "repeat",
                        ["count"] = ((int)iterations),
                        ["index"] = loop.Index,
                        ["body"] = LowerActions(
                        statements: loop.Body,
                        scope: scope
                    ),
                    };
                }

            case BreakStatementNode:
                return new JsonObject { ["kind"] = "break" };

            case ExpressionStatementNode { Expression: CallExpressionNode call }:
                return LowerCallAction(
                    call: call,
                    scope: scope
                );

            default:
                Refuse(
                    scope: scope,
                    span: statement.Span,
                    message: $"{Spell(statement: statement)} is not a cartridge rule step"
                );

                return null;
        }
    }
    private static JsonArray LowerActions(IReadOnlyList<StatementNode> statements, DocumentScope scope) {
        var arr = new JsonArray();

        foreach (var (statement, iteration) in DocumentLowering.ExpandBody(
            scope: scope,
            statements: statements
        )) {
            if (LowerAction(
                scope: iteration,
                statement: statement
            ) is { } action) {
                arr.AppendNode(item: action);
            }
        }

        return arr;
    }
    // A null operation is plain assignment, which no opcode spells: the field is omitted rather than carrying a name.
    private static JsonNode? LowerAssignment(RowRefNode target, string? operation, RhsNode rhs, SourceSpan span, DocumentScope scope) {
        var destination = CartridgeOperand.FromRowRef(
            reason: out var targetReason,
            rowRef: target,
            scope: scope
        );

        if (destination is null) {
            Refuse(
                message: targetReason!,
                scope: scope,
                span: span
            );

            return null;
        }

        if (rhs is not RhsOperandNode operand) {
            Refuse(
                message: "a cartridge value is a literal, variable or array element",
                scope: scope,
                span: span
            );

            return null;
        }

        var value = CartridgeOperand.FromOperand(
            operand: operand.Expression,
            scope: scope,
            reason: out var valueReason
        );

        if (value is null) {
            Refuse(
                message: valueReason!,
                scope: scope,
                span: span
            );

            return null;
        }

        var step = new JsonObject {
            ["kind"] = "set",
            ["target"] = destination,
            ["value"] = value,
        };

        if (operation is not null) {
            step["operation"] = operation;
        }

        return step;
    }
    // A named block is one row of the section its identifier names (`sound "chime" { }` appends to `sounds`); an
    // unnamed one is that section's own object (`palettes { }`).
    private static void LowerBlock(BlockNode block, JsonObject target, DocumentScope scope) {
        var obj = new JsonObject();
        var pointer = scope.CurrentPointer;
        // Resolved rather than read straight off the node, so a row generated inside a `for` can carry an
        // interpolated name (`sound $"tone-{index}" { }`) and land as its own row rather than as a nameless section.
        var name = DocumentLowering.ResolveBlockName(
            block: block,
            scope: scope
        );

        var section = Pluralize(identifier: block.Identifier);

        scope.CurrentPointer = ((name is null)
            ? DocumentJsonPointer.Child(name: block.Identifier, pointer: pointer)
            : DocumentJsonPointer.Child(index: (target[section] as JsonArray)?.Count ?? 0, pointer: DocumentJsonPointer.Child(name: section, pointer: pointer))
        );
        scope.SourceMap?.Register(
            jsonPointer: scope.CurrentPointer,
            span: block.Span
        );

        foreach (var statement in block.Statements) {
            ProcessStatement(
                scope: scope,
                statement: statement,
                target: obj
            );
        }

        scope.CurrentPointer = pointer;

        if (name is null) {
            DocumentLowering.AssignMember(
                key: block.Identifier,
                scope: scope,
                span: block.Span,
                target: target,
                value: obj
            );

            return;
        }

        obj["name"] = name;

        Append(
            target: target,
            section: Pluralize(identifier: block.Identifier),
            item: obj
        );
    }
    private static JsonNode? LowerCallAction(CallExpressionNode call, DocumentScope scope) {
        if (!CallActions.Contains(item: call.Name)) {
            Refuse(
                scope: scope,
                span: call.Span,
                message: $"'{call.Name}' is not a cartridge rule step"
            );

            return null;
        }

        var result = new JsonObject { ["kind"] = call.Name };
        var positionalIndex = 0;

        foreach (var argument in call.Arguments) {
            // A positional argument takes the member name the vocabulary gives its position; a position the
            // vocabulary names nothing for is refused rather than given a made-up member.
            if ((argument.Name ?? CartridgeVocabulary.Instance.NameCallArgument(
                callName: call.Name,
                positionalIndex: positionalIndex
            )) is not { } key) {
                Refuse(
                    scope: scope,
                    span: argument.Value.Span,
                    message: $"'{call.Name}' names no positional argument {(positionalIndex + 1)}; write that argument by its member name"
                );

                return null;
            }

            if (OperandArguments.Contains(item: key)) {
                var operand = CartridgeOperand.FromExpression(
                    argument.Value,
                    scope,
                    out var reason
                );

                if (operand is null) {
                    Refuse(
                        scope: scope,
                        span: argument.Value.Span,
                        message: $"'{key}': {reason}"
                    );

                    return null;
                }

                result[key] = operand;
            } else {
                result[key] = DocumentLowering.LowerValue(
                    expr: argument.Value,
                    scope: scope,
                    fieldKey: key
                );
            }

            positionalIndex++;
        }

        return result;
    }
    // A gate lowers to the engine's own predicate vocabulary, so and/or/not are the composition arms rather than
    // three different cartridge spellings. A button test is a comparison of the reserved input channel against one,
    // which is what lets input sit under or and not like any other operand.
    private static JsonNode? LowerGate(PredicateNode predicate, DocumentScope scope) {
        switch (predicate) {
            case AndPredicateNode and:
                return Composite(
                    discriminator: "all",
                    operands: and.Operands,
                    scope: scope
                );

            case OrPredicateNode or:
                return Composite(
                    discriminator: "any",
                    operands: or.Operands,
                    scope: scope
                );

            case NotPredicateNode not: {
                    var inner = LowerGate(
                        predicate: not.Operand,
                        scope: scope
                    );

                    return ((inner is null)
                        ? null
                        : new JsonObject { ["$type"] = "not", ["predicate"] = inner }
                    );
                }

            case ComparisonPredicateNode comparison: {
                    if (!ExpressionComparisons.TryParseSymbol(
                        comparison: out var parsedComparison,
                        symbol: comparison.Comparator
                    )) {
                        Refuse(
                            scope: scope,
                            span: comparison.Span,
                            message: $"'{comparison.Comparator}' is not a cartridge comparison"
                        );

                        return null;
                    }

                    var left = CartridgeOperand.FromOperand(
                        operand: comparison.Left,
                        scope: scope,
                        reason: out var leftReason
                    );
                    var right = CartridgeOperand.FromOperand(
                        operand: comparison.Right,
                        scope: scope,
                        reason: out var rightReason
                    );

                    if (
                        (left is null) ||
                        (right is null)
                    ) {
                        Refuse(
                            scope: scope,
                            span: comparison.Span,
                            message: (leftReason ?? rightReason)!
                        );

                        return null;
                    }

                    return Compare(
                        comparison: Enum.GetName(value: parsedComparison)!,
                        left: left,
                        right: right
                    );
                }

            case CallPredicateNode { Call.Name: "key" } key: {
                    if (key.Call.Arguments.Count != 2) {
                        Refuse(
                            scope: scope,
                            span: key.Span,
                            message: "a key condition reads 'key(<button>, <held|pressed|released>)'"
                        );

                        return null;
                    }

                    var button = ArgumentWord(argument: key.Call.Arguments[0]);
                    var mode = ArgumentWord(argument: key.Call.Arguments[1]);

                    return Compare(
                        left: JsonValue.Create(value: $"{CartridgeExpressions.KeyPrefix}{button}:{mode}"),
                        comparison: nameof(ExpressionOp.Equal),
                        right: JsonValue.Create(value: "1")
                    );
                }

            default:
                Refuse(
                    scope: scope,
                    span: predicate.Span,
                    message: "a cartridge gate composes comparisons and key tests through and, or and not"
                );

                return null;
        }
    }
    private static JsonObject LowerRule(RuleBlockNode rule, DocumentScope scope) {
        JsonNode? conditions = null;
        var body = new JsonArray();

        foreach (var (statement, iteration) in DocumentLowering.ExpandBody(
            scope: scope,
            statements: rule.Statements
        )) {
            if (statement is WhenStatementNode gate) {
                conditions = LowerGate(
                    predicate: gate.Predicate,
                    scope: iteration
                );

                continue;
            }

            if (LowerAction(
                scope: iteration,
                statement: statement
            ) is { } action) {
                body.AppendNode(item: action);
            }
        }

        // An interpolated header (rule $"wander{i}" in a compile-time for) names each rule it generates.
        var result = new JsonObject { ["name"] = (DocumentLowering.ResolveRuleName(rule: rule, scope: scope) ?? rule.Name) };

        // A rule with no gate carries no gate member; the absent one is what "every frame" is spelled as.
        if (conditions is not null) {
            result["when"] = conditions;
        }

        result["body"] = body;

        return result;
    }
    private static string Pluralize(string identifier) => (identifier.EndsWith(
        comparisonType: StringComparison.Ordinal,
        value: "s"
    )
        ? identifier
        : (identifier + "s")
    );
    private static void ProcessStatement(StatementNode statement, JsonObject target, DocumentScope scope) {
        scope.Budget.Step(span: statement.Span);

        switch (statement) {
            case LetNode:
            case TemplateNode:
            // An import contributes compile-time templates and constants (LowerSource resolves them first), never rows.
            case ImportNode:
                break;

            case PropertyNode property: {
                    var lowered = DocumentLowering.LowerValue(
                        expr: property.Value,
                        scope: scope,
                        fieldKey: property.Name
                    );

                    scope.SourceMap?.Register(
                        jsonPointer: DocumentJsonPointer.Child(name: property.Name, pointer: scope.CurrentPointer),
                        span: property.Span
                    );
                    DocumentLowering.AssignMember(
                        key: property.Name,
                        scope: scope,
                        span: property.Span,
                        target: target,
                        value: lowered
                    );

                    break;
                }

            case RuleBlockNode rule:
                scope.SourceMap?.Register(
                    jsonPointer: DocumentJsonPointer.Child(index: ((target["rules"] as JsonArray)?.Count ?? 0), pointer: DocumentJsonPointer.Child(name: "rules", pointer: scope.CurrentPointer)),
                    span: rule.Span
                );
                Append(
                    target: target,
                    section: "rules",
                    item: LowerRule(
                        rule: rule,
                        scope: scope
                    )
                );

                break;

            case ExpressionStatementNode { Expression: CallExpressionNode call }:
                DocumentLowering.ExpandTemplate(
                    call: call,
                    scope: scope,
                    sink: ProcessStatement,
                    target: target
                );

                break;

            case BlockNode block:
                LowerBlock(
                    block: block,
                    scope: scope,
                    target: target
                );

                break;

            // A `for` is a compile-time loop: the document carries the rows it produced, never the loop. A cartridge
            // author generates repeated rules and section rows exactly as a world author generates repeated shapes.
            case ForStatementNode loop:
                DocumentLowering.ExpandFor(
                    loop: loop,
                    scope: scope,
                    sink: ProcessStatement,
                    target: target
                );

                break;

            case ConditionalStatementNode branch:
                DocumentLowering.ExpandConditional(branch: branch, scope: scope, sink: ProcessStatement, target: target);

                break;

            // A statement no case above admits would otherwise be dropped without a trace — a misspelled row keyword
            // silently losing the whole row and everything nested in it.
            default:
                Refuse(
                    scope: scope,
                    span: statement.Span,
                    message: $"{Spell(statement: statement)} has no place in a cartridge document"
                );

                break;
        }
    }
    private static void Refuse(DocumentScope scope, SourceSpan span, string message) =>
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.SemanticValidation,
            message: message,
            span: span
        );
    // How a refused statement is named back to its author: what they wrote, never the parser's type for it.
    private static string Spell(StatementNode statement) => statement switch {
        BlockNode block => $"a '{block.Identifier}' block",
        FlagStatementNode flag => $"a bare '{flag.Name}'",
        PropertyNode property => $"a '{property.Name}' property",
        ExpressionStatementNode => "an expression statement",
        _ => "this statement",
    };

    /// <summary>Lowers a parsed document and serializes it to canonical JSON text.</summary>
    /// <param name="document">The parsed document.</param>
    /// <returns>Canonical JSON text.</returns>
    /// <exception cref="InvalidOperationException">Lowering reports an error.</exception>
    public static string CompileToJson(DocumentNode document) =>
        Encoding.UTF8.GetString(bytes: CompileToUtf8Bytes(document: document));
    /// <summary>Lowers a parsed document and serializes it to canonical JSON bytes.</summary>
    /// <param name="document">The parsed document.</param>
    /// <returns>Deterministic canonical UTF-8 bytes.</returns>
    /// <exception cref="InvalidOperationException">Lowering reports an error.</exception>
    public static byte[] CompileToUtf8Bytes(DocumentNode document) =>
        CanonicalJsonDocument.Serialize(node: LowerWithDiagnostics(document: document).RequireValue());
    /// <summary>
    /// Lowers a cartridge source read from a file, first importing the templates and constants its <c>import</c>
    /// statements name, resolved beside <paramref name="sourcePath"/>. This is how one game serves several targets:
    /// each target's source imports the shared module and supplies its own target and palettes.
    /// </summary>
    /// <param name="document">The parsed source.</param>
    /// <param name="sourcePath">The source's file path, which its imports resolve against.</param>
    /// <param name="sources">The compile session's parses, which every imported module is read through.</param>
    /// <param name="diagnostics">The bag refusals are reported into, or <see langword="null"/> for a fresh one.</param>
    /// <param name="sourceMap">The JSON-pointer-to-span map to fill, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels import traversal, evaluation and expansion.</param>
    /// <returns>The canonical object, or a <see langword="null"/> value when an import does not resolve, paired with
    /// the diagnostics raised.</returns>
    public static CompilationResult<JsonObject> LowerSource(DocumentNode document, string sourcePath, PuckSourceTable sources, DiagnosticBag? diagnostics = null, SourceMap? sourceMap = null, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);

        diagnostics ??= new DiagnosticBag();

        // One budget for the whole compile: the import walk charges it first and the lowering goes on charging it.
        var budget = new DocumentEvaluationBudget { CancellationToken = cancellationToken };
        var withModules = ModuleResolver.ImportModules(
            budget: budget,
            diagnostics: diagnostics,
            parsed: out _,
            rootDoc: document,
            rootPath: sourcePath,
            sources: sources,
            vocabulary: CartridgeVocabulary.Instance
        );

        return ((withModules is null)
            ? new CompilationResult<JsonObject>(
                null,
                diagnostics
            )
            : Lower(
                budget: budget,
                diagnostics: diagnostics,
                document: withModules,
                sourceMap: sourceMap
            ));
    }
    /// <summary>Lowers a parsed document into a canonical cartridge JSON object.</summary>
    /// <param name="document">The parsed document.</param>
    /// <param name="diagnostics">The bag refusals are reported into, or <see langword="null"/> for a fresh one.</param>
    /// <param name="sourceMap">The JSON-pointer-to-span map to fill, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <returns>The canonical object, paired with the diagnostics raised while building it.</returns>
    public static CompilationResult<JsonObject> LowerWithDiagnostics(DocumentNode document, DiagnosticBag? diagnostics = null, SourceMap? sourceMap = null, CancellationToken cancellationToken = default) {
        ArgumentNullException.ThrowIfNull(document);

        return Lower(
            budget: new DocumentEvaluationBudget { CancellationToken = cancellationToken },
            diagnostics: (diagnostics ?? new DiagnosticBag()),
            document: document,
            sourceMap: sourceMap
        );
    }
    // Lowers under `budget`, which the compile's import walk may already have charged.
    private static CompilationResult<JsonObject> Lower(DocumentNode document, DiagnosticBag diagnostics, SourceMap? sourceMap, DocumentEvaluationBudget budget) =>
        DocumentEvaluationBudget.RunLowering(lower: () => LowerOnStack(document: document, diagnostics: diagnostics, sourceMap: sourceMap, budget: budget));

    private static CompilationResult<JsonObject> LowerOnStack(DocumentNode document, DiagnosticBag diagnostics, SourceMap? sourceMap, DocumentEvaluationBudget budget) {
        var root = new JsonObject();
        var scope = new DocumentScope(
            vocabulary: CartridgeVocabulary.Instance,
            sourceMap: sourceMap,
            diagnostics: diagnostics,
            schema: (document.Schema ?? CartridgeDocument.SchemaId)
        ) { Budget = budget };

        if (document.Schema is not null) {
            root["schema"] = document.Schema;
        }

        scope.IndexDeclarations(statements: document.Statements);
        foreach (var statement in document.Statements) {
            try {
                ProcessStatement(
                    scope: scope,
                    statement: statement,
                    target: root
                );
            } catch (DocumentEvaluationException error) {
                diagnostics.Report(diagnostic: error.ToDiagnostic());
                if ((error.Code == PuckDiagnosticCodes.EvaluationLimit) && (scope.Budget.Work >= DocumentEvaluationBudget.WorkLimit)) {
                    break;
                }
            }
        }

        SpellExpressionFields(
            root: root,
            scope: scope
        );

        return new CompilationResult<JsonObject>(
            ((JsonObject)DocumentLowering.Canonicalize(node: root)!),
            diagnostics
        ) { EvaluationWork = scope.Budget.Work };
    }
    // The document's expression fields (CartridgeVocabulary.IsExpressionField) stand on the root, as the scrolls do, or
    // on an object one level down: a sprite, a layer, a raster row, the panel, the turning background, the surface.
    // A value lowered at compile time (a number, or an expression spelled as text) becomes its canonical infix text
    // here; one that reads machine state already is (CartridgeVocabulary.TryLowerValue).
    private static void SpellExpressionFields(JsonObject root, DocumentScope scope) {
        Spell(holder: root);
        foreach (var (_, member) in root) {
            switch (member) {
                case JsonObject section:
                    Spell(holder: section);
                    break;
                case JsonArray rows:
                    foreach (var row in rows) {
                        if (row is JsonObject holder) { Spell(holder: holder); }
                    }
                    break;
            }
        }

        void Spell(JsonObject holder) {
            foreach (var key in holder.Select(selector: static pair => pair.Key).Where(predicate: CartridgeVocabulary.IsExpressionField).ToArray()) {
                if (holder[key] is not JsonValue value) {
                    continue;
                }

                JsonNode? spelled;
                string? reason;

                try {
                    spelled = CartridgeOperand.FromLoweredValue(
                        node: value,
                        reason: out reason,
                        scope: scope
                    );
                } catch (DocumentEvaluationException error) {
                    scope.Diagnostics.Report(diagnostic: error.ToDiagnostic());
                    continue;
                }

                if (spelled is null) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.SemanticValidation,
                        message: $"'{key}': {reason}",
                        span: default
                    );
                    continue;
                }

                holder[key] = spelled;
            }
        }
    }
}
