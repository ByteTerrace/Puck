using Puck.Assets.Documents;
using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.World.Transpiler.Lowering;

public static partial class WorldDocumentEmitter {
    /// <summary>Lowers a <c>stabilize</c> group into a fixpoint entry of the document's <c>ruleGroups</c> array and
    /// its member rules into <c>rules</c>.</summary>
    /// <remarks>The body is a rule scope: its <c>when</c>, <c>local</c> and property statements apply to every member,
    /// and each <c>rule</c> block becomes one member named <c>&lt;group&gt;$&lt;rule&gt;</c>. <c>maxPasses(N)</c> is
    /// the pass ceiling whose breach is a counted refusal; <c>until</c> arms the group while its gate reads false, so
    /// it lowers to the gate's negation.</remarks>
    private static void LowerStabilizeGroup(
        JsonObject parent,
        StabilizeGroupNode stabilizeNode,
        DocumentScope scope,
        RuleScopeContext? parentContext = null
    ) {
        var resolvedGroupName = DocumentLowering.ResolveName(
            nameExpression: stabilizeNode.NameExpression,
            scope: scope,
            written: stabilizeNode.Name
        );

        RefuseReservedScopedName(
            name: resolvedGroupName,
            prefix: parentContext?.Prefix,
            scope: scope,
            span: stabilizeNode.Span
        );

        var groupName = PrefixedName(
            name: resolvedGroupName,
            prefix: parentContext?.Prefix,
            scope: scope
        );

        if (string.IsNullOrEmpty(value: groupName)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.RuleGroupShapeInadmissible,
                message: "a stabilize group needs a name; the group's name is what its refusals and its checkpoint progress are counted under.",
                span: stabilizeNode.Span
            );

            return;
        }

        var expanded = DocumentLowering.ExpandBody(
            statements: stabilizeNode.Statements,
            scope: scope,
            inRuleBody: false
        ).ToList();

        var context = LowerScopeHeader(
            expanded: expanded,
            headerWhen: null,
            parentContext: parentContext,
            prefix: groupName,
            scope: scope
        );
        var steps = new JsonArray();

        foreach (var (stmt, stmtScope) in expanded) {
            using var origin = stmtScope.EnterOrigin();

            switch (stmt) {
                case WhenStatementNode:
                case LocalStatementNode:
                case PropertyNode:
                    break;

                case RuleBlockNode member: {
                        // A member's name is whatever the rule lowering resolves it to, so an interpolated name reaches
                        // the step rather than the empty string the header wrote.
                        var memberName = (DocumentLowering.ResolveRuleName(
                            rule: member,
                            scope: stmtScope
                        ) ?? member.Name);

                        LowerRuleBlock(
                            parent: parent,
                            rule: member,
                            scope: stmtScope,
                            scopeContext: context
                        );
                        steps.AppendNode(item: new JsonObject {
                            ["rule"] = JsonValue.Create(value: PrefixedName(
                                name: memberName,
                                prefix: groupName,
                                scope: scope
                            )),
                        });
                        break;
                    }

                default:
                    ReportUnrecognizedSectionStatement(
                        admitted: "'when', 'local', rule properties and 'rule' blocks",
                        scope: stmtScope,
                        section: "stabilize",
                        stmt: stmt
                    );
                    break;
            }
        }

        if (steps.Count == 0) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.RuleGroupShapeInadmissible,
                message: $"stabilize group '{groupName}' declares no rule; write at least one `rule` block in its body, or drop the group.",
                span: stabilizeNode.Span
            );

            return;
        }

        var group = new JsonObject {
            ["name"] = JsonValue.Create(value: groupName),
            ["shape"] = JsonValue.Create(value: "Fixpoint"),
            ["steps"] = steps,
        };

        if (stabilizeNode.Undo is { } undo) {
            group["undo"] = LowerExpression(expr: undo, fieldKey: "undo", scope: scope);
        }

        if (stabilizeNode.MaxPasses is { } passesExpr) {
            var passes = EvaluateGroupPasses(
                expression: passesExpr,
                name: groupName,
                scope: scope,
                span: stabilizeNode.Span
            );

            if (passes <= 0) {
                return;
            }

            group["passes"] = JsonValue.Create(value: passes);
        }
        if (stabilizeNode.UntilCondition is { } until) {
            group["trigger"] = new JsonObject {
                ["$type"] = JsonValue.Create(value: "not"),
                ["predicate"] = LowerPredicate(
                    node: until,
                    scope: scope
                ),
            };
        }

        AppendRuleGroup(
            group: group,
            parent: parent,
            scope: scope,
            span: stabilizeNode.Span
        );
    }
    /// <summary>Appends one lowered group to the document's <c>ruleGroups</c> array, creating it on first use, and
    /// registers the entry's own pointer so a refusal about the group names the line that declared it.</summary>
    /// <param name="parent">The document object the group belongs to.</param>
    /// <param name="group">The lowered group.</param>
    /// <param name="scope">The document scope whose source map the pointer is registered in.</param>
    /// <param name="span">The span of the <c>stabilize</c> or <c>workflow</c> statement that declared it.</param>
    private static void AppendRuleGroup(JsonObject parent, JsonObject group, DocumentScope scope, SourceSpan span) {
        if (parent["ruleGroups"] is not JsonArray groups) {
            groups = [];
            parent["ruleGroups"] = groups;
        }

        scope.SourceMap?.Register(
            jsonPointer: DocumentJsonPointer.Child(index: groups.Count, pointer: DocumentJsonPointer.Child(name: "ruleGroups", pointer: scope.CurrentPointer)),
            span: span
        );
        groups.AppendNode(item: group);
    }
    /// <summary>Joins a scope prefix to a name the way a rule scope names what it holds: the generated
    /// <c>prefix$name</c> (<see cref="GeneratedName.Append"/>), which no author-written rule or group can spell.</summary>
    /// <param name="prefix">The enclosing prefix, or <see langword="null"/>/empty for none.</param>
    /// <param name="name">The name being prefixed. One carrying <c>$</c> is refused where it was written
    /// (<see cref="RefuseReservedScopedName"/>) and is returned unjoined.</param>
    /// <param name="scope">The document scope, which records the joined name as one this compilation generated.</param>
    /// <returns>The joined name.</returns>
    private static string PrefixedName(string? prefix, string name, DocumentScope scope) => ((string.IsNullOrEmpty(value: prefix) || name.Contains(value: GeneratedName.Joiner))
        ? name
        : (string.IsNullOrEmpty(value: name)
            ? prefix
            : Generated(
                name: GeneratedName.Append(
                name: prefix,
                part: name
            ),
                scope: scope
            ))
    );
    /// <summary>Reports PUCK113 for a rule, scope or group name the author wrote in the spelling Puck reserves for
    /// the names it generates: a <c>$</c> inside it, or, beneath a scope, a <c>$</c> anywhere, since the scope joins
    /// its own name to it with one. A name refused here is refused once: the document-wide check that follows
    /// lowering passes over it.</summary>
    /// <param name="name">The name as written.</param>
    /// <param name="prefix">The enclosing scope's prefix, or <see langword="null"/>/empty at the top level.</param>
    /// <param name="scope">The document scope.</param>
    /// <param name="span">The span that wrote the name.</param>
    private static void RefuseReservedScopedName(string name, string? prefix, DocumentScope scope, SourceSpan span) {
        if (GeneratedName.TryValidateAuthored(
            name: name,
            reason: out var reason
        )) {
            if (string.IsNullOrEmpty(value: prefix) || !name.Contains(value: GeneratedName.Joiner)) {
                return;
            }

            reason = $"'{name}' carries '{GeneratedName.Joiner}', which the enclosing scope '{prefix}' would join its own name to it with; write a name without '{GeneratedName.Joiner}'";
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.GeneratedNameReserved,
            message: reason,
            span: span
        );
        _ = GetOrCreateGeneratedNames(scope: scope).Add(item: name);
    }
    /// <summary>Evaluates a group's authored pass ceiling at compile time.</summary>
    /// <param name="expression">The authored ceiling.</param>
    /// <param name="name">The group's name, for the refusal.</param>
    /// <param name="span">The group's span, for the refusal.</param>
    /// <param name="scope">The document scope.</param>
    /// <returns>The ceiling, or <c>0</c> when it was refused.</returns>
    private static int EvaluateGroupPasses(ExpressionNode expression, string name, SourceSpan span, DocumentScope scope) {
        var evaluated = DocumentLowering.LowerValue(
            expr: expression,
            scope: scope
        );

        if (
            (evaluated is JsonValue value) &&
            DocumentNumbers.TryInteger(
                node: value,
                number: out var parsed
            ) &&
            (parsed >= 1) &&
            (parsed <= int.MaxValue)
        ) {
            return ((int)parsed);
        }

        scope.Diagnostics.ReportError(
            code: PuckDiagnosticCodes.RuleGroupShapeInadmissible,
            message: $"stabilize group '{name}' declares maxPasses '{evaluated}', which must evaluate to a positive integer at compile time.",
            span: span
        );

        return 0;
    }
}
