using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.SignedDistance;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Rewriting;

namespace Puck.World.Transpiler.Lowering;

/// <summary>Lowers <c>.puck</c> expressions and blocks for <see cref="SdfSpatialProgramDefinition"/> using the
/// shared language bindings, user functions, <c>let</c>, and <c>reduce</c> expansion.</summary>
internal sealed class WorldSpatialLowering {
    private sealed record Bound(ExpressionNode Source, DocumentScope Scope) : DocumentBoundExpression(Source, Scope) {
        public SdfSpatialExpression? Cached { get; set; }
        public SyntaxNode[] Expanding { get; } = DocumentLowering.ExpandingFunctions(scope: Scope);
    }

    private static readonly HashSet<string> ValidOutputs = new(comparer: StringComparer.Ordinal) {
        "density",
        "scale",
        "yaw",
        "tilt",
        "variant",
        "materialOffset",
        "offset",
    };
    private static readonly HashSet<string> ValidInputs = new(comparer: StringComparer.Ordinal) {
        "sample.position",
        "sample.localPosition",
        "sample.cellId",
        "sample.rank",
        "sample.seed",
        "surface.position",
        "surface.layerPosition",
        "surface.normal",
        "surface.up",
        "surface.slope",
        "surface.altitude",
        "surface.curvature",
        "surface.depth",
        "surface.material",
        "surface.footprint",
    };
    private static readonly HashSet<string> BuiltinOps = new(comparer: StringComparer.Ordinal) {
        "float2",
        "float3",
        "float4",
        "min",
        "max",
        "clamp",
        "saturate",
        "abs",
        "floor",
        "ceil",
        "round",
        "fraction",
        "mod",
        "mix",
        "smoothstep",
        "step",
        "sqrt",
        "sin",
        "cos",
        "tan",
        "asin",
        "acos",
        "atan",
        "atan2",
        "pow",
        "exp",
        "exp2",
        "log2",
        "dot",
        "cross",
        "length",
        "normalize",
        "select",
        "xor",
        "lattice",
        "hash01",
        "field",
        "uint",
        "sign",
        "hypotenuse",
        "logarithm",
    };
    private static readonly Dictionary<string, string> Spellings = BuildSpellings();
    private readonly HashSet<ExpressionNode> m_resolving = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly List<SdfSpatialOutput> m_outputs = [];
    private string m_name = "spatial";
    private int m_maxSteps = 256;

    /// <summary>Lowers a spatial program expression (`{ density: ... }` or scalar shorthand) into serialized JSON.</summary>
    public static JsonNode? Lower(ExpressionNode expression, DocumentScope scope) => DocumentLowering.At(
        context: null,
        lower: () => {
            try {
                var lowering = new WorldSpatialLowering();

                if (TryAlreadySerialized(existing: out var existing, expression: expression, scope: scope)) {
                    return existing;
                }
                lowering.LowerRootExpression(expression: expression, scope: scope);
                return lowering.BuildJson(span: expression.Span, scope: scope);
            } catch (DocumentEvaluationException error) {
                scope.Diagnostics.Report(diagnostic: error.ToDiagnostic());
                return null;
            }
        },
        scope: scope
    );
    /// <summary>Lowers a spatial program block (`program { let ...; density: ... }`) into serialized JSON.</summary>
    public static JsonNode? LowerBlock(BlockNode block, DocumentScope scope) => DocumentLowering.At(
        context: null,
        lower: () => {
            try {
                var lowering = new WorldSpatialLowering();

                if (!string.IsNullOrWhiteSpace(value: block.Name)) {
                    lowering.m_name = block.Name!;
                }
                var derived = scope.WithConstants(scope.Constants.Derive());

                foreach (var stmt in block.Statements) {
                    lowering.LowerStatement(scope: derived, statement: stmt);
                }
                return lowering.BuildJson(span: block.Span, scope: scope);
            } catch (DocumentEvaluationException error) {
                scope.Diagnostics.Report(diagnostic: error.ToDiagnostic());
                return null;
            }
        },
        scope: scope
    );

    private JsonNode? BuildJson(SourceSpan span, DocumentScope scope) {
        if (scope.Diagnostics.HasErrors) {
            return null;
        }
        var definition = new SdfSpatialProgramDefinition(
            MaxSteps: m_maxSteps,
            Name: m_name,
            Outputs: m_outputs
        );

        if (!FixedSpatialProgram.TryCompile(definition: definition, program: out _, reason: out var reason)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: reason, span: span);
            return null;
        }

        var node = JsonSerializer.SerializeToNode(value: definition, jsonTypeInfo: WorldJsonContext.Default.SdfSpatialProgramDefinition)!;

        scope.Budget.Spend(charge: DocumentEvaluationBudget.Measure(value: node.DeepClone()), span: span);
        return scope.Budget.Adopt(span: span, value: node);
    }
    private static bool TryAlreadySerialized(ExpressionNode expression, DocumentScope scope, out JsonNode? existing) {
        existing = null;
        if (expression is not ObjectExpressionNode obj) {
            return false;
        }
        if (!obj.Properties.Any(predicate: static prop => (prop.Name == "outputs"))) {
            return false;
        }

        var evaluated = DocumentLowering.EvaluateAtNoPosition(expr: expression, fieldKey: null, scope: scope);

        if (evaluated is null) {
            return false;
        }
        try {
            var parsed = evaluated.Deserialize(jsonTypeInfo: WorldJsonContext.Default.SdfSpatialProgramDefinition);

            if ((parsed is not null) && FixedSpatialProgram.TryCompile(definition: parsed, program: out _, reason: out _)) {
                existing = evaluated;
                return true;
            }
        } catch (JsonException) {
        }

        return false;
    }
    private void LowerRootExpression(ExpressionNode expression, DocumentScope scope) {
        if (expression is DocumentBoundExpression bound) {
            LowerRootExpression(expression: bound.Source, scope: bound.Scope);
            return;
        }
        if ((expression is IdentifierExpressionNode id) && scope.TryGetExpression(id.Name, out var target, out var lexical)) {
            if (!m_resolving.Add(item: target!)) {
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Spatial binding '{id.Name}' reads itself recursively.", span: expression.Span);
            }
            try {
                LowerRootExpression(expression: target!, scope: lexical);
                return;
            } finally {
                m_resolving.Remove(item: target!);
            }
        }
        if (expression is ObjectExpressionNode obj) {
            foreach (var prop in obj.Properties) {
                LowerProperty(property: prop, scope: scope);
            }
            return;
        }
        if ((expression is CallExpressionNode { IsBuiltin: false } call) && (DocumentLowering.CallableNamed(call.Name, scope, SpatialBuiltin) is { } callee) && (callee.Builtin is null)) {
            if (DocumentLowering.BindCall(call, callee, scope, static (argument, lexical) => new Bound(Scope: lexical, Source: argument)) is { } body) {
                _ = DocumentLowering.InlineCall(call, callee, scope, () => {
                    LowerRootExpression(expression: callee.Body, scope: body);
                    return true;
                }, false);
                return;
            }
        }
        // Shorthand scalar expression for `{ density: expr }`.
        m_outputs.Add(item: new SdfSpatialOutput(Name: "density", Value: LowerExpression(expression: expression, scope: scope)));
    }
    private void LowerStatement(StatementNode statement, DocumentScope scope) {
        switch (statement) {
            case LetNode let: {
                    var snapshot = scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals);
                    var bound = new Bound(let.Value, snapshot);

                    if (!DocumentLowering.IsCallable(let.Value, snapshot, SpatialBuiltin)) {
                        bound.Cached = LowerExpression(expression: let.Value, scope: snapshot);
                    }
                    scope.Constants[let.Name] = bound;
                    break;
                }
            case PropertyNode prop:
                LowerProperty(property: prop, scope: scope);
                break;
            default:
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "Inside a spatial program block, use only 'let' bindings and output assignments (density, scale, yaw, tilt, variant, materialOffset, offset).", span: statement.Span);
        }
    }
    private void LowerProperty(PropertyNode property, DocumentScope scope) {
        if (property.Name == "name") {
            var val = DocumentLowering.EvaluateValue(expr: property.Value, fieldKey: null, scope: scope);

            if ((val is JsonValue jv) && jv.TryGetValue<string>(value: out var text) && !string.IsNullOrWhiteSpace(value: text)) {
                m_name = text;
                return;
            }
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "Spatial program 'name' must be a non-empty string.", span: property.Span);
        }
        if (property.Name == "maxSteps") {
            var val = DocumentLowering.EvaluateValue(expr: property.Value, fieldKey: null, scope: scope);

            if ((val is JsonValue jv) && int.TryParse(jv.ToJsonString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var steps) && (steps > 0)) {
                m_maxSteps = steps;
                return;
            }
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "Spatial program 'maxSteps' must be a positive whole number.", span: property.Span);
        }
        if (!ValidOutputs.Contains(item: property.Name)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Unknown spatial program output '{property.Name}'. Expected density, scale, yaw, tilt, variant, materialOffset, or offset.", span: property.Span);
        }
        m_outputs.Add(item: new SdfSpatialOutput(Name: property.Name, Value: LowerExpression(expression: property.Value, scope: scope)));
    }
    private SdfSpatialExpression LowerExpression(ExpressionNode expression, DocumentScope scope) {
        using var evaluation = scope.Budget.Enter(span: expression.Span);

        switch (expression) {
            case Bound bound:
                if (bound.Cached is null) {
                    bound.Cached = DocumentLowering.ExpandAsBound(scope: bound.Scope, atBinding: bound.Expanding, expand: () => LowerExpression(expression: bound.Source, scope: bound.Scope));
                }
                return bound.Cached;

            case DocumentBoundExpression argument:
                return LowerExpression(expression: argument.Source, scope: argument.Scope);

            case UnitAnnotationNode annotated:
                return (TryStructuralLiteral(expression: annotated, literal: out var unitLit, scope: scope)
                    ? unitLit
                    : LowerExpression(expression: annotated.Value, scope: scope));

            case LiteralExpressionNode or ColorExpressionNode:
                return Literal(node: DocumentLowering.EvaluateValue(expr: expression, fieldKey: null, scope: scope), span: expression.Span);

            case ArrayExpressionNode array:
                if (TryStructuralLiteral(expression: array, literal: out var arrLit, scope: scope)) {
                    return arrLit;
                }
                if (array.Elements.Count is < 2 or > 4) {
                    throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A runtime vector in a spatial program must have 2 to 4 components.", span: expression.Span);
                }
                return new SdfSpatialExpression(
                    Op: $"float{array.Elements.Count}",
                    Args: array.Elements.Select(selector: e => LowerExpression(expression: e, scope: scope)).ToArray()
                );

            case IdentifierExpressionNode id: {
                    if ((id.Name.Length > 2) && (id.Name[^2] == '.') && DocumentLowering.TryComponentIndex(member: id.Name[^1..], index: out var channel)) {
                        var target = new IdentifierExpressionNode(Name: id.Name[..^2]) with { Offset = id.Offset, Length = (id.Length - 2), Line = id.Line, Column = id.Column };

                        return LowerComponent(target: target, selector: channel.ToString(provider: CultureInfo.InvariantCulture), scope: scope, site: id);
                    }
                    if (scope.Locals.TryGetValue(key: id.Name, value: out var local)) {
                        return Literal(node: local, span: id.Span);
                    }
                    if (scope.TryGetExpression(id.Name, out var declared, out var lexical)) {
                        if (!m_resolving.Add(item: declared!)) {
                            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Spatial binding '{id.Name}' reads itself before it is defined.", span: id.Span);
                        }
                        try {
                            return LowerExpression(expression: declared!, scope: lexical);
                        } finally {
                            m_resolving.Remove(item: declared!);
                        }
                    }
                    if (DocumentBuiltins.NamedConstants.TryGetValue(key: id.Name, value: out var named)) {
                        return new SdfSpatialExpression(Op: "literal", Number: ((float)named));
                    }
                    if (!ValidInputs.Contains(item: id.Name) &&
                        (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path) &&
                        (scope.Locals.ContainsKey(key: path.Head) || scope.TryGetExpression(path.Head, out _, out _)) &&
                        TryStructuralLiteral(expression: id, literal: out var dottedLit, scope: scope)) {
                        return dottedLit;
                    }
                    return ReadInput(name: id.Name, span: id.Span);
                }

            case MemberAccessExpressionNode member: {
                    if ((Qualified(node: member) is { } qualified) && ValidInputs.Contains(item: qualified)) {
                        return new SdfSpatialExpression(Op: "input", Name: qualified);
                    }
                    if (TryStructuralLiteral(expression: member, literal: out var structLit, scope: scope)) {
                        return structLit;
                    }
                    if (DocumentLowering.TryComponentIndex(member: member.Member, index: out var component)) {
                        return LowerComponent(target: member.Target, selector: component.ToString(provider: CultureInfo.InvariantCulture), scope: scope, site: member);
                    }
                    return ReadInput(name: (Qualified(node: member) ?? member.Member), span: member.Span);
                }

            case IndexExpressionNode indexed:
                if (TryStructuralLiteral(expression: indexed, literal: out var indexLit, scope: scope)) {
                    return indexLit;
                }
                var ordinalNode = DocumentLowering.EvaluateValue(expr: RequireStructural(expression: indexed.Index, scope: scope), fieldKey: null, scope: scope);

                if (!int.TryParse(ordinalNode?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ordinal) || (ordinal is < 0 or > 3)) {
                    throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A runtime vector index in a spatial program must evaluate to 0, 1, 2, or 3.", span: indexed.Span);
                }
                return LowerComponent(target: indexed.Target, selector: ordinal.ToString(provider: CultureInfo.InvariantCulture), scope: scope, site: indexed);

            case LetExpressionNode letIn: {
                    if (scope.Locals.ContainsKey(key: letIn.Name)) {
                        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"The 'let {letIn.Name}' hides a parameter of the same name.", span: letIn.Span);
                    }
                    var held = new Bound(letIn.Value, scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals));
                    var inner = scope.Constants.Derive();

                    if (!DocumentLowering.IsCallable(letIn.Value, held.Scope, SpatialBuiltin)) {
                        held.Cached = LowerExpression(expression: letIn.Value, scope: held.Scope);
                    }
                    inner[letIn.Name] = held;
                    return LowerExpression(expression: letIn.Body, scope: scope.WithConstants(inner));
                }

            case UnaryExpressionNode { Operator: "-" } unary:
                return new SdfSpatialExpression(Op: "negate", Args: [LowerExpression(expression: unary.Operand, scope: scope)]);

            case UnaryExpressionNode { Operator: "not" or "!" } unaryNot:
                return new SdfSpatialExpression(Op: "select", Args: [
                    LowerExpression(expression: unaryNot.Operand, scope: scope),
                    new SdfSpatialExpression(Op: "literal", Number: 0f),
                    new SdfSpatialExpression(Op: "literal", Number: 1f),
                ]);

            case BinaryExpressionNode binary:
                return LowerBinary(binary: binary, scope: scope);

            case ConditionalExpressionNode conditional:
                if (TryStructuralLiteral(expression: conditional.Condition, literal: out var condLit, scope: scope) &&
                    (condLit.Op == "literal") &&
                    (condLit.Number is { } condNum)) {
                    return LowerExpression(expression: ((condNum != 0f) ? conditional.WhenTrue : conditional.WhenFalse), scope: scope);
                }
                return new SdfSpatialExpression(Op: "select", Args: [
                    LowerExpression(expression: conditional.Condition, scope: scope),
                    LowerExpression(expression: conditional.WhenTrue, scope: scope),
                    LowerExpression(expression: conditional.WhenFalse, scope: scope),
                ]);

            case CallExpressionNode { Name: "reduce" } fold when ((fold.Arguments.Count == 3) && (DocumentLowering.CallableOf(fold.Arguments[2].Value, scope, SpatialBuiltin) is { } step)):
                return LowerReduce(fold: fold, scope: scope, step: step);

            case CallExpressionNode { IsBuiltin: false } call when (DocumentLowering.CallableNamed(call.Name, scope, SpatialBuiltin) is { } callee):
                return Apply(call: call, callee: callee, scope: scope);

            case CallExpressionNode call:
                return LowerCall(call: call, scope: scope);

            default:
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Unsupported construct '{ExpressionDescription.Of(expression: expression)}' in spatial program.", span: expression.Span);
        }
    }
    private SdfSpatialExpression LowerBinary(BinaryExpressionNode binary, DocumentScope scope) {
        if (binary.Operator == "and") {
            return new SdfSpatialExpression(Op: "select", Args: [
                LowerExpression(expression: binary.Left, scope: scope),
                new SdfSpatialExpression(Op: "!=", Args: [
                    LowerExpression(expression: binary.Right, scope: scope),
                    new SdfSpatialExpression(Op: "literal", Number: 0f),
                ]),
                new SdfSpatialExpression(Op: "literal", Number: 0f),
            ]);
        }
        if (binary.Operator == "or") {
            return new SdfSpatialExpression(Op: "select", Args: [
                LowerExpression(expression: binary.Left, scope: scope),
                new SdfSpatialExpression(Op: "literal", Number: 1f),
                new SdfSpatialExpression(Op: "!=", Args: [
                    LowerExpression(expression: binary.Right, scope: scope),
                    new SdfSpatialExpression(Op: "literal", Number: 0f),
                ]),
            ]);
        }

        var op = binary.Operator switch {
            "+" or "-" or "*" or "/" or "%" or "<" or "<=" or ">" or ">=" or "==" or "!=" => binary.Operator,
            _ => throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Unsupported binary operator '{binary.Operator}' in spatial program.", span: binary.Span),
        };

        return new SdfSpatialExpression(Op: op, Args: [
            LowerExpression(expression: binary.Left, scope: scope),
            LowerExpression(expression: binary.Right, scope: scope),
        ]);
    }
    private SdfSpatialExpression LowerCall(CallExpressionNode call, DocumentScope scope) {
        var name = (Spellings.TryGetValue(key: call.Name, value: out var spelled) ? spelled : call.Name);

        switch (name) {
            case "uint" when (call.Arguments.Count == 1): {
                    if (TryStructuralUInt(expression: call.Arguments[0].Value, scope: scope, span: call.Span, value: out var exactUInt)) {
                        return new SdfSpatialExpression(Op: "uint", UInt: exactUInt);
                    }
                    return new SdfSpatialExpression(Op: "uint", Args: [LowerExpression(expression: call.Arguments[0].Value, scope: scope)]);
                }
            case "field": {
                    if (call.Arguments.Count is not (2 or 3)) {
                        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "Spatial 'field' call requires field(rowName, pos) or field(regionName, rowName, pos).", span: call.Span);
                    }
                    string? regionName = null;
                    string columnName;
                    ExpressionNode posExpr;

                    if (call.Arguments.Count == 2) {
                        columnName = EvaluateString(expr: call.Arguments[0].Value, what: "field row name", scope: scope);
                        posExpr = call.Arguments[1].Value;
                    } else {
                        regionName = EvaluateString(expr: call.Arguments[0].Value, what: "field region name", scope: scope);
                        columnName = EvaluateString(expr: call.Arguments[1].Value, what: "field row name", scope: scope);
                        posExpr = call.Arguments[2].Value;
                    }

                    return new SdfSpatialExpression(
                        Op: "field",
                        Args: [LowerExpression(expression: posExpr, scope: scope)],
                        FieldName: regionName,
                        ColumnName: columnName
                    );
                }
            case "sign" when (call.Arguments.Count == 1): {
                    var arg = LowerExpression(expression: call.Arguments[0].Value, scope: scope);
                    var zero = new SdfSpatialExpression(Op: "literal", Number: 0f);

                    return new SdfSpatialExpression(Op: "-", Args: [
                        new SdfSpatialExpression(Op: ">", Args: [arg, zero]),
                        new SdfSpatialExpression(Op: "<", Args: [arg, zero]),
                    ]);
                }
            case "hypotenuse" when (call.Arguments.Count == 2): {
                    var a = LowerExpression(expression: call.Arguments[0].Value, scope: scope);
                    var b = LowerExpression(expression: call.Arguments[1].Value, scope: scope);

                    return new SdfSpatialExpression(Op: "sqrt", Args: [
                        new SdfSpatialExpression(Op: "+", Args: [
                            new SdfSpatialExpression(Op: "*", Args: [a, a]),
                            new SdfSpatialExpression(Op: "*", Args: [b, b]),
                        ]),
                    ]);
                }
            case "logarithm" when (call.Arguments.Count == 2):
                return new SdfSpatialExpression(Op: "/", Args: [
                    new SdfSpatialExpression(Op: "log2", Args: [LowerExpression(expression: call.Arguments[0].Value, scope: scope)]),
                    new SdfSpatialExpression(Op: "log2", Args: [LowerExpression(expression: call.Arguments[1].Value, scope: scope)]),
                ]);
            default: {
                    if (!BuiltinOps.Contains(item: name)) {
                        var suggestion = DocumentNearestNames.Suggestion(name: call.Name, candidates: BuiltinOps.Concat(second: Spellings.Keys));

                        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Spatial program has no function or operation named '{call.Name}'.{suggestion}", span: call.Span);
                    }
                    return new SdfSpatialExpression(
                        Op: name,
                        Args: call.Arguments.Select(selector: a => LowerExpression(expression: a.Value, scope: scope)).ToArray()
                    );
                }
        }
    }
    private string EvaluateString(ExpressionNode expr, string what, DocumentScope scope) {
        var node = DocumentLowering.EvaluateValue(expr: RequireStructural(expression: expr, scope: scope), fieldKey: null, scope: scope);

        if ((node is JsonValue jv) && jv.TryGetValue<string>(value: out var text) && !string.IsNullOrWhiteSpace(value: text)) {
            return text;
        }
        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Expected a compile-time non-empty string for {what}.", span: expr.Span);
    }
    private SdfSpatialExpression Apply(CallExpressionNode call, DocumentCallable callee, DocumentScope scope) {
        if (callee.Builtin is not null) {
            return LowerExpression(expression: callee.BuiltinCall(call: call), scope: scope);
        }
        var fallback = new SdfSpatialExpression(Op: "literal", Number: 0f);

        return ((DocumentLowering.BindCall(call, callee, scope, static (argument, lexical) => new Bound(Scope: lexical, Source: argument)) is { } body)
            ? DocumentLowering.InlineCall(call, callee, scope, () => LowerExpression(expression: callee.Body, scope: body), fallback)
            : fallback);
    }
    private SdfSpatialExpression LowerReduce(CallExpressionNode fold, DocumentCallable step, DocumentScope scope) {
        if ((step.Builtin is null) && (step.Parameters.Count != 2)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A spatial 'reduce' function takes two parameters (accumulator, item).", span: fold.Span);
        }
        var items = ((DocumentLowering.EvaluateValue(expr: RequireStructural(expression: fold.Arguments[0].Value, scope: scope), fieldKey: null, scope: scope) as JsonArray)
            ?? throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A spatial 'reduce' requires a compile-time array sequence.", span: fold.Span));
        var running = LowerExpression(expression: fold.Arguments[1].Value, scope: scope);

        foreach (var value in items) {
            var held = new Bound(fold.Arguments[1].Value, scope) { Cached = running };
            var call = fold with {
                Name = (step.Builtin ?? "reduce step"),
                Arguments = [new ArgumentNode(null, held), new ArgumentNode(null, PuckPrinter.ValueSyntax(value: value))],
            };

            running = Apply(call: call, callee: step, scope: scope);
        }

        return running;
    }
    private SdfSpatialExpression LowerComponent(ExpressionNode target, string selector, DocumentScope scope, ExpressionNode site) {
        if (TryStructuralLiteral(expression: site, literal: out var lit, scope: scope)) {
            return lit;
        }

        return new SdfSpatialExpression(
            Op: "component",
            Args: [LowerExpression(expression: target, scope: scope)],
            Name: selector
        );
    }
    private SdfSpatialExpression ReadInput(string name, SourceSpan span) {
        if (!ValidInputs.Contains(item: name)) {
            var suggestion = DocumentNearestNames.Suggestion(candidates: ValidInputs, name: name);

            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"Unknown spatial input or undefined binding '{name}'.{suggestion}", span: span);
        }

        return new SdfSpatialExpression(Op: "input", Name: name);
    }
    private bool TryStructuralLiteral(ExpressionNode expression, DocumentScope scope, out SdfSpatialExpression literal) {
        literal = null!;
        if ((Qualified(node: expression) is { } qualified) && ValidInputs.Any(predicate: input => input.StartsWith(comparisonType: StringComparison.Ordinal, value: qualified))) {
            return false;
        }
        var diagnostics = scope.Diagnostics;
        var mark = diagnostics.Count;
        var refused = false;
        JsonNode? value;

        try {
            var indexed = expression switch {
                IndexExpressionNode i => i.Target,
                MemberAccessExpressionNode m => m.Target,
                _ => null,
            };

            if ((indexed is not null) && (DocumentLowering.EvaluateValue(expr: RequireStructural(expression: indexed, scope: scope), scope: scope) is JsonValue text) && text.TryGetValue<string>(value: out _)) {
                return false;
            }
            value = DocumentLowering.EvaluateValue(expr: RequireStructural(expression: expression, scope: scope), fieldKey: null, scope: scope);
            for (var index = mark; (index < diagnostics.Count); index++) {
                refused |= (diagnostics[index].Severity == DiagnosticSeverity.Error);
            }
        } catch (DocumentEvaluationException) {
            return false;
        } finally {
            diagnostics.TruncateTo(count: mark);
        }

        if (refused || (value is not (JsonValue or JsonArray))) {
            return false;
        }
        literal = Literal(node: value, span: expression.Span);
        return true;
    }
    private static SdfSpatialExpression Literal(JsonNode? node, SourceSpan span) {
        if ((node is JsonValue boolean) && boolean.TryGetValue<bool>(value: out var flag)) {
            return new SdfSpatialExpression(Op: "literal", Number: (flag ? 1f : 0f));
        }
        if ((node is JsonValue text) && text.TryGetValue<string>(value: out var color) && HexColor.TryParse(color: out var display, value: color)) {
            var rgb = display.ToScene().Linear;

            return new SdfSpatialExpression(Op: "vec", Vector: [rgb.X, rgb.Y, rgb.Z]);
        }
        if (node is JsonArray array) {
            if (array.Count is < 2 or > 4) {
                throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A spatial vector literal must have 2 to 4 numeric components.", span: span);
            }
            var components = new float[array.Count];

            for (var i = 0; (i < array.Count); i++) {
                if (!double.TryParse(array[i]?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || !double.IsFinite(d: val)) {
                    throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A spatial vector literal component must be a finite number.", span: span);
                }
                components[i] = ((float)val);
            }
            return new SdfSpatialExpression(Op: "vec", Vector: components);
        }

        if (!double.TryParse(node?.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(d: number)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "A spatial literal value must be a finite number or vector.", span: span);
        }
        return new SdfSpatialExpression(Op: "literal", Number: ((float)number));
    }
    private static string? Qualified(ExpressionNode node) => node switch {
        IdentifierExpressionNode id => id.Name,
        MemberAccessExpressionNode member when (Qualified(node: member.Target) is { } head) => $"{head}.{member.Member}",
        _ => null,
    };
    private static string? SpatialBuiltin(string name) {
        var mapped = (Spellings.TryGetValue(key: name, value: out var spelled) ? spelled : name);

        return (BuiltinOps.Contains(item: mapped) ? mapped : null);
    }
    private static Dictionary<string, string> BuildSpellings() {
        var spellings = new Dictionary<string, string>(comparer: StringComparer.Ordinal) {
            ["minimum"] = "min",
            ["maximum"] = "max",
        };

        foreach (var (alias, canonical) in ExpressionVocabulary.Aliases) {
            if (BuiltinOps.Contains(item: alias)) {
                spellings[canonical] = alias;
            }
        }

        return spellings;
    }
    private static bool TryStructuralUInt(ExpressionNode expression, DocumentScope scope, SourceSpan span, out uint value) {
        value = 0u;
        var diagnostics = scope.Diagnostics;
        var mark = diagnostics.Count;
        var refused = false;
        JsonNode? node;

        try {
            node = DocumentLowering.EvaluateValue(expr: RequireStructural(expression: expression, scope: scope), fieldKey: null, scope: scope);
            for (var index = mark; (index < diagnostics.Count); index++) {
                refused |= (diagnostics[index].Severity == DiagnosticSeverity.Error);
            }
        } catch (DocumentEvaluationException) {
            return false;
        } finally {
            diagnostics.TruncateTo(count: mark);
        }

        if (refused || (node is not JsonValue jv) || jv.TryGetValue<string>(value: out _) || jv.TryGetValue<bool>(value: out _)) {
            return false;
        }
        if (!double.TryParse(jv.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var num) ||
            !double.IsFinite(d: num) ||
            (num < 0d) ||
            (num > uint.MaxValue) ||
            (Math.Truncate(d: num) != num)) {
            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: "Spatial 'uint' literal must be an unsigned 32-bit integer.", span: span);
        }
        value = ((uint)num);
        return true;
    }
    private static ExpressionNode RequireStructural(ExpressionNode expression, DocumentScope scope) =>
        new Structural(scope: scope, visiting: new HashSet<ExpressionNode>(comparer: ReferenceEqualityComparer.Instance)).Apply(expression: expression);

    private sealed class Structural(DocumentScope scope, HashSet<ExpressionNode> visiting) : PuckSyntaxRewriter {
        public ExpressionNode Apply(ExpressionNode expression) => RewriteExpression(expression: expression);

        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            if (expression is DocumentBoundExpression bound) {
                return new Structural(scope: bound.Scope, visiting: visiting).Apply(expression: bound.Source);
            }
            if (expression is IdentifierExpressionNode id) {
                if (scope.Locals.TryGetValue(key: id.Name, value: out var local)) {
                    return PuckPrinter.ValueSyntax(value: local);
                }
                if (scope.TryGetExpression(id.Name, out var source, out var lexical)) {
                    if (!visiting.Add(item: source!)) {
                        throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"The structural binding '{id.Name}' reads itself recursively.", span: id.Span);
                    }
                    try {
                        return new Structural(scope: lexical, visiting: visiting).Apply(expression: source!);
                    } finally {
                        visiting.Remove(item: source!);
                    }
                }
                if (!id.Name.StartsWith(value: '`') &&
                    !id.Name.StartsWith(value: '$') &&
                    (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path)) {
                    ExpressionNode? target = null;

                    if (scope.Locals.TryGetValue(key: path.Head, value: out var headLocal)) {
                        target = PuckPrinter.ValueSyntax(value: headLocal);
                    } else if (scope.TryGetExpression(path.Head, out var headSource, out var headLexical)) {
                        if (!visiting.Add(item: headSource!)) {
                            throw new DocumentEvaluationException(code: PuckDiagnosticCodes.InvalidValue, message: $"The structural binding '{id.Name}' reads itself recursively.", span: id.Span);
                        }
                        try {
                            target = new Structural(scope: headLexical, visiting: visiting).Apply(expression: headSource!);
                        } finally {
                            visiting.Remove(item: headSource!);
                        }
                    }
                    if (target is not null) {
                        if (target is not (IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode or CallExpressionNode or LiteralExpressionNode or ColorExpressionNode or ArrayExpressionNode or ObjectExpressionNode)) {
                            target = target with { Parenthesized = true };
                        }
                        foreach (var segment in path.Segments.Skip(count: 1)) {
                            target = new MemberAccessExpressionNode(Target: target, Member: segment, Offset: id.Offset, Length: id.Length, Line: id.Line, Column: id.Column);
                        }
                        return target;
                    }
                }
            }
            return base.RewriteExpression(expression: expression);
        }
    }
}
