using System.Globalization;
using Puck.Assets.Documents;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Lowering;

// The one member read. Every spelling of a read through a compile-time value (a dotted name `o.a.b`, a member access
// `rows[0].y`, an index `o["a"]` or `xs[k]`, a read in a cell or a rule operand, which evaluate here too) walks its
// chain through ReadMember, so every spelling answers the same: a present member is its value, an absent one is
// refused naming the members that are there unless the read stands under `??` (an optional read, whose absence is
// null), a member read from a number, a truth or an absent value is refused, and a dotted name whose head names no
// binding is refused rather than read as its own text.
public static partial class DocumentLowering {
    private readonly record struct ReadReceiver(string? Spelling = null, ExpressionNode? Expression = null) {
        public override string ToString() => (Spelling ?? ExpressionDescription.Quote(expression: Expression!));
    }

    /// <summary>Evaluates a read that may find nothing, as the left side of <c>??</c> does: an absent member or an
    /// out-of-range element anywhere along the read's chain is <see langword="null"/> rather than a refusal.</summary>
    /// <param name="expression">The read: a dotted name, a member access or an index; any other expression is
    /// evaluated as it stands.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The value read, borrowed; <see langword="null"/> when the read finds nothing.</returns>
    public static DocumentValue? EvaluateOptional(ExpressionNode expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return (IsReadShape(expression: expression, scope: scope)
            ? EvaluateRead(expr: expression, fieldKey: null, optional: true, scope: scope)
            : EvaluateValue(expr: expression, scope: scope));
    }
    /// <summary>Returns whether a call is an absence test: the rule language's <c>isAbsent</c> with one positional
    /// argument, whose read, like the left side of <c>??</c>, answers absence rather than refusing it. A function the
    /// document declares under that name is the caller's to rule out before asking.</summary>
    /// <param name="name">The called name.</param>
    /// <param name="arguments">The number of arguments the call passes.</param>
    /// <param name="firstNamed">Whether the first argument is passed by name.</param>
    /// <returns><see langword="true"/> for an absence test.</returns>
    public static bool IsAbsenceTest(string name, int arguments, bool firstNamed) =>
        ((arguments == 1) && !firstNamed && (Puck.State.ExpressionVocabulary.Canonical(name: name) == "isAbsent"));
    /// <summary>Evaluates an absence test (<see cref="IsAbsenceTest"/>): 1 when the read finds nothing, as the left
    /// side of <c>??</c> would fall back, and 0 when it finds a value.</summary>
    /// <param name="read">The read.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>1 or 0, or the refusal's placeholder when the read is refused for another reason than absence.</returns>
    public static DocumentValue EvaluateAbsence(ExpressionNode read, DocumentScope scope) {
        var found = EvaluateOptional(expression: read, scope: scope);

        return (IsRefusedRead(value: found) ? found! : DocumentPrimitive.Create(value: ((found is null) ? 1L : 0L)));
    }

    // Whether an expression is a read the door walks: a dotted name, a member access or an index.
    private static bool IsReadShape(ExpressionNode expression, DocumentScope scope) => (expression switch {
        IdentifierExpressionNode ident => (QualifiedName.HasMember(text: ident.Name) && !scope.Locals.ContainsKey(key: ident.Name)),
        MemberAccessExpressionNode or IndexExpressionNode => true,
        _ => false,
    });
    private static DocumentValue? EvaluateRead(ExpressionNode expr, DocumentScope scope, string? fieldKey, bool optional, DocumentKeptEvaluations.Selection? selection = null) {
        if ((selection is not null) || !DocumentKeptEvaluations.Recording) {
            return ReadCore(expr: expr, fieldKey: fieldKey, optional: optional, scope: scope, selection: selection);
        }
        selection = new DocumentKeptEvaluations.Selection();
        return selection.Result = ReadCore(expr: expr, fieldKey: fieldKey, optional: optional, scope: scope, selection: selection);
    }
    private static DocumentValue? ReadCore(ExpressionNode expr, DocumentScope scope, string? fieldKey, bool optional, DocumentKeptEvaluations.Selection? selection) {
        switch (expr) {
            case IdentifierExpressionNode ident when (QualifiedName.ParseMember(text: ident.Name) is { } path): {
                    // A dotted name a binding bears whole (a module's exported let) is that binding.
                    if (scope.TryEvaluateBinding(fieldKey: fieldKey, name: ident.Name, value: out var whole, selection: selection)) { return whole; }
                    if (scope.TryEvaluateBinding(fieldKey: null, name: path.Head, value: out var walked, selection: selection)) {
                        var receiver = path.Head;

                        foreach (var segment in path.Segments.Skip(count: 1)) {
                            walked = ReadMember(key: null, member: segment, optional: optional, receiver: new ReadReceiver(Spelling: receiver), scope: scope, span: ident.Span, target: walked, selection: selection);
                            receiver = $"{receiver}.{segment}";
                        }
                        return walked;
                    }
                    // A name a module instance of this scope declares: `alias.name`.
                    if (scope.TryQualify(qualified: out var instanceName, reference: ident.Name)) {
                        return DocumentPrimitive.Create(value: instanceName);
                    }
                    return RefuseUnbound(head: path.Head, read: ident.Name, scope: scope, span: ident.Span);
                }
            case MemberAccessExpressionNode access: {
                    if (QualifiedName.From(expression: access)?.ToString() is { } dotted) {
                        if (scope.TryEvaluateBinding(fieldKey: fieldKey, name: dotted, value: out var whole, selection: selection)) { return whole; }
                        // A name a module instance declares, nested or not: `outer.inner.name`.
                        if (scope.TryQualify(qualified: out var instanceMember, reference: dotted)) {
                            return DocumentPrimitive.Create(value: instanceMember);
                        }
                    }
                    if ((access.Target is IdentifierExpressionNode { Name: var head } plain) && !IsReadShape(expression: plain, scope: scope) && !NamesValue(name: head, scope: scope, selection: selection)) {
                        return RefuseUnbound(head: head, read: $"{head}.{access.Member}", scope: scope, span: access.Span);
                    }
                    var target = ReadTarget(expression: access.Target, fieldKey: null, optional: optional, scope: scope, selection: selection);

                    return ReadMember(key: null, member: access.Member, optional: optional, receiver: new ReadReceiver(Expression: access.Target), scope: scope, span: access.Span, target: target, selection: selection);
                }
            case IndexExpressionNode indexed: {
                    var target = ReadTarget(expression: indexed.Target, fieldKey: fieldKey, optional: optional, scope: scope, selection: selection);
                    var index = EvaluateValue(expr: indexed.Index, scope: scope);

                    return ReadMember(key: index, member: null, optional: optional, receiver: new ReadReceiver(Expression: indexed.Target), scope: scope, span: indexed.Span, target: target, selection: selection);
                }
            default:
                return Evaluate(expr: expr, fieldKey: fieldKey, scope: scope);
        }
    }
    // A read's target: a read itself, walked under the same optionality, or any other value.
    private static DocumentValue? ReadTarget(ExpressionNode expression, string? fieldKey, bool optional, DocumentScope scope, DocumentKeptEvaluations.Selection? selection) => ((optional && IsReadShape(expression: expression, scope: scope))
        ? EvaluateRead(expr: expression, fieldKey: fieldKey, optional: true, scope: scope, selection: selection)
        : Evaluate(expr: expression, fieldKey: fieldKey, scope: scope, selection: selection));
    // Whether a bare name stands for a value: a binding, or one of the language's words.
    private static bool NamesValue(string name, DocumentScope scope, DocumentKeptEvaluations.Selection? selection) => ((name is "null" or "true" or "false" or "auto") || scope.TryEvaluateBinding(fieldKey: null, name: name, selection: selection, value: out _) ||
        scope.TryGetRefusedBinding(name: name, refusal: out _));
    // A read through a name an import that failed may have declared is the import's refusal, already reported.
    private static DocumentPrimitive RefuseUnbound(string head, string read, DocumentScope scope, SourceSpan span) => (scope.Diagnostics.MayComeFromFailedImport(name: read)
        ? RefusedRead()
        : Refuse(
            code: PuckDiagnosticCodes.InvalidValue,
            message: DiagnosticText.Compose(
                fix: $"Declare '{head}' with 'let', pass it as a parameter, or check its spelling",
                problem: $"'{read}' reads through '{head}', which names no compile-time binding in scope"
            ),
            scope: scope,
            span: span
        ));
    // The one step of every read: the member or element `key` names in `target`. An object is read by a member name,
    // or by the spelling of a number (KeyText, the key groupBy writes for one); an array by a whole index or a
    // component name (`.x` is `[0]`); a string by the index of one of its characters.
    private static DocumentValue? ReadMember(DocumentValue? target, DocumentValue? key, string? member, ReadReceiver receiver, bool optional, SourceSpan span, DocumentScope scope, DocumentKeptEvaluations.Selection? selection = null) {
        if (FirstRefused(first: target, second: key) is { } refused) { return refused; }

        switch (target) {
            case null:
                return (optional ? null : Refuse(
                    code: PuckDiagnosticCodes.IndexRefused,
                    message: DiagnosticText.Compose(
                        fix: $"Give '{receiver}' a value, or write the read as '{receiver}… ?? fallback' where it may be absent",
                        problem: $"'{receiver}' is absent, so it has no {What()}"
                    ),
                    scope: scope,
                    span: span
                ));
            case DocumentObject record: {
                    if ((member ?? KeyText(node: key)) is not { } name) {
                        return Refuse(
                            code: PuckDiagnosticCodes.IndexRefused,
                            message: DiagnosticText.Compose(
                                fix: "Read an object by a member name, such as 'o.name' or 'o[\"name\"]'",
                                problem: $"'{receiver}' is an object, and it is read by {Describe(value: key)}"
                            ),
                            scope: scope,
                            span: span
                        );
                    }
                    if (record.TryGetValue(name: name, value: out var found)) {
                        selection?.Walked(from: record, index: 0, name: name, to: found);
                        return found;
                    }
                    if (optional) { return null; }
                    var suggestion = DocumentNearestNames.Suggestion(candidates: record.Select(selector: static pair => pair.Key), name: name);
                    // The read as the author spelled it: `o.name`, `o["name"]`, or `o[1]` for a number's key.
                    var read = ((member is not null) ? $"{receiver}.{name}" : (((key is DocumentPrimitive text) && text.TryGetValue<string>(value: out _)) ? $"{receiver}[\"{name}\"]" : $"{receiver}[{name}]"));

                    return Refuse(
                        code: PuckDiagnosticCodes.IndexRefused,
                        message: $"{DiagnosticText.Compose(problem: $"'{receiver}' has no member '{name}'")}{suggestion} {DiagnosticText.Compose(problem: $"Read one of its members ({DiagnosticText.List(items: [.. record.Select(selector: static pair => pair.Key)])}), or write '{read} ?? fallback' where the member may be absent")}",
                        scope: scope,
                        span: span
                    );
                }
            case DocumentArray items: {
                    long ordinal;

                    var letter = (member ?? DocumentValue.TextOf(value: key));

                    if (letter is not null) {
                        if (!TryComponentIndex(index: out var at, member: letter)) {
                            return Refuse(
                                code: PuckDiagnosticCodes.IndexRefused,
                                message: DiagnosticText.Compose(
                                    fix: "Read an array by a whole index, or by '.x', '.y', '.z' or '.w'",
                                    problem: $"'{receiver}' is an array, which has no member '{letter}'"
                                ),
                                scope: scope,
                                span: span
                            );
                        }
                        ordinal = at;
                    } else if (!DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: key), number: out ordinal)) {
                        return Refuse(
                            code: PuckDiagnosticCodes.IndexRefused,
                            message: DiagnosticText.Compose(
                                fix: "Use a whole number the compiler can compute, such as a literal or a 'let' constant",
                                problem: "The index into an array is not a whole number known at compile time"
                            ),
                            scope: scope,
                            span: span
                        );
                    }
                    if ((ordinal >= 0) && (ordinal < items.Count)) {
                        var element = items[((int)ordinal)];

                        selection?.Walked(from: items, index: ((int)ordinal), name: null, to: element);
                        return element;
                    }
                    if (optional) { return null; }
                    // A component past the array's end is named as written, with the components the array does hold.
                    if (letter is { } written) {
                        return Refuse(
                            code: PuckDiagnosticCodes.IndexRefused,
                            message: DiagnosticText.Compose(
                                fix: ((items.Count > 0)
                                    ? $"Read a component it holds, from '.x' to '.{ComponentNames[(Math.Min(val1: items.Count, val2: ComponentNames.Length) - 1)]}'"
                                    : "An empty array has no component; guard the read before reading one"),
                                problem: $"'{receiver}.{written}' reads element {ordinal.ToString(provider: CultureInfo.InvariantCulture)}, and '{receiver}' holds {items.Count.ToString(provider: CultureInfo.InvariantCulture)} elements"
                            ),
                            scope: scope,
                            span: span
                        );
                    }
                    return RefuseOutside(count: items.Count, noun: "array", ordinal: ordinal, scope: scope, span: span, unit: "elements");
                }
            // A string indexes like the array of its Unicode scalar values, the unit length(value) counts, and yields
            // the string of the one scalar value at that position (a surrogate pair whole, never half of one).
            case DocumentPrimitive value when value.TryGetValue<string>(value: out var text): {
                    if (!DocumentNumbers.TryInteger(node: DocumentValue.ScalarJson(value: key), number: out var ordinal)) {
                        return Refuse(
                            code: PuckDiagnosticCodes.IndexRefused,
                            message: DiagnosticText.Compose(
                                fix: "Index text by a whole number the compiler can compute",
                                problem: $"'{receiver}' is text, which has no {What()}"
                            ),
                            scope: scope,
                            span: span
                        );
                    }
                    var scalars = 0;

                    foreach (var rune in text.EnumerateRunes()) {
                        if (scalars++ == ordinal) { return DocumentPrimitive.Create(value: rune.ToString()); }
                    }
                    if (optional) { return null; }
                    return RefuseOutside(count: scalars, noun: "string", ordinal: ordinal, scope: scope, span: span, unit: "characters");
                }
            default:
                return Refuse(
                    code: PuckDiagnosticCodes.IndexRefused,
                    message: DiagnosticText.Compose(
                        fix: "Read a member of an object or an element of an array or a string",
                        problem: $"'{receiver}' is {Describe(value: target)}, which has no {What()}"
                    ),
                    scope: scope,
                    span: span
                );
        }

        string What() => (((member ?? DocumentValue.TextOf(value: key)) is { } named)
            ? $"member '{named}'" : $"element {Describe(value: key)}");
    }
    private static DocumentPrimitive RefuseOutside(long ordinal, int count, string noun, string unit, SourceSpan span, DocumentScope scope) => Refuse(
        code: PuckDiagnosticCodes.IndexRefused,
        message: DiagnosticText.Compose(
            fix: ((count > 0)
                ? $"Use an index from 0 to {(count - 1).ToString(provider: CultureInfo.InvariantCulture)}, counting from zero"
                : $"An empty {noun} has no valid index; guard the read before indexing"),
            problem: $"Index {ordinal.ToString(provider: CultureInfo.InvariantCulture)} is outside the {noun}, which holds {count.ToString(provider: CultureInfo.InvariantCulture)} {unit}"
        ),
        scope: scope,
        span: span
    );
    // A value in words, for a refusal that names what was read.
    private static string Describe(DocumentValue? value) => (value switch {
        null => "absent (null)",
        DocumentObject => "an object",
        DocumentArray => "an array",
        DocumentPrimitive text when text.TryGetValue<string>(value: out var written) => $"the text \"{((written.Length > 24) ? (written[..24] + "…") : written)}\"",
        DocumentPrimitive truth when truth.TryGetValue<bool>(value: out var flag) => (flag ? "the truth true" : "the truth false"),
        _ => $"the number {FormatHole(node: value)}",
    });
}
