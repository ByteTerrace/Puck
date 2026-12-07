using Puck.Assets.Documents;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Parsing;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.World.Transpiler.Lowering;

// Rule sugar carries parsed operand trees. Binding resolves names by position before the resulting runtime
// instructions classify compareState/compareValue and value/fromState/expression document members.
public static partial class WorldDocumentEmitter {
    private static void LowerRuleBlock(RuleBlockNode rule, JsonObject parent, DocumentScope scope, RuleScopeContext? scopeContext = null) {
        if (parent["rules"] is not JsonArray rulesArr) {
            rulesArr = [];
            parent["rules"] = rulesArr;
        }

        var ruleIdx = rulesArr.Count;
        var rulePointer = DocumentJsonPointer.Child(index: ruleIdx, pointer: DocumentJsonPointer.Child(name: "rules", pointer: scope.CurrentPointer));

        scope.SourceMap?.Register(
            jsonPointer: rulePointer,
            span: rule.Span
        );
        var oldPointer = scope.CurrentPointer;

        scope.CurrentPointer = rulePointer;

        var written = (DocumentLowering.ResolveRuleName(
            rule: rule,
            scope: scope
        ) ?? string.Empty);

        // A bare identifier in the name position that is also an active template parameter never reached Rename, so
        // the rule would take the parameter's own spelling and every instantiation would mint the same name.
        if (
            !rule.NameQuoted &&
            (rule.NameExpression is null) &&
            scope.ActiveTemplateParameters.Contains(item: written)
        ) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.RuleNameNotLiteral,
                message: $"Rule name '{written}' is template parameter '{written}', so every instantiation would mint the same name — write an interpolated name such as rule $\"{written}-{{{written}}}\" {{ }}, or move the rule to the template's top level where the parameter substitutes.",
                span: rule.Span
            );
        }

        RefuseReservedScopedName(
            name: written,
            prefix: scopeContext?.Prefix,
            scope: scope,
            span: rule.Span
        );

        var ruleName = PrefixedName(
            name: written,
            prefix: scopeContext?.Prefix,
            scope: scope
        );

        // A local is read by its bare name wherever the rule spells an expression, whichever statement declares
        // it, so the names are gathered before any of the rule's text is parsed. Direct locals and the rule's own
        // pool binding are registered ahead of ExpandBody so a rule-body `if` never mistakes a local or pool binding
        // for a compile-time constant of the same name.
        var bindings = PoolBindings(scope: scope);
        var poolBindings = bindings.Names;
        var addedPoolBinding = ((rule.PoolBinding is { } binding) && poolBindings.Add(item: binding));
        var bindingPools = bindings.Pools;
        string? previousPool = null;
        var assignedPool = false;
        var inRule = default(DocumentAnnotation<bool?>.Holding);

        var obj = new JsonObject { ["name"] = ruleName };

        try {
            if ((rule.PoolForEach is { } pool) && (rule.PoolBinding is { } poolBinding)) {
                var resolvedPool = ResolvePoolName(name: pool, scope: scope, span: rule.Span);

                _ = bindingPools.TryGetValue(key: poolBinding, value: out previousPool);
                bindingPools[poolBinding] = resolvedPool;
                assignedPool = true;
                RefusePoolBindingRowCollision(alias: poolBinding, scope: scope, span: rule.Span);
                obj["poolForEach"] = new JsonObject { ["pool"] = resolvedPool, ["binding"] = poolBinding };
            }

            var localNames = new HashSet<string>(comparer: StringComparer.Ordinal);

            foreach (var inherited in (scopeContext?.Locals ?? [])) {
                if (inherited["name"]?.ToString() is { Length: > 0 } inheritedName) {
                    _ = localNames.Add(item: inheritedName);
                }
            }
            foreach (var direct in rule.Statements) {
                if ((direct is LocalStatementNode declared) && (declared.NameExpression is null)) {
                    _ = localNames.Add(item: declared.Name);
                }
            }

            using var ruleLocals = BindRuleLocals(scope, localNames);

            // A compile-time `for`, `if`, `let` or rule template in the body is unrolled first, so the locals it
            // declares are known by their resolved names before any later condition or expression that reads them.
            var body = new List<(StatementNode Statement, DocumentScope Scope)>();

            foreach (var item in DocumentLowering.ExpandBody(
                statements: rule.Statements,
                scope: scope,
                inRuleBody: true,
                foldIf: TryFoldCompileTimeIf
            )) {
                if (item.Statement is LocalStatementNode declared) {
                    _ = localNames.Add(item: DocumentLowering.ResolveLocalName(local: declared, scope: item.Scope));
                }
                body.Add(item: item);
            }

            // Pre-lower explicit `locals [...]` properties so their declared names are visible to gates, effects and
            // sibling locals regardless of where they appear, while preserving exact source order when building `locals`.
            Dictionary<PropertyNode, JsonNode?>? explicitLocalsByProp = null;

            foreach (var (statement, statementScope) in body) {
                if (statement is PropertyNode { Name: "locals" } property) {
                    explicitLocalsByProp ??= new Dictionary<PropertyNode, JsonNode?>(comparer: ReferenceEqualityComparer.Instance);
                    var loweredLocals = LowerModelMember(holder: typeof(WorldRule), property: property, scope: statementScope);

                    explicitLocalsByProp[property] = loweredLocals;
                    if (loweredLocals is JsonArray explicitLocals) {
                        foreach (var local in explicitLocals) {
                            if ((local is JsonObject declaration) && (declaration["name"]?.ToString() is { Length: > 0 } name)) {
                                _ = localNames.Add(item: name);
                            }
                        }
                    }
                }
            }

            // A rule is lowered once as written. When that finds locals the rule may write in place (InlinableLocals), it
            // is lowered again with each of their reads written as the read the local holds, quietly, since the first
            // lowering reported everything; the second replaces the first only when it refuses nothing and no read of
            // those locals is left, so a printed rule, which spells the reads in place, lowers to the same document.
            var errorsBefore = scope.Diagnostics.Count(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

            inRule = InRuleAnnotation.Hold(scope: scope, value: true);
            var (effects, locals) = LowerStatements(target: obj, inlined: null, quiet: null);

            if ((scope.Diagnostics.Count(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)) == errorsBefore) &&
                (InlinableLocals(rule: obj, effects: effects, locals: locals, localNames: localNames, scope: scope) is { Count: > 0 } inlined)) {
                var quiet = new DiagnosticBag();
                var retry = new JsonObject { ["name"] = ruleName };
                (JsonArray Effects, JsonArray? Locals) inPlace;

                if (obj["poolForEach"] is { } iteration) {
                    retry["poolForEach"] = iteration.DeepClone();
                }
                using (InlinedRuleLocalsAnnotation.Hold(scope: scope, value: inlined)) {
                    inPlace = LowerStatements(target: retry, inlined: inlined, quiet: quiet);
                }
                if (!quiet.HasErrors && !ReadsAnyLocal(names: inlined.Keys, nodes: [retry, inPlace.Effects, inPlace.Locals])) {
                    obj = retry;
                    (effects, locals) = inPlace;
                }
            }

            (JsonArray Effects, JsonArray? Locals) LowerStatements(JsonObject target, IReadOnlyDictionary<string, ExpressionSpelling.SyntaxNode>? inlined, DiagnosticBag? quiet) {
                var effects = new JsonArray();
                JsonArray? locals = null;

                if (scopeContext?.Locals is { Count: > 0 } parentLocals) {
                    locals = [];
                    foreach (var l in parentLocals) {
                        if (!Inlined(local: l)) {
                            locals.AppendNode(item: l.DeepClone());
                        }
                    }
                }

                foreach (var (stmt, writtenScope) in body) {
                    var stmtScope = ((quiet is null) ? writtenScope : writtenScope.WithDiagnostics(diagnostics: quiet));
                    using var origin = stmtScope.EnterOrigin();

                    switch (stmt) {
                        case WhenStatementNode when1:
                            var ruleGate = LowerPredicate(
                                node: when1.Predicate,
                                ruleObj: target,
                                scope: stmtScope
                            );

                            // A `when` constants decide true adds no conjunct, so a rule with no other gate has none.
                            if (IsAlways(gate: ruleGate)) {
                                break;
                            }
                            scope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: "gate", pointer: rulePointer),
                                span: when1.Span
                            );
                            target["gate"] = CombineGates(existing: (target["gate"] as JsonObject), newGate: ruleGate);
                            break;
                        case LocalStatementNode local when ((inlined is not null) && inlined.ContainsKey(key: DocumentLowering.ResolveLocalName(local: local, scope: stmtScope))):
                            break;
                        case LocalStatementNode local:
                            locals ??= [];
                            var loweredLocal = LowerLocal(local: local, scope: stmtScope);

                            scope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(index: locals.Count, pointer: DocumentJsonPointer.Child(name: "locals", pointer: rulePointer)),
                                span: local.Span
                            );
                            locals.AppendNode(item: loweredLocal);
                            break;
                        case DecisionBlockNode decision:
                            scope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: "decision", pointer: rulePointer),
                                span: decision.Span
                            );
                            target["decision"] = LowerDecisionBlock(
                                decision: decision,
                                scope: stmtScope
                            );
                            break;
                        case PropertyNode { Name: "forEach", Value: CallExpressionNode sweep }:
                            target["forEach"] = LowerSweepSource(scope: stmtScope, sweep: sweep);
                            break;
                        case PropertyNode { Name: "locals" } prop: {
                                var loweredLocals = ((explicitLocalsByProp is not null) && explicitLocalsByProp.TryGetValue(key: prop, value: out var cached)
                                    ? cached
                                    : LowerModelMember(holder: typeof(WorldRule), property: prop, scope: stmtScope));

                                if (loweredLocals is JsonArray arr) {
                                    locals ??= [];
                                    // The pre-lowered declarations stay whole for a second lowering of the rule; each lands as a copy.
                                    foreach (var item in arr) {
                                        if (Inlined(local: item)) {
                                            continue;
                                        }
                                        scope.SourceMap?.Register(
                                            jsonPointer: DocumentJsonPointer.Child(index: locals.Count, pointer: DocumentJsonPointer.Child(name: "locals", pointer: rulePointer)),
                                            span: prop.Span
                                        );
                                        locals.AppendNode(item: item?.DeepClone());
                                    }
                                } else {
                                    DocumentLowering.AssignMember(
                                        key: prop.Name,
                                        scope: stmtScope,
                                        span: prop.Span,
                                        target: target,
                                        value: loweredLocals
                                    );
                                }
                                break;
                            }
                        case PropertyNode { Name: "effects" } prop: {
                                var loweredEffects = LowerModelMember(holder: typeof(WorldRule), property: prop, scope: stmtScope);

                                if (loweredEffects is JsonArray arr) {
                                    var items = arr.ToList();

                                    arr.Clear();
                                    foreach (var item in items) {
                                        scope.SourceMap?.Register(
                                            jsonPointer: DocumentJsonPointer.Child(index: effects.Count, pointer: DocumentJsonPointer.Child(name: "effects", pointer: rulePointer)),
                                            span: prop.Span
                                        );
                                        effects.AppendNode(item: item);
                                    }
                                } else {
                                    DocumentLowering.AssignMember(
                                        key: prop.Name,
                                        scope: stmtScope,
                                        span: prop.Span,
                                        target: target,
                                        value: loweredEffects
                                    );
                                }
                                break;
                            }
                        case PropertyNode prop:
                            var loweredProp = LowerModelMember(holder: typeof(WorldRule), property: ZoneTableLiteral(property: prop, scope: stmtScope), scope: stmtScope);
                            scope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: prop.Name, pointer: rulePointer),
                                span: prop.Span
                            );
                            DocumentLowering.AssignMember(
                                key: prop.Name,
                                scope: stmtScope,
                                span: prop.Span,
                                target: target,
                                value: loweredProp
                            );
                            break;
                        case EffectStatementNode or ExpressionStatementNode:
                            AppendExpandedEffect(
                                effects: effects,
                                pointer: DocumentJsonPointer.Child(name: "effects", pointer: rulePointer),
                                ruleObj: target,
                                scope: stmtScope,
                                statement: stmt
                            );
                            break;
                        default:
                            ReportUnrecognizedSectionStatement(
                                admitted: "'local', 'when', 'decision', rule properties and effect statements",
                                scope: stmtScope,
                                section: "rule",
                                stmt: stmt
                            );
                            break;
                    }
                }

                return (effects, locals);

                bool Inlined(JsonNode? local) => ((inlined is not null) && (local is JsonObject declaration) &&
                    (declaration["name"]?.ToString() is { } name) && inlined.ContainsKey(key: name));
            }

            if (scopeContext?.Gate is not null) {
                obj["gate"] = CombineGates(existing: ((JsonObject)scopeContext.Gate.DeepClone()), newGate: (obj["gate"] as JsonObject));
            }

            if (scopeContext?.Properties is { Count: > 0 } parentProps) {
                foreach (var (k, v) in parentProps) {
                    if (!obj.ContainsKey(propertyName: k)) {
                        obj[k] = v?.DeepClone();
                    } else if ((k == "zones") && (v is JsonArray scopeZones) && (obj["zones"] is JsonArray ruleZones)) {
                        var existingSet = new HashSet<string>(comparer: StringComparer.Ordinal);

                        foreach (var item in ruleZones) {
                            if (item?.ToString() is { } s) {
                                existingSet.Add(item: s);
                            }
                        }
                        foreach (var item in scopeZones) {
                            if ((item?.ToString() is { } s) && existingSet.Add(item: s)) {
                                ruleZones.AppendNode(item: item.DeepClone());
                            }
                        }
                    }
                }
            }

            if ((effects.Count > 0) || !obj.ContainsKey(propertyName: "effects")) {
                obj["effects"] = effects;
            }
            if (locals is not null) {
                RefuseEarlyLocals(locals: [.. locals], scope: scope);
                obj["locals"] = locals;
            }

        } finally {
            inRule.Dispose();
            if (addedPoolBinding) { _ = poolBindings.Remove(item: rule.PoolBinding!); }
            if (assignedPool) { RestoreBoundPool(alias: rule.PoolBinding!, pools: bindingPools, previous: previousPool); }
            scope.CurrentPointer = oldPointer;
        }
        rulesArr.AppendNode(item: obj);
    }

    // The model types a rule's own property lines, its decision's and an option's fill, so each line is written in
    // the one spelling its member takes.
    private static readonly Type? DecisionModel = WorldCallArguments.MemberType(member: "decision", owner: typeof(WorldRule));
    private static readonly Type? OptionModel = ((DecisionModel is null) ? null : WorldCallArguments.MemberType(member: "options", owner: DecisionModel));

    // A sweep written as a call, `forEach: region(place)` or `forEach: inputEvents(seat)`, names a reserved channel
    // by its arguments as a gate's fact does. Each argument is a compile-time value.
    private static JsonNode LowerSweepSource(CallExpressionNode sweep, DocumentScope scope) {
        var arguments = new ChannelArgument[sweep.Arguments.Count];

        for (var index = 0; index < arguments.Length; index++) {
            var argument = sweep.Arguments[index];
            if (argument.Name is not null) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.InvalidValue,
                    message: $"'forEach: {sweep.Name}(...)' takes its arguments by position, and '{argument.Name}:' names one.",
                    span: argument.Span
                );
            }
            arguments[index] = ChannelSpelling.Argument(text: DocumentLowering.LowerValue(expr: argument.Value, fieldKey: "forEach", scope: scope)?.ToString() ?? "");
        }

        return StateChannelRefJsonConverter.ToNode(value: StateChannelRef.OfCall(call: new ChannelCall(Channel: sweep.Name, Arguments: arguments)));
    }
    // A rule's zone table written as a value known at compile time (a `let` bound to a list of names, or a function
    // that computes one) lowers as the literal list it evaluates to, each name bare and "" for a gap, so one table is
    // written once and shared by every rule that chooses among the same piles. Any other spelling lowers as written.
    private static PropertyNode ZoneTableLiteral(PropertyNode property, DocumentScope scope) {
        if ((property.Name != "zones") ||
            (property.Value is not (IdentifierExpressionNode or CallExpressionNode)) ||
            (DocumentLowering.EvaluateValue(expr: property.Value, scope: scope) is not JsonArray names)) {
            return property;
        }

        var elements = new ExpressionNode[names.Count];
        var value = property.Value;

        for (var index = 0; (index < elements.Length); index++) {
            if ((names[index] is not JsonValue element) || !element.TryGetValue<string>(value: out var name)) {
                return property;
            }

            elements[index] = ((name.Length == 0)
                ? new LiteralExpressionNode(Column: value.Column, Length: value.Length, Line: value.Line, Offset: value.Offset, Value: name)
                : new IdentifierExpressionNode(Column: value.Column, Length: value.Length, Line: value.Line, Name: name, Offset: value.Offset));
        }

        return property with { Value = new ArrayExpressionNode(Column: value.Column, Elements: elements, Length: value.Length, Line: value.Line, Offset: value.Offset) };
    }
    private static JsonNode? LowerModelMember(Type? holder, PropertyNode property, DocumentScope scope) => DocumentLowering.LowerMember(
        fieldKey: property.Name,
        holder: holder,
        holderName: null,
        memberName: property.Name,
        scope: scope,
        value: property.Value
    );
    // The locals a rule lowered as written may write in place, each with the syntax of the read it holds; null for none.
    // A local is taken once, before the gate, and the effects run in order with each seeing the writes before it, so its
    // read written in place answers what the local does only where no effect of the rule can write a row the read reads;
    // this is the one judge of that, over the lowered rule, which a printed rule lowers to the same way. A local
    // qualifies when it holds one read of a row's cell and nothing else, no effect writes that row or a row its key reads
    // (an effect that writes anything but a named row, or a decision, keeps every local), and the read costs no more
    // where it is read than the local would: a literal key of a fixed row is read through a planned slot, the price of a
    // read of the local, and any other read qualifies only when the rule reads the local once.
    private static Dictionary<string, ExpressionSpelling.SyntaxNode>? InlinableLocals(JsonObject rule, JsonArray effects, JsonArray? locals, IReadOnlySet<string> localNames, DocumentScope scope) {
        if ((locals is not { Count: > 0 }) || rule.ContainsKey(propertyName: "decision")) {
            return null;
        }
        Dictionary<string, string>? familyOf = null;
        var written = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (!CollectWrittenRows(effects: effects, into: written, root: Root)) {
            return null;
        }
        Dictionary<string, ExpressionSpelling.SyntaxNode>? inlined = null;
        Dictionary<string, List<string>>? readRows = null;

        foreach (var node in locals) {
            if ((node is not JsonObject local) || (local["name"]?.ToString() is not { Length: > 0 } name) ||
                (local["expression"] is not JsonObject expression) || (expression["subprograms"] is JsonArray { Count: > 0 }) ||
                (expression["instructions"] is not JsonArray { Count: 1 } instructions) || (instructions[0] is not JsonObject instruction) ||
                (instruction["op"]?.ToString() != "Operand") || (instruction["name"] is not JsonValue rowName) ||
                !rowName.TryGetValue<string>(value: out var row) || row.Contains(value: '.') ||
                instruction.Any(predicate: static pair => (pair.Key is not ("op" or "name" or "key")))) {
                continue;
            }
            var rows = new List<string> { Root(name: row) };
            var planned = !row.Contains(value: '[');

            switch (instruction["key"]) {
                case null:
                    break;
                case JsonValue literal when literal.TryGetValue<string>(value: out _):
                    break;
                case JsonObject { Count: 1 } bound when (bound["channel"]?.ToString() is "each" or "member"):
                    planned = false;
                    break;
                case JsonObject { Count: 2 } keyLocal when ((keyLocal["channel"]?.ToString() == "local") &&
                    (keyLocal["arguments"] is JsonArray { Count: 1 } arguments) && (arguments[0]?.ToString() is { } keyName)):
                    planned = false;
                    if (readRows?.TryGetValue(key: keyName, value: out var keyRows) == true) {
                        rows.AddRange(collection: keyRows);
                    }
                    break;
                default:
                    continue;
            }
            if (rows.Any(predicate: written.Contains) || (!planned && (LocalReads(name: name, nodes: [rule, effects, locals]) != 1))) {
                continue;
            }
            var operand = PuckParser.CreateOperand(form: DocumentValueForm.Expression, text: WorldExpressionJson.SourceText(locals: localNames, node: expression));

            if ((operand.Syntax is not { } syntax) || (operand.Atoms.Count != 0)) {
                continue;
            }
            (inlined ??= new Dictionary<string, ExpressionSpelling.SyntaxNode>(comparer: StringComparer.Ordinal))[name] = syntax;
            (readRows ??= new Dictionary<string, List<string>>(comparer: StringComparer.Ordinal))[name] = rows;
        }
        return inlined;

        // A row spelled by its family's member, by a selection of one (`fam[$member]`) or by the family's name is the family.
        string Root(string name) {
            var bracket = name.IndexOf(value: '[');
            var root = ((bracket < 0) ? name : name[..bracket]);

            if (familyOf is null) {
                familyOf = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
                foreach (var family in GetOrCreateStateFamilies(scope: scope).Values) {
                    foreach (var member in family.MemberNames) {
                        familyOf[member] = family.Name;
                    }
                }
            }
            return (familyOf.TryGetValue(key: root, value: out var owner) ? owner : root);
        }
    }
    // Adds the rows a list of effects can write; false when one can write something no row name says (a pool, a body,
    // a transform, a generator, a placement), so no row is known to be left alone.
    private static bool CollectWrittenRows(JsonArray? effects, HashSet<string> into, Func<string, string> root) {
        foreach (var node in (effects ?? [])) {
            if (node is not JsonObject effect) {
                return false;
            }
            switch (effect["$type"]?.ToString()) {
                case "setState" or "addState" or "scheduleState" or "removeStateCell" or "pushState":
                    if ((effect["state"] is not JsonValue state) || !state.TryGetValue<string>(value: out var row)) {
                        return false;
                    }
                    _ = into.Add(item: root(arg: row));
                    break;
                case "if":
                    if (!CollectWrittenRows(effects: (effect["then"] as JsonArray), into: into, root: root) ||
                        !CollectWrittenRows(effects: (effect["else"] as JsonArray), into: into, root: root)) {
                        return false;
                    }
                    break;
                case "transaction":
                    if (!CollectWrittenRows(effects: (effect["effects"] as JsonArray), into: into, root: root)) {
                        return false;
                    }
                    break;
                case "emitCue":
                    break;
                default:
                    return false;
            }
        }
        return true;
    }
    // How many times lowered rule JSON reads a local, by its `local` channel or its `$local:` spelling, whole or inside a
    // spelled name (a live row's selection, `Pile[$local:k]`).
    private static int LocalReads(string name, JsonNode?[] nodes) {
        var reads = 0;
        var spelling = $"{RuleFacts.LocalPrefix}{name}";

        foreach (var node in nodes) {
            Visit(node: node);
        }
        return reads;

        int Spellings(string text) {
            var found = 0;

            for (var at = text.IndexOf(value: spelling, comparisonType: StringComparison.Ordinal); (at >= 0); at = text.IndexOf(value: spelling, startIndex: (at + 1), comparisonType: StringComparison.Ordinal)) {
                var end = (at + spelling.Length);

                if ((end == text.Length) || !(char.IsAsciiLetterOrDigit(c: text[end]) || (text[end] == '_'))) {
                    found++;
                }
            }
            return found;
        }

        void Visit(JsonNode? node) {
            switch (node) {
                case JsonObject channel when ((channel["channel"]?.ToString() == "local") && (channel["arguments"] is JsonArray { Count: 1 } arguments) && (arguments[0]?.ToString() == name)):
                    reads++;
                    break;
                case JsonObject container:
                    foreach (var (_, child) in container) {
                        Visit(node: child);
                    }
                    break;
                case JsonArray list:
                    foreach (var child in list) {
                        Visit(node: child);
                    }
                    break;
                case JsonValue text when text.TryGetValue<string>(value: out var spelled):
                    reads += Spellings(text: spelled);
                    break;
            }
        }
    }
    private static bool ReadsAnyLocal(IEnumerable<string> names, JsonNode?[] nodes) =>
        names.Any(predicate: name => (LocalReads(name: name, nodes: nodes) > 0));
    private static JsonObject LowerLocal(LocalStatementNode local, DocumentScope scope) {
        var program = BindOperand(operand: local.Expression, scope: scope);
        var lowered = new JsonObject {
            ["name"] = DocumentLowering.ResolveLocalName(local: local, scope: scope),
            ["expression"] = ExpressionProgramJsonConverter.ToNode(program),
        };

        WrittenLocals.AddOrUpdate(key: lowered, value: new WrittenLocal(Local: local, SourcePath: scope.SourcePath));
        return lowered;
    }
    // `cell = cell + n` with a whole number `n` is `cell += n`: the same read, kind and checked addition, so the two
    // spellings lower to one write. Only an unkeyed cell whose name the operand reads as that cell (no local, binding or
    // loop variable of the name) qualifies; the right side is `n` alone.
    private static RhsOperandNode? SelfAdd(SetCellStatementNode statement, DocumentScope scope) {
        if ((statement.Target.Key is not null) || (statement.Rhs is not RhsOperandNode { Expression: { Syntax: { } syntax } operand } rhs) ||
            (ExpressionSpelling.Ungrouped(node: syntax) is not ExpressionSpelling.Binary { Operator: "+", Left: ExpressionSpelling.SourceName { Quoted: false } read, Right: ExpressionSpelling.Literal { Value: { Scale: 0 } } step }) ||
            (read.Name != statement.Target.Name) || (RuleLocalsOf(scope)?.Contains(item: read.Name) == true) ||
            scope.RuleBinders.Contains(item: read.Name) || scope.Locals.ContainsKey(key: read.Name) || scope.Constants.ContainsKey(key: read.Name)) {
            return null;
        }
        return rhs with { Expression = operand with { Syntax = step } };
    }
    // The statement each lowered local was written as, for a refusal that names it (RefuseEarlyLocals).
    [SideTable(reason: "attaches the authored statement to each lowered local, which no code derives from the lowered node")]
    private static readonly ConditionalWeakTable<JsonObject, WrittenLocal> WrittenLocals = [];
    private sealed record WrittenLocal(LocalStatementNode Local, string? SourcePath);
    // A rule's locals are evaluated in declared order, all of them before its gate and effects, so only a local can
    // read one declared after it, which has nothing to read yet; that read is refused at the local that makes it, naming
    // both locals as the author wrote them. Which names a local reads is what its lowered program reads as a local.
    private static void RefuseEarlyLocals(IReadOnlyList<JsonNode?> locals, DocumentScope scope) {
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);
        var declared = new Dictionary<string, JsonObject>(comparer: StringComparer.Ordinal);

        foreach (var node in locals) {
            if ((node is JsonObject local) && (local["name"]?.GetValue<string>() is { } name)) { names.Add(item: name); declared.TryAdd(key: name, value: local); }
        }
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var node in locals) {
            if ((node is not JsonObject local) || (local["name"]?.GetValue<string>() is not { } name)) { continue; }
            if (WrittenLocals.TryGetValue(key: local, value: out var written) && local["expression"] is { } expression) {
                var program = ExpressionProgramJsonConverter.FromNode(expression);
                foreach (var read in LocalNames(program: program).Distinct(comparer: StringComparer.Ordinal)) {
                    if (!names.Contains(item: read) || seen.Contains(item: read)) { continue; }
                    var problem = ((read == name)
                        ? $"'local {name}' reads '{name}', itself, which has no value until it is declared"
                        : $"'local {name}' reads '{read}' before 'local {read}' declares it, so there is nothing to read yet");

                    scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                        code: PuckDiagnosticCodes.LocalReadEarly,
                        message: DiagnosticText.Compose(fix: $"Declare 'local {read}' above 'local {name}'", problem: problem),
                        span: written.Local.Expression.Span
                    ) with {
                        Related = ((read != name) && declared.TryGetValue(key: read, value: out var later) && WrittenLocals.TryGetValue(key: later, value: out var laterWritten))
                            ? new DiagnosticRelated(Message: $"'local {read}' is declared here.", SourcePath: laterWritten.SourcePath, Span: laterWritten.Local.Span)
                            : null,
                    });
                }
            }
            seen.Add(item: name);
        }

        static IEnumerable<string> LocalNames(ExpressionProgram program) => program.Instructions.Concat(second: program.Subprograms.SelectMany(selector: static subprogram => subprogram.Instructions))
            .SelectMany(selector: static instruction => (instruction.Payload is InstructionPayload.State state) ? (IEnumerable<StateChannelRef?>)[state.Name, state.Key] : [])
            .Select(selector: static channel => channel?.Spelling)
            .Where(predicate: static spelled => (spelled?.StartsWith(value: RuleFacts.LocalPrefix, comparisonType: StringComparison.Ordinal) == true))
            .Select(selector: static spelled => spelled![RuleFacts.LocalPrefix.Length..]);
    }

    private static JsonObject LowerDecisionBlock(DecisionBlockNode decision, DocumentScope scope) {
        var decisionPointer = DocumentJsonPointer.Child(name: "decision", pointer: scope.CurrentPointer);
        var obj = new JsonObject();
        var options = new JsonArray();

        foreach (var (stmt, stmtScope) in DocumentLowering.ExpandBody(
            statements: decision.Statements,
            scope: scope,
            inRuleBody: false
        )) {
            switch (stmt) {
                case InterruptStatementNode interrupt: {
                        var interruptGate = LowerPredicate(
                            node: interrupt.Predicate,
                            scope: stmtScope
                        );

                        if (!IsAlways(gate: interruptGate)) {
                            stmtScope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: "interrupt", pointer: decisionPointer),
                                span: interrupt.Span
                            );
                            obj["interrupt"] = CombineGates(existing: (obj["interrupt"] as JsonObject), newGate: interruptGate);
                        }
                        break;
                    }
                case OnNoChoiceBlockNode onNoChoice: {
                        var onNoChoicePointer = DocumentJsonPointer.Child(name: "onNoChoice", pointer: decisionPointer);

                        stmtScope.SourceMap?.Register(
                            jsonPointer: onNoChoicePointer,
                            span: onNoChoice.Span
                        );
                        DocumentLowering.AssignMember(
                            key: "onNoChoice",
                            scope: stmtScope,
                            span: onNoChoice.Span,
                            target: obj,
                            value: LowerEffectList(
                                pointer: onNoChoicePointer,
                                ruleObj: null,
                                scope: stmtScope,
                                statements: onNoChoice.Effects
                            )
                        );
                        break;
                    }
                case OptionBlockNode option: {
                        var optionPointer = DocumentJsonPointer.Child(index: options.Count, pointer: DocumentJsonPointer.Child(name: "options", pointer: decisionPointer));

                        stmtScope.SourceMap?.Register(
                            jsonPointer: optionPointer,
                            span: option.Span
                        );
                        options.AppendNode(item: LowerOptionBlock(
                            option: option,
                            pointer: optionPointer,
                            scope: stmtScope
                        ));
                        break;
                    }
                case PropertyNode { Name: "options" } p: {
                        var loweredOptions = LowerModelMember(holder: DecisionModel, property: p, scope: stmtScope);

                        if (loweredOptions is JsonArray arr) {
                            var items = arr.ToList();

                            arr.Clear();
                            foreach (var item in items) {
                                stmtScope.SourceMap?.Register(
                                    jsonPointer: DocumentJsonPointer.Child(index: options.Count, pointer: DocumentJsonPointer.Child(name: "options", pointer: decisionPointer)),
                                    span: p.Span
                                );
                                options.AppendNode(item: item);
                            }
                        } else {
                            stmtScope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: p.Name, pointer: decisionPointer),
                                span: p.Span
                            );
                            DocumentLowering.AssignMember(key: p.Name, scope: stmtScope, span: p.Span, target: obj, value: loweredOptions);
                        }
                        break;
                    }
                case PropertyNode p: {
                        stmtScope.SourceMap?.Register(
                            jsonPointer: DocumentJsonPointer.Child(name: p.Name, pointer: decisionPointer),
                            span: p.Span
                        );
                        DocumentLowering.AssignMember(
                            key: p.Name,
                            scope: stmtScope,
                            span: p.Span,
                            target: obj,
                            value: LowerModelMember(holder: DecisionModel, property: p, scope: stmtScope)
                        );
                        break;
                    }
                default:
                    ReportUnrecognizedSectionStatement(
                        admitted: "'option', 'interrupt', 'onNoChoice' and decision properties",
                        scope: stmtScope,
                        section: "decision",
                        stmt: stmt
                    );
                    break;
            }
        }

        if ((options.Count > 0) || !obj.ContainsKey(propertyName: "options")) {
            obj["options"] = options;
        }
        return obj;
    }
    private static JsonObject LowerOptionBlock(OptionBlockNode option, DocumentScope scope, string pointer) {
        var optionName = DocumentLowering.ResolveName(nameExpression: option.NameExpression, scope: scope, written: option.Name);
        var obj = new JsonObject { ["name"] = optionName };
        var effects = new JsonArray();

        foreach (var (stmt, stmtScope) in DocumentLowering.ExpandBody(
            statements: option.Statements,
            scope: scope,
            inRuleBody: true,
            foldIf: TryFoldCompileTimeIf
        )) {
            switch (stmt) {
                case WhenStatementNode when1: {
                        var optionGate = LowerPredicate(
                            node: when1.Predicate,
                            scope: stmtScope
                        );

                        if (!IsAlways(gate: optionGate)) {
                            stmtScope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: "gate", pointer: pointer),
                                span: when1.Span
                            );
                            obj["gate"] = CombineGates(existing: (obj["gate"] as JsonObject), newGate: optionGate);
                        }
                        break;
                    }
                case ScoreStatementNode score:
                    stmtScope.SourceMap?.Register(
                        jsonPointer: DocumentJsonPointer.Child(name: "score", pointer: pointer),
                        span: score.Span
                    );
                    DocumentLowering.AssignMember(
                        key: "score",
                        scope: stmtScope,
                        span: score.Span,
                        target: obj,
                        value: ExpressionProgramJsonConverter.ToNode(BindOperand(operand: score.Expression, scope: stmtScope))
                    );
                    break;
                case PropertyNode { Name: "effects" } p: {
                        var loweredEffects = LowerModelMember(holder: OptionModel, property: p, scope: stmtScope);

                        if (loweredEffects is JsonArray arr) {
                            var items = arr.ToList();

                            arr.Clear();
                            foreach (var item in items) {
                                stmtScope.SourceMap?.Register(
                                    jsonPointer: DocumentJsonPointer.Child(index: effects.Count, pointer: DocumentJsonPointer.Child(name: "effects", pointer: pointer)),
                                    span: p.Span
                                );
                                effects.AppendNode(item: item);
                            }
                        } else {
                            stmtScope.SourceMap?.Register(
                                jsonPointer: DocumentJsonPointer.Child(name: p.Name, pointer: pointer),
                                span: p.Span
                            );
                            DocumentLowering.AssignMember(key: p.Name, scope: stmtScope, span: p.Span, target: obj, value: loweredEffects);
                        }
                        break;
                    }
                case PropertyNode p:
                    stmtScope.SourceMap?.Register(
                        jsonPointer: DocumentJsonPointer.Child(name: p.Name, pointer: pointer),
                        span: p.Span
                    );
                    DocumentLowering.AssignMember(
                        key: p.Name,
                        scope: stmtScope,
                        span: p.Span,
                        target: obj,
                        value: LowerModelMember(holder: OptionModel, property: p, scope: stmtScope)
                    );
                    break;
                case EffectStatementNode or ExpressionStatementNode:
                    AppendExpandedEffect(
                        effects: effects,
                        pointer: DocumentJsonPointer.Child(name: "effects", pointer: pointer),
                        ruleObj: null,
                        scope: stmtScope,
                        statement: stmt
                    );
                    break;
                default:
                    ReportUnrecognizedSectionStatement(
                        admitted: "'when', 'score', option properties and effect statements",
                        scope: stmtScope,
                        section: "option",
                        stmt: stmt
                    );
                    break;
            }
        }

        if ((effects.Count > 0) || !obj.ContainsKey(propertyName: "effects")) {
            obj["effects"] = effects;
        }
        return obj;
    }
    // ---- Gate lowering (§1) --------------------------------------------------------------------------------

    // A gate lowers after its compile-time constants fold, so a gate a constant decides is the gate it chooses: a
    // constant comparison is `all []` (true) or `not all []` (false), and an `and` or `or` keeps only what it
    // still reads.
    private static JsonObject LowerPredicate(PredicateNode node, DocumentScope scope, JsonObject? ruleObj = null) => (FoldGate(node: node, scope: scope) switch {
        (null, true) => new JsonObject { ["$type"] = "all", ["predicates"] = new JsonArray() },
        (null, false) => new JsonObject { ["$type"] = "not", ["predicate"] = new JsonObject { ["$type"] = "all", ["predicates"] = new JsonArray() } },
        ( { } gate, _) => LowerGate(node: gate, ruleObj: ruleObj, scope: scope),
    });
    // Whether a lowered gate is the one a constant decides true, which reads nothing and holds always.
    private static bool IsAlways(JsonObject gate) => ((gate["$type"]?.ToString() == "all") && (gate["predicates"] is JsonArray { Count: 0 }));
    // Folds a rule-body `if`'s condition once: a constant chooses the branch that splices in place, and anything else is
    // the residual the runtime `if` lowers from (AppendExpandedEffect reads it as it stands). Folding writes nothing
    // but its diagnostics, which it reports here once: a value the condition reads more than once is a lexical `let`,
    // evaluated once a kind at run time, so the fold declares no rule local.
    private static (bool? Chosen, PredicateNode? Residual) TryFoldCompileTimeIf(PredicateNode condition, DocumentScope scope) {
        var (residual, chosen) = FoldGate(node: condition, scope: scope);

        return ((residual is null) ? (chosen, null) : (null, residual));
    }
    // The gate with its constants folded, or null and the constant truth it folds to.
    private static (PredicateNode? Gate, bool Constant) FoldGate(PredicateNode node, DocumentScope scope) {
        switch (node) {
            case ComparisonPredicateNode cmp: {
                    var left = FoldOperand(operand: cmp.Left, scope: scope);
                    var right = FoldOperand(operand: cmp.Right, scope: scope);

                    if ((Unwrap(node: left.Syntax) is { } x) && (Unwrap(node: right.Syntax) is { } y) && (ResidualFold.FoldBinary(left: x, operation: cmp.Comparator, right: y) is ExpressionSpelling.Literal decided)) {
                        return (null, (decided.Value != 0m));
                    }
                    // A comparison over compile-time non-row values (`null`, records, arrays, or two string literals)
                    // folds by document equality. A binding holding a string compared against a number or string
                    // literal is not folded here because in a rule operand a string binding names a state row
                    // (`site == 1` reads the row named by `site`, and `moodRow == "calm"` reads a Text row).
                    if ((cmp.Comparator == "!=") && (cmp.Right.Offset == 0) && (cmp.Right.Length == 0) &&
                        (Unwrap(node: right.Syntax) is ExpressionSpelling.Literal { Value: 0m }) &&
                        TryCompileTimeGateValue(operand: left, scope: scope, value: out var truthValue) &&
                        (truthValue is null or JsonObject or JsonArray)) {
                        return (null, DocumentLowering.IsTruthy(node: truthValue));
                    }
                    if ((cmp.Comparator is "==" or "!=") &&
                        TryCompileTimeGateValue(operand: left, scope: scope, value: out var leftValue) &&
                        TryCompileTimeGateValue(operand: right, scope: scope, value: out var rightValue) &&
                        ((leftValue is null or JsonObject or JsonArray) ||
                         (rightValue is null or JsonObject or JsonArray) ||
                         ((Unwrap(node: left.Syntax) is ExpressionSpelling.SourceString) && (Unwrap(node: right.Syntax) is ExpressionSpelling.SourceString)))) {
                        var equal = DocumentValueEqualityComparer.Values.Equals(x: leftValue, y: rightValue);

                        return (null, ((cmp.Comparator == "==") ? equal : !equal));
                    }
                    // A truth test of a gate is the gate: comparisons, and, or and not already yield 0 or 1.
                    if ((cmp.Comparator is "!=" or "==") && (Unwrap(node: right.Syntax) is ExpressionSpelling.Literal { Value: 0m }) && IsGateSyntax(node: Unwrap(node: left.Syntax))) {
                        var gate = PuckParser.CreateGate(operand: left);

                        return FoldGate(node: ((cmp.Comparator == "!=") ? gate : new NotPredicateNode(Operand: gate, Offset: cmp.Offset, Length: cmp.Length, Line: cmp.Line, Column: cmp.Column)), scope: scope);
                    }
                    return ((ReferenceEquals(objA: left, objB: cmp.Left) && ReferenceEquals(objA: right, objB: cmp.Right)) ? (cmp, false) : (cmp with { Left = left, Right = right }, false));
                }
            case AndPredicateNode and: {
                    return Junction(operands: and.Operands, decides: false, rebuild: kept => and with { Operands = kept });
                }
            case OrPredicateNode or: {
                    return Junction(operands: or.Operands, decides: true, rebuild: kept => or with { Operands = kept });
                }
            case NotPredicateNode not: {
                    var (gate, constant) = FoldGate(node: not.Operand, scope: scope);

                    // A gate is two-valued (GateOp.Not), so `not not p` is `p`: a chain of negations nests one level
                    // at most, however long it is written.
                    return gate switch {
                        null => (null, !constant),
                        NotPredicateNode inner => (inner.Operand, false),
                        _ => (not with { Operand = gate }, false),
                    };
                }
            default:
                return (node, false);
        }

        // An `and` (decided by false) or `or` (decided by true) keeps the operands it still reads, in order. A constant
        // that does not decide it drops out. One that decides it decides the whole gate when nothing before it is read;
        // after a read it stays as written and ends the list, because the junction short-circuits left to right and a
        // read before it that faults still closes the gate.
        (PredicateNode? Gate, bool Constant) Junction(IReadOnlyList<PredicateNode> operands, bool decides, Func<IReadOnlyList<PredicateNode>, PredicateNode> rebuild) {
            var kept = new List<PredicateNode>();

            foreach (var operand in operands) {
                var (gate, constant) = FoldGate(node: operand, scope: scope);

                // A junction of the same kind inside this one is its operands in place: `all [all [a, b], c]` is
                // `all [a, b, c]`, in the same order, so an inlined guard reads as the guard written out.
                if ((gate is AndPredicateNode { } innerAnd) && !decides) {
                    kept.AddRange(collection: innerAnd.Operands);
                } else if ((gate is OrPredicateNode { } innerOr) && decides) {
                    kept.AddRange(collection: innerOr.Operands);
                } else if (gate is not null) {
                    kept.Add(item: gate);
                } else if (constant == decides) {
                    if (kept.Count == 0) { return (null, decides); }
                    kept.Add(item: operand);
                    break;
                }
            }
            return kept switch { [] => (null, !decides), [var only] => (only, false), _ => (rebuild(kept), false) };
        }
        static ExpressionSpelling.SyntaxNode? Unwrap(ExpressionSpelling.SyntaxNode? node) => ((node is null) ? null : ExpressionSpelling.Ungrouped(node: node));
        static bool IsGateSyntax(ExpressionSpelling.SyntaxNode? node) => node switch {
            ExpressionSpelling.Binary { Operator: "==" or "!=" or "<" or "<=" or ">" or ">=" or "and" or "or" } => true,
            ExpressionSpelling.Unary { Operator: "not" } => true,
            _ => false,
        };
    }
    // The compile-time value a gate operand stands for when it holds a literal, `null`, a string, a record, an array
    // or a read through one, so compile-time `if` conditions such as `liveScale == null` or `cue != null` fold.
    private static bool TryCompileTimeGateValue(OperandExpressionNode operand, DocumentScope scope, out JsonNode? value) {
        value = null;
        if (operand.Syntax is not { } written) {
            return false;
        }
        var syntax = ExpressionSpelling.Ungrouped(node: written);

        switch (syntax) {
            case ExpressionSpelling.Literal literal:
                value = JsonValue.Create(value: literal.Value);
                return true;
            case ExpressionSpelling.SourceString text:
                value = JsonValue.Create(value: text.Value);
                return true;
            case ExpressionSpelling.SourceName { Quoted: false, Name: "null" }:
                value = null;
                return true;
            case ExpressionSpelling.SourceName { Quoted: false, Name: "true" or "false" } flag:
                value = JsonValue.Create(value: (flag.Name == "true"));
                return true;
            case ExpressionSpelling.SourceAtom atom:
                value = DocumentLowering.LowerValue(operand.Atoms[atom.Index].Value, scope);
                return true;
            case ExpressionSpelling.SourceName { Quoted: false } name when TryReadCompileTimeName(bound: out var bound, name: name.Name, scope: scope):
                if (scope.TryRefuseRead(name: name.Name, span: operand.Span)) {
                    return false;
                }
                value = bound;
                return true;
            case ExpressionSpelling.SourceAccess or ExpressionSpelling.SourceIndex when HasCompileTimeGateRoot(node: syntax, scope: scope):
                value = DocumentLowering.LowerValue(CompileTimeOperand(operand: operand, scope: scope), scope);
                return true;
            default:
                return false;
        }

        static bool HasCompileTimeGateRoot(ExpressionSpelling.SyntaxNode node, DocumentScope scope) {
            for (var current = node; ;) {
                switch (current) {
                    case ExpressionSpelling.SourceAccess access:
                        current = access.Target;
                        break;
                    case ExpressionSpelling.SourceIndex index:
                        if (!IsCompileTimeGateIndex(node: index.Index, scope: scope)) {
                            return false;
                        }
                        current = index.Target;
                        break;
                    case ExpressionSpelling.SourceName { Quoted: false } root:
                        return (TryReadCompileTimeName(bound: out var bound, name: root.Name, scope: scope) && (bound is JsonObject or JsonArray));
                    default:
                        return false;
                }
            }
        }
        static bool IsCompileTimeGateIndex(ExpressionSpelling.SyntaxNode node, DocumentScope scope) => ExpressionSpelling.Ungrouped(node: node) switch {
            ExpressionSpelling.Literal or ExpressionSpelling.SourceString or ExpressionSpelling.SourceAtom => true,
            ExpressionSpelling.SourceName { Quoted: false } name => TryReadCompileTimeName(bound: out _, name: name.Name, scope: scope),
            _ => false,
        };
    }
    private static JsonObject LowerGate(PredicateNode node, DocumentScope scope, JsonObject? ruleObj = null) => node switch {
        ComparisonPredicateNode cmp => LowerComparison(
            cmp: cmp,
            ruleObj: ruleObj,
            scope: scope
        ),
        AndPredicateNode and => LowerPredicateList(
            "all",
            "predicates",
            and.Operands,
            scope,
            ruleObj
        ),
        OrPredicateNode or => LowerPredicateList(
            "any",
            "predicates",
            or.Operands,
            scope,
            ruleObj
        ),
        NotPredicateNode not => new JsonObject {
            ["$type"] = "not",
            ["predicate"] = LowerGate(
                node: not.Operand,
                ruleObj: ruleObj,
                scope: scope
            ),
        },
        CallPredicateNode call => RefuseCallGate(
            call: call,
            scope: scope
        ),
        _ => throw new InvalidOperationException(message: $"unrecognized predicate node '{node.GetType()}'"),
    };
    // A world gate is a comparison, or and/or/not over comparisons - there is no arm for a named test. The vacuous
    // `all` keeps the shape well-formed for whatever else the emitter is midway through building; the reported error
    // is what stops the compile.
    private static JsonObject RefuseCallGate(CallPredicateNode call, DocumentScope scope) {
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.UnsupportedCallGate,
            message: DiagnosticText.Compose(
                example: "'when state.health < 10'",
                fix: "Write a comparison of two operands, joined with 'and', 'or' and 'not'",
                problem: $"'{call.Call.Name}(...)' is not a gate a world rule admits"
            ),
            span: call.Span
        );

        return new JsonObject { ["$type"] = "all", ["predicates"] = new JsonArray() };
    }
    private static JsonObject LowerPredicateList(string discriminator, string propertyName, IReadOnlyList<PredicateNode> operands, DocumentScope scope, JsonObject? ruleObj = null) {
        var arr = new JsonArray();

        foreach (var operand in operands) {
            arr.AppendNode(item: LowerGate(
                node: operand,
                ruleObj: ruleObj,
                scope: scope
            ));
        }
        return new JsonObject { ["$type"] = discriminator, [propertyName] = arr };
    }
    private static JsonObject LowerComparison(ComparisonPredicateNode cmp, DocumentScope scope, JsonObject? ruleObj = null) {
        // A gate operand is resolved against the `let` bindings and loop locals in scope BEFORE it is classified.
        // Without this a bare name can only ever read as a state row, so a bound named `wellFloor` silently became
        // a read of a row by that name and the author had to write the number out with a comment naming what it
        // meant. A binding shadows a state row of the same name, which is the same precedence the cartridge
        // vocabulary's operands already use.
        var authoredLeftText = cmp.Left.Text;
        var authoredRightText = cmp.Right.Text;
        var left = cmp.Left.Syntax is ExpressionSpelling.SourceString ? null : BindOperand(cmp.Left, scope);
        var right = cmp.Right.Syntax is ExpressionSpelling.SourceString ? null : BindOperand(cmp.Right, scope);

        if (!ExpressionComparisons.TryParseSymbol(
            cmp.Comparator,
            out var parsedComparison
        )) {
            throw new InvalidOperationException(message: $"'{cmp.Comparator}' is not a DSL comparison operator");
        }
        var comparison = Enum.GetName(value: parsedComparison)!;

        if ((cmp.Left.Syntax is ExpressionSpelling.SourceString) || (cmp.Right.Syntax is ExpressionSpelling.SourceString)) {
            var literalOnRight = (cmp.Right.Syntax is ExpressionSpelling.SourceString);
            var literal = ((cmp.Right.Syntax as ExpressionSpelling.SourceString) ?? ((ExpressionSpelling.SourceString)cmp.Left.Syntax!));
            var program = literalOnRight ? left : right;

            // The state row is the subject, so a literal written first flips the comparator as a constant's does.
            if (program?.Instructions is [{ Payload: InstructionPayload.State state }]) {
                return NewCompareState(state.Name, state.Key, (literalOnRight ? comparison : Enum.GetName(value: parsedComparison.Flip())!), text: literal.Value);
            }
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse,
                message: DiagnosticText.Compose(
                    example: "'state.mood == \"calm\"'",
                    fix: "Compare the text with a Text state row, written as 'state.<row>' or by its row name",
                    problem: "A comparison with text has no state row on its other side"
                ), span: cmp.Span);
            return new JsonObject { ["$type"] = "all", ["predicates"] = new JsonArray() };
        }

        if (
            TryTypedPoolFieldKind(kind: out _, scope: scope, text: authoredLeftText) ||
            TryTypedPoolFieldKind(kind: out _, scope: scope, text: authoredRightText)
        ) {
            return new JsonObject {
                ["$type"] = "compareValue",
                ["comparison"] = comparison,
                ["left"] = ExpressionProgramJsonConverter.ToNode(left!),
                ["right"] = ExpressionProgramJsonConverter.ToNode(right!),
            };
        }

        switch (ClassifyBareComparison(
            left: left!,
            leftToken: out var leftToken,
            right: right!,
            rightToken: out var rightToken
        )) {
            case BareComparisonShape.StateAgainstConstant:
                return NewCompareState(
                    (((InstructionPayload.State)leftToken!.Payload!)).Name,
                    (((InstructionPayload.State)leftToken!.Payload!)).Key,
                    comparison,
                    value: (((InstructionPayload.Constant)rightToken!.Payload!)).Value
                );
            case BareComparisonShape.StateAgainstState:
                return NewCompareState(
                    (((InstructionPayload.State)leftToken!.Payload!)).Name,
                    (((InstructionPayload.State)leftToken!.Payload!)).Key,
                    comparison,
                    comparandState: (((InstructionPayload.State)rightToken!.Payload!)).Name,
                    comparandKey: (((InstructionPayload.State)rightToken!.Payload!)).Key
                );
            case BareComparisonShape.ConstantAgainstState:
                // Operands swapped so the live State read is always the CompareState subject — the decompiler never
                // emits this constant-first spelling, only the compiler tolerates it.
                return NewCompareState(
                    (((InstructionPayload.State)rightToken!.Payload!)).Name,
                    (((InstructionPayload.State)rightToken!.Payload!)).Key,
                    Enum.GetName(value: parsedComparison.Flip())!,
                    value: (((InstructionPayload.Constant)leftToken!.Payload!)).Value
                );
            default:
                return new JsonObject {
                    ["$type"] = "compareValue",
                    ["comparison"] = comparison,
                    ["left"] = ExpressionProgramJsonConverter.ToNode(left!),
                    ["right"] = ExpressionProgramJsonConverter.ToNode(right!),
                };
        }
    }
    // `binding.field`: a field of a record a lexical pool binding in scope holds.
    private static bool TryPoolBindingField(string text, DocumentScope scope, out string binding, out string field) {
        var name = QualifiedName.Parse(text: text);

        (binding, field) = (name.Head, name.Last);

        return (
            (name.Segments.Count == 2) &&
            name.IsWellFormed &&
            PoolBindings(scope: scope).Names.Contains(item: binding) &&
            IdentifierSpelling.IsName(text: field)
        );
    }
    private static bool TryTypedPoolFieldKind(string text, DocumentScope scope, out string kind) {
        kind = "Fixed";
        string? pool = null;
        string? fieldName = null;

        if (TryPoolBindingField(binding: out var binding, field: out var bound, scope: scope, text: text)) {
            _ = PoolBindings(scope: scope).Pools.TryGetValue(key: binding, value: out pool);
            fieldName = bound;
        } else if (TryStaticPoolField(reference: out var staticField, scope: scope, text: text)) {
            pool = staticField.PoolField!.Pool;
            fieldName = staticField.PoolField.Field;
        }
        if (
            (pool is null) ||
            !GetOrCreateRecordPools(scope: scope).TryGetValue(key: pool, value: out var recordName) ||
            !GetOrCreateRecords(scope: scope).TryGetValue(key: recordName, value: out var record)
        ) {
            return false;
        }
        var field = record.Fields.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: fieldName, comparisonType: StringComparison.Ordinal));

        if (field is null) {
            return false;
        }
        kind = ((field.TypeName is "Bool" or "Fixed" or "Text" or "Vector")
            ? field.TypeName
            : "Int"
        );
        return true;
    }
    private static bool TryStaticPoolField(string text, DocumentScope scope, out StateChannelRef reference) {
        reference = null!;
        var open = text.IndexOf(value: '[');
        var close = text.IndexOf(value: ']');
        var dot = text.IndexOf(value: '.', startIndex: Math.Max(val1: 0, val2: close));

        if ((open <= 0) || (close <= open) || (dot != (close + 1)) || !int.TryParse(provider: System.Globalization.CultureInfo.InvariantCulture, result: out var slot, s: text[(open + 1)..close], style: System.Globalization.NumberStyles.Integer) || !GetOrCreateRecordPools(scope: scope).ContainsKey(key: text[..open])) {
            return false;
        }
        reference = StateChannelRef.OfStaticPoolField(pool: text[..open], slot: slot, field: text[(dot + 1)..]);
        return true;
    }

    /// <summary>Which node an unannotated <c>left cmp right</c> comparison lowers to.</summary>
    internal enum BareComparisonShape {
        /// <summary>A <c>compareValue</c> node carrying both operand texts verbatim.</summary>
        CompareValue,

        /// <summary>A <c>compareState</c> node reading the left operand's row against a literal.</summary>
        StateAgainstConstant,

        /// <summary>A <c>compareState</c> node reading the left operand's row against the right operand's row.</summary>
        StateAgainstState,

        /// <summary>A <c>compareState</c> node built from the FLIPPED comparison, the right operand's row as
        /// subject and the left operand's literal as comparand.</summary>
        ConstantAgainstState,
    }

    /// <summary>Classifies what a comparison with no <c>: Kind</c> annotation lowers to.</summary>
    /// <remarks>The decompiler's <c>FormatCompareValue</c> calls this to decide whether a <c>compareValue</c>
    /// node's bare <c>left cmp right</c> text would re-lower to <c>compareState</c>, which is when it must print
    /// the kind annotation even for the default kind.</remarks>
    /// <param name="left">The left operand's program.</param>
    /// <param name="right">The right operand's program.</param>
    /// <param name="leftToken">The left operand's single token, when it has exactly one; otherwise
    /// <see langword="null"/>.</param>
    /// <param name="rightToken">The right operand's single token, when it has exactly one; otherwise
    /// <see langword="null"/>.</param>
    /// <returns>The shape the comparison lowers to.</returns>
    internal static BareComparisonShape ClassifyBareComparison(ExpressionProgram left, ExpressionProgram right, out Instruction? leftToken, out Instruction? rightToken) {
        leftToken = left.Instructions is [var leftInstruction] ? leftInstruction : null;
        rightToken = right.Instructions is [var rightInstruction] ? rightInstruction : null;

        return (leftToken?.Payload, rightToken?.Payload) switch {
            (InstructionPayload.State, InstructionPayload.Constant) => BareComparisonShape.StateAgainstConstant,
            (InstructionPayload.State, InstructionPayload.State) => BareComparisonShape.StateAgainstState,
            (InstructionPayload.Constant, InstructionPayload.State) => BareComparisonShape.ConstantAgainstState,
            _ => BareComparisonShape.CompareValue,
        };
    }

    private static JsonObject NewCompareState(StateChannelRef state, StateChannelRef? key, string comparison, decimal? value = null, StateChannelRef? comparandState = null, StateChannelRef? comparandKey = null, string? text = null) {
        var obj = new JsonObject { ["$type"] = "compareState", ["state"] = BareComparisonRow(state), ["comparison"] = comparison };

        if (key is not null) {
            obj["key"] = StateChannelRefJsonConverter.ToNode(key);
        }
        if (value is { } v) {
            obj["value"] = v;
        }
        if (text is not null) { obj["text"] = text; }
        if (comparandState is not null) {
            obj["comparandState"] = BareComparisonRow(comparandState);
        }
        if (comparandKey is not null) {
            obj["comparandKey"] = StateChannelRefJsonConverter.ToNode(comparandKey);
        }
        return obj;

        // Declared pool fields took the compareValue path. The same indexed syntax names a family member's cell
        // when the declaration comes from an inherited world, which resolves this row reference against its families.
        static JsonNode BareComparisonRow(StateChannelRef reference) =>
            StateChannelRefJsonConverter.ToNode(reference.PoolField is null ? reference : StateChannelRef.OfName(reference.Spelling));
    }
    // ---- Effect statement lowering (§2) ---------------------------------------------------------------------

    // Null means "refused, and the refusal is already reported": a caller drops it rather than writing a null into
    // an effects array.
    // Lowers one statement of an effect list onto the end of `effects`, whose own pointer is `pointer`, and maps
    // the element to its span. Compile-time `for` and compile-time `if` have already been expanded by
    // `DocumentLowering.ExpandBody(..., foldIf: TryFoldCompileTimeIf)`, so an `IfStatementNode` arriving here is a
    // runtime conditional whose condition is already the fold's residual (ConditionFolded); one that reached this
    // list another way is folded here.
    private static void AppendExpandedEffect(JsonArray effects, StatementNode statement, DocumentScope scope, string pointer, JsonObject? ruleObj, PredicateNode? runtimeIfCondition = null) {
        var element = DocumentJsonPointer.Child(index: effects.Count, pointer: pointer);

        if (statement is IfStatementNode conditional) {
            var (test, chosen) = (conditional.ConditionFolded ? (conditional.Condition, false) : FoldGate(node: conditional.Condition, scope: scope));

            if (test is null) {
                foreach (var (branchStmt, branchScope) in DocumentLowering.ExpandBody(
                    statements: (chosen ? conditional.Then : (conditional.Else ?? [])),
                    scope: scope,
                    inRuleBody: true,
                    foldIf: TryFoldCompileTimeIf
                )) {
                    AppendExpandedEffect(effects: effects, pointer: pointer, ruleObj: ruleObj, runtimeIfCondition: runtimeIfCondition, scope: branchScope, statement: branchStmt);
                }
                return;
            }
            var loweredIf = LowerIf(condition: test, ifStmt: conditional, pointer: element, ruleObj: ruleObj, scope: scope);

            scope.SourceMap?.Register(
                jsonPointer: element,
                span: statement.Span
            );
            effects.AppendNode(item: loweredIf);
            return;
        }

        if (LowerEffectStatement(pointer: element, ruleObj: ruleObj, runtimeIfCondition: runtimeIfCondition, scope: scope, stmt: statement) is { } lowered) {
            scope.SourceMap?.Register(
                jsonPointer: element,
                span: statement.Span
            );
            effects.AppendNode(item: lowered);
        }
    }
    private static JsonArray LowerEffectList(IReadOnlyList<StatementNode> statements, DocumentScope scope, string pointer, JsonObject? ruleObj, PredicateNode? runtimeIfCondition = null) {
        var effects = new JsonArray();

        foreach (var (produced, iteration) in DocumentLowering.ExpandBody(
            statements: statements,
            scope: scope,
            inRuleBody: true,
            foldIf: TryFoldCompileTimeIf
        )) {
            AppendExpandedEffect(
                effects: effects,
                pointer: pointer,
                ruleObj: ruleObj,
                runtimeIfCondition: runtimeIfCondition,
                scope: iteration,
                statement: produced
            );
        }

        return effects;
    }
    private static JsonNode? LowerEffectStatement(StatementNode stmt, DocumentScope scope, string pointer, JsonObject? ruleObj = null, PredicateNode? runtimeIfCondition = null) => stmt switch {
        SetCellStatementNode s when (SelfAdd(statement: s, scope: scope) is { } added) => LowerCellEffect(
            discriminator: "addState",
            target: s.Target,
            rhs: added,
            allowText: false,
            ruleObj: ruleObj,
            scope: scope
        ),
        SetCellStatementNode s => LowerCellEffect(
            discriminator: "setState",
            target: s.Target,
            rhs: s.Rhs,
            allowText: true,
            ruleObj: ruleObj,
            scope: scope
        ),
        AddCellStatementNode a => LowerCellEffect(
            discriminator: "addState",
            target: a.Target,
            rhs: a.Rhs,
            allowText: false,
            ruleObj: ruleObj,
            scope: scope
        ),
        PushStatementNode push => LowerPush(push: push, ruleObj: ruleObj, scope: scope),
        RemoveCellStatementNode remove => LowerRowOnlyEffect(
            discriminator: "removeStateCell",
            ruleObj: ruleObj,
            scope: scope,
            target: remove.Target
        ),
        ScheduleStatementNode schedule => LowerSchedule(ruleObj: ruleObj, schedule: schedule, scope: scope),
        TransformStatementNode transform => LowerTransformStatement(scope: scope, transform: transform),
        DrawStatementNode draw => new JsonObject {
            ["$type"] = "transformState",
            ["transform"] = new JsonObject {
                ["$type"] = "transfer",
                ["from"] = ResolveEffectRow(effect: "draw", scope: scope, target: draw.From),
                ["to"] = ResolveEffectRow(effect: "draw", scope: scope, target: draw.To),
                ["selector"] = "First",
            },
        },
        DealStatementNode deal => new JsonObject {
            ["$type"] = "transformState",
            ["transform"] = new JsonObject {
                ["$type"] = "transfer",
                ["from"] = ResolveEffectRow(effect: "deal", scope: scope, target: deal.From),
                ["to"] = ResolveEffectRow(effect: "deal", scope: scope, target: deal.To),
                ["selector"] = "First",
                ["count"] = LowerExpression(expr: deal.Count, fieldKey: "count", scope: scope),
            },
        },
        ShuffleStatementNode shuffle => new JsonObject {
            ["$type"] = "transformState",
            ["transform"] = new JsonObject {
                ["$type"] = "shuffle",
                ["row"] = ResolveEffectRow(effect: "shuffle", scope: scope, target: shuffle.Row),
                ["draw"] = ResolveEffectRow(effect: "shuffle", scope: scope, target: shuffle.Draw),
            },
        },
        TransactionStatementNode transaction => LowerTransaction(
            pointer: pointer,
            ruleObj: ruleObj,
            scope: scope,
            transaction: transaction
        ),
        ExpressionStatementNode { Expression: CallExpressionNode call } => DocumentLowering.At(
            scope: scope,
            context: typeof(ActionEffect),
            lower: () => LowerExpression(call, scope)
        )!,
        CompoundAssignStatementNode compound => LowerCompoundAssignment(
            compound: compound,
            ruleObj: ruleObj,
            scope: scope
        ),
        RepeatStatementNode => RefuseControlFlow(
            alternative: "a rule already runs once per matching subject - use 'forEach'",
            keyword: "repeat",
            scope: scope,
            stmt: stmt
        ),
        BreakStatementNode => RefuseControlFlow(
            alternative: "there is no loop in a puck.world.definition.v1 rule to leave",
            keyword: "break",
            scope: scope,
            stmt: stmt
        ),
        ClaimStatementNode claim => LowerPoolBlock(alias: claim.Alias, body: claim.Body, discriminator: "claim", pointer: pointer, pool: claim.Pool, ruleObj: ruleObj, scope: scope, span: claim.Span),
        ClaimPairStatementNode claim => LowerPairPoolClaim(claim: claim, pointer: pointer, ruleObj: ruleObj, scope: scope),
        ReleaseStatementNode release => new JsonObject { ["$type"] = "release", ["binding"] = release.Alias },
        PoolForEachStatementNode each => LowerPoolBlock(alias: each.Alias, body: each.Body, discriminator: "forEachPool", pointer: pointer, pool: each.Pool, ruleObj: ruleObj, scope: scope, span: each.Span),
        LocalStatementNode or WhenStatementNode or DecisionBlockNode or PropertyNode when (runtimeIfCondition is not null) =>
            RefuseRuntimeIfMember(condition: runtimeIfCondition, scope: scope, stmt: stmt),
        _ => ReportUnrecognizedEffect(scope: scope, stmt: stmt),
    };
    private static JsonNode? RefuseRuntimeIfMember(StatementNode stmt, PredicateNode condition, DocumentScope scope) {
        var reads = RuntimeReads(condition: condition, scope: scope);
        var readList = ((reads.Count > 0) ? DiagnosticText.List(items: [.. reads]) : "runtime state");
        var (problem, fix) = stmt switch {
            LocalStatementNode local => (
                $"A 'local' ('{local.Name}') cannot be declared inside a runtime 'if' — its condition reads state ({readList})",
                $"Declare 'local {local.Name}' outside the 'if' and choose its value with 'condition ? a : b', or make the 'if' condition depend only on compile-time names"
            ),
            WhenStatementNode => (
                $"A 'when' clause cannot appear inside a runtime 'if' — its condition reads state ({readList})",
                "Combine the condition into the rule's own 'when' with 'and' or 'or', split into a separate rule, or make the 'if' condition depend only on compile-time names"
            ),
            DecisionBlockNode => (
                $"A 'decision' cannot appear inside a runtime 'if' — its condition reads state ({readList})",
                "Place the 'decision' directly in the rule body, or make the 'if' condition depend only on compile-time names"
            ),
            PropertyNode prop => (
                $"Rule property '{prop.Name}' cannot appear inside a runtime 'if' — its condition reads state ({readList})",
                "Place the property directly in the rule body, or make the 'if' condition depend only on compile-time names"
            ),
            _ => (
                $"This statement cannot appear inside a runtime 'if' — its condition reads state ({readList})",
                "Place it directly in the rule body, or make the 'if' condition depend only on compile-time names"
            ),
        };

        scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
            code: PuckDiagnosticCodes.RuntimeIfRuleMember,
            message: DiagnosticText.Compose(fix: fix, problem: problem),
            span: stmt.Span
        ) with {
            Related = new DiagnosticRelated(
                Message: "This 'if' condition reads state, so the branch runs at runtime.",
                SourcePath: scope.SourcePath,
                Span: condition.Span
            ),
        });
        return null;
    }
    // Names the state rows, rule locals, pool fields or runtime fact calls read by a folded runtime gate, in source
    // order without duplicates, so a diagnostic can explain why the `if` stayed runtime.
    private static List<string> RuntimeReads(PredicateNode condition, DocumentScope scope) {
        var reads = new List<string>();
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        WalkPredicate(node: condition);
        return reads;

        void Add(string label) {
            if (seen.Add(item: label)) {
                reads.Add(item: label);
            }
        }
        void WalkPredicate(PredicateNode node) {
            switch (node) {
                case AndPredicateNode and:
                    foreach (var operand in and.Operands) { WalkPredicate(node: operand); }
                    break;
                case OrPredicateNode or:
                    foreach (var operand in or.Operands) { WalkPredicate(node: operand); }
                    break;
                case NotPredicateNode not:
                    WalkPredicate(node: not.Operand);
                    break;
                case ComparisonPredicateNode cmp:
                    if (cmp.Left.Syntax is { } left) { WalkSyntax(node: left, binders: null); }
                    if (cmp.Right.Syntax is { } right) { WalkSyntax(node: right, binders: null); }
                    break;
                case CallPredicateNode call:
                    Add(label: $"{call.Call.Name}(...)");
                    break;
            }
        }
        void WalkSyntax(ExpressionSpelling.SyntaxNode node, HashSet<string>? binders) {
            switch (node) {
                case ExpressionSpelling.SourceGroup group:
                    WalkSyntax(node: group.Value, binders: binders);
                    break;
                case ExpressionSpelling.SourceName { Quoted: false } name when (
                    (name.Name is not ("true" or "false" or "null")) &&
                    (binders?.Contains(item: name.Name) != true)
                ):
                    if (IsRuleLocal(name: name.Name, scope: scope)) {
                        Add(label: name.Name);
                    } else if (name.Name.StartsWith(value: '$') || !scope.TryReadBinding(name.Name, out _)) {
                        Add(label: name.Name);
                    }
                    break;
                case ExpressionSpelling.SourceIndex index:
                    WalkSyntax(node: index.Target, binders: binders);
                    WalkSyntax(node: index.Index, binders: binders);
                    break;
                case ExpressionSpelling.SourceAccess access:
                    if (QualifiedName.From(syntax: access)?.ToString() is { } qualified) {
                        Add(label: qualified);
                    } else {
                        WalkSyntax(node: access.Target, binders: binders);
                    }
                    break;
                case ExpressionSpelling.SourceCall call:
                    if (ExpressionVocabulary.Functions.ContainsKey(key: (ExpressionVocabulary.Aliases.GetValueOrDefault(key: call.Name) ?? call.Name))) {
                        foreach (var argument in call.Arguments) {
                            WalkSyntax(node: argument.Value, binders: binders);
                        }
                    } else {
                        Add(label: $"{call.Name}(...)");
                    }
                    break;
                case ExpressionSpelling.SourceLambda lambda: {
                        var inner = new HashSet<string>(collection: (binders ?? []), comparer: StringComparer.Ordinal) { lambda.Binder };

                        foreach (var extra in lambda.AdditionalParameters) { inner.Add(item: extra); }
                        WalkSyntax(node: lambda.Body, binders: inner);
                        break;
                    }
                default:
                    foreach (var child in ExpressionSpelling.SourceChildren(node: node)) {
                        WalkSyntax(node: child, binders: binders);
                    }
                    break;
            }
        }
    }
    private static JsonNode? ReportUnrecognizedEffect(StatementNode stmt, DocumentScope scope) {
        ReportUnrecognizedSectionStatement(
            admitted: "effect statements ('=', '+=', '-=', 'push', 'remove', 'schedule', 'transform', 'draw', 'deal', 'shuffle', 'if', 'transaction', 'claim', 'release', 'for each') and action calls",
            scope: scope,
            section: "effect body",
            stmt: stmt
        );
        return null;
    }
    private static JsonArray LowerPoolScope(
        string alias,
        IReadOnlyList<StatementNode> body,
        string pointer,
        string? pool,
        JsonObject? ruleObj,
        DocumentScope scope,
        SourceSpan span
    ) {
        var bindings = PoolBindings(scope: scope);

        RefusePoolBindingRowCollision(alias: alias, scope: scope, span: span);
        var added = bindings.Names.Add(item: alias);
        string? previous = null;

        if (pool is not null) {
            _ = bindings.Pools.TryGetValue(key: alias, value: out previous);
            bindings.Pools[alias] = pool;
        }

        try {
            return LowerEffectList(
                pointer: DocumentJsonPointer.Child(name: "effects", pointer: pointer),
                ruleObj: ruleObj,
                scope: scope,
                statements: body
            );
        } finally {
            if (added) { _ = bindings.Names.Remove(item: alias); }
            if (pool is not null) { RestoreBoundPool(alias: alias, pools: bindings.Pools, previous: previous); }
        }
    }
    private static void RestoreBoundPool(string alias, Dictionary<string, string> pools, string? previous) {
        if (previous is null) { _ = pools.Remove(key: alias); }
        else { pools[alias] = previous; }
    }
    // A `claim` or a `for each`: the pool it names, and its body lowered with the alias bound to an instance of it.
    private static JsonObject LowerPoolBlock(string discriminator, string pool, string alias, IReadOnlyList<StatementNode> body, SourceSpan span, DocumentScope scope, string pointer, JsonObject? ruleObj) {
        var resolved = ResolvePoolName(name: pool, scope: scope, span: span);

        return new() {
            ["$type"] = discriminator,
            ["pool"] = resolved,
            ["binding"] = alias,
            ["effects"] = LowerPoolScope(alias: alias, body: body, pointer: pointer, pool: resolved, ruleObj: ruleObj, scope: scope, span: span),
        };
    }
    private static JsonObject LowerPairPoolClaim(ClaimPairStatementNode claim, DocumentScope scope, string pointer, JsonObject? ruleObj) => new() {
        ["$type"] = "claimPair",
        ["pool"] = ResolvePoolName(name: claim.Pool, scope: scope, span: claim.Span),
        ["left"] = claim.Left,
        ["right"] = claim.Right,
        ["binding"] = claim.Alias,
        ["effects"] = LowerPoolScope(
            alias: claim.Alias,
            body: claim.Body,
            pointer: pointer,
            pool: null,
            ruleObj: ruleObj,
            scope: scope,
            span: claim.Span
        ),
    };
    // The active aliases and their pools are restored when a rule or effect group leaves scope. A template keys
    // the bindings it enters with. A value evaluation does not carry that context.
    private sealed class PoolBindingScope {
        public HashSet<string> Names { get; } = new(comparer: StringComparer.Ordinal);
        public Dictionary<string, string> Pools { get; } = new(comparer: StringComparer.Ordinal);
    }
    // A read of it notes overlay state (PoolBindings) unless it keys a template expansion, which holds what it read.
    private static readonly DocumentAnnotation<PoolBindingScope> PoolBindingScopeAnnotation = DocumentAnnotation<PoolBindingScope>.Ledger(name: "WorldPoolBindingScope");
    private static PoolBindingScope PoolBindings(DocumentScope scope, bool keying = false) {
        if (!keying) { DocumentKeptEvaluations.NoteOverlayState(); }
        if (PoolBindingScopeAnnotation.Read(scope: scope) is { } held) { return held; }
        var bindings = new PoolBindingScope();

        PoolBindingScopeAnnotation.Set(scope: scope, value: bindings);
        return bindings;
    }
    // Set while a rule lowers, so a template called inside it is expanded as it stands.
    private static readonly DocumentAnnotation<bool?> InRuleAnnotation = DocumentAnnotation<bool?>.Context(name: "WorldInRule",
        digest: static inRule => ((inRule == true) ? UInt128.One : (UInt128)2));
    private static string TemplatePoolBindings(DocumentScope scope) {
        var bindings = PoolBindings(scope: scope, keying: true);
        if (bindings.Names.Count == 0) { return ""; }

        return DocumentCatalogDigests.Texts(texts: bindings.Names.Order(comparer: StringComparer.Ordinal)
            .SelectMany(selector: name => new[] { name, bindings.Pools.GetValueOrDefault(key: name) })).ToString("x32");
    }
    internal sealed record RecordedPoolBinding(string Alias, SourceSpan Span, string? SourcePath, DiagnosticRelated? OriginRelated);

    // Every pool binding the document wrote, judged against its rows once it has lowered.
    internal static readonly DocumentCatalogEncoding<RecordedPoolBinding> PoolBindingEncoding = new(
        name: "RecordedPoolBindings", digest: static entry =>
            DocumentCatalogDigests.Texts(texts: new[] { entry.Alias, entry.SourcePath, SpanDigestText(span: entry.Span) }
                .Concat(second: entry.OriginRelated?.Chain().SelectMany(selector: static link => new[] { link.Message, link.SourcePath, SpanDigestText(span: link.Span) }) ?? [])),
        write: static (writer, entry) => {
            writer.Write(value: entry.Alias);
            entry.Span.Write(writer: writer);
            WriteOptionalText(writer: writer, text: entry.SourcePath);
            DiagnosticRelated.WriteChain(writer: writer, related: entry.OriginRelated);
        },
        read: static reader => new RecordedPoolBinding(reader.ReadString(), SourceSpan.Read(reader: reader),
            ReadOptionalText(reader: reader), DiagnosticRelated.ReadChain(reader: reader)));

    private static DocumentCatalogView<RecordedPoolBinding> RecordedPoolBindings(DocumentScope scope) =>
        DocumentCatalog<RecordedPoolBinding>.Of(encoding: PoolBindingEncoding, scope: scope);
    private static void RefusePoolBindingRowCollision(string alias, DocumentScope scope, SourceSpan span) {
        var recorded = RecordedPoolBindings(scope: scope);

        recorded.Set(key: recorded.Count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            value: new RecordedPoolBinding(Alias: alias, OriginRelated: scope.OriginRelated, SourcePath: scope.SourcePath, Span: span));
    }

    internal static void ValidatePoolBindingCollisions(JsonObject root, DocumentScope scope) {
        if (RecordedPoolBindings(scope: scope) is not { Count: > 0 } recorded) {
            return;
        }

        var rowNames = new HashSet<string>(comparer: StringComparer.Ordinal);

        if (root["state"] is JsonObject state) {
            if (state["world"] is JsonArray rows) {
                foreach (var row in rows.OfType<JsonObject>()) {
                    if (row["name"]?.ToString() is { Length: > 0 } name) {
                        _ = rowNames.Add(item: name);
                    }
                }
            }
            if (state["pools"] is JsonArray pools) {
                foreach (var pool in pools.OfType<JsonObject>()) {
                    if (pool["name"]?.ToString() is { Length: > 0 } name) {
                        _ = rowNames.Add(item: name);
                    }
                }
            }
            if (state["pairPools"] is JsonArray pairPools) {
                foreach (var pool in pairPools.OfType<JsonObject>()) {
                    if (pool["name"]?.ToString() is { Length: > 0 } name) {
                        _ = rowNames.Add(item: name);
                    }
                }
            }
        }
        foreach (var catalog in (ReadOnlySpan<DocumentCatalogView<bool>>)[scope.DeclaredRows, scope.DeclaredPools]) {
            foreach (var (name, _) in catalog) {
                _ = rowNames.Add(item: name);
            }
        }

        foreach (var entry in recorded.Values) {
            if (!rowNames.Contains(item: entry.Alias)) {
                continue;
            }
            using var sourceGuard = (((entry.SourcePath is not null) || (entry.OriginRelated is not null))
                ? scope.Diagnostics.PushSource(related: entry.OriginRelated, sourcePath: entry.SourcePath)
                : null);

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationBehaviorConflict,
                message: $"pool binding '{entry.Alias}' conflicts with a state row of the same name; choose a distinct binding so '{entry.Alias}[key]' is unambiguous",
                span: entry.Span
            );
        }
    }
    private static JsonNode? LowerCompoundAssignment(CompoundAssignStatementNode compound, DocumentScope scope, JsonObject? ruleObj) {
        if ((compound.Operator == "-") && (compound.Rhs is RhsSecondsNode seconds)) {
            return LowerCellEffect(discriminator: "addState", target: compound.Target,
                rhs: seconds with { Seconds = -seconds.Seconds }, allowText: false, scope: scope, ruleObj: ruleObj);
        }
        if (compound.Rhs is not RhsOperandNode operand) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue,
                message: $"'{compound.Operator}=' requires a numeric expression; durations are admitted only with '+=' and '-='",
                span: compound.Rhs.Span);
            return null;
        }
        if (compound.Operator == "-") {
            var negatedExpression = operand.Expression.Syntax is { } syntax
                ? operand.Expression with { Syntax = new ExpressionSpelling.Unary("-", syntax) }
                : operand.Expression;

            return LowerCellEffect(discriminator: "addState", target: compound.Target,
                rhs: operand with { Expression = negatedExpression },
                allowText: false, scope: scope, ruleObj: ruleObj);
        }
        var resolved = ResolveEffectTarget(target: compound.Target, scope: scope);
        var obj = new JsonObject { ["$type"] = "setState", ["state"] = resolved.State };

        if (resolved.Key is not null) { obj["key"] = StateChannelRefJsonConverter.ToNode(resolved.Key); }
        // The write resolves its key before evaluating this expression. Its read uses that same key,
        // without hoisting the computation into the rule's pre-gate locals.
        var key = resolved.Key is { Call: not null } ? StateChannelRef.Parse("$write") : resolved.Key;
        var left = Instruction.Operand(name: StateChannelRefJsonConverter.FromNode(resolved.State), key: key);
        var right = BindOperand(operand.Expression, scope);
        obj["expression"] = ExpressionProgramJsonConverter.ToNode(right with {
            Instructions = [left, .. right.Instructions, ExpressionOperators.Binary(compound.Operator)],
        });
        return obj;
    }
    // `if Gate { ... } [else { ... }]` whose gate still reads something (AppendEffect splices one constants decide)
    // lowers to ActionEffect.If over its folded condition, the gate lowering `when` uses. An `else if` chain is already
    // one nested IfStatementNode per level (the parser's own shape), so its branches recurse through AppendEffect and
    // nest the same way. `repeat` and `break` still have nothing to lower onto in a straight-line rule body.
    private static JsonObject LowerIf(IfStatementNode ifStmt, PredicateNode condition, DocumentScope scope, string pointer, JsonObject? ruleObj) {
        var thenArr = LowerEffectList(
            pointer: DocumentJsonPointer.Child(name: "then", pointer: pointer),
            ruleObj: ruleObj,
            runtimeIfCondition: condition,
            scope: scope,
            statements: ifStmt.Then
        );
        var obj = new JsonObject {
            ["$type"] = "if",
            ["condition"] = LowerGate(node: condition, ruleObj: ruleObj, scope: scope),
            ["then"] = thenArr,
        };

        if (ifStmt.Else is { } elseStatements) {
            obj["else"] = LowerEffectList(
                pointer: DocumentJsonPointer.Child(name: "else", pointer: pointer),
                ruleObj: ruleObj,
                runtimeIfCondition: condition,
                scope: scope,
                statements: elseStatements
            );
        }
        return obj;
    }
    // puck.world.definition.v1 rule effects are a straight line: the rule's own gate decides whether the whole body runs,
    // and there is no branch or loop for one to lower onto. The language still parses control flow, because another
    // document vocabulary (a cartridge's rules) carries it natively.
    private static JsonNode? RefuseControlFlow(StatementNode stmt, string keyword, string alternative, DocumentScope scope) {
        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.UnsupportedControlFlow,
            message: $"a puck.world.definition.v1 rule body is straight-line, so '{keyword}' has nothing to lower onto - {alternative}",
            span: stmt.Span
        );

        return null;
    }
    private static JsonObject LowerCellEffect(string discriminator, RowRefNode target, RhsNode rhs, bool allowText, DocumentScope scope, JsonObject? ruleObj = null) {
        var resolved = ResolveEffectTarget(scope: scope, target: target);
        var obj = new JsonObject { ["$type"] = discriminator, ["state"] = resolved.State };

        if (resolved.Key is not null) {
            obj["key"] = StateChannelRefJsonConverter.ToNode(resolved.Key);
        }

        var targetRowSpace = FindRowSpace(rowName: resolved.Row, scope: scope);
        var isVectorRow = (targetRowSpace is not null);

        if (isVectorRow && (discriminator != "setState")) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.StateDeclarationModifierNotAdmitted,
                message: $"Vector row '{resolved.Row}' admits only assignment ('=' / setState), not '{discriminator}'.",
                span: target.Span
            );
        }

        ApplyRhs(
            allowText: allowText,
            isVectorRow: isVectorRow,
            obj: obj,
            rhs: rhs,
            ruleObj: ruleObj,
            scope: scope,
            targetRowSpace: targetRowSpace
        );
        return obj;
    }
    // An assignment target's key is a key like any read's: a bare word is that key, and anything else is an
    // expression whose compile-time bindings bind here, exactly as they do in a read of the same cell.
    private static StateChannelRef BindTargetKey(string key, SourceSpan span, DocumentScope scope) {
        // A dotted key over a pool binding reads its field, as it does in a read.
        var expression = key.StartsWith(RuleFacts.ExpressionKeyPrefix, StringComparison.Ordinal)
            ? key[RuleFacts.ExpressionKeyPrefix.Length..]
            : QualifiedName.Parse(key) is { IsQualified: true, Head.Length: > 0 } dotted && PoolBindings(scope).Names.Contains(dotted.Head)
                ? key : null;
        if (expression is null) { return StateChannelRef.Parse(key); }

        return ExpressionSpelling.ComputedKey(BindOperand(PuckParser.CreateOperand(
            column: span.Column, form: DocumentValueForm.Expression, length: span.Length, line: span.Line, offset: span.Offset, text: expression), scope));
    }
    // `allowText` gates whether an RhsTextNode's Text lands on the object — AddState carries no Text field at all;
    // a string RHS reaching it is already PUCK009 from the parser, and best-effort lowering here emits nothing for
    // the field the destination cannot carry rather than shaping JSON that violates the target's own record.
    private static void ApplyRhs(JsonObject obj, RhsNode rhs, bool allowText, bool isVectorRow, string? targetRowSpace, DocumentScope scope, JsonObject? ruleObj = null) {
        switch (rhs) {
            case RhsTextNode text:
                if (isVectorRow) {
                    if (TryResolveEmbeddedText(text.Text, targetRowSpace, scope, text.Span, out var b64)) {
                        obj["vector"] = b64;
                    }
                } else if (allowText) {
                    obj["text"] = text.Text;
                }
                break;
            case RhsSecondsNode seconds:
                if (isVectorRow) {
                    scope.Diagnostics.ReportError(
                        code: PuckDiagnosticCodes.VectorLiteralMisplaced,
                        message: DiagnosticText.Compose(
                            fix: "Assign a vector literal, such as 'vector(0.1, 0.2)', or an 'embed(...)' text",
                            problem: "A duration in seconds is written to a Vector row, which holds a vector"
                        ),
                        span: seconds.Span
                    );
                } else {
                    obj["valueSeconds"] = seconds.Seconds;
                }
                break;
            // A string known at compile time (an interpolated string, or a let or loop variable holding one) is text, as
            // the same string written literally is; only a name read at run time copies a row.
            case RhsOperandNode operand when (allowText && !isVectorRow && (CompileTimeText(operand: operand.Expression, scope: scope) is { } computed)):
                obj["text"] = computed;
                break;
            case RhsOperandNode operand:
                ApplyOperandRhs(
                    isVectorRow: isVectorRow,
                    obj: obj,
                    ruleObj: ruleObj,
                    scope: scope,
                    span: operand.Span,
                    targetRowSpace: targetRowSpace,
                    operand: operand.Expression
                );
                break;
        }
    }
    private static string? CompileTimeText(OperandExpressionNode operand, DocumentScope scope) {
        var syntax = ((operand.Syntax is { } written) ? ExpressionSpelling.Ungrouped(node: written) : null);
        var value = syntax switch {
            ExpressionSpelling.SourceAtom atom => DocumentLowering.LowerValue(operand.Atoms[atom.Index].Value, scope),
            ExpressionSpelling.SourceName { Quoted: false } name when (!IsRuntimeRead(name: name.Name, scope: scope) &&
                !IsLocalParameter(name: name.Name, scope: scope) &&
                scope.TryLowerBinding(name.Name, out var bound)) => bound,
            // A member or element read through a compile-time object or array (`look.lit`, `inks[1]`).
            ExpressionSpelling.SourceAccess or ExpressionSpelling.SourceIndex => CompileTimeRead(operand: operand, scope: scope),
            _ => null,
        };

        return (((value is JsonValue scalar) && scalar.TryGetValue<string>(value: out var text) && !decimal.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) ? text : null);
    }
    // A single unkeyed state read supplies fromState. A keyed read stays an expression.
    private static void ApplyOperandRhs(JsonObject obj, OperandExpressionNode operand, DocumentScope scope, bool isVectorRow = false, string? targetRowSpace = null, SourceSpan span = default, JsonObject? ruleObj = null) {
        var folded = FoldOperand(operand, scope);
        var binder = new OperandBinder(scope);
        var syntax = binder.BindFolded(folded);
        if (ExpressionSpelling.Ungrouped(syntax) is ExpressionSpelling.SourceCall { Name: "vector" or "embed" }) {
            if (!isVectorRow) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.VectorLiteralMisplaced,
                    message: "A vector or embed literal needs a vector row or a vector operation.", span: span);
                return;
            }
            if (!ExpressionSpelling.TryCompileVector(syntax, out var vector, out var error)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.VectorLiteralInvalid, message: error, span: span);
                return;
            }
            if (vector is VectorOperand.Embed embed && TryResolveEmbeddedText(embed.Text, embed.Space ?? targetRowSpace, scope, span, out var b64)) {
                obj["vector"] = b64;
            } else if (vector is VectorOperand.Literal literal && TryAdmitVectorLiteral(literal.Value, targetRowSpace, scope, span)) {
                obj["vector"] = literal.Value;
            }
            return;
        }

        var program = binder.Compile(syntax, operand);
        switch (program.Instructions) {
            case [{ Payload: InstructionPayload.Constant }] when isVectorRow:
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.VectorLiteralMisplaced,
                    message: "A vector row needs a vector literal, an embed literal or a vector state read.", span: span);
                break;
            case [{ Payload: InstructionPayload.Constant constant }]:
                obj["value"] = constant.Value;
                break;
            case [{ Payload: InstructionPayload.State { Key: null } state }]:
                obj["fromState"] = StateChannelRefJsonConverter.ToNode(state.Name);
                break;
            default:
                obj["expression"] = ExpressionProgramJsonConverter.ToNode(program);
                break;
        }
    }

    /// <summary>Writes a state write's source in the one form ApplyOperandRhs gives the sugar: an <c>expression</c>
    /// that is one constant is that <c>value</c>, and one that is one unkeyed row read is that <c>fromState</c>, so
    /// <c>row = 4</c> and <c>setState(state: row, expression: 4)</c> are one effect.</summary>
    /// <param name="effect">A <c>setState</c> or <c>addState</c> effect; rewritten in place.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    public static void CanonicalizeEffectSource(JsonObject effect) {
        ArgumentNullException.ThrowIfNull(argument: effect);

        if (effect.ContainsKey(propertyName: "value") || effect.ContainsKey(propertyName: "fromState") ||
            (effect["expression"] is not JsonObject { } expression) || (expression["instructions"] is not JsonArray { Count: 1 } instructions) ||
            (instructions[0] is not JsonObject instruction)) {
            return;
        }
        switch (instruction["op"]?.ToString()) {
            case "Constant" when ((instruction["value"] is JsonValue constant) && (instruction.Count == 2)):
                _ = effect.Remove(propertyName: "expression");
                effect["value"] = constant.DeepClone();
                break;
            case "Operand" when ((instruction["name"] is { } name) && (instruction.Count == 2)):
                _ = effect.Remove(propertyName: "expression");
                effect["fromState"] = name.DeepClone();
                break;
        }
    }

    // Calls, sugar and classified block members bind the same operand tree. Quoted names and computed atoms
    // are terminal values, so binding never interprets their contents as further source syntax.
    internal static JsonNode? LowerOperandArgument(OperandExpressionNode operand, DocumentScope scope) {
        operand = FoldOperand(operand: operand, scope: scope);
        var binder = new OperandBinder(scope: scope);

        if (binder.TryReadWholeValue(operand: operand, value: out var value)) { return value; }
        if (operand.Form == DocumentValueForm.Expression) {
            return ExpressionProgramJsonConverter.ToNode(binder.BindProgram(operand));
        }
        var syntax = binder.BindFolded(operand);
        if (operand.Form == DocumentValueForm.Key) {
            if (ExpressionSpelling.TryCompileKey(syntax, out var key, out var error)) {
                return IsChannelPosition(scope) ? StateChannelRefJsonConverter.ToNode(key) : JsonValue.Create(key.Spelling);
            }
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse, message: $"'{operand.Text}' {error}", span: operand.Span);
            return JsonValue.Create(operand.Text);
        }
        if (operand.Form == DocumentValueForm.Name) {
            return LowerBoundName(syntax, operand, scope);
        }
        return JsonValue.Create(operand.Text);
    }

    private static bool IsChannelPosition(DocumentScope scope) =>
        DocumentLowering.MemberContext(scope) is Type type && (Nullable.GetUnderlyingType(type) ?? type) == typeof(StateChannelRef);

    private static bool IsCellNamePosition(DocumentScope scope) =>
        ReferenceEquals(DocumentLowering.MemberContext(scope), WorldDocumentVocabulary.CellNamePosition);

    private static JsonNode LowerBoundName(ExpressionSpelling.SyntaxNode syntax, OperandExpressionNode operand, DocumentScope scope) {
        if (syntax is ExpressionSpelling.SourceName name) {
            return IsChannelPosition(scope)
                ? StateChannelRefJsonConverter.ToNode(StateChannelRef.Parse(name.Name))
                : JsonValue.Create(name.Name)!;
        }
        if (ExpressionSpelling.TryCompileSyntax(syntax, out var program, out _) &&
            program.Instructions is [{ Payload: InstructionPayload.State { Key: null } state }]) {
            if ((state.Name.PoolField is not null) && IsCellNamePosition(scope)) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.InvalidValue,
                    message: $"'{operand.Text}' reads the field '{state.Name.PoolField}' of a pool, and this member names a row, not a field of one.",
                    span: operand.Span
                );

                return JsonValue.Create(operand.Text)!;
            }

            return IsChannelPosition(scope) || state.Name.PoolField is not null
                ? StateChannelRefJsonConverter.ToNode(state.Name)
                : JsonValue.Create(state.Name.Spelling)!;
        }
        return JsonValue.Create(ExpressionSpelling.PrintSyntax(syntax, static _ => string.Empty))!;
    }
    // A StateChannelRef member has one structural representation even when a binding or interpolation computed
    // its spelling. Dots in a name position denote pool fields, never ordinary row names. Keys and expressions
    // retain their separate grammars; their dotted reads need not mean a pool field.
    internal static JsonNode? NormalizeChannelReference(JsonNode? value) {
        if (value is JsonArray array) {
            for (var index = 0; (index < array.Count); index++) {
                var item = array[index];
                var normalized = NormalizeChannelReference(value: item);

                if (!ReferenceEquals(objA: item, objB: normalized)) {
                    array[index] = normalized;
                }
            }
            return array;
        }
        if (
            (value is JsonValue scalar) && scalar.TryGetValue<string>(value: out var text) &&
            text.Length > 0
        ) {
            if (text.Contains('.') && ExpressionSpelling.TryParse(text, out var program, out _) &&
                program.Instructions is [{ Payload: InstructionPayload.State { Name.PoolField: not null, Key: null } state }]) {
                return StateChannelRefJsonConverter.ToNode(state.Name);
            }
            var reference = StateChannelRef.Parse(text);
            return reference.Call is null ? value : StateChannelRefJsonConverter.ToNode(reference);
        }

        return value;
    }

    private static JsonObject LowerPush(PushStatementNode push, DocumentScope scope, JsonObject? ruleObj = null) {
        var obj = new JsonObject { ["$type"] = "pushState", ["state"] = ResolveEffectRow(effect: "push", scope: scope, target: push.Target) };
        // PushState carries no Text/Key/ValueSeconds field; ApplyRhs's text/seconds arms would shape JSON it
        // cannot carry, so only the classified-operand arm applies here (the parser already refuses the others).
        if (push.Rhs is RhsOperandNode operand) {
            ApplyOperandRhs(
                obj: obj,
                ruleObj: ruleObj,
                scope: scope,
                operand: operand.Expression
            );
        }
        return obj;
    }
    private static JsonObject LowerRowOnlyEffect(string discriminator, RowRefNode target, DocumentScope scope, JsonObject? ruleObj = null) {
        var resolved = ResolveEffectTarget(scope: scope, target: target);
        var obj = new JsonObject { ["$type"] = discriminator, ["state"] = resolved.State };

        if (resolved.Key is not null) {
            obj["key"] = StateChannelRefJsonConverter.ToNode(resolved.Key);
        }
        return obj;
    }
    private static JsonObject LowerSchedule(ScheduleStatementNode schedule, DocumentScope scope, JsonObject? ruleObj = null) {
        var resolved = ResolveEffectTarget(scope: scope, target: schedule.Target);
        var obj = new JsonObject {
            ["$type"] = "scheduleState",
            ["state"] = resolved.State,
            ["delaySeconds"] = LowerExpression(expr: schedule.Delay, fieldKey: "delaySeconds", scope: scope),
        };

        if (resolved.Key is not null) {
            obj["key"] = StateChannelRefJsonConverter.ToNode(resolved.Key);
        }
        return obj;
    }

    // The cell an effect writes. State is the document's spelling of the row: a pool field's structural reference,
    // or the name a declared family's member or a live row position resolves to. Row is that row as a name, for
    // reading what the document declares about it; Key is the bound cell key, when the target has one.
    private readonly record struct EffectTarget(JsonNode State, string Row, StateChannelRef? Key);

    // Every effect that addresses one cell resolves its target here, so an assignment, a removal and a schedule
    // agree on what a target spelling means and refuse the same targets.
    private static EffectTarget ResolveEffectTarget(RowRefNode target, DocumentScope scope) {
        // A row named by a binding that holds a name (a template parameter, a loop variable) is that row, as the same
        // name read in an expression is.
        if (!PoolBindings(scope: scope).Names.Contains(item: target.Name) && IdentifierSpelling.IsName(text: target.Name) &&
            scope.TryReadBinding(target.Name, out var boundRow) && (boundRow is JsonValue rowName) && rowName.TryGetValue<string>(value: out var named) &&
            !scope.TryRefuseRead(name: target.Name, span: target.Span)) {
            target = target with { Name = named };
        }
        if (GetOrCreateDerivedState(scope: scope).ContainsKey(key: target.Name)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue,
                message: $"Derived state '{target.Name}' is read-only; assign to its source row", span: target.Span);
        }
        if ((target.Operand is { } operand) && !GetOrCreateStateFamilies(scope: scope).ContainsKey(key: target.Name)) {
            var program = BindOperand(operand: operand, scope: scope);

            if (program.Instructions is [{ Payload: InstructionPayload.State state }]) {
                return new EffectTarget(
                    Key: state.Key,
                    Row: state.Name.Spelling,
                    State: StateChannelRefJsonConverter.ToNode(value: state.Name)
                );
            }
        }
        // A computed key is spelled first, exactly as the same atom in a read is, and the target is that key: a name
        // the bare form cannot carry comes back backquoted, and the key is the name inside the quotes.
        if (target.KeyAtom is { } atom) {
            var spelled = Puck.Transpiler.Lowering.DocumentLowering.SpliceAtoms(
                operand: Puck.Transpiler.Parsing.PuckParser.CreateOperand(
                    expression: atom,
                    form: DocumentValueForm.Expression
                ),
                scope: scope
            );

            target = (target with {
                Key = (((spelled.Length >= 2) && (spelled[0] == '`') && (spelled[^1] == '`'))
                    ? spelled[1..^1]
                    : spelled
                ),
                KeyAtom = null,
            });
        }

        var written = ((target.Key is null) ? target.Name : $"{target.Name}[{target.Key}]");

        if ((target.Key is not null) && PoolBindings(scope: scope).Names.Contains(item: target.Name)) {
            return new EffectTarget(
                Key: null,
                Row: QualifiedName.Parse(text: target.Name).Append(member: target.Key).ToString(),
                State: StateChannelRefJsonConverter.ToNode(value: StateChannelRef.OfBindingField(binding: target.Name, field: target.Key))
            );
        }
        // A row a module instance of this scope declares, written `alias.name`.
        if (target.FieldAccess && (target.Key is { } member) && scope.TryQualify(qualified: out var instanceRow, reference: QualifiedName.Parse(text: target.Name).Append(member: member).ToString())) {
            return new EffectTarget(Key: null, Row: instanceRow, State: JsonValue.Create(value: instanceRow));
        }
        if (target.FieldAccess && (target.Key?.Contains(value: '.') == true)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse,
                message: DiagnosticText.Compose(
                    fix: "Write 'alias.row' for a module instance's row, or 'binding.field' for a pool field",
                    problem: $"'{target.Name}.{target.Key}' names no module instance's row, and a pool field is read with exactly one dot"
                ), span: target.Span);
            return new EffectTarget(Key: null, Row: target.Name, State: JsonValue.Create(value: target.Name));
        }
        if (TryStaticPoolField(reference: out var staticField, scope: scope, text: written)) {
            return new EffectTarget(Key: null, Row: written, State: StateChannelRefJsonConverter.ToNode(value: staticField));
        }

        var expressionKey = (target.Key?.StartsWith(comparisonType: StringComparison.Ordinal, value: RuleFacts.ExpressionKeyPrefix) == true);
        var referenceText = (expressionKey ? target.Name : written);
        var resolved = BindRowReference(scope: scope, span: target.Span, text: referenceText);
        var row = target.Name;
        var key = target.Key;

        // A live row position stays one spelling, whatever it resolved from: the rule compiler selects the row from
        // it and the remainder, if any, is the cell key inside that row.
        if (TryLiveRowHead(head: out var liveHead, key: out var liveKey, scope: scope, text: resolved)) {
            row = liveHead;
            if (!expressionKey) {
                key = liveKey;
            }
        } else if (resolved != referenceText) {
            var open = resolved.IndexOf(value: '[');
            var close = resolved.LastIndexOf(value: ']');

            row = ((open < 0) ? resolved : resolved[..open]);
            if (!expressionKey) {
                key = ((open < 0) ? null : ((close > open) ? resolved[(open + 1)..close] : resolved[(open + 1)..]));
            }
        }
        if ((row.Length >= 2) && (row[0] == '`') && (row[^1] == '`')) {
            row = row[1..^1];
        }

        return new EffectTarget(
            Key: ((key is null) ? null : BindTargetKey(key: key, scope: scope, span: target.Span)),
            Row: row,
            State: StateChannelRefJsonConverter.ToNode(StateChannelRef.Parse(row))
        );
    }
    // The row a whole-row effect names (`push`, `draw`, `deal`, `shuffle`): resolved as every effect target is, and
    // refused when it addresses one cell, which such an effect has no use for.
    private static JsonNode ResolveEffectRow(RowRefNode target, DocumentScope scope, string effect) {
        var resolved = ResolveEffectTarget(scope: scope, target: target);

        if (resolved.Key is not null) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.RowReferenceExpected,
                message: $"'{effect}' names a whole row, and '{resolved.Row}[{resolved.Key}]' names one cell of '{resolved.Row}'",
                span: target.Span
            );
        }
        return resolved.State;
    }
    // The pool a `claim` or a `for each` names: a binding that holds a name (a template parameter, a loop variable)
    // is that pool, as the same name is the row it holds in every other effect.
    private static string ResolvePoolName(string name, DocumentScope scope, SourceSpan span) => ((
        !PoolBindings(scope: scope).Names.Contains(item: name) &&
        scope.TryReadBinding(name, out var bound) && (bound is JsonValue value) && value.TryGetValue<string>(value: out var named) &&
        !scope.TryRefuseRead(name: name, span: span)
    ) ? named : name);
    private static JsonObject LowerTransaction(TransactionStatementNode transaction, DocumentScope scope, string pointer, JsonObject? ruleObj = null) {
        var obj = new JsonObject {
            ["$type"] = "transaction",
            ["effects"] = LowerEffectList(
                pointer: DocumentJsonPointer.Child(name: "effects", pointer: pointer),
                ruleObj: ruleObj,
                scope: scope,
                statements: transaction.MainEffects
            ),
        };

        if (transaction.OnFailureEffects is { } onFailure) {
            // The `onFailure` block's own node is the array: its refusals name the array, never one element.
            scope.SourceMap?.Register(
                jsonPointer: DocumentJsonPointer.Child(name: "onFailure", pointer: pointer),
                span: (transaction.OnFailureSpan ?? transaction.Span)
            );
            obj["onFailure"] = LowerEffectList(
                pointer: DocumentJsonPointer.Child(name: "onFailure", pointer: pointer),
                ruleObj: ruleObj,
                scope: scope,
                statements: onFailure
            );
        }
        return obj;
    }
}
