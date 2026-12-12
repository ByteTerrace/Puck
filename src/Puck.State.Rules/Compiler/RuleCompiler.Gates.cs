using System.Globalization;

namespace Puck.State.Rules;

public static partial class RuleCompiler {
    /// <summary>Emits a bounded postfix Boolean program: leaf comparisons push, All/Any consume their child count,
    /// Not flips one result. A <see langword="null"/> predicate compiles to the empty program ("always").</summary>
    /// <param name="predicate">The authored gate.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled gate.</returns>
    public static CompiledGate CompileGate(ActionPredicate? predicate, string ruleName, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var gate = new List<GateToken>();

        FlattenPredicate(
            context: context,
            gate: gate,
            predicate: predicate,
            ruleName: ruleName
        );

        gate = ShortCircuitGate(tokens: gate);
        if (gate.Count > RuleCapacity.MaxPredicateTokens) {
            throw new RuleException(
                detail: $"gate compiles to {gate.Count} tokens, exceeding the {RuleCapacity.MaxPredicateTokens}-token ceiling",
                refusal: RuleRefusal.PredicateKindInadmissible,
                ruleName: ruleName
            );
        }

        return [.. gate];
    }

    private static List<GateToken> ShortCircuitGate(List<GateToken> tokens) {
        var stack = new Stack<List<GateToken>>();

        foreach (var token in tokens) {
            var arity = ((token.Op == GateOp.Compare) ? 0 : ((token.Op == GateOp.Not) ? 1 : token.Arity));
            var children = new List<GateToken>[arity];

            for (var index = (arity - 1); (index >= 0); index--) { children[index] = stack.Pop(); }
            var result = new List<GateToken>();
            var jumps = new List<int>();

            for (var index = 0; (index < arity); index++) {
                result.AddRange(collection: children[index]);
                if (((index + 1) < arity) && (token.Op is GateOp.All or GateOp.Any)) {
                    jumps.Add(item: result.Count);
                    result.Add(item: new GateToken(default, default, default, default, token.Describe,
                        Op: GateOp.ShortCircuit, Arity: index, SkipWhen: (token.Op == GateOp.Any)));
                }
            }
            result.Add(item: token);
            foreach (var jump in jumps) { result[jump] = result[jump] with { Skip = ((result.Count - jump) - 1) }; }
            stack.Push(item: result);
        }
        return ((stack.Count == 0) ? [] : stack.Pop());
    }

    /// <summary>Compiles an expression key evaluated where it is read or written. Identical programs
    /// in the same binding scope share compiled code, never a pre-gate value.</summary>
    /// <param name="expression">The bound key program.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="where">The field the key was spelled in, for refusal text.</param>
    /// <returns>The key that evaluates the expression.</returns>
    public static CompiledCellRef CompileKeyExpression(ExpressionProgram expression, string ruleName, RuleCompileContext context, string where) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var cacheKey = (expression, context.BindingScope);
        var cacheable = context.LexicalBinding is null;

        if (cacheable && context.KeyExpressions.TryGetValue(
            key: cacheKey,
            value: out var cached
        )) {
            context.LocalReads?.UnionWith(other: cached.Locals);
            return cached.Reference;
        }
        var outer = context.LocalReads;
        var reads = new HashSet<int>();
        CompiledProgram program;

        context.LocalReads = reads;
        try {
            program = CompileExpression(
                context: context,
                expression: expression,
                kind: CellKind.Int,
                ruleName: ruleName,
                verb: $"{where} key expression"
            );
        } finally {
            context.LocalReads = outer;
        }
        outer?.UnionWith(other: reads);

        // An expression key whose program is a single local read lowers to the same LocalKeyFact as `$local:<name>`
        // so naming a key expression in a rule `local` never prices above writing the expression inline.
        var reference = ((program is [{ Operation: ExpressionOp.Operand, Operand: LocalOperand local }])
            ? new CompiledCellRef(
                Custom: new LocalKeyFact(
                    ordinal: local.Ordinal,
                    source: local.Source?.Expression
                ),
                Key: default,
                RowOrdinal: -1
            )
            : new CompiledCellRef(
                Key: default,
                Program: program,
                RowOrdinal: -1
            )
        );

        if (cacheable) { context.KeyExpressions.Add(key: cacheKey, value: (reference, [.. reads])); }
        return reference;
    }

    // Both sides of a compareValue share one domain. A declared kind is that domain; an undeclared one is inferred
    // the way a local's carrier is: Int, unless both sides are constants alone and one holds a fraction, and the
    // other domain when the first reading refuses either side. A refusal under both readings reports the first.
    private static (CellKind Result, CellKind LeftCarrier, CellKind RightCarrier) CompileComparisonSides(ActionPredicate.CompareValue expression, string ruleName, RuleCompileContext context, out CompiledProgram left, out CompiledProgram right) {
        var kind = (expression.Kind ?? (((IsFixedConstantExpression(expression: expression.Left) || IsFixedConstantExpression(expression: expression.Right)) &&
            IsConstantExpression(expression: expression.Left) && IsConstantExpression(expression: expression.Right))
            ? CellKind.Fixed
            : CellKind.Int
        ));

        try {
            return CompileComparisonCarrier(carrier: kind, context: context, expression: expression, left: out left, right: out right, ruleName: ruleName);
        } catch (RuleException first) when ((expression.Kind is null)) {
            var other = ((kind == CellKind.Int) ? CellKind.Fixed : CellKind.Int);

            try {
                return CompileComparisonCarrier(carrier: other, context: context, expression: expression, left: out left, right: out right, ruleName: ruleName);
            } catch (RuleException) {
                throw first;
            }
        }
    }
    private static (CellKind Result, CellKind LeftCarrier, CellKind RightCarrier) CompileComparisonCarrier(
        ActionPredicate.CompareValue expression, CellKind carrier, string ruleName, RuleCompileContext context,
        out CompiledProgram left, out CompiledProgram right) {
        var required = expression.Kind ?? (IsConstantExpression(expression.Left) && IsConstantExpression(expression.Right)
            ? carrier : (CellKind?)null);
        // D6: a lone fractional literal facing any other side under an Int carrier is not a narrowing of the literal
        // but the exact integer comparison the gate lowers it to (LowerConstantComparison), so a declared Int keeps its
        // kind. The side stands as an Int placeholder that the gate's lowering replaces whenever the comparison stays
        // Int, and that the constant branch below recompiles when the other side is Fixed.
        var exactLeft = (carrier == CellKind.Int) && TryFractionalLiteral(program: expression.Left, literal: out _) &&
            !TryFractionalLiteral(program: expression.Right, literal: out _);
        var exactRight = (carrier == CellKind.Int) && TryFractionalLiteral(program: expression.Right, literal: out _) &&
            !TryFractionalLiteral(program: expression.Left, literal: out _);
        var leftKind = CellKind.Int;
        var rightKind = CellKind.Int;
        // The side being compiled, so a refusal names the member of the comparison it was drawn under.
        const string Left = "left";
        const string Right = "right";
        var side = Left;

        try {
            left = (exactLeft
                ? [Literal(raw: 0L)]
                : CompileExpression(expression.Left, carrier, ruleName, "compareValue left", context,
                    resultKind: required, result: out leftKind));
            side = Right;
            right = (exactRight
                ? [Literal(raw: 0L)]
                : CompileExpression(expression.Right, carrier, ruleName, "compareValue right", context,
                    resultKind: required, result: out rightKind));
            var leftCarrier = carrier;
            var rightCarrier = carrier;

            if ((leftKind != rightKind) && (expression.Kind is null)) {
                if (IsConstantExpression(expression: expression.Right)) {
                    rightCarrier = leftKind;
                    right = CompileExpression(expression.Right, leftKind, ruleName, "compareValue right", context);
                    rightKind = leftKind;
                } else if (IsConstantExpression(expression: expression.Left)) {
                    side = Left;
                    leftCarrier = rightKind;
                    left = CompileExpression(expression.Left, rightKind, ruleName, "compareValue left", context);
                    leftKind = rightKind;
                }
            }
            if (leftKind != rightKind) {
                var common = leftKind == CellKind.Fixed || rightKind == CellKind.Fixed ? CellKind.Fixed : leftKind;
                side = Left;
                left = CompileExpression(expression.Left, common, ruleName, "comparison left", context);
                side = Right;
                right = CompileExpression(expression.Right, common, ruleName, "comparison right", context);
                leftCarrier = rightCarrier = common;
                leftKind = common;
            }
            return (leftKind, leftCarrier, rightCarrier);
        } catch (RuleException refusal) {
            throw refusal.Within(segment: side);
        }
    }
    private static bool IsConstantExpression(ExpressionProgram expression) =>
        !expression.Instructions.Concat(second: expression.Subprograms.SelectMany(selector: static subprogram => subprogram.Instructions))
            .Any(predicate: static instruction => (instruction.Payload is InstructionPayload.State));

    /// <summary>Lowers a constant comparand against a cell exactly: an integral literal is the raw it names, and a
    /// fractional one against an Int or Bool cell becomes the equivalent integer comparison rather than a rounded
    /// literal that would move the gate. A Fixed cell keeps its exact fixed-point literal.</summary>
    /// <param name="kind">The cell kind the comparison reads in.</param>
    /// <param name="literal">The authored literal.</param>
    /// <param name="comparison">The authored comparison.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <returns>The raw comparand and the comparison it is applied with.</returns>
    /// <remarks>The conversion table, stated once for every spelling that compares a literal against a cell:
    /// <c>x &gt; 1.5</c> is <c>x &gt;= 2</c>, <c>x &gt;= 1.5</c> is <c>x &gt;= 2</c>, <c>x &lt; 1.5</c> is
    /// <c>x &lt;= 1</c>, <c>x &lt;= 1.5</c> is <c>x &lt;= 1</c>, <c>x == 1.5</c> never holds, and
    /// <c>x != 1.5</c> always holds.</remarks>
    public static (long Value, ExpressionOp Comparison) LowerConstantComparison(CellKind kind, decimal literal, ExpressionOp comparison, string ruleName) {
        if (
            (kind == CellKind.Fixed) ||
            (decimal.Truncate(d: literal) == literal)
        ) {
            return (LiteralToRaw(
                kind: kind,
                literal: literal,
                ruleName: ruleName,
                verb: "compareState"
            ), comparison);
        }

        var ceiling = LiteralToRaw(
            kind: kind,
            literal: decimal.Ceiling(d: literal),
            ruleName: ruleName,
            verb: "compareState"
        );
        var floor = LiteralToRaw(
            kind: kind,
            literal: decimal.Floor(d: literal),
            ruleName: ruleName,
            verb: "compareState"
        );

        return (comparison switch {
            ExpressionOp.Greater or ExpressionOp.GreaterOrEqual => (ceiling, ExpressionOp.GreaterOrEqual),
            ExpressionOp.Less or ExpressionOp.LessOrEqual => (floor, ExpressionOp.LessOrEqual),
            ExpressionOp.Equal => (long.MaxValue, ExpressionOp.Greater),
            _ => (long.MinValue, ExpressionOp.GreaterOrEqual),
        });
    }
    /// <summary>Resolves a <c>$cell:&lt;row&gt;:&lt;key&gt;</c> indirection: the named cell must exist on a declared
    /// int or text row, since its value is read as a key every evaluation.</summary>
    /// <param name="row">The row name.</param>
    /// <param name="key">The inner key.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="channel">The authored spelling, for refusal text.</param>
    /// <returns>The compiled indirection.</returns>
    public static CompiledCellRef ResolveCellRef(string row, string key, string ruleName, RuleCompileContext context, string channel) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var declared = ResolveRequiredRow(
            channel: channel,
            context: context,
            malformed: RuleRefusal.StateCellUnaddressable,
            name: row,
            requireKeyed: false,
            requireNumeric: false,
            ruleName: ruleName
        );

        if (declared.Kind is not (CellKind.Int or CellKind.Text)) {
            throw new RuleException(
                detail: $"'{channel}' reads row '{row}' as a key, but it is kind={StateSpelling.Kind(kind: declared.Kind)} — a key cell is kind=Int or Text",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        var rowOrdinal = ResolveRowOrdinal(
            context: context,
            name: row
        );

        if (
            (RuleBindingTokens.OfKeyToken(key: key) is var innerBinding) &&
            (innerBinding != BoundKey.None)
        ) {
            RequireBindingInScope(
                binding: innerBinding,
                context: context,
                ruleName: ruleName,
                spelled: key,
                where: $"'{channel}' inner key"
            );

            return new CompiledCellRef(
                InnerKeyBinding: innerBinding,
                Key: default,
                Kind: declared.Kind,
                RowOrdinal: rowOrdinal
            );
        }

        var resolvedKey = ResolveKey(
            key: key,
            keyFieldLabel: "key",
            row: declared,
            ruleName: ruleName,
            verb: channel
        );

        if (!DeclaresCell(context: context, key: resolvedKey, row: declared)) {
            throw new RuleException(
                detail: $"'{channel}' reads cell '{row}'.'{resolvedKey}' as a key, which the row does not declare",
                refusal: RuleRefusal.StateCellUndeclared,
                ruleName: ruleName
            );
        }

        return new CompiledCellRef(
            Key: InternKey(
                context: context,
                name: resolvedKey
            ),
            Kind: declared.Kind,
            RowOrdinal: rowOrdinal
        );
    }
    /// <summary>Resolves a dynamic key spelling — a binding token, a registered key family's spelling, a
    /// <c>$zone:</c> endpoint, an <c>$expr:</c> expression, a <c>$local:</c> binding, or a <c>$cell:</c> indirection.
    /// A literal key returns <see langword="false"/>.</summary>
    /// <param name="reference">The authored key: a literal key, or a reserved channel as a call.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="verb">The authored verb, for refusal text.</param>
    /// <param name="keyFieldLabel">The field the key was spelled in, for refusal text.</param>
    /// <param name="cell">The compiled indirection, when dynamic.</param>
    /// <returns><see langword="true"/> when the key is dynamic.</returns>
    public static bool TryResolveDynamicKey(StateChannelRef? reference, string ruleName, RuleCompileContext context, string verb, string keyFieldLabel, out CompiledCellRef cell) {
        ArgumentNullException.ThrowIfNull(argument: context);

        // The call is what the walk dispatches on; the spelling is what a binding token and a refusal read.
        var call = reference?.Call;
        var key = reference?.Spelling;

        if (
            (RuleBindingTokens.OfKeyToken(key: key) is var bound) &&
            (bound != BoundKey.None)
        ) {
            RequireBindingInScope(
                binding: bound,
                context: context,
                ruleName: ruleName,
                spelled: key!,
                where: $"'{verb}' {keyFieldLabel}"
            );
            cell = new CompiledCellRef(
                Binding: bound,
                // A pattern word's first token has no token before it, and the authored contract is that $previous
                // reads the cell no keyed row holds there, not that it names nothing.
                Key: ((bound == BoundKey.Previous)
                    ? InternKey(
                        context: context,
                        name: StateRow.SlotKey.Value
                    )
                    : default
                ),
                RowOrdinal: -1
            );

            return true;
        }
        // The member a fold visits, as a key: one token the body runs in front of the read, as a computed key's are.
        if (string.Equals(
            a: key,
            b: RuleFacts.FoldMemberKey,
            comparisonType: StringComparison.Ordinal
        )) {
            if (context.FoldMember is not CellKind.Int) {
                throw new RuleException(
                    detail: $"'{verb}' {keyFieldLabel} '{key}' keys by a fold's member, which needs the body of a fold over an Int row",
                    refusal: RuleRefusal.StateCellUnaddressable,
                    ruleName: ruleName
                );
            }

            cell = new CompiledCellRef(
                Key: default,
                Program: [new CompiledExpressionToken(Operation: ExpressionOp.Member)],
                RowOrdinal: -1
            );

            return true;
        }

        if (reference is not null) {
            foreach (var family in context.Vocabulary.Keys) {
                if (family.TryCompile(
                    cell: out cell,
                    context: context,
                    keyFieldLabel: keyFieldLabel,
                    reference: reference,
                    ruleName: ruleName,
                    verb: verb
                )) {
                    context.Needs.AddFact(fact: cell.Custom);

                    return true;
                }
            }
            if (call?.Channel == "zone") {
                var parts = call.Tokens();

                if (
                    (parts.Length != 3) ||
                    (parts[2] is not ("first" or "last"))
                ) {
                    throw new RuleException(
                        detail: $"'{verb}' {keyFieldLabel} '{key}' must spell '$zone:<ordered-zone>:<first|last>'",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                var last = (parts[2] == "last");

                if (TryResolveLiveRow(
                    argument: call.Arguments[0],
                    context: context,
                    name: parts[1],
                    ruleName: ruleName,
                    row: out var live,
                    where: $"'{verb}' {keyFieldLabel} '{key}' zone"
                )) {
                    cell = new CompiledCellRef(
                        Custom: new ZoneEndKey(
                            last: last,
                            rowFrom: live,
                            rowOrdinal: -1
                        ),
                        Key: default,
                        RowOrdinal: -1
                    );

                    return true;
                }
                if (context.FindRow(name: parts[1])?.EffectiveDomain is not StateDomain.KeysOf { Ordered: true }) {
                    throw new RuleException(
                        detail: $"'{verb}' {keyFieldLabel} '{key}' must spell '$zone:<ordered-zone>:<first|last>'",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                cell = new CompiledCellRef(
                    Custom: new ZoneEndKey(
                        last: last,
                        rowFrom: null,
                        rowOrdinal: ResolveRowOrdinal(
                            context: context,
                            name: parts[1]
                        )
                    ),
                    Key: default,
                    RowOrdinal: -1
                );

                return true;
            }
            // A rule's own binding as a key — the same implicit-binding carrier an expression key reads back through.
            if (call?.Channel == "local") {
                var binding = ResolveLocalOperand(
                    context: context,
                    key: null,
                    keyFieldLabel: keyFieldLabel,
                    name: key!,
                    ruleName: ruleName,
                    throughSlot: true
                );

                if (binding.ValueKind != CellKind.Int) {
                    throw new RuleException(
                        detail: $"'{verb}' {keyFieldLabel} '{key}' is a fixed binding — a key binding is int",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    );
                }

                cell = new CompiledCellRef(
                    Custom: new LocalKeyFact(
                        ordinal: ((LocalOperand)binding.Operand).Ordinal,
                        source: ((LocalOperand)binding.Operand).Source?.Expression
                    ),
                    Key: default,
                    RowOrdinal: -1
                );

                return true;
            }
            if (call is { Channel: "expr" }) {
                var expression = call.Arguments switch {
                    [ChannelArgument.Expression argument] => argument.Program,
                    [ChannelArgument.Number number] => new ExpressionProgram([Instruction.Constant(number.Value)]),
                    _ => throw new RuleException(
                        detail: $"'{verb}' {keyFieldLabel} '{key}' needs one expression argument",
                        refusal: RuleRefusal.StateCellUnaddressable,
                        ruleName: ruleName
                    ),
                };
                cell = CompileKeyExpression(
                    context: context,
                    expression: expression,
                    ruleName: ruleName,
                    where: $"'{verb}' {keyFieldLabel}"
                );

                return true;
            }
        }

        if (call?.Channel != "cell") {
            cell = default;

            return false;
        }

        var segments = call.Texts();

        if (segments.Length != 2) {
            throw new RuleException(
                detail: $"'{verb}' {keyFieldLabel} '{key}' does not spell '{RuleFacts.CellKeyPrefix}<row>:<key>'",
                refusal: RuleRefusal.StateCellUnaddressable,
                ruleName: ruleName
            );
        }

        cell = ResolveCellRef(
            channel: $"{verb} {keyFieldLabel} '{key}'",
            context: context,
            key: segments[1],
            row: segments[0],
            ruleName: ruleName
        );

        return true;
    }
    /// <summary>Resolves a live row spelling: <c>$zones[&lt;index&gt;]</c> against the enclosing rule's zone table,
    /// or <c>&lt;family&gt;[&lt;index&gt;]</c> against a declared family. A literal row name returns
    /// <see langword="false"/>.</summary>
    /// <param name="name">The authored row position.</param>
    /// <param name="ruleName">The rule being compiled.</param>
    /// <param name="context">The compile context.</param>
    /// <param name="where">Where the row is spelled, for refusal text.</param>
    /// <param name="row">The live row, when the spelling is one.</param>
    /// <returns><see langword="true"/> when the spelling selects a row live.</returns>
    /// <exception cref="RuleException">The spelling is malformed, the index is not live, or the rule declares no
    /// zone table.</exception>
    public static bool TryResolveLiveRow(string name, string ruleName, RuleCompileContext context, string where, out LiveRow? row) =>
        TryResolveLiveRow(name, ruleName, context, where, out row, zoneProgram: null);

    private static bool TryResolveLiveRow(StateChannelRef reference, string ruleName, RuleCompileContext context, string where, out LiveRow? row) =>
        TryResolveLiveRow(reference.Spelling, ruleName, context, where, out row,
            reference.Call is { Channel: "zones", Arguments: [ChannelArgument.Zone zone] } ? zone.Program : null);

    private static bool TryResolveLiveRow(ChannelArgument argument, string name, string ruleName, RuleCompileContext context, string where, out LiveRow? row) =>
        TryResolveLiveRow(name, ruleName, context, where, out row, (argument as ChannelArgument.Zone)?.Program);

    private static bool TryResolveLiveRow(string name, string ruleName, RuleCompileContext context, string where, out LiveRow? row, ExpressionProgram? zoneProgram) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: name);

        row = null;

        var bracket = name.IndexOf(value: '[');

        if (
            (bracket <= 0) ||
            (name[^1] != ']')
        ) {
            return false;
        }

        var head = name[..bracket];
        var overZones = string.Equals(
            a: $"{head}[",
            b: RuleFacts.LiveZonePrefix,
            comparisonType: StringComparison.Ordinal
        );
        var family = default(RowFamily);

        // A head that is not a well-formed cell name selects nothing live; the spelling falls through to the row
        // resolution that refuses it by name.
        if (
            !overZones &&
            (!CellName.TryParse(
            candidate: head,
            name: out var headName,
            reason: out _
        ) || !context.Catalog.TryGetFamily(
            family: out family,
            name: headName
        ))
        ) {
            return false;
        }

        RuleException Malformed(string detail) => new(
            detail: $"{where} '{name}' {detail}",
            refusal: RuleRefusal.StateCellUnaddressable,
            ruleName: ruleName
        );

        var inner = name[(bracket + 1)..^1];

        if (inner.Length == 0) {
            throw Malformed(detail: "carries an empty index");
        }
        if (inner.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: RuleFacts.ExpressionKeyPrefix
        )) {
            throw Malformed(detail: $"spells its index with '{RuleFacts.ExpressionKeyPrefix}' — the brackets already hold an expression, so write it bare");
        }
        var key = string.Empty;
        if (zoneProgram is null && !ExpressionSpelling.TryParseKey(
            error: out var error,
            key: out key,
            text: inner
        )) {
            throw Malformed(detail: $"index '{inner}' does not parse: {error}");
        }
        CompiledCellRef index;
        var outerReads = context.LocalReads;
        var indexReads = new HashSet<int>();

        // The locals the index reads are recorded apart, so a zone selection, which resolves before the gate, can
        // hand them to its table (ZoneTable.SelectionLocals); they still reach whatever recorded around this spelling.
        context.LocalReads = indexReads;
        try {
            // An entry of a family table is live at any index, a literal one included: `$zones[2]` is entry 2's member
            // at the binding's own key, which differs per binding, so a fixed index there still selects a row live; a
            // literal family index (`pile[2]`, read as `pile[2][card]`) selects its one member.
            if (overZones && (zoneProgram ?? ParseZoneIndex(inner)) is { } zoneIndex) {
                index = CompileZoneIndex(zoneIndex, context, ruleName, where);
            } else if ((!overZones || (context.Zones is { PerBinding: true })) && long.TryParse(s: inner, style: System.Globalization.NumberStyles.None, provider: System.Globalization.CultureInfo.InvariantCulture, result: out var literal)) {
                index = CompileKeyExpression(
                    context: context,
                    expression: new ExpressionProgram([Instruction.Constant(literal)]),
                    ruleName: ruleName,
                    where: where
                );
            } else if (!TryResolveDynamicKey(
                cell: out index,
                context: context,
                reference: StateChannelRef.OfNullable(spelling: key),
                keyFieldLabel: "index",
                ruleName: ruleName,
                verb: where
            )) {
                throw Malformed(detail: $"index '{inner}' is not live — a live row is chosen by a cell, a bound token, a binding, or an expression; a fixed row is named by its row");
            }
        } finally {
            context.LocalReads = outerReads;
        }
        outerReads?.UnionWith(other: indexReads);

        if (overZones) {
            var table = (context.Zones ?? throw Malformed(detail: "selects a zone live, but the rule declares no 'zones' table"));

            var selector = index.Program is { } program ? CloseZoneIndex(program, context) : null;
            if (index.Program is null || ReferenceEquals(index.Program, selector)) {
                row = table.Reference(index, indexReads, name);
            } else {
                if (selector is not null) {
                    _ = table.Reference(index with { Program = selector }, indexReads, name);
                }
                row = LiveRow.OverZones(table, index, name);
            }

            return true;
        }

        row = LiveRow.OverFamily(
            family: family,
            index: index,
            spelling: name,
            sweepsFamily: (context.ForEachFamily is not null)
        );

        return true;
    }

    private static ExpressionProgram? ParseZoneIndex(string text) =>
        ExpressionSpelling.TryParse(text: text, program: out var program, error: out _) ? program : null;

    private static CompiledCellRef CompileZoneIndex(ExpressionProgram program, RuleCompileContext context, string ruleName, string where) {
        if (program.Instructions is [{ Payload: InstructionPayload.State state }]) {
            if (state.Key is null && state.Name.Call is not null &&
                !state.Name.Spelling.StartsWith(RuleFacts.LocalPrefix, StringComparison.Ordinal) &&
                TryResolveDynamicKey(state.Name, ruleName, context, where, "index", out var binding)) {
                return binding;
            }
            if (state.Name.Name is { } row && state.Key is { } key &&
                context.FindRow(row) is { Kind: CellKind.Text } &&
                (key.Name is not null || RuleBindingTokens.OfKeyToken(key.Spelling) != BoundKey.None)) {
                return ResolveCellRef(row, key.Spelling, ruleName, context, where);
            }
        }
        return CompileKeyExpression(program, ruleName, context, where);
    }

    // The pre-gate copy has its own frame. Close over the typed initializers the in-expression
    // selector would find in its surrounding scopes. A selector that needs a fold member or a
    // function argument can only run at its occurrence, where that value is bound.
    private static CompiledProgram? CloseZoneIndex(CompiledProgram index, RuleCompileContext context) {
        LexicalBinding.Bodies? bodies = null;
        foreach (var binding in context.LexicalBinding?.Enclosing() ?? []) {
            bodies ??= new LexicalBinding.Bodies();
            var slots = bodies.UsedInitializers(index, binding);
            if (slots.Length == 0) { continue; }

            var work = RuleWorkBudget.Steps(index);
            foreach (var slot in slots) {
                if (NeedsInvocation(slot.Initializer)) { return null; }
                work = Puck.Maths.BinaryIntegerFunctions.AddSaturating(work, RuleWorkBudget.Steps(slot.Initializer));
            }
            index = context.Programs.Intern([new CompiledExpressionToken(ExpressionOp.Let, Constant: binding, CarrierKind: CellKind.Int,
                Call: new CompiledLet(index, work, slots)) { PreservesAbsence = true }], CellKind.Int, CellKind.Int);
        }
        return NeedsInvocation(index) ? null : index;

        // Whether the program reads a fold member or a function argument its own tokens do not bind. A body that runs in the
        // program's frame (a lexical scope, an inlined binding, a short-circuit arm, a call of a lexical function, which
        // ProgramClosures runs as a scope whatever parameters it takes, and a word's per-token program) and a slot's
        // initializer read the enclosing ones; a fold's body binds its own member, and a called subprogram binds its own
        // arguments and reads the member of the scope that declared it, never one a fold around the call binds.
        static bool NeedsInvocation(CompiledProgram program, bool ownMember = false, bool ownArguments = false) => program.Tokens.Any(token =>
            ((token.Operation is ExpressionOp.Member) && !ownMember) ||
            ((token.Operation is ExpressionOp.Argument) && !ownArguments) ||
            ((token.Fold is { } fold) && NeedsInvocation(fold.Body, ownMember: true, ownArguments: ownArguments)) ||
            ((token.Operand is IWordFoldOperand { WordProgram: { } word }) && NeedsInvocation(word, ownMember: ownMember, ownArguments: ownArguments)) ||
            ((token.Call is { } call) && Enters(token: token, call: call, ownMember: ownMember, ownArguments: ownArguments)));
        static bool Enters(in CompiledExpressionToken token, CompiledSubprogram call, bool ownMember, bool ownArguments) {
            var sameFrame = ((token.Operation is ExpressionOp.Let or ExpressionOp.LetRead) || Deferred(token.Operation) ||
                ((token.Operation is ExpressionOp.Call) && (call is CompiledLet { Parameters: not null })));
            var arguments = (ownArguments || !sameFrame);
            var member = (ownMember && sameFrame);

            if (!sameFrame && (token.Step != ExpressionStep.Call)) {
                return false;
            }
            return NeedsInvocation(call.Body, ownMember: member, ownArguments: arguments) ||
                ((call.Alternative is { } alternative) && NeedsInvocation(alternative, ownMember: member, ownArguments: arguments)) ||
                ((call is CompiledLet let) && let.Slots.Any(slot => NeedsInvocation(slot.Initializer, ownMember: ownMember, ownArguments: ownArguments)));
        }
    }

    private static CompiledExpressionToken Literal(long raw) => new(
        Constant: raw,
        Operation: ExpressionOp.Constant
    );
    private static bool TryFractionalLiteral(ExpressionProgram? program, out decimal literal) {
        if (
            (program is { Instructions: [{ Payload: InstructionPayload.Constant constant }] }) &&
            (decimal.Truncate(d: constant.Value) != constant.Value)
        ) {
            literal = constant.Value;

            return true;
        }

        literal = decimal.Zero;

        return false;
    }
    // A nested predicate flattened as any other, its refusal named under the member of its parent it stands in.
    private static void FlattenWithin(string segment, ActionPredicate predicate, List<GateToken> gate, string ruleName, RuleCompileContext context, int depth) {
        try {
            FlattenPredicate(context: context, depth: depth, gate: gate, predicate: predicate, ruleName: ruleName);
        } catch (RuleException refusal) {
            throw refusal.Within(segment: segment);
        }
    }
    private static string PredicateSegment(int index) => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"predicates[{index}]");
    private static void FlattenPredicate(ActionPredicate? predicate, List<GateToken> gate, string ruleName, RuleCompileContext context, int depth = 0) {
        if (depth >= RuleCapacity.MaxPredicateNesting) {
            throw new RuleException(
                detail: $"a gate nests more than {RuleCapacity.MaxPredicateNesting} predicates deep; name the inner condition as a local and test that",
                refusal: RuleRefusal.PredicateKindInadmissible,
                ruleName: ruleName
            );
        }

        // A host vocabulary owns its leaf meanings, including a core spelling used in another scope.
        // Boolean structure always belongs to this compiler.
        if ((predicate is not null and not (ActionPredicate.All or ActionPredicate.Any or ActionPredicate.Not)) &&
            (context.Vocabulary.PredicateOf(predicate: predicate) is { } family)) {
            gate.Add(item: family.Compile(context: context, predicate: predicate, ruleName: ruleName));
            return;
        }
        if ((predicate is not null and not (ActionPredicate.All or ActionPredicate.Any or ActionPredicate.Not)) &&
            !context.Vocabulary.CorePredicates) {
            throw new RuleException(RuleRefusal.PredicateKindInadmissible, ruleName,
                $"'{predicate.GetType().Name}' has no meaning in this gate's vocabulary");
        }

        switch (predicate) {
            case null:
                break;
            case ActionPredicate.All all:
                if (all.Predicates is null) {
                    throw new RuleException(
                        detail: "an 'all' gate must carry a non-null predicate list",
                        refusal: RuleRefusal.PredicateKindInadmissible,
                        ruleName: ruleName
                    );
                }

                for (var index = 0; (index < all.Predicates.Count); index++) {
                    if (all.Predicates[index] is not { } inner) {
                        throw new RuleException(
                            detail: "an 'all' gate contains a null predicate row",
                            refusal: RuleRefusal.PredicateKindInadmissible,
                            ruleName: ruleName
                        );
                    }

                    FlattenWithin(
                        context: context,
                        depth: (depth + 1),
                        gate: gate,
                        predicate: inner,
                        ruleName: ruleName,
                        segment: PredicateSegment(index: index)
                    );
                }

                gate.Add(item: Logical(
                    arity: all.Predicates.Count,
                    describe: "all",
                    op: GateOp.All
                ));

                break;
            case ActionPredicate.Any any:
                if (any.Predicates is not { Count: > 0 }) {
                    throw new RuleException(
                        detail: "an 'any' gate must carry at least one predicate",
                        refusal: RuleRefusal.PredicateKindInadmissible,
                        ruleName: ruleName
                    );
                }

                for (var index = 0; (index < any.Predicates.Count); index++) {
                    if (any.Predicates[index] is not { } inner) {
                        throw new RuleException(
                            detail: "an 'any' gate contains a null predicate row",
                            refusal: RuleRefusal.PredicateKindInadmissible,
                            ruleName: ruleName
                        );
                    }

                    FlattenWithin(
                        context: context,
                        depth: (depth + 1),
                        gate: gate,
                        predicate: inner,
                        ruleName: ruleName,
                        segment: PredicateSegment(index: index)
                    );
                }

                gate.Add(item: Logical(
                    arity: any.Predicates.Count,
                    describe: "any",
                    op: GateOp.Any
                ));

                break;
            case ActionPredicate.Not not:
                if (not.Predicate is null) {
                    throw new RuleException(
                        detail: "a 'not' gate must carry one non-null predicate",
                        refusal: RuleRefusal.PredicateKindInadmissible,
                        ruleName: ruleName
                    );
                }

                FlattenWithin(
                    context: context,
                    depth: (depth + 1),
                    gate: gate,
                    predicate: not.Predicate,
                    ruleName: ruleName,
                    segment: "predicate"
                );
                gate.Add(item: Logical(
                    arity: 1,
                    describe: "not",
                    op: GateOp.Not
                ));

                break;
            case ActionPredicate.CompareValue expression:
                if (
                    (expression.Kind is { } declaredKind and not (CellKind.Int or CellKind.Fixed)) ||
                    !expression.Comparison.IsComparison()
                ) {
                    throw new RuleException(
                        detail: "compareValue requires Int or Fixed and a defined comparison",
                        refusal: RuleRefusal.PredicateKindInadmissible,
                        ruleName: ruleName
                    );
                }

                var comparison = expression.Comparison;
                var (valueKind, leftCarrier, rightCarrier) = CompileComparisonSides(
                    context: context,
                    expression: expression,
                    left: out var left,
                    right: out var right,
                    ruleName: ruleName
                );

                // The one conversion table, reached from this spelling too: a fractional literal on either side of an
                // Int comparison lowers to the exact integer comparison rather than to a rounded literal.
                if (valueKind == CellKind.Int) {
                    if (TryFractionalLiteral(
                        literal: out var rightLiteral,
                        program: expression.Right
                    )) {
                        var (raw, lowered) = LowerConstantComparison(
                            comparison: comparison,
                            kind: CellKind.Int,
                            literal: rightLiteral,
                            ruleName: ruleName
                        );

                        comparison = lowered;
                        right = [Literal(raw: raw)];
                    } else if (TryFractionalLiteral(
                        literal: out var leftLiteral,
                        program: expression.Left
                    )) {
                        var (raw, lowered) = LowerConstantComparison(
                            comparison: comparison.Flip(),
                            kind: CellKind.Int,
                            literal: leftLiteral,
                            ruleName: ruleName
                        );

                        comparison = lowered.Flip();
                        left = [Literal(raw: raw)];
                    }
                }

                gate.Add(item: new GateToken(
                    Comparison: comparison,
                    Describe: $"compareValue {valueKind} {comparison.Symbol()}",
                    LeftSource: CompiledValueSource.FromExpression(carrierKind: leftCarrier, expression: left, kind: valueKind),
                    RightSource: CompiledValueSource.FromExpression(carrierKind: rightCarrier, expression: right, kind: valueKind),
                    ValueKind: valueKind
                ));

                break;
            case ActionPredicate.CompareState compare:
                gate.Add(item: ResolvePredicate(
                    compare: compare,
                    context: context,
                    ruleName: ruleName
                ));

                break;
            default:
                throw new RuleException(
                    detail: $"'{predicate.GetType().Name}' has no rule-scope meaning — a gate admits 'compareState', 'compareValue', 'all', 'any', and 'not'",
                    refusal: RuleRefusal.PredicateKindInadmissible,
                    ruleName: ruleName
                );
        }

        static GateToken Logical(GateOp op, int arity, string describe) => new(
            Arity: arity,
            Comparison: ExpressionOp.Equal,
            Describe: describe,
            LeftSource: default,
            Op: op,
            RightSource: default,
            ValueKind: CellKind.Bool
        );
    }
    private static GateToken ResolvePredicate(ActionPredicate.CompareState compare, string ruleName, RuleCompileContext context) {
        var comparison = compare.Comparison;
        var hasComparand = (compare.ComparandState is not null);
        var hasValue = ((compare.Value is not null) || (compare.Text is not null));
        var name = compare.State.Spelling;

        if (!comparison.IsComparison()) {
            throw new RuleException(
                detail: $"compareState names '{comparison}', which is not a comparison",
                refusal: RuleRefusal.PredicateKindInadmissible,
                ruleName: ruleName
            );
        }

        // 'comparandKey' is an appendage of 'comparandState'; on its own it is a parsed-and-discarded field, refused
        // by name rather than silently ignored under the constant spelling.
        if (
            (compare.ComparandKey is not null) &&
            (compare.ComparandState is null)
        ) {
            throw new RuleException(
                detail: "names 'comparandKey' without 'comparandState' — a comparand key addresses a cell inside a comparand row, which must be named",
                refusal: RuleRefusal.ComparandAmbiguous,
                ruleName: ruleName
            );
        }
        if (((compare.Value is not null) && (compare.Text is not null)) || (hasValue == hasComparand)) {
            throw new RuleException(
                detail: ((compare.Text is not null)
                ? "compareState requires exactly one of 'value', 'text' and 'comparandState'"
                : (hasValue
                ? "names both 'value' and 'comparandState' — a compareState spells exactly one comparand, never both"
                : "names neither 'value' nor 'comparandState' — a compareState must spell exactly one comparand")),
                refusal: RuleRefusal.ComparandAmbiguous,
                ruleName: ruleName
            );
        }

        var lhs = ResolveOperand(
            context: context,
            cell: compare.Key,
            operand: compare.State,
            site: new OperandSite(
                AllowText: true,
                FieldLabel: "state",
                KeyFieldLabel: "key",
                RuleName: ruleName,
                Verb: "compareState"
            )
        );

        if (hasValue) {
            if (compare.Text is { } text) {
                if (lhs.ValueKind != CellKind.Text) {
                    throw new RuleException(RuleRefusal.ComparandKindMismatch, ruleName,
                        $"'{name}' is kind={lhs.ValueKind} but its comparand is Text");
                }
                ValidateTextComparison(comparison: comparison, length: text.Length, ruleName: ruleName);
                return new GateToken(CompiledValueSource.FromOperand(operand: lhs.Operand), comparison,
                    new CompiledValueSource(Text: text), CellKind.Text, $"{lhs.Describe} {comparison.Symbol()} \"{text}\"");
            }
            if (lhs.ValueKind == CellKind.Text) {
                throw new RuleException(RuleRefusal.ComparandKindMismatch, ruleName,
                    $"'{name}' is kind=Text but its comparand is numeric");
            }
            var (value, lowered) = LowerConstantComparison(
                comparison: comparison,
                kind: lhs.ValueKind,
                literal: compare.Value!.Value,
                ruleName: ruleName
            );

            return new GateToken(
                Comparison: lowered,
                Describe: $"{lhs.Describe} {comparison.Symbol()} {compare.Value.Value.ToString(provider: CultureInfo.InvariantCulture)}",
                LeftSource: CompiledValueSource.FromOperand(operand: lhs.Operand),
                RightSource: CompiledValueSource.Constant(rawValue: value),
                ValueKind: lhs.ValueKind
            );
        }

        var rhs = ResolveOperand(
            context: context,
            cell: compare.ComparandKey,
            operand: compare.ComparandState!,
            site: new OperandSite(
                AllowText: true,
                FieldLabel: "comparandState",
                KeyFieldLabel: "comparandKey",
                RuleName: ruleName,
                Verb: "compareState"
            )
        );

        // Int and Fixed compare in Fixed, the Int side widened exactly; every other pair of kinds compares only with
        // its own kind.
        if ((lhs.ValueKind != rhs.ValueKind) &&
            ((lhs.ValueKind is not (CellKind.Int or CellKind.Fixed)) || (rhs.ValueKind is not (CellKind.Int or CellKind.Fixed)))) {
            throw new RuleException(
                detail: $"'{name}' is kind={StateSpelling.Kind(kind: lhs.ValueKind)} but comparand '{compare.ComparandState}' is kind={StateSpelling.Kind(kind: rhs.ValueKind)}; only Int and Fixed compare across kinds",
                refusal: RuleRefusal.ComparandKindMismatch,
                ruleName: ruleName
            );
        }

        var commonKind = lhs.ValueKind == CellKind.Fixed || rhs.ValueKind == CellKind.Fixed ? CellKind.Fixed : lhs.ValueKind;
        var leftSource = ConvertOperand(lhs.Operand, commonKind, ruleName, "comparison left", context);
        var rightSource = ConvertOperand(rhs.Operand, commonKind, ruleName, "comparison right", context);
        if (lhs.ValueKind == CellKind.Text) { ValidateTextComparison(comparison: comparison, length: 0, ruleName: ruleName); }

        return new GateToken(
            Comparison: comparison,
            Describe: $"{lhs.Describe} {comparison.Symbol()} {rhs.Describe}",
            LeftSource: leftSource,
            RightSource: rightSource,
            ValueKind: commonKind
        );
    }
    private static void ValidateTextComparison(ExpressionOp comparison, int length, string ruleName) {
        if ((comparison is not (ExpressionOp.Equal or ExpressionOp.NotEqual)) || (length > StateCapacity.MaxTextValueLength)) {
            throw new RuleException(RuleRefusal.PredicateKindInadmissible, ruleName,
                $"Text comparisons require == or != and at most {StateCapacity.MaxTextValueLength} characters");
        }
    }
}
