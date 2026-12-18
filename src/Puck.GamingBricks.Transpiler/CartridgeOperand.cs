using System.Globalization;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Parsing;

using Puck.GamingBricks.Forge;

namespace Puck.GamingBricks.Transpiler;

/// <summary>Reads and writes a cartridge operand: a <c>ExpressionProgram</c> for a read, and a state-and-key pair for a
/// write.</summary>
/// <remarks>An expression is carried as its canonical infix spelling, which is the same text an author wrote, so a
/// compiled cartridge reads as arithmetic rather than as nested operand objects. The one thing this does beyond
/// parsing is substitute the document's compile-time bindings: a <c>let</c> or <c>for</c> name is not machine state,
/// so it is replaced by the value it stands for wherever it appears in the expression, at any depth.</remarks>
public static class CartridgeOperand {
    private static decimal? Number(JsonValue value) {
        if (value.TryGetValue<decimal>(value: out var exact)) { return exact; }
        if (value.TryGetValue<long>(value: out var integral)) { return integral; }
        if (value.TryGetValue<int>(value: out var narrow)) { return narrow; }
        if (
            value.TryGetValue<double>(value: out var real) &&
            double.IsFinite(d: real) &&
            (real >= 0) &&
            (real <= CartridgeLimits.WideMaximum)
        ) {
            return DecimalValues.FromDouble(value: real);
        }

        return null;
    }
    // `expanding` holds the names whose values are being substituted on this path, so a name whose value spells itself,
    // directly or through others, is refused by name instead of being expanded until the stack runs out.
    private static List<Instruction>? Resolve(IReadOnlyList<Instruction> tokens, DocumentScope scope, out string? reason, HashSet<string>? expanding = null) {
        scope.Budget.Step(span: default);

        reason = null;

        var result = new List<Instruction>(capacity: tokens.Count);

        foreach (var token in tokens) {
            switch (token) {
                case { Payload: InstructionPayload.Constant constant }:
                    // The widest slot a document may declare. Whether a literal fits the slot it is actually paired
                    // with is the forge validator's question, since only it knows that slot's declared ceiling.
                    if (
                        (constant.Value != decimal.Truncate(d: constant.Value)) ||
                        (constant.Value < 0) ||
                        (constant.Value > CartridgeLimits.WideMaximum)
                    ) {
                        reason = $"'{constant.Value}' is not a whole number in 0..{CartridgeLimits.WideMaximum}";

                        return null;
                    }

                    result.Add(item: token);

                    break;
                case { Payload: InstructionPayload.State { Key: null } state }: {
                        var name = state.Name.Spelling;

                        if (expanding?.Contains(item: name) is true) {
                            reason = $"'{name}' is defined in terms of itself";

                            return null;
                        }
                        // A let of arithmetic is the program its expression is (DocumentLowering.CarriedLet): the one
                        // whole number every kind agrees on, as a literal written in place is, or else the program
                        // itself, which the cartridge's arithmetic decides as it decides the expression written there.
                        if (DocumentLowering.CarriedLet(name: name, scope: scope) is { } carried) {
                            if (!ExpressionSpelling.TryCompileSyntax(syntax: carried, program: out var parsed, error: out reason)) {
                                return null;
                            }
                            (expanding ??= new(comparer: StringComparer.Ordinal)).Add(item: name);
                            var program = ((Puck.State.Rules.RuleCompiler.TryFoldContextFree(expression: parsed, kind: out var kind, raw: out var whole) && (kind == CellKind.Int))
                                ? Substitute(expanding: expanding, node: DocumentPrimitive.Create(value: whole), reason: out reason, scope: scope)
                                : Resolve(expanding: expanding, reason: out reason, scope: scope, tokens: parsed.Instructions));

                            _ = expanding.Remove(item: name);
                            if (program is null) {
                                return null;
                            }
                            result.AddRange(collection: program);

                            break;
                        }
                        // A name bound by a `for` is not machine state either, and it shadows a constant of the same
                        // name: the loop already lowered its value, so it needs no second pass.
                        if (!scope.TryLowerBinding(
                            name,
                            out var bound
                        )) {
                            result.Add(item: token);

                            break;
                        }

                        (expanding ??= new(comparer: StringComparer.Ordinal)).Add(item: name);
                        var substituted = Substitute(
                            expanding: expanding,
                            node: bound,
                            reason: out reason,
                            scope: scope
                        );

                        _ = expanding.Remove(item: name);

                        if (substituted is null) {
                            return null;
                        }

                        result.AddRange(collection: substituted);

                        break;
                    }
                case { Payload: InstructionPayload.State state }: {
                        ExpressionProgram? index;

                        try {
                            index = CartridgeExpressions.Index(key: state.Key?.Spelling);
                        } catch (FormatException error) {
                            reason = $"the index of '{state.Name}' does not parse: {error.Message}";

                            return null;
                        }

                        if (index is null) {
                            reason = $"'{state.Name}' is indexed by nothing";

                            return null;
                        }

                        var inner = Resolve(
                            expanding: expanding,
                            tokens: index.Instructions,
                            scope: scope,
                            reason: out reason
                        );

                        if (inner is null) {
                            return null;
                        }

                        result.Add(item: Instruction.Operand(
                            key: CartridgeExpressions.Key(index: new ExpressionProgram(Instructions: inner)),
                            name: state.Name.Spelling
                        ));

                        break;
                    }
                default:
                    // The cartridge evaluates unsigned operands, where floor modulo is the remainder.
                    result.Add(item: ((token.Operation == ExpressionOp.FloorModulo)
                        ? Instruction.Of(operation: ExpressionOp.Remainder)
                        : token));

                    break;
            }
        }

        return result;
    }
    private static List<Instruction>? Substitute(DocumentValue? node, DocumentScope scope, out string? reason, HashSet<string>? expanding = null) {
        reason = null;

        if (node is not DocumentPrimitive value) {
            reason = "a bound name stands for a number or an expression";

            return null;
        }

        if (value.TryGetValue<string>(value: out var text)) {
            if (!ExpressionSpelling.TryParse(
                error: out var error,
                program: out var parsed,
                text: text
            )) {
                reason = error;

                return null;
            }

            return Resolve(
                expanding: expanding,
                reason: out reason,
                scope: scope,
                tokens: parsed.Instructions
            );
        }

        // A lowered number arrives in whichever numeric backing the value lowering produced, so each is asked for
        // rather than assuming one.
        if (Number(value: value.Json) is { } number) {
            if (
                (number != decimal.Truncate(d: number)) ||
                (number < 0) ||
                (number > CartridgeLimits.WideMaximum)
            ) {
                reason = $"'{number}' is not a whole number in 0..{CartridgeLimits.WideMaximum}";

                return null;
            }

            return [Instruction.Constant(value: number)];
        }

        reason = "a bound name stands for a number or an expression";

        return null;
    }

    /// <summary>Parses one operand's source text into an expression with every compile-time binding substituted.</summary>
    /// <param name="text">The text as written.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="reason">Why the conversion failed, or <see langword="null"/>.</param>
    /// <returns>The expression, or <see langword="null"/> when <paramref name="reason"/> says why not.</returns>
    public static ExpressionProgram? Expression(string text, DocumentScope scope, out string? reason) {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(text);

        if (!ExpressionSpelling.TryParse(
            error: out var error,
            program: out var parsed,
            text: text
        )) {
            reason = error;

            return null;
        }

        var resolved = Resolve(
            reason: out reason,
            scope: scope,
            tokens: parsed.Instructions
        );

        return ((resolved is null)
            ? null
            : new ExpressionProgram(Instructions: resolved)
        );
    }
    /// <summary>Returns whether an expression reads machine state: whether it names anything no compile-time binding of
    /// the scope declares. A value function's call reads state when its arguments do; inline it first
    /// (<see cref="DocumentLowering.InlineFunctions"/>) to ask about its body too.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The lowering scope, whose constants and locals are compile-time.</param>
    /// <returns><see langword="true"/> when the expression reads machine state.</returns>
    public static bool ReadsState(ExpressionNode expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(scope);
        using var evaluation = scope.Budget.Enter(span: expression.Span);

        return expression switch {
            // A dotted name (`drill.left`) reads a member of its head, so the head decides.
            IdentifierExpressionNode name => ((QualifiedName.Parse(text: name.Name).Head is var head) && !scope.Constants.ContainsKey(key: head) && !scope.Locals.ContainsKey(key: head)),
            BinaryExpressionNode binary => (ReadsState(expression: binary.Left, scope: scope) || ReadsState(expression: binary.Right, scope: scope)),
            ChainExpressionNode chain => chain.Operands.Any(predicate: operand => ReadsState(expression: operand, scope: scope)),
            PrefixChainExpressionNode prefixes => ReadsState(expression: prefixes.Operand, scope: scope),
            ConditionalExpressionNode conditional => (ReadsState(expression: conditional.Condition, scope: scope) || ReadsState(expression: conditional.WhenTrue, scope: scope) || ReadsState(expression: conditional.WhenFalse, scope: scope)),
            UnaryExpressionNode unary => ReadsState(expression: unary.Operand, scope: scope),
            MemberAccessExpressionNode member => ReadsState(expression: member.Target, scope: scope),
            IndexExpressionNode index => (ReadsState(expression: index.Target, scope: scope) || ReadsState(expression: index.Index, scope: scope)),
            CallExpressionNode call => call.Arguments.Any(predicate: argument => ReadsState(expression: argument.Value, scope: scope)),
            _ => false,
        };
    }
    /// <summary>Lowers an authored expression without folding machine state as compile-time data.</summary>
    /// <param name="expression">The parsed expression.</param>
    /// <param name="scope">The compile-time bindings.</param>
    /// <param name="reason">The refusal, if any.</param>
    /// <returns>The canonical runtime operand.</returns>
    public static JsonNode? FromExpression(ExpressionNode expression, DocumentScope scope, out string? reason) {
        ArgumentNullException.ThrowIfNull(scope);
        scope.Budget.Step(span: expression.Span);

        // Cartridge operands keep argument expressions at their use sites. Stage the machine arithmetic through
        // the same cartridge operations for both written expressions and inlined function calls.
        expression = DocumentLowering.InlineFunctions(
            bindsOnce: false,
            expression: expression,
            scope: scope
        );
        if (!Runtime(node: expression)) {
            return FromLoweredValue(
                node: DocumentLowering.LowerValue(
                    expression,
                    scope
                ),
                scope: scope,
                reason: out reason
            );
        }
        return FromText(
            text: Spell(node: expression),
            scope: scope,
            reason: out reason
        );

        bool Runtime(ExpressionNode node) => ReadsState(expression: node, scope: scope);
        string Spell(ExpressionNode node) {
            using var evaluation = scope.Budget.Enter(span: node.Span);

            if (!Runtime(node: node)) {
                var lowered = FromLoweredValue(
                    node: DocumentLowering.LowerValue(
                        node,
                        scope
                    ),
                    scope: scope,
                    reason: out var error
                );

                if (error is not null) {
                    throw new DocumentEvaluationException(
                    message: error,
                    span: node.Span,
                    code: Puck.Transpiler.Diagnostics.PuckDiagnosticCodes.InvalidValue
                );
                }
                return lowered!.GetValue<string>();
            }
            return node switch {
                IdentifierExpressionNode name => ExpressionSpelling.PrintName(
                    name: name.Name,
                    quoted: true
                ),
                BinaryExpressionNode binary => $"({Spell(node: binary.Left)} {binary.Operator} {Spell(node: binary.Right)})",
                ChainExpressionNode chain => Spell(node: chain.ToBinary()),
                PrefixChainExpressionNode prefixes => Spell(node: prefixes.ToUnary()),
                ConditionalExpressionNode conditional => $"({Spell(node: conditional.Condition)} ? {Spell(node: conditional.WhenTrue)} : {Spell(node: conditional.WhenFalse)})",
                UnaryExpressionNode unary => $"({unary.Operator}{Spell(node: unary.Operand)})",
                MemberAccessExpressionNode member => (DocumentLowering.TryComponentIndex(member: member.Member, index: out var component)
                    ? $"{Spell(node: member.Target)}[{component.ToString(provider: CultureInfo.InvariantCulture)}]"
                    : $"{Spell(node: member.Target)}.{member.Member}"),
                IndexExpressionNode index => $"{Spell(node: index.Target)}[{Spell(node: index.Index)}]",
                CallExpressionNode call => $"{call.Name}({string.Join(
                separator: ", ",
                values: call.Arguments.Select(selector: argument => Spell(node: argument.Value))
            )})",
                _ => throw new DocumentEvaluationException(
                "This value is not a cartridge expression.",
                node.Span
            ),
            };
        }
    }
    /// <summary>Converts an already-lowered JSON value into an expression node, for a call argument the generic value
    /// lowering has already turned into a number or a name.</summary>
    /// <param name="node">The lowered node.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="reason">Why the conversion failed, or <see langword="null"/>.</param>
    /// <returns>The operand, or <see langword="null"/> when <paramref name="reason"/> says why not.</returns>
    public static JsonNode? FromLoweredValue(JsonNode? node, DocumentScope scope, out string? reason) {
        ArgumentNullException.ThrowIfNull(scope);

        reason = null;

        if (node is not JsonValue value) {
            reason = "expected a number, a state name or an expression";

            return null;
        }

        if (value.TryGetValue<string>(value: out var name)) {
            return FromText(
                reason: out reason,
                scope: scope,
                text: name
            );
        }

        if (Number(value: value) is { } number) {
            if (
                (number != decimal.Truncate(d: number)) ||
                (number < 0) ||
                (number > CartridgeLimits.WideMaximum)
            ) {
                reason = $"{number.ToString(provider: CultureInfo.InvariantCulture)} is not a whole number in 0..{CartridgeLimits.WideMaximum}";

                return null;
            }

            return JsonValue.Create(value: number.ToString(provider: CultureInfo.InvariantCulture));
        }

        reason = "expected a number, a state name or an expression";

        return null;
    }
    /// <summary>Converts a parsed row reference into a write target.</summary>
    /// <param name="rowRef">The reference, whose key — when present — is the array index.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="reason">Why the conversion failed, or <see langword="null"/>.</param>
    /// <returns>The target, or <see langword="null"/> when <paramref name="reason"/> says why not.</returns>
    public static JsonObject? FromRowRef(RowRefNode rowRef, DocumentScope scope, out string? reason) {
        ArgumentNullException.ThrowIfNull(rowRef);

        reason = null;

        if (rowRef.Key is null) {
            return new JsonObject { ["state"] = rowRef.Name };
        }

        // The parser hands the key over in the expression language's key grammar: a bare number or cell, a computed
        // index behind the expression prefix, or an index read from another cell.
        ExpressionProgram written;

        try {
            written = CartridgeExpressions.Index(key: rowRef.Key)!;
        } catch (FormatException error) {
            reason = $"the index of '{rowRef.Name}' does not parse: {error.Message}";

            return null;
        }

        var resolved = Resolve(
            reason: out reason,
            scope: scope,
            tokens: written.Instructions
        );

        if (resolved is null) {
            return null;
        }

        return new JsonObject {
            ["state"] = rowRef.Name,
            ["key"] = CartridgeExpressions.Key(index: new ExpressionProgram(Instructions: resolved)),
        };
    }
    /// <summary>Converts a parsed operand into an expression node, its value function calls written out
    /// (<see cref="DocumentLowering.InlineFunctions"/>), so a function reads as the expression it stands for.</summary>
    /// <param name="operand">The operand as parsed.</param>
    /// <param name="scope">The lowering scope, whose functions inline and whose <c>let</c> and <c>for</c> bindings
    /// resolve.</param>
    /// <param name="reason">Why the conversion failed, or <see langword="null"/>.</param>
    /// <returns>The operand, or <see langword="null"/> when <paramref name="reason"/> says why not.</returns>
    public static JsonNode? FromOperand(OperandExpressionNode operand, DocumentScope scope, out string? reason) {
        ArgumentNullException.ThrowIfNull(operand);
        ArgumentNullException.ThrowIfNull(scope);

        // An operand that calls a value function or reads a compile-time record is read as the expression it spells, so
        // the call inlines and its compile-time parts evaluate (FromExpression); any other operand is the text as
        // written.
        return (((operand.Syntax is { } syntax) && CallsFunction(node: syntax))
            ? FromExpression(
                expression: PuckParser.OperandSource(node: syntax, operand: operand),
                reason: out reason,
                scope: scope
            )
            : FromText(
                reason: out reason,
                scope: scope,
                text: operand.Text
            )
        );

        // A call of a value function, or a member/index read from a compile-time record or list (`adaptation.gain`,
        // `v.x`, `v[0]`), needs the document's evaluation; a bare name the substitution in FromText resolves.
        bool CallsFunction(ExpressionSpelling.SyntaxNode node) => ExpressionSpelling.SourceAny(match: Calls, node: node);
        bool Calls(ExpressionSpelling.SyntaxNode node) => (node switch {
            ExpressionSpelling.SourceCall call when (scope.Constants.ContainsKey(key: call.Name) &&
                DocumentLowering.IsCallable(new IdentifierExpressionNode(call.Name), scope)) => true,
            ExpressionSpelling.SourceLet let when DocumentLowering.IsCallable(PuckParser.OperandSource(operand, let.Value), scope) => true,
            ExpressionSpelling.SourceName { Quoted: false } name when name.Name.Contains(value: '.') => Bound(name: QualifiedName.Parse(text: name.Name).Head),
            ExpressionSpelling.SourceAccess or ExpressionSpelling.SourceIndex when (PuckParser.OperandRoot(node: node) is ExpressionSpelling.SourceName { Quoted: false } root) => BoundContainer(name: root.Name),
            _ => false,
        });
        bool Bound(string name) => (scope.Constants.ContainsKey(key: name) || scope.Locals.ContainsKey(key: name));
        bool BoundContainer(string name) => (Bound(name: name) && scope.TryReadBinding(name: name, value: out var bound) && (bound is DocumentObject or DocumentArray));
    }
    /// <summary>Converts one operand's source text into an expression node.</summary>
    /// <param name="text">The text as written.</param>
    /// <param name="scope">The lowering scope, whose <c>let</c> and <c>for</c> bindings resolve first.</param>
    /// <param name="reason">Why the conversion failed, or <see langword="null"/>.</param>
    /// <returns>The operand, or <see langword="null"/> when <paramref name="reason"/> says why not.</returns>
    public static JsonNode? FromText(string text, DocumentScope scope, out string? reason) {
        var expression = Expression(
            reason: out reason,
            scope: scope,
            text: text
        );

        if (expression is null) {
            return null;
        }

        return JsonValue.Create(value: ExpressionSpelling.Print(instructions: expression.Instructions));
    }
    /// <summary>Writes a write target back as the source text that addresses it.</summary>
    /// <param name="node">The target node.</param>
    /// <returns>The source spelling.</returns>
    public static string TargetToSource(JsonNode? node) {
        if (node is not JsonObject target) {
            return "0";
        }

        var state = (target["state"]?.GetValue<string>() ?? "0");

        if (target["key"]?.GetValue<string>() is not { } key) {
            return state;
        }

        return $"{state}[{ExpressionSpelling.Print(instructions: (CartridgeExpressions.Index(key: key)?.Instructions ?? []))}]";
    }
    /// <summary>Writes an operand back as the source text that reads it.</summary>
    /// <param name="node">The operand node.</param>
    /// <returns>The source spelling.</returns>
    /// <exception cref="FormatException">The operand carries the postfix token spelling, which a cartridge document
    /// never writes: every expression a cartridge carries serializes as its infix spelling.</exception>
    public static string ToSource(JsonNode? node) => (node switch {
        JsonObject => throw new FormatException(message: "a cartridge operand is read from its infix spelling, not from a token list"),
        JsonValue value when value.TryGetValue<string>(value: out var text) => text,
        JsonValue value when value.TryGetValue<decimal>(value: out var number) => number.ToString(provider: CultureInfo.InvariantCulture),
        _ => "0",
    });
}
