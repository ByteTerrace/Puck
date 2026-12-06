using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    internal sealed record RuleScopeContext(
        string Prefix,
        JsonObject? Gate,
        IReadOnlyList<JsonObject>? Locals,
        IReadOnlyDictionary<string, JsonNode?>? Properties
    );

    /// <summary>Folds a rule scope or group body's shared <c>local</c>, <c>when</c> and property statements into the
    /// context its member rules lower under.</summary>
    private static RuleScopeContext LowerScopeHeader(
        IReadOnlyList<(StatementNode Statement, DocumentScope Scope)> expanded,
        string prefix,
        PredicateNode? headerWhen,
        DocumentScope scope,
        RuleScopeContext? parentContext
    ) {
        RefuseLateLocals(statements: expanded, scope: scope, afterGate: false);

        var localNames = new HashSet<string>(comparer: StringComparer.Ordinal);
        var declaredLocals = new HashSet<string>(comparer: StringComparer.Ordinal);
        var localsList = new List<JsonObject>();

        if (parentContext?.Locals is { Count: > 0 } parentLocals) {
            foreach (var l in parentLocals) {
                if (l["name"]?.ToString() is { Length: > 0 } inheritedName) {
                    _ = localNames.Add(item: inheritedName);
                    _ = declaredLocals.Add(item: inheritedName);
                }
                localsList.Add(item: ((JsonObject)l.DeepClone()));
            }
        }
        foreach (var (stmt, stmtScope) in expanded) {
            if (stmt is LocalStatementNode declared) {
                _ = localNames.Add(item: DocumentLowering.ResolveLocalName(local: declared, scope: stmtScope));
            }
        }

        var props = new Dictionary<string, JsonNode?>(comparer: StringComparer.Ordinal);

        if (parentContext?.Properties is { Count: > 0 } parentProps) {
            foreach (var (k, v) in parentProps) {
                props[k] = v?.DeepClone();
            }
        }

        var combinedGate = (parentContext?.Gate?.DeepClone() as JsonObject);

        using (ExpressionSpelling.WithLocals(locals: localNames)) {
            foreach (var (stmt, stmtScope) in expanded) {
                if (stmt is LocalStatementNode localStmt) {
                    using var origin = stmtScope.EnterOrigin();
                    var localName = DocumentLowering.ResolveLocalName(local: localStmt, scope: stmtScope);

                    RefuseForwardLocalReferences(
                        allLocals: localNames,
                        declaredSoFar: declaredLocals,
                        local: localStmt,
                        localName: localName,
                        scope: stmtScope
                    );
                    localsList.Add(item: LowerLocal(local: localStmt, scope: stmtScope));
                    _ = declaredLocals.Add(item: localName);
                }
            }

            if (headerWhen is not null) {
                var headerGate = LowerPredicate(node: headerWhen, scope: scope);

                if (!IsAlways(gate: headerGate)) {
                    combinedGate = CombineGates(existing: combinedGate, newGate: headerGate);
                }
            }

            foreach (var (stmt, stmtScope) in expanded) {
                using var origin = stmtScope.EnterOrigin();

                switch (stmt) {
                    case WhenStatementNode whenStmt: {
                            var bodyGate = LowerPredicate(node: whenStmt.Predicate, scope: stmtScope);

                            if (!IsAlways(gate: bodyGate)) {
                                combinedGate = CombineGates(existing: combinedGate, newGate: bodyGate);
                            }
                            break;
                        }

                    case PropertyNode propNode:
                        props[propNode.Name] = LowerModelMember(
                            holder: typeof(WorldRule),
                            property: ZoneTableLiteral(property: propNode, scope: stmtScope),
                            scope: stmtScope
                        );
                        break;
                }
            }
        }

        return new RuleScopeContext(
            Locals: ((localsList.Count > 0) ? localsList : null),
            Gate: combinedGate,
            Prefix: prefix,
            Properties: ((props.Count > 0) ? props : null)
        );
    }

    private static void LowerRuleScope(
        JsonObject parent,
        RuleScopeNode scopeNode,
        DocumentScope scope,
        RuleScopeContext? parentContext = null
    ) {
        var scopeName = DocumentLowering.ResolveName(
            nameExpression: scopeNode.NameExpression,
            scope: scope,
            written: scopeNode.Name
        );

        RefuseReservedScopedName(
            name: scopeName,
            prefix: parentContext?.Prefix,
            scope: scope,
            span: scopeNode.Span
        );

        var prefix = PrefixedName(
            name: scopeName,
            prefix: parentContext?.Prefix,
            scope: scope
        );

        var expanded = DocumentLowering.ExpandBody(
            statements: scopeNode.Statements,
            scope: scope,
            inRuleBody: false
        ).ToList();

        var currentContext = LowerScopeHeader(
            expanded: expanded,
            headerWhen: scopeNode.HeaderWhen?.Predicate,
            parentContext: parentContext,
            prefix: prefix,
            scope: scope
        );

        foreach (var (stmt, stmtScope) in expanded) {
            using var origin = stmtScope.EnterOrigin();

            switch (stmt) {
                case WhenStatementNode:
                case LocalStatementNode:
                case PropertyNode:
                    break;

                case RuleBlockNode childRule:
                    LowerRuleBlock(
                        parent: parent,
                        rule: childRule,
                        scope: stmtScope,
                        scopeContext: currentContext
                    );
                    break;

                case RuleScopeNode nestedScope:
                    LowerRuleScope(
                        parent: parent,
                        parentContext: currentContext,
                        scope: stmtScope,
                        scopeNode: nestedScope
                    );
                    break;

                case StabilizeGroupNode stabilizeGroup:
                    LowerStabilizeGroup(
                        parent: parent,
                        parentContext: currentContext,
                        scope: stmtScope,
                        stabilizeNode: stabilizeGroup
                    );
                    break;

                case WorkflowNode workflow:
                    LowerWorkflow(
                        parent: parent,
                        parentContext: currentContext,
                        scope: stmtScope,
                        workflowNode: workflow
                    );
                    break;

                default:
                    ReportUnrecognizedSectionStatement(
                        admitted: "'when', 'local', rule properties, 'rule', nested 'rules', 'stabilize' and 'workflow' blocks",
                        scope: stmtScope,
                        section: "rules",
                        stmt: stmt
                    );
                    break;
            }
        }
    }

    // Conjunction is associative, so both sides are spliced flat: a scope gate over a member's own `and` chain is
    // `all[scope, A, B]`, never `all[scope, all[A, B]]`. Nesting would price the same work as two gates.
    internal static JsonObject? CombineGates(JsonObject? existing, JsonObject? newGate) {
        if (existing is null) {
            return newGate;
        }
        if (newGate is null) {
            return existing;
        }

        if ((existing["$type"]?.ToString() == "all") && (existing["predicates"] is JsonArray arr)) {
            AppendConjuncts(gate: newGate, into: arr);
            return existing;
        }

        var newAll = new JsonArray();

        AppendConjuncts(gate: existing, into: newAll);
        AppendConjuncts(gate: newGate, into: newAll);
        return new JsonObject {
            ["$type"] = "all",
            ["predicates"] = newAll,
        };
    }

    private static void AppendConjuncts(JsonArray into, JsonObject gate) {
        if ((gate["$type"]?.ToString() == "all") && (gate["predicates"] is JsonArray conjuncts)) {
            foreach (var conjunct in conjuncts) {
                into.AppendNode(item: conjunct?.DeepClone());
            }

            return;
        }

        into.AppendNode(item: gate.DeepClone());
    }
}
