using System.Collections.Immutable;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.State;
using Puck.Transpiler.Diagnostics;
using Syntax = Puck.State.ExpressionSpelling;

namespace Puck.Transpiler.Lowering;

public static partial class DocumentLowering {
    // The placeholders a document receives for refused reads (IsRefusedRead), each its own node.
    [SideTable(reason: "marks the placeholder nodes a document receives for refused reads")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonNode, object> RefusedNodes = new();

    /// <summary>Whether a document received the placeholder for an already reported failure in place of a value.</summary>
    /// <param name="value">The node.</param>
    /// <returns><see langword="true"/> for the placeholder.</returns>
    public static bool IsRefusedRead(JsonNode? value) => ((value is not null) && RefusedNodes.TryGetValue(key: value, value: out _));
    /// <summary>Lowers one expression to the JSON a document receives: its value (<see cref="PlaceValue"/>), charged
    /// for what it expands to, written as a node the caller owns.</summary>
    /// <param name="expr">The expression to lower.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The enclosing JSON key this expression fills (<see cref="PlaceValue"/>).</param>
    /// <param name="form">The vocabulary's operand form when the expression fills a classified position.</param>
    /// <returns>The node, or <see langword="null"/> for a null literal or an unrecognized expression.</returns>
    public static JsonNode? LowerValue(ExpressionNode expr, DocumentScope scope, string? fieldKey = null, DocumentValueForm form = DocumentValueForm.Unclassified) =>
        Write(value: PlaceValue(expr: expr, fieldKey: fieldKey, form: form, scope: scope));
    /// <summary>Lowers one member of an object or a call to the JSON a document receives (<see cref="PlaceMember"/>).</summary>
    /// <param name="holder">The position of the object or call holding the member.</param>
    /// <param name="holderName">The call's name, or <see langword="null"/> for an object.</param>
    /// <param name="memberName">The member's name.</param>
    /// <param name="value">The authored value.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="sourcePointer">An exact authored value pointer to map, or null when the caller maps a semantic construct separately.</param>
    /// <param name="sourceIndexOffset">The final start index when this property's array appends to an existing array.</param>
    /// <returns>The node.</returns>
    public static JsonNode? LowerMember(object? holder, string? holderName, string memberName, ExpressionNode value, string? fieldKey, DocumentScope scope, string? sourcePointer = null, int sourceIndexOffset = 0) =>
        Write(value: PlaceMember(fieldKey: fieldKey, holder: holder, holderName: holderName, memberName: memberName, scope: scope, sourceIndexOffset: sourceIndexOffset, sourcePointer: sourcePointer, value: value));
    /// <summary>Writes a placed value as the JSON a document receives: a new node, or the refusal's placeholder for a
    /// refused read's (<see cref="IsRefusedRead(JsonNode?)"/>).</summary>
    /// <param name="value">The value.</param>
    /// <returns>The node.</returns>
    public static JsonNode? Write(DocumentValue? value) {
        if (!IsRefusedRead(value: value)) { return value?.ToNode(); }

        var placeholder = JsonValue.Create(value: 0L);

        RefusedNodes.AddOrUpdate(key: placeholder, value: placeholder);
        return placeholder;
    }
    /// <summary>Lowers an expression to the JSON a place of <paramref name="kind"/> receives, as
    /// <see cref="LowerInKind(ExpressionNode, DocumentScope, CellKind, string?, DocumentValue?)"/> places its value:
    /// <paramref name="lowered"/>, the JSON the expression already lowered to, when it has no arithmetic to fold.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="kind">The place's kind.</param>
    /// <param name="lowered">The JSON the expression lowered to, or <see langword="null"/> to lower it here.</param>
    /// <param name="fieldKey">The destination field used to validate units.</param>
    /// <returns>The node.</returns>
    public static JsonNode? LowerNodeInKind(ExpressionNode expr, DocumentScope scope, CellKind kind, JsonNode? lowered, string? fieldKey = null) {
        ArgumentNullException.ThrowIfNull(argument: expr);
        ArgumentNullException.ThrowIfNull(argument: scope);

        if ((expr is LiteralExpressionNode or UnitAnnotationNode) || (ClosedArithmetic(expr: expr, scope: scope) is not { } closed) || (Syntax.Ungrouped(node: closed) is Syntax.Literal)) {
            return (lowered ?? LowerValue(expr: expr, fieldKey: fieldKey, scope: scope));
        }
        if (FoldInKind(kind: kind, program: closed, scope: scope, span: expr.Span) is { } folded) { return Write(value: folded); }
        scope.Diagnostics.MarkRefused(span: expr.Span);
        return Write(value: RefusedRead());
    }
    /// <summary>Reads a document's node as a truth value, as <see cref="IsTruthy(DocumentValue?)"/> reads a value.</summary>
    /// <param name="node">The node.</param>
    /// <returns><see langword="true"/> when the node reads as true.</returns>
    public static bool IsTruthy(JsonNode? node) => ((node is JsonValue scalar) ? IsTruthy(node: DocumentPrimitive.View(value: scalar)) : (node is not null));
    /// <summary>Reads a document's node as an object key, as <see cref="KeyText(DocumentValue?)"/> reads a value.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The key text, or <see langword="null"/> when the node cannot key an object.</returns>
    public static string? KeyText(JsonNode? node) => ((node is JsonValue scalar) ? KeyText(node: DocumentPrimitive.View(value: scalar)) : null);
    /// <summary>Reads a document's number whatever JSON numeric kind it landed as, as
    /// <see cref="TryReadNumber(DocumentValue?, out double)"/> reads a value.</summary>
    /// <param name="node">The node.</param>
    /// <param name="number">The value read, or zero.</param>
    /// <returns><see langword="true"/> when the node held a number.</returns>
    public static bool TryReadNumber(JsonNode? node, out double number) {
        number = 0d;
        return ((node is JsonValue scalar) && TryReadNumber(node: DocumentPrimitive.View(value: scalar), number: out number));
    }
    /// <summary>Writes a lowered value into a section, extending rather than replacing when both the value and
    /// what is already there are arrays.</summary>
    /// <param name="target">The object the section belongs to.</param>
    /// <param name="key">The section name.</param>
    /// <param name="value">The lowered value.</param>
    /// <remarks>A section's array is built in statement order: a sugar block appends one row and a property
    /// carrying an array appends its rows, so the two compose instead of the later one erasing the earlier.
    /// Assigning over a statement-built array is how rows went missing with no diagnostic.</remarks>
    public static void AssignOrExtend(JsonObject target, string key, JsonNode? value) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(key);

        if (
            (target[key] is JsonArray existing) &&
            (value is JsonArray addition)
        ) {
            var items = addition.ToList();

            addition.Clear();

            foreach (var item in items) {
                existing.AppendNode(item: item);
            }

            return;
        }

        target[key] = value;
    }
    /// <summary>Writes a member the document's author wrote, composing with what an earlier statement already wrote
    /// there instead of replacing it.</summary>
    /// <param name="target">The object the member belongs to.</param>
    /// <param name="key">The member name.</param>
    /// <param name="value">The lowered value.</param>
    /// <param name="scope">The scope that reports the refusal.</param>
    /// <param name="span">Where the later writing stands.</param>
    /// <remarks>This is the one rule for a member written twice, whatever spelled it (a property, a block, a section
    /// block): two arrays append, two objects merge member by member under the same rule, and anything else is
    /// <see cref="PuckDiagnosticCodes.RepeatedMember"/> at the later writing, because one of the two would otherwise
    /// vanish without a trace.</remarks>
    public static void AssignMember(JsonObject target, string key, JsonNode? value, DocumentScope scope, SourceSpan span) =>
        AssignMember(
            key: key,
            path: key,
            scope: scope,
            sourcePath: scope?.SourcePath,
            span: span,
            target: target,
            value: value
        );
    /// <summary>Writes every member of <paramref name="incoming"/> into <paramref name="target"/> as each was written into
    /// <paramref name="incoming"/>, composing with what <paramref name="target"/> already holds (<see cref="AssignMember(JsonObject, string, JsonNode?, DocumentScope, SourceSpan)"/>):
    /// an array extends, an object merges member by member, and a member assigned twice is reported where it was
    /// written. A member written in place rather than assigned replaces what it finds, unless both are collections.
    /// <paramref name="incoming"/> is left empty.</summary>
    /// <param name="target">The object the members land in.</param>
    /// <param name="incoming">The object holding them, such as a template body's overlay.</param>
    /// <param name="scope">The lowering scope.</param>
    public static void AssignMembers(JsonObject target, JsonObject incoming, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(incoming);
        ArgumentNullException.ThrowIfNull(scope);
        var incomingOrigins = MemberOrigins(scope: scope).GetValueOrDefault(key: incoming);

        foreach (var (name, member) in incoming.ToList()) {
            _ = incoming.Remove(propertyName: name);
            if ((incomingOrigins is not null) && incomingOrigins.TryGetValue(key: name, value: out var recorded)) {
                AssignMember(key: name, path: name, scope: scope, sourcePath: recorded.SourcePath, span: recorded.Span, target: target, value: member);
            } else if (((target[name], member) is (JsonArray, JsonArray) or (JsonObject, JsonObject)) || !target.ContainsKey(propertyName: name)) {
                AssignMember(key: name, path: name, scope: scope, sourcePath: scope.SourcePath, span: SourceSpan.None, target: target, value: member);
            } else {
                target[name] = member;
            }
        }
        DocumentKeptEvaluations.NoteMergedMembers(source: incoming);
    }

    // Origins belong to the objects written by lowering. The kept door copies those reachable from its overlay.
    internal static Dictionary<JsonObject, Dictionary<string, (string? SourcePath, SourceSpan Span)>> MemberOrigins(DocumentScope scope) {
        if (MemberOriginsAnnotation.Read(scope: scope) is { } origins) {
            return origins;
        }
        origins = new(comparer: ReferenceEqualityComparer.Instance);
        MemberOriginsAnnotation.Set(scope: scope, value: origins);
        return origins;
    }

    private static void AssignMember(JsonObject target, string key, string path, JsonNode? value, DocumentScope scope, SourceSpan span, string? sourcePath) {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(scope);

        var origins = MemberOrigins(scope: scope);

        if (!target.ContainsKey(propertyName: key)) {
            DocumentKeptEvaluations.NoteMemberOrigin(scope: scope, target: target);
            target[key] = value;
            if (!origins.TryGetValue(key: target, value: out var members)) {
                members = new Dictionary<string, (string? SourcePath, SourceSpan Span)>(comparer: StringComparer.Ordinal);
                if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofInsertion(key: target, table: origins); }
                origins[target] = members;
            }
            if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofAssignment(key: key, table: members); }
            members[key] = (sourcePath, span);

            return;
        }

        switch (target[key], value) {
            case (JsonArray existingArray, JsonArray addition):
                AssignOrExtend(
                    key: key,
                    target: target,
                    value: addition
                );

                break;

            case (JsonObject existingObject, JsonObject incoming): {
                    var incomingOrigins = origins.GetValueOrDefault(key: incoming);

                    foreach (var (name, member) in incoming.ToList()) {
                        _ = incoming.Remove(propertyName: name);
                        var (memberSourcePath, memberSpan) = (((incomingOrigins is not null) && incomingOrigins.TryGetValue(key: name, value: out var recorded))
                            ? recorded
                            : (sourcePath, span));

                        AssignMember(
                            key: name,
                            path: $"{path}.{name}",
                            scope: scope,
                            sourcePath: memberSourcePath,
                            span: memberSpan,
                            target: existingObject,
                            value: member
                        );
                    }
                    DocumentKeptEvaluations.NoteMergedMembers(source: incoming);

                    break;
                }

            default: {
                    DiagnosticRelated? earlierLink = null;

                    if (origins.TryGetValue(key: target, value: out var existingMembers) && existingMembers.TryGetValue(key: key, value: out var earlier) && (earlier.Span.Line > 0)) {
                        earlierLink = new DiagnosticRelated(
                            Message: $"'{path}' was first written here.",
                            SourcePath: earlier.SourcePath,
                            Span: earlier.Span
                        );
                    }
                    scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                        code: PuckDiagnosticCodes.RepeatedMember,
                        message: DiagnosticText.Compose(
                            fix: "Write each member once, or merge the two writings into one",
                            problem: $"'{path}' is written more than once, and the later writing would silently replace the earlier one"
                        ),
                        span: span
                    ) with {
                        Related = earlierLink,
                        SourcePath = sourcePath,
                    });

                    break;
                }
        }
    }

    [ThreadStatic]
    private static KeyValuePair<string, JsonNode?>[]? MemberSortScratch;

    /// <summary>Canonicalizes a JSON node in place. Every object puts its <c>$type</c> discriminator first and sorts
    /// its other properties ordinally. Arrays keep their order and numbers take their canonical spelling
    /// (<see cref="DocumentNumberSpelling.Canonical"/>).</summary>
    /// <param name="node">The node to canonicalize; the caller owns it, and it is reordered where it stands.</param>
    /// <returns><paramref name="node"/> itself, its canonical number when it is a bare number, or
    /// <see langword="null"/> when the input was null.</returns>
    /// <remarks>The document being canonicalized is the lowering's own output, so it is reordered rather than
    /// rebuilt: rebuilding it copied every node of a document that is discarded the moment the copy exists. An
    /// object already in order is left untouched, and only a number whose spelling changes is replaced.</remarks>
    public static JsonNode? Canonicalize(JsonNode? node) {
        switch (node) {
            case JsonObject obj:
                if (!IsSorted(obj: obj)) {
                    var entries = ((obj.Count <= 64)
                        ? (MemberSortScratch ??= new KeyValuePair<string, JsonNode?>[64]).AsSpan(start: 0, length: obj.Count)
                        : new KeyValuePair<string, JsonNode?>[obj.Count]);

                    for (var index = 0; (index < entries.Length); index++) {
                        entries[index] = obj.GetAt(index: index);
                    }
                    entries.Sort(comparison: static (left, right) => CompareMembers(left: left.Key, right: right.Key));
                    obj.Clear();
                    foreach (var entry in entries) {
                        obj.Add(property: entry);
                    }
                    entries.Clear();
                }
                for (var index = 0; (index < obj.Count); index++) {
                    var member = obj.GetAt(index: index).Value;

                    if ((Canonicalize(node: member) is var canonical) && !ReferenceEquals(objA: canonical, objB: member)) {
                        obj.SetAt(index: index, value: canonical);
                    }
                }

                return obj;

            case JsonArray arr:
                for (var index = 0; (index < arr.Count); index++) {
                    var element = arr[index];

                    if ((Canonicalize(node: element) is var canonical) && !ReferenceEquals(objA: canonical, objB: element)) {
                        arr[index] = canonical;
                    }
                }

                return arr;

            default:
                return DocumentNumberSpelling.Canonical(node: node);
        }

        static bool IsSorted(JsonObject obj) {
            for (var index = 1; (index < obj.Count); index++) {
                if (CompareMembers(left: obj.GetAt(index: (index - 1)).Key, right: obj.GetAt(index: index).Key) > 0) {
                    return false;
                }
            }

            return true;
        }

        static int CompareMembers(string left, string right) {
            var metadataOrder = (right == "$type").CompareTo(value: (left == "$type"));

            return ((metadataOrder != 0) ? metadataOrder : string.CompareOrdinal(strA: left, strB: right));
        }
    }
}
