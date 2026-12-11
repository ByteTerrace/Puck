using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.Maths;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Units;

namespace Puck.Transpiler.Lowering;

/// <summary>Lowers the parts of a parsed document that mean the same thing in every schema: values, constants,
/// units, arithmetic, template invocation, and canonical key order. What a SECTION means is a vocabulary's own
/// emitter; what <c>1.5m</c>, <c>-spread</c> or <c>2 * 3</c> mean is here.</summary>
public static partial class DocumentLowering {
    // The placeholders refused reads lowered to (DocumentScope.TryRefuseRead), each its own node.
    [SideTable(reason: "marks the placeholder nodes refused reads lowered to")]
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<JsonNode, object> RefusedReads = new();

    // Whether a value is the placeholder a refused read lowered to: a name whose value no read may take
    // (DocumentScope.BindRefused), or a let whose arithmetic has none, was reported where it was read, and the
    // placeholder stands in its place. Evaluate marks the source of every such value (DiagnosticBag.MarkRefused), so
    // what judges it downstream is dropped rather than reporting the same mistake again as a value of the wrong kind.
    /// <summary>Whether evaluation returned the placeholder for an already reported failure.</summary>
    public static bool IsRefusedRead(JsonNode? value) => (
        (value is not null) &&
        RefusedReads.TryGetValue(
            key: value,
            value: out _
        )
    );
    // A new placeholder for a refusal already reported where it was read (IsRefusedRead).
    internal static JsonValue RefusedRead() {
        var placeholder = JsonValue.Create(value: 0L);

        RefusedReads.AddOrUpdate(key: placeholder, value: placeholder);
        return placeholder;
    }
    // The one way an evaluation refuses: the mistake is reported where it stands, and the value it stands for is the
    // refusal's placeholder, so a consumer propagates it rather than reporting the same mistake again as a value of
    // the wrong kind, and null keeps meaning only "absent".
    internal static JsonValue Refuse(DocumentScope scope, string code, string message, SourceSpan span) {
        scope.Diagnostics.ReportError(code: code, message: message, span: span);
        return RefusedRead();
    }
    // The first of the values that is a refusal's placeholder, which a step over them answers as it stands.
    private static JsonNode? FirstRefused(JsonNode? first, JsonNode? second) => (IsRefusedRead(value: first) ? first : (IsRefusedRead(value: second) ? second : null));
    /// <summary>Evaluates an expression to a borrowed, read-only value: a binding's cached node, or one element of a
    /// cached array, rather than a copy. Clone it before it enters an output container; never mutate it.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <returns>The borrowed value, which keeps the identity a vocabulary observed it by
    /// (<see cref="IDocumentVocabulary.NoteWrittenString"/>).</returns>
    public static JsonNode? EvaluateValue(ExpressionNode expr, DocumentScope scope, string? fieldKey = null) => Evaluate(
        expr: expr,
        fieldKey: fieldKey,
        owned: out _,
        scope: scope
    );

    [ThreadStatic]
    private static bool EvaluatingField;
    [ThreadStatic]
    private static string? EvaluatedField;
    [ThreadStatic]
    private static FieldUnit? EvaluatedDestination;
    [ThreadStatic]
    private static FieldUnit? ActiveDestination;

    /// <summary>Gets the physical unit contract of the destination currently being lowered, or <see langword="null"/>
    /// when no schema destination governs the current expression.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The active destination contract, or <see langword="null"/>.</returns>
    public static FieldUnit? DestinationUnit(DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ActiveDestination;
    }
    /// <summary>Runs <paramref name="lower"/> with <paramref name="destination"/> as the active physical unit contract.</summary>
    /// <typeparam name="T">What <paramref name="lower"/> returns.</typeparam>
    /// <param name="destination">The destination contract, or <see langword="null"/>.</param>
    /// <param name="lower">The lowering to run.</param>
    /// <returns>What <paramref name="lower"/> returned.</returns>
    public static T AtDestination<T>(FieldUnit? destination, Func<T> lower) {
        ArgumentNullException.ThrowIfNull(argument: lower);

        return AtDestination(destination: destination, lower: static run => run(), state: lower);
    }
    /// <summary>Runs <paramref name="lower"/> over <paramref name="state"/> with <paramref name="destination"/> as the
    /// active physical unit contract.</summary>
    /// <typeparam name="TState">What <paramref name="lower"/> reads.</typeparam>
    /// <typeparam name="T">What <paramref name="lower"/> returns.</typeparam>
    /// <param name="destination">The destination contract, or <see langword="null"/>.</param>
    /// <param name="state">The state handed to <paramref name="lower"/>.</param>
    /// <param name="lower">The lowering to run.</param>
    /// <returns>What <paramref name="lower"/> returned.</returns>
    public static T AtDestination<TState, T>(FieldUnit? destination, TState state, Func<TState, T> lower) {
        ArgumentNullException.ThrowIfNull(argument: lower);

        var outer = ActiveDestination;

        ActiveDestination = destination;
        try {
            return lower(arg: state);
        } finally {
            ActiveDestination = outer;
        }
    }

    // Whether a value evaluated now for `fieldKey` is entered within the evaluation of that same field and destination,
    // which checks its dimension once (Evaluate): part of what a kept evaluation is keyed by.
    internal static bool EntersOwnField(string? fieldKey) => (
        EvaluatingField &&
        string.Equals(a: EvaluatedField, b: fieldKey, comparisonType: StringComparison.Ordinal) &&
        (EvaluatedDestination == ((fieldKey is null) ? null : ActiveDestination))
    );
    // The field being evaluated on this thread and the active destination (which a binding read is memoized under), for a
    // kept evaluation's record of a read, and the scope that reads again as it was read.
    internal static (bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) FieldState => (EvaluatingField, EvaluatedField, EvaluatedDestination, ActiveDestination);
    internal static FieldStateScope InFieldState((bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) state) {
        var outer = (EvaluatingField, EvaluatedField, EvaluatedDestination, ActiveDestination);

        (EvaluatingField, EvaluatedField, EvaluatedDestination, ActiveDestination) = state;
        return new FieldStateScope(outer: outer);
    }
    internal readonly struct FieldStateScope((bool Evaluating, string? Field, FieldUnit? Destination, FieldUnit? Active) outer) : IDisposable {
        public void Dispose() => (EvaluatingField, EvaluatedField, EvaluatedDestination, ActiveDestination) = outer;
    }

    /// <summary>Evaluates an expression and says whether the result is owned: a value this evaluation built from
    /// nothing any binding, cache or vocabulary holds, every node beneath it included, so it can go into a container
    /// as it stands. Everything else is borrowed, and a container takes a copy
    /// (<see cref="DocumentEvaluationBudget.Take"/>).</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <param name="owned">Whether the caller alone holds the result.</param>
    /// <param name="requireBinding">Whether a standalone bare name must resolve to a value.</param>
    /// <param name="selection">The member read for which this expression supplies the receiver.</param>
    /// <returns>The value, or <see langword="null"/> for a null literal or an unrecognized expression.</returns>
    /// <remarks>An expression entered for another field than the one being evaluated (the value a field receives, not
    /// a part of it) has its dimension checked first, once (<see cref="DocumentDimensions.CheckField"/>).</remarks>
    internal static JsonNode? Evaluate(ExpressionNode expr, DocumentScope scope, string? fieldKey, out bool owned, bool requireBinding = false, DocumentKeptEvaluations.Selection? selection = null) {
        ArgumentNullException.ThrowIfNull(expr);
        ArgumentNullException.ThrowIfNull(scope);

        var currentDestination = ((fieldKey is null) ? null : ActiveDestination);
        var (outerInField, outerField, outerDestination) = (EvaluatingField, EvaluatedField, EvaluatedDestination);

        if (!outerInField || !string.Equals(a: outerField, b: fieldKey, comparisonType: StringComparison.Ordinal) || (outerDestination != currentDestination)) {
            DocumentDimensions.CheckField(expression: expr, fieldKey: fieldKey, scope: scope);
        }

        (EvaluatingField, EvaluatedField, EvaluatedDestination) = (true, fieldKey, currentDestination);

        try {
            var value = EvaluateInField(expr: expr, fieldKey: fieldKey, owned: out owned, requireBinding: requireBinding, scope: scope, selection: selection);

            // Every vocabulary read passes here, so whatever judges this value later is known to judge a refusal's
            // placeholder (DiagnosticBag.MarkRefused) without any vocabulary checking for one.
            if (IsRefusedRead(value: value)) {
                scope.Diagnostics.MarkRefused(span: expr.Span);
            } else if ((fieldKey is null) && (selection is null) && (expr is CallExpressionNode) && (scope.Written is { Taps: true } written) && (Leaf(value: value) is { } leaf)) {
                // A call a let's element evaluates for its value, which the element's closing reads as this number.
                written.Tap(leaf: expr, program: leaf);
            }
            return value;
        } finally {
            (EvaluatingField, EvaluatedField, EvaluatedDestination) = (outerInField, outerField, outerDestination);
        }
    }

    /// <summary>Evaluates a standalone author query. A bare name without a binding is an error in this position.</summary>
    public static JsonNode? EvaluateQuery(ExpressionNode expression, DocumentScope scope) =>
        DocumentEvaluationBudget.RunLowering(lower: () => Evaluate(expr: expression, fieldKey: null, owned: out _, requireBinding: true, scope: scope));

    private static JsonNode? EvaluateInField(ExpressionNode expr, DocumentScope scope, string? fieldKey, out bool owned, bool requireBinding, DocumentKeptEvaluations.Selection? selection) {
        using var evaluation = scope.Budget.Enter(span: expr.Span);

        owned = false;
        if (scope.Vocabulary.TryLowerValue(
            expression: expr,
            fieldKey: fieldKey,
            scope: scope,
            value: out var specialized
        )) {
            if (DocumentKeptEvaluations.Recording && !scope.Vocabulary.RecordsValues) {
                DocumentKeptEvaluations.Taint();
            }
            return specialized;
        }

        owned = true;

        switch (expr) {
            case CallbackBody callback when (callback.Callable.Builtin is not null):
                return Evaluate(callback.Callable.BuiltinCall(call: callback.Call), scope, fieldKey, out owned);
            case CallbackBody callback:
                owned = false;
                return CallFunction(call: callback.Call, callee: callback.Callable, fieldKey: fieldKey, scope: scope);
            // An argument is read as if at the call that wrote it, so a call there of a function being expanded now is
            // the call it was, never a recursion.
            // A value bound by need is evaluated only here, through the by-need door, so a kept evaluation knows whether it
            // saw what the value read (DocumentKeptEvaluations.ByNeed); a read no binding read announced is judged here.
            case LazyArgument argument: {
                    var announced = DocumentKeptEvaluations.TakeAnnounced(binding: argument.ByNeed);

                    // A memo read reaches the same height as evaluating the argument at this position.
                    var previous = argument.Value;
                    if ((previous.Height.Bindings == 0) || !scope.Budget.ReadHeight(height: previous.Height)) {
                        using (var detached = scope.Budget.Detach(name: argument.Name, span: argument.Span))
                        using (DocumentKeptEvaluations.ByNeed(binding: argument.ByNeed, budget: scope.Budget)) {
                            var node = ExpandAsBound(atBinding: argument.Expanding, expand: () => At(
                                context: argument.Context,
                                lower: static argument => EvaluateValue(expr: argument.Source, fieldKey: DocumentDimensions.ArgumentPosition, scope: argument.Scope),
                                scope: argument.Scope,
                                state: argument
                            ), scope: argument.Scope);
                            if (DocumentKeptEvaluations.Proving) {
                                DocumentKeptEvaluations.NoteProofMutation(owner: argument, previous: previous,
                                    restore: static (owner, _, prior, _) => ((LazyArgument)owner).Value = (DocumentBindingValue)prior!);
                            }
                            argument.Value = new(Node: node, Height: detached.Height);
                        }
                    }
                    owned = false;
                    // An angle, held in radians, read by a field written in degrees is read as that field reads it.
                    JsonNode? read;

                    if (DocumentDimensions.ReadsInFieldUnit(fieldKey: fieldKey, lexical: argument.Scope, scope: scope, written: argument.Source)) {
                        using (scope.Budget.Detach(name: argument.Name, span: argument.Span))
                        using (DocumentKeptEvaluations.ByNeed(binding: argument.ByNeed, budget: scope.Budget)) {
                            read = ExpandAsBound(atBinding: argument.Expanding, expand: () => EvaluateValue(expr: argument.Source, fieldKey: fieldKey, scope: argument.Scope), scope: argument.Scope);
                        }
                    } else {
                        read = argument.Value.Node;
                    }
                    if (!announced && DocumentKeptEvaluations.Recording) { DocumentKeptEvaluations.ReadAtDoor(binding: argument.ByNeed); }
                    return read;
                }
            case LazyLet let: {
                    var announced = DocumentKeptEvaluations.TakeAnnounced(binding: let.ByNeed);

                    if (!let.Values.TryGetValue(key: fieldKey ?? "", value: out var value) || !scope.Budget.ReadHeight(height: value.Height)) {
                        using (var detached = scope.Budget.Detach(name: let.Name, span: let.Span))
                        using (DocumentKeptEvaluations.ByNeed(binding: let.ByNeed, budget: scope.Budget)) {
                            var node = EvaluateValue(expr: let.Source, fieldKey: fieldKey, scope: let.Scope);

                            value = new(Node: node, Height: detached.Height);
                        }
                        if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofAssignment(table: let.Values, key: (fieldKey ?? "")); }
                        let.Values[fieldKey ?? ""] = value;
                    }
                    owned = false;
                    if (!announced && DocumentKeptEvaluations.Recording) { DocumentKeptEvaluations.ReadAtDoor(binding: let.ByNeed); }
                    return value.Node;
                }

            case LiteralExpressionNode lit:
                return LowerLiteral(
                    fieldKey: fieldKey,
                    lit: lit,
                    scope: scope
                );

            case UnitAnnotationNode annotated: {
                    var value = Evaluate(expr: annotated.Value, fieldKey: fieldKey, owned: out owned, scope: scope);

                    if (!DocumentDimensions.ReadsInUnit(annotation: annotated, scope: scope) || !TryReadNumber(node: value, number: out var number)) {
                        return value;
                    }

                    owned = true;

                    return LowerUnitLiteral(
                        authored: (DocumentNumbers.TryExact(node: value, number: out var exact) ? exact : null),
                        fieldKey: fieldKey,
                        numVal: number,
                        scope: scope,
                        span: annotated.Span,
                        unit: annotated.Unit
                    );
                }

            case InterpolatedStringNode interpolated: {
                    var built = new System.Text.StringBuilder();

                    foreach (var segment in interpolated.Segments) {
                        switch (segment) {
                            case InterpolationSegment.Literal text:
                                built.Append(value: text.Text);

                                break;

                            case InterpolationSegment.Hole hole:
                                built.Append(value: FormatHole(node: LowerValue(
                                    expr: hole.Expression,
                                    scope: scope
                                )));

                                break;
                        }
                        if (built.Length > DocumentEvaluationBudget.TextLimit) {
                            throw new DocumentEvaluationException(
                                "The interpolated string exceeds the text limit.",
                                expr.Span
                            );
                        }
                    }
                    var interpolatedText = JsonValue.Create(value: built.ToString());

                    scope.Vocabulary.NoteWrittenString(scope: scope, value: interpolatedText);
                    return interpolatedText;
                }

            case ColorExpressionNode color:
                // The parser admitted the literal, so it canonicalizes: every spelling of one colour lowers to one text.
                return JsonValue.Create(value: (HexColor.TryCanonicalize(canonical: out var canonical, value: color.Hex) ? canonical : color.Hex));

            case IdentifierExpressionNode ident:
                if (scope.TryRefuseRead(name: ident.Name, span: ident.Span)) {
                    return RefusedRead();
                }
                // A name that declares a function or a template, read outside a schema position, is a reference to it,
                // which a record, a list or a binding holds and a call of its holder calls (DocumentCallableReference).
                if (!scope.Locals.ContainsKey(key: ident.Name) && (MemberContext(scope: scope) is null)) {
                    if (scope.Constants.TryGetValue(key: ident.Name, value: out var callable)) {
                        if (callable is FunctionExpressionNode) { return DocumentCallableReference.Function(name: ident.Name); }
                    } else if (scope.TryTemplate(name: ident.Name, template: out _)) {
                        return DocumentCallableReference.Template(name: ident.Name);
                    }
                }
                // A let holding a record lands where it is read as the record written there: its members take a row's
                // spelling and lower at their own positions.
                if ((fieldKey is not null and not DocumentDimensions.ArgumentPosition) && !scope.Locals.ContainsKey(key: ident.Name) && scope.Constants.TryGetValue(key: ident.Name, value: out var declared) &&
                    (declared is not (LiteralExpressionNode or ColorExpressionNode or UnitAnnotationNode or InterpolatedStringNode or FunctionExpressionNode)) &&
                    (MemberContext(scope: scope) is { } position)) {
                    if (scope.TryLowerBindingAt(fieldKey: fieldKey, name: ident.Name, position: position, value: out var placed)) {
                        return placed;
                    }
                }
                if (scope.TryEvaluateBinding(
                    ident.Name,
                    fieldKey,
                    out var bound,
                    out var noValue,
                    selection: selection
                )) {
                    owned = false;

                    return bound;
                }
                // A let of arithmetic with no real value is refused where its value is read, by the place that reads it,
                // naming the step that has none; a binding that reads it holds the same fault.
                if (noValue is not null) {
                    var related = (noValue.Related ?? new DiagnosticRelated(Message: noValue.Message, SourcePath: noValue.SourcePath, Span: noValue.Span));
                    var refusal = new DocumentEvaluationException($"'{ident.Name}' is read as a number here, and its arithmetic has no value.", ident.Span, PuckDiagnosticCodes.InvalidValue) {
                        NoValue = true,
                        Related = related,
                    };

                    if (DocumentScope.HoldsNoValue) { throw refusal; }
                    scope.Diagnostics.Report(diagnostic: refusal.ToDiagnostic());
                    return RefusedRead();
                }
                if (string.Equals(
                    a: ident.Name,
                    b: "null",
                    comparisonType: StringComparison.Ordinal
                )) {
                    return null;
                }
                if (string.Equals(
                    a: ident.Name,
                    b: "true",
                    comparisonType: StringComparison.Ordinal
                )) {
                    return JsonValue.Create(value: true);
                }
                if (string.Equals(
                    a: ident.Name,
                    b: "false",
                    comparisonType: StringComparison.Ordinal
                )) {
                    return JsonValue.Create(value: false);
                }
                if (string.Equals(
                    a: ident.Name,
                    b: "auto",
                    comparisonType: StringComparison.Ordinal
                )) {
                    return JsonValue.Create(value: "auto");
                }
                if (QualifiedName.HasMember(text: ident.Name)) {
                    return EvaluateRead(expr: ident, fieldKey: fieldKey, optional: false, owned: out owned, scope: scope, selection: selection);
                }
                if (scope.TryQualify(qualified: out var instanceName, reference: ident.Name)) {
                    return JsonValue.Create(value: instanceName);
                }
                if ((requireBinding || ident.Name.Contains(value: QualifiedName.Separator)) &&
                    scope.Diagnostics.MayComeFromFailedImport(name: ident.Name)) {
                    return RefusedRead();
                }
                if (requireBinding) {
                    return Refuse(code: PuckDiagnosticCodes.InvalidValue, message: $"'{ident.Name}' has no compile-time binding in scope.", scope: scope, span: ident.Span);
                }

                // A bare word is its own text, and a backquoted name (`attach-figure`) the name it quotes, in every
                // position, so a name the printer backquotes reads back as the name it printed.
                return JsonValue.Create(value: (((ident.Name.Length >= 2) && (ident.Name[0] == '`') && (ident.Name[^1] == '`')) ? ident.Name[1..^1] : ident.Name));

            case MemberAccessExpressionNode:
                return EvaluateRead(expr: expr, fieldKey: fieldKey, optional: false, owned: out owned, scope: scope, selection: selection);

            case ArrayExpressionNode arr: {
                    scope.Budget.Collection(
                        count: arr.Elements.Count,
                        span: arr.Span
                    );
                    var jsonArr = new JsonArray();

                    AppendArrayElements(
                        elements: arr.Elements,
                        fieldKey: fieldKey,
                        into: jsonArr,
                        scope: scope
                    );

                    return jsonArr;
                }

            case ForExpressionNode loop: {
                    var jsonArr = new JsonArray();

                    AppendForExpression(
                        fieldKey: fieldKey,
                        into: jsonArr,
                        loop: loop,
                        scope: scope
                    );

                    return jsonArr;
                }

            case ObjectExpressionNode obj: {
                    var jsonObj = new JsonObject();

                    var holder = MemberContext(scope: scope);
                    // A discriminated object and its call spelling share one member contract. Choose the arm
                    // before lowering any value, even when the discriminator is the object's last property.
                    var discriminator = obj.Properties.FirstOrDefault(predicate: static property => (property.Name == "$type"));

                    if (discriminator is not null) {
                        var name = discriminator.Value switch {
                            IdentifierExpressionNode identifier => identifier.Name,
                            LiteralExpressionNode { Value: string text } => text,
                            _ => null,
                        };

                        if (name is not null) { holder = (scope.Vocabulary.CallContext(callName: name, context: holder) ?? holder); }
                    }

                    var members = ObjectMembers(record: obj, scope: scope);
                    // Lower `clock` first when present alongside other properties so a keyed object's `keys` know
                    // which clock governs `at` regardless of property order.
                    var clockProperty = ((holder is not null) ? members.FirstOrDefault(predicate: static property => (property.Name == "clock")) : null);

                    if (clockProperty is not null) {
                        var clockPointer = ValueChild(scope: scope, member: clockProperty.Name);
                        var clockValue = LowerMember(
                            fieldKey: clockProperty.Name,
                            holder: holder,
                            holderName: null,
                            memberName: clockProperty.Name,
                            scope: scope,
                            value: clockProperty.Value,
                            sourcePointer: clockPointer
                        );

                        jsonObj[clockProperty.Name] = clockValue;
                        holder = scope.Vocabulary.RefineContext(context: holder, memberName: clockProperty.Name, scope: scope, value: clockValue);
                    }

                    foreach (var prop in members) {
                        if (ReferenceEquals(objA: prop, objB: clockProperty)) {
                            continue;
                        }
                        var pointer = ValueChild(scope: scope, member: prop.Name);
                        var lowered = LowerMember(
                            fieldKey: prop.Name,
                            holder: holder,
                            holderName: null,
                            memberName: prop.Name,
                            scope: scope,
                            value: prop.Value,
                            sourcePointer: pointer
                        );

                        jsonObj[prop.Name] = lowered;
                        holder = scope.Vocabulary.RefineContext(context: holder, memberName: prop.Name, scope: scope, value: lowered);
                    }

                    return jsonObj;
                }

            // The base's object with the overrides' members in place of its own, the ones it lacks added: the object
            // written out, lowered at this value's position like any object literal.
            case WithExpressionNode derived: {
                    var basedOn = Evaluate(expr: derived.Base, fieldKey: fieldKey, owned: out var baseOwned, scope: scope);

                    if (IsRefusedRead(value: basedOn)) { return basedOn; }
                    if (basedOn is not JsonObject based) {
                        return Refuse(
                            scope: scope,
                            code: PuckDiagnosticCodes.InvalidValue,
                            message: DiagnosticText.Compose(
                                fix: "Write an object (a literal, or a 'let' bound to one) before 'with'",
                                problem: "The value before 'with' is not an object, so there is nothing to derive from"
                            ),
                            span: derived.Base.Span
                        );
                    }
                    var result = (baseOwned ? based : ((JsonObject)based.DeepClone()));

                    var overriding = Evaluate(expr: derived.Overrides, fieldKey: fieldKey, owned: out var overridesOwned, scope: scope);

                    if (overriding is JsonObject overrides) {
                        var written = overrides.ToArray();

                        // Overrides the evaluation alone holds give their members up; borrowed ones lend copies.
                        if (overridesOwned) { overrides.Clear(); }
                        foreach (var (key, value) in written) {
                            result[key] = (overridesOwned ? value : value?.DeepClone());
                        }
                    } else if (IsRefusedRead(value: overriding)) {
                        return overriding;
                    } else {
                        return Refuse(
                            scope: scope,
                            code: PuckDiagnosticCodes.InvalidValue,
                            message: DiagnosticText.Compose(
                                example: "'base with { speed: 5 }'",
                                fix: "Write the overrides as an object after 'with'",
                                problem: "The value after 'with' is not an object of overrides"
                            ),
                            span: derived.Overrides.Span
                        );
                    }

                    return result;
                }

            // The value is bound by need (BindLazily): evaluated once, when the body first reads it, and never when the
            // body does not.
            case LetExpressionNode let:
                return Evaluate(expr: let.Body, fieldKey: fieldKey, owned: out owned, scope: BindLazily(name: let.Name, scope: scope, value: let.Value));

            case CallExpressionNode { IsBuiltin: false } call when (CallableNamed(name: call.Name, scope: scope) is { } callee): {
                    if (callee.Builtin is not null) {
                        return Evaluate(expr: callee.BuiltinCall(call: call), fieldKey: fieldKey, owned: out owned, scope: scope);
                    }
                    owned = false;

                    return CallFunction(call: call, callee: callee, fieldKey: fieldKey, scope: scope);
                }

            // An absence test answers whether its read finds anything, as the left side of `??` does.
            case CallExpressionNode absence when IsAbsenceTest(arguments: absence.Arguments.Count, firstNamed: (absence.Arguments.Count > 0) && (absence.Arguments[0].Name is not null), name: absence.Name):
                return EvaluateAbsence(read: absence.Arguments[0].Value, scope: scope);

            case FunctionExpressionNode function:
                return Refuse(
                    scope: scope,
                    code: PuckDiagnosticCodes.InvalidValue,
                    message: DiagnosticText.Compose(
                        fix: "Call it with its arguments, such as 'name(1, 2)'",
                        problem: "A function name is written where a value belongs, without a call"
                    ),
                    span: function.Span
                );

            case CallExpressionNode call: {
                    var context = MemberContext(scope: scope);
                    var arm = scope.Vocabulary.CallContext(callName: call.Name, context: context);
                    // A call filling a declared document arm constructs that arm. Only calls outside such a
                    // position are compile-time builtins, even when the two vocabularies share a name.
                    if ((call.IsBuiltin || (context is null) || (arm is null)) && DocumentBuiltins.TryFold(
                        call: call,
                        fieldKey: fieldKey,
                        owned: out var builtinOwned,
                        result: out var builtin,
                        scope: scope
                    )) {
                        owned = builtinOwned;

                        return builtin;
                    }
                    // A call that is no compile-time function and no arm the vocabulary declares anywhere would reach the
                    // document as an arm nothing reads, and fail far from here; it is refused at the call instead, by
                    // name, with no alias taken (`min` is not `minimum`).
                    if (
                        (arm is null) &&
                        !scope.TryTemplate(name: call.Name, template: out _) &&
                        !scope.Vocabulary.NamesArm(callName: call.Name)
                    ) {
                        if (ValueCalledAsFunction(call: call, scope: scope) is { } hidden) {
                            return Refuse(code: PuckDiagnosticCodes.BuiltinRefused, message: hidden, scope: scope, span: call.Span);
                        }
                        var hint = ((DocumentBuiltins.SpellingFor(written: call.Name) is { } spelling)
                            ? $" Write '{spelling}' instead."
                            : DocumentNearestNames.Suggestion(
                                candidates: DocumentBuiltins.Names,
                                name: call.Name
                            ));

                        return Refuse(
                            scope: scope,
                            code: PuckDiagnosticCodes.BuiltinRefused,
                            message: $"{DiagnosticText.Compose(problem: $"'{call.Name}' is not a known function or construct in this document")}{hint}",
                            span: call.Span
                        );
                    }

                    var jsonObj = new JsonObject {
                        ["$type"] = call.Name,
                    };
                    var positionalIndex = 0;

                    foreach (var arg in call.Arguments) {
                        var key = (arg.Name ?? (scope.Vocabulary.NameCallArgument(
                            callName: call.Name,
                            positionalIndex: positionalIndex
                        ) ?? $"arg{positionalIndex}"));

                        // Classified by the qualified `call.argument` key, so a unit reads against the argument's own
                        // dimension rather than whatever a same-named block property elsewhere means.
                        jsonObj[key] = LowerMember(
                            fieldKey: QualifiedName.Parse(text: call.Name).Append(member: key).ToString(),
                            holder: arm,
                            holderName: call.Name,
                            memberName: key,
                            scope: scope,
                            value: arg.Value,
                            sourcePointer: ValueChild(member: key, scope: scope)
                        );
                        positionalIndex++;
                    }

                    return jsonObj;
                }

            // A vocabulary that classifies an argument as an operand lowers it; one that does not never produces the
            // node, so the text reaches the document as written.
            case OperandExpressionNode operand:
                return JsonValue.Create(value: SpliceAtoms(operand: operand, scope: scope));

            case IndexExpressionNode:
                return EvaluateRead(expr: expr, fieldKey: fieldKey, optional: false, owned: out owned, scope: scope, selection: selection);

            case BinaryExpressionNode bin:
                // A coalescence answers one of its operands as it stands, which may be a binding's own value.
                owned = (bin.Operator != "??");

                return EvaluateBinary(
                    bin: bin,
                    fieldKey: fieldKey,
                    scope: scope
                );

            case ChainExpressionNode chain:
                return EvaluateChain(chain: chain, fieldKey: fieldKey, scope: scope);

            case PrefixChainExpressionNode prefixes:
                return EvaluatePrefixes(fieldKey: fieldKey, prefixes: prefixes, scope: scope);

            // The condition reads as a truth value, and only the arm it selects is lowered, so an arm the condition
            // rules out is never evaluated.
            case ConditionalExpressionNode conditional: {
                    var condition = EvaluateValue(expr: conditional.Condition, scope: scope, fieldKey: fieldKey);

                    if (IsRefusedRead(value: condition)) { return condition; }
                    return Evaluate(
                        expr: (IsTruthy(node: condition) ? conditional.WhenTrue : conditional.WhenFalse),
                        fieldKey: fieldKey,
                        owned: out owned,
                        scope: scope
                    );
                }

            case UnaryExpressionNode un:
                return EvaluateUnary(
                    fieldKey: fieldKey,
                    scope: scope,
                    un: un
                );

            case RangeExpressionNode range: {
                    var rangeArr = new JsonArray();

                    rangeArr.AppendNode(item: ((range.Start is { } start) ? LowerValue(expr: start, fieldKey: fieldKey, scope: scope) : null));
                    rangeArr.AppendNode(item: ((range.End is { } end) ? LowerValue(expr: end, fieldKey: fieldKey, scope: scope) : null));

                    return rangeArr;
                }

            case LambdaExpressionNode lambda:
                return Refuse(
                    scope: scope,
                    code: PuckDiagnosticCodes.LambdaAsValue,
                    message: DiagnosticText.Compose(
                        fix: $"Call it ('f(x)'), pass it to a function or template that calls it, or to one of {string.Join(
                            separator: ", ",
                            values: DocumentBuiltins.LambdaTakers
                        )}. A lambda is inlined where it is called and is never a value a document holds, so it cannot be stored, compared or printed; to hold a function in a record or a list, declare it with 'function' and write its name",
                        problem: "A lambda ('x => ...') is read as a value"
                    ),
                    span: lambda.Span
                );

            default:
                return null;
        }
    }

    /// <summary>Returns an object literal's members, each key once: a key written again is refused at the later
    /// writing, naming the first, and the first one stands, as a <c>let</c> written twice in one scope is.</summary>
    /// <param name="record">The object literal.</param>
    /// <param name="scope">The scope the refusal is reported into.</param>
    /// <returns>The members in written order, the later writing of a key left out.</returns>
    public static IReadOnlyList<PropertyNode> ObjectMembers(ObjectExpressionNode record, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: record);
        ArgumentNullException.ThrowIfNull(argument: scope);
        Dictionary<string, PropertyNode>? first = null;
        List<PropertyNode>? kept = null;

        for (var index = 0; (index < record.Properties.Count); index++) {
            var property = record.Properties[index];

            first ??= new(comparer: StringComparer.Ordinal);
            if (first.TryAdd(key: property.Name, value: property)) {
                kept?.Add(item: property);
                continue;
            }
            var earlier = first[property.Name];

            kept ??= [.. record.Properties.Take(count: index)];
            scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                code: PuckDiagnosticCodes.DuplicateName,
                message: DiagnosticText.Compose(
                    fix: $"Write the key once, or rename one of the two; the first one, at line {earlier.Line.ToString(provider: CultureInfo.InvariantCulture)}, column {earlier.Column.ToString(provider: CultureInfo.InvariantCulture)}, stands",
                    problem: $"The key '{property.Name}' is written twice in one object"
                ),
                span: property.Span
            ) with {
                Related = new DiagnosticRelated(Message: $"'{property.Name}' was first written here.", SourcePath: scope.SourcePath, Span: earlier.Span),
            });
        }
        return ((IReadOnlyList<PropertyNode>?)kept ?? record.Properties);
    }
    /// <summary>Gets the annotation holding the position the value being lowered fills (<see cref="MemberContext"/>),
    /// the position a kept evaluation's key is made at. A scope that lowers with annotations of its own, as a module
    /// instance does, shares it from where it stands (<see cref="DocumentAnnotations.Share"/>).</summary>
    public static DocumentAnnotation<object> MemberContextAnnotation { get; } = DocumentAnnotation<object>.Position(name: "MemberContext");

    // The functions being expanded where a scope is read now. A kept evaluation proves a read of it itself: it records
    // what it expanded (NoteExpansion), and is served only where none of that is being expanded.
    private static readonly DocumentAnnotation<HashSet<SyntaxNode>> CallingFunctions = DocumentAnnotation<HashSet<SyntaxNode>>.Ledger(name: "CallingFunctions");
    // Which source wrote each member of an object the lowering built. A kept evaluation carries the origins its value's
    // objects hold (NoteMemberOrigin and its record's marks).
    private static readonly DocumentAnnotation<Dictionary<JsonObject, Dictionary<string, (string? SourcePath, SourceSpan Span)>>> MemberOriginsAnnotation =
        DocumentAnnotation<Dictionary<JsonObject, Dictionary<string, (string? SourcePath, SourceSpan Span)>>>.Ledger(name: "MemberOrigins");

    /// <summary>Returns the value function a name calls in this scope.</summary>
    /// <param name="name">The called name.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The function, or <see langword="null"/> when the name declares none.</returns>
    public static FunctionExpressionNode? FunctionNamed(string name, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ((!scope.Locals.ContainsKey(key: name) && scope.Constants.TryGetValue(key: name, value: out var value) && (value is FunctionExpressionNode function)) ? function : null);
    }
    /// <summary>Explains a call whose name is bound, in the innermost scope that binds it, to a value rather than a
    /// function. The innermost binding wins, so a parameter, a <c>let</c> or a loop variable hides a function of the same
    /// name, and a value cannot be called.</summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">The lowering scope the call is read in.</param>
    /// <param name="valueIs">What the binding is, in words, when the caller knows more than its expression shows (a
    /// vocabulary's own binding of a template parameter); <see langword="null"/> to quote the bound expression.</param>
    /// <returns>The message, naming the value and, when one is visible where the value was bound, the function it hides;
    /// <see langword="null"/> when the name is bound to no value.</returns>
    /// <param name="where">Where the call stands, such as <c> at line 4, column 9</c>, for a message the use site does not
    /// locate; empty when the diagnostic's own span does.</param>
    public static string? ValueCalledAsFunction(CallExpressionNode call, DocumentScope scope, string? valueIs = null, string where = "") {
        ArgumentNullException.ThrowIfNull(argument: call);
        ArgumentNullException.ThrowIfNull(argument: scope);
        string what;
        FunctionExpressionNode? hidden = null;

        if (scope.Locals.TryGetValue(key: call.Name, value: out var local)) {
            what = (valueIs ?? $"a local value ({(local?.ToJsonString() ?? "null")})");
        } else if (scope.TryGetExpression(name: call.Name, expression: out var bound, lexical: out var lexical) && (bound is not null) && (bound is not FunctionExpressionNode)) {
            hidden = FunctionNamed(name: call.Name, scope: lexical);
            what = (valueIs ?? $"the value '{ExpressionDescription.Quote(expression: bound)}'");
        } else {
            return null;
        }

        return DiagnosticText.Compose(
            fix: "Rename the value or the function so the two names differ; the innermost binding of a name wins, and a value cannot be called",
            problem: $"'{call.Name}'{where} is called like a function, but here it names {what}{((hidden is null) ? ", which hides any function of that name" : $", which hides the function '{call.Name}' declared at line {hidden.Span.Line.ToString(provider: CultureInfo.InvariantCulture)}")}"
        );
    }
    /// <summary>Matches a call's arguments to a function's parameters: positional arguments in order, then named ones by
    /// name, and a parameter no argument supplies takes its default. A missing argument, a name no parameter has, a
    /// parameter supplied twice and too many arguments are refused at the call.</summary>
    /// <param name="name">The function's name, for the refusal.</param>
    /// <param name="parameters">The function's parameters (<see cref="DocumentCallable.Parameters"/>).</param>
    /// <param name="arguments">The call's arguments, each named or positional (<see cref="ArgumentNode.Name"/>).</param>
    /// <param name="span">The call's span.</param>
    /// <param name="scope">The lowering scope, whose diagnostics take a refusal.</param>
    /// <returns>For each parameter, the index of its argument, or -1 for its default; <see langword="null"/> after a
    /// refusal.</returns>
    public static int[]? BindFunctionArguments(string name, IReadOnlyList<TemplateParameterNode> parameters, IReadOnlyList<ArgumentNode> arguments, SourceSpan span, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: parameters);
        ArgumentNullException.ThrowIfNull(argument: arguments);
        ArgumentNullException.ThrowIfNull(argument: scope);
        var bound = new int[parameters.Count];
        string? refusal = null;

        Array.Fill(array: bound, value: -1);
        for (var index = 0; ((index < arguments.Count) && (refusal is null)); index++) {
            var at = index;

            if (arguments[index].Name is { } named) {
                at = 0;
                while ((at < parameters.Count) && (parameters[at].Name != named)) { at++; }
            }

            refusal = ((at >= bound.Length)
                ? ((arguments[index].Name is { } unknown)
                    ? $"{DiagnosticText.Compose(problem: $"The function '{name}' has no parameter '{unknown}'")}{DocumentNearestNames.Suggestion(candidates: parameters.Select(selector: static parameter => parameter.Name), name: unknown)}"
                    : DiagnosticText.Compose(
                        fix: $"Pass at most {bound.Length.ToString(provider: CultureInfo.InvariantCulture)}: {string.Join(separator: ", ", values: parameters.Select(selector: static parameter => parameter.Name))}",
                        problem: $"The function '{name}' is called with more arguments than it takes"))
                : ((bound[at] >= 0)
                    ? DiagnosticText.Compose(
                        fix: "Pass it once, by position or by name",
                        problem: $"The function '{name}' is given its parameter '{parameters[at].Name}' twice")
                    : null));
            if (refusal is null) { bound[at] = index; }
        }
        for (var at = 0; ((at < bound.Length) && (refusal is null)); at++) {
            if ((bound[at] < 0) && (parameters[at].DefaultValue is null)) {
                refusal = DiagnosticText.Compose(
                    fix: $"Pass it, or give the parameter a default in the function's declaration ('{parameters[at].Name} = ...')",
                    problem: $"The function '{name}' needs its argument '{parameters[at].Name}'"
                );
            }
        }
        if (refusal is not null) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: refusal, span: span);
            return null;
        }
        return bound;
    }
    /// <summary>Runs <paramref name="expand"/> as the expansion of one call of a function, refusing a call the
    /// function makes of itself, directly or through another: a function is inlined, so it cannot recur.</summary>
    /// <typeparam name="T">What the expansion returns.</typeparam>
    /// <param name="function">The node that declares what is expanded (a <see cref="DocumentCallable.Declaration"/>, or
    /// a template): its identity, so a lambda handed on under another name is still the same function.</param>
    /// <param name="name">The name the call wrote, for the refusal.</param>
    /// <param name="span">The call's span.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="expand">The expansion.</param>
    /// <param name="refused">What the call stands for when it is refused.</param>
    /// <returns>The expansion's result, or <paramref name="refused"/>.</returns>
    public static T ExpandFunction<T>(SyntaxNode function, string name, SourceSpan span, DocumentScope scope, Func<T> expand, T refused) {
        ArgumentNullException.ThrowIfNull(argument: function);
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: expand);
        if (CallingFunctions.Read(scope: scope) is not { } calling) {
            calling = new HashSet<SyntaxNode>(comparer: ReferenceEqualityComparer.Instance);
            CallingFunctions.Set(scope: scope, value: calling);
        }
        if (!calling.Add(item: function)) {
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: DiagnosticText.Compose(
                fix: "Express the repetition with a compile-time 'for' or a collection function such as 'map' or 'reduce'",
                problem: $"The function '{name}' calls itself, directly or through another function, and a function is inlined where it is called, so it cannot recur"
            ), span: span);
            return refused;
        }
        if (DocumentKeptEvaluations.Recording) { DocumentKeptEvaluations.NoteExpansion(declaration: function); }
        var profile = scope.Budget.Profile;

        profile?.Enter(declaration: function, name: name, work: scope.Budget.Work);
        try {
            return expand();
        } finally {
            profile?.Exit(work: scope.Budget.Work);
            calling.Remove(item: function);
        }
    }
    /// <summary>The functions being expanded where <paramref name="scope"/> is read now: what a lazily lowered argument
    /// records when it is bound, so <see cref="ExpandAsBound"/> can lower it later as if at its call site.</summary>
    /// <param name="scope">The scope whose expansion stack is read.</param>
    /// <returns>A copy of the declarations being expanded (<see cref="ExpandFunction"/>).</returns>
    public static SyntaxNode[] ExpandingFunctions(DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        return ((CallingFunctions.Read(scope: scope) is { } calling) ? [.. calling] : []);
    }
    /// <summary>Lowers a lazily bound argument as if at its call site: the functions expanded since it was bound (the
    /// callee reading it, and anything the callee called) are set aside for the duration, so `f(f(x))` is two calls,
    /// never a recursion, while a function that really reaches itself is still refused.</summary>
    /// <param name="scope">The scope whose expansion stack is adjusted.</param>
    /// <param name="atBinding">What <see cref="ExpandingFunctions"/> answered when the argument was bound.</param>
    /// <param name="expand">The lowering of the argument.</param>
    /// <typeparam name="T">The lowering's result.</typeparam>
    /// <returns>What <paramref name="expand"/> returned.</returns>
    public static T ExpandAsBound<T>(DocumentScope scope, IReadOnlyCollection<SyntaxNode> atBinding, Func<T> expand) {
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: atBinding);
        ArgumentNullException.ThrowIfNull(argument: expand);
        if ((CallingFunctions.Read(scope: scope) is not { } calling) || (calling.Count == atBinding.Count)) { return expand(); }
        var since = calling.Where(predicate: name => !atBinding.Contains(value: name, comparer: ReferenceEqualityComparer.Instance)).ToArray();

        foreach (var name in since) { calling.Remove(item: name); }
        try {
            return expand();
        } finally {
            foreach (var name in since) { calling.Add(item: name); }
        }
    }

    // A call of a function at compile time: the body evaluated in its scope with each parameter bound to its argument
    // (BodyScope), through the door that serves a call kept from an earlier evaluation. The body scope is made before the
    // door, so a kept call's proof reads the new call's parameters where its body would. Each argument is bound by need,
    // so an argument the body never reads is never evaluated. A lambda passed as an argument runs as if where it was
    // written (DocumentCallable.Expanding).
    private static JsonNode? CallFunction(CallExpressionNode call, DocumentCallable callee, string? fieldKey, DocumentScope scope) {
        if ((BindFunctionArguments(arguments: call.Arguments, name: call.Name, parameters: callee.Parameters, scope: scope, span: call.Span) is not { } bound) ||
            (BodyScope(boundAt: out var boundAt, call: call, callee: callee, scope: scope) is not { } body)) {
            return RefusedRead();
        }
        return DocumentKeptEvaluations.Call(
            arguments: KeyArguments(bound: bound, call: call, callee: callee, scope: scope),
            body: body,
            boundAt: boundAt,
            bound: bound,
            call: call,
            callee: callee,
            caller: scope,
            evaluate: () => ((callee.Expanding is { } atBinding)
                ? ExpandAsBound(atBinding: atBinding, expand: () => InlineCall(call, callee, scope, () => EvaluateValue(expr: callee.Body, fieldKey: fieldKey, scope: body), RefusedRead()), scope: scope)
                : InlineCall(call, callee, scope, () => EvaluateValue(expr: callee.Body, fieldKey: fieldKey, scope: body), RefusedRead())),
            fieldKey: fieldKey
        );
    }
    // Whether `function` is being expanded where `scope` reads (ExpandFunction): a call of it there would recur.
    internal static bool IsExpanding(DocumentScope scope, SyntaxNode function) =>
        ((CallingFunctions.Read(scope: scope) is { } calling) && calling.Contains(item: function));

    /// <summary>Gets the position the value being lowered fills, in the vocabulary's own terms.</summary>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The position, or <see langword="null"/> when none is known.</returns>
    public static object? MemberContext(DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return MemberContextAnnotation.Read(scope: scope);
    }
    /// <summary>Lowers one member of an object or a call in the member's one spelling: the vocabulary says what the
    /// member holds, a misspelling is refused, and the value is lowered at the member's own position.</summary>
    /// <param name="holder">The position of the object or call holding the member.</param>
    /// <param name="holderName">The call's name, or <see langword="null"/> for an object.</param>
    /// <param name="memberName">The member's name.</param>
    /// <param name="value">The authored value.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="sourcePointer">An exact authored value pointer to map, or null when the caller maps a semantic construct separately.</param>
    /// <param name="sourceIndexOffset">The final start index when this property's array appends to an existing array.</param>
    /// <returns>The lowered value.</returns>
    public static JsonNode? LowerMember(object? holder, string? holderName, string memberName, ExpressionNode value, string? fieldKey, DocumentScope scope, string? sourcePointer = null, int sourceIndexOffset = 0) {
        ArgumentNullException.ThrowIfNull(argument: memberName);
        ArgumentNullException.ThrowIfNull(argument: scope);
        ArgumentNullException.ThrowIfNull(argument: value);

        var form = scope.Vocabulary.ClassifyMember(context: holder, memberName: memberName);

        sourcePointer ??= ValueChild(member: memberName, scope: scope);
        if (sourcePointer is not null) { scope.SourceMap?.RegisterValue(jsonPointer: sourcePointer, span: value.Span, form: form); }

        RefuseMisspelledMember(form: form, holderName: holderName, memberName: memberName, scope: scope, value: value);
        if ((value is IdentifierExpressionNode word) && scope.Vocabulary.IsChoiceWord(context: holder, memberName: memberName, word: word.Name) &&
            !scope.Locals.ContainsKey(key: word.Name)) {
            return JsonValue.Create(value: word.Name);
        }

        var destination = scope.Vocabulary.ClassifyDestination(context: holder, memberName: memberName, scope: scope);

        // Static lambdas over the member's state, so lowering a member builds no closure.
        return AtValuePointer(
            indexOffset: sourceIndexOffset,
            lower: static member => At(
                context: member.Scope.Vocabulary.MemberContext(context: member.Holder, memberName: member.MemberName),
                lower: static member => AtDestination(
                    destination: member.Destination,
                    lower: static member => member.Scope.Vocabulary.NormalizeMemberValue(
                        form: member.Form,
                        scope: member.Scope,
                        value: LowerValue(expr: member.Value, fieldKey: member.FieldKey, form: member.Form, scope: member.Scope)
                    ),
                    state: member
                ),
                scope: member.Scope,
                state: member
            ),
            pointer: sourcePointer,
            scope: scope,
            state: (Scope: scope, Form: form, Value: value, FieldKey: fieldKey, Holder: holder, MemberName: memberName, Destination: destination)
        );
    }
    /// <summary>Runs <paramref name="lower"/> with <paramref name="context"/> as the position its values fill.</summary>
    /// <typeparam name="T">What <paramref name="lower"/> returns.</typeparam>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="context">The position, in the vocabulary's own terms.</param>
    /// <param name="lower">The lowering to run.</param>
    /// <returns>What <paramref name="lower"/> returned.</returns>
    public static T At<T>(DocumentScope scope, object? context, Func<T> lower) {
        ArgumentNullException.ThrowIfNull(argument: lower);

        return At(
            context: context,
            lower: static run => run(),
            scope: scope,
            state: lower
        );
    }
    /// <summary>Runs <paramref name="lower"/> over <paramref name="state"/> with <paramref name="context"/> as the
    /// position its values fill.</summary>
    /// <typeparam name="TState">What <paramref name="lower"/> reads.</typeparam>
    /// <typeparam name="T">What <paramref name="lower"/> returns.</typeparam>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="context">The position, in the vocabulary's own terms.</param>
    /// <param name="state">The values <paramref name="lower"/> reads, so a hot caller passes a static lambda
    /// rather than building a closure per value.</param>
    /// <param name="lower">The lowering to run.</param>
    /// <returns>What <paramref name="lower"/> returned.</returns>
    public static T At<TState, T>(DocumentScope scope, object? context, TState state, Func<TState, T> lower) {
        ArgumentNullException.ThrowIfNull(argument: lower);
        ArgumentNullException.ThrowIfNull(argument: scope);

        // A position the vocabulary reads more than its identity at makes what lowers there no kept evaluation's.
        using var held = MemberContextAnnotation.Hold(scope: scope, value: context);

        return lower(arg: state);
    }
    /// <summary>Evaluates an expression at no position, so what it holds is classified where it lands rather than where
    /// it is read: a binding's value, kept for every reading, or a file path re-expressed from the source that wrote
    /// it.</summary>
    /// <param name="expr">The expression.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The key a unit on the value is classified by.</param>
    /// <returns>The value, borrowed as <see cref="EvaluateValue"/> returns it.</returns>
    public static JsonNode? EvaluateAtNoPosition(ExpressionNode expr, DocumentScope scope, string? fieldKey) => At(
        context: null,
        lower: static state => EvaluateValue(expr: state.Expression, fieldKey: state.FieldKey, scope: state.Scope),
        scope: scope,
        state: (Expression: expr, FieldKey: fieldKey, Scope: scope)
    );

    // The vocabulary classifies a member after parsing. Convert its syntax structurally, preserving explicit
    // grouping and atom identity. An array lowers element by element at the same position. A name or a key the
    // compile-time grammar computes (`possess: map(range(0, seats), slot => $"seat-{slot}")`) is that value, never
    // operand text: only a value expression reads state. So is the call of a function the document declares
    // (`parent: displayParent(display)`), which means what its body evaluates to, as it does in any other value.
    private static ExpressionNode Operand(ExpressionNode value, DocumentValueForm form, DocumentScope scope) => (value switch {
        _ when (form is not (DocumentValueForm.Name or DocumentValueForm.Key or DocumentValueForm.Expression)) => value,
        OperandExpressionNode operand => (operand with { Form = form }),
        ArrayExpressionNode array => OperandElements(array: array, form: form, scope: scope),
        LiteralExpressionNode { Value: string } or InterpolatedStringNode or ObjectExpressionNode or IdentifierExpressionNode { Name: "null" } => value,
        CallExpressionNode call when ((form != DocumentValueForm.Expression) &&
            (ComputesAtCompileTime(call: call) || (!call.IsBuiltin && (CallableNamed(name: call.Name, scope: scope) is { Builtin: null })))) => value,
        _ => Parsing.PuckParser.CreateOperand(expression: value, form: form),
    });
    // Whether a call is a collection builtin the document evaluates. A builtin that shares its name with a rule's own
    // call (a fold, `reduce`'s channel) is the builtin only when it carries a lambda, which no rule call takes in a
    // name or key.
    private static bool ComputesAtCompileTime(CallExpressionNode call) {
        var name = DocumentBuiltins.Canonical(name: call.Name);

        return (
            DocumentBuiltins.Collections.ContainsKey(key: name) &&
            (!Puck.State.ExpressionSpelling.IsReservedName(name: name) || call.Arguments.Any(predicate: static argument => (argument.Value is LambdaExpressionNode)))
        );
    }
    // Whether a dotted name reads down a binding: its head is a binding holding an object, or an array with a component
    // suffix. The one test that evaluation and the member-spelling refusal share, so a name one evaluates is never
    // refused by the other as an unbound word.
    private static bool TryReadQualifiedHead(string name, DocumentScope scope, out JsonNode? head, out QualifiedName path) {
        path = QualifiedName.Parse(text: name);
        head = null;

        return (
            path is { IsQualified: true, Head.Length: > 0 } &&
            scope.TryEvaluateBinding(fieldKey: null, name: path.Head, value: out head) &&
            ((head is JsonObject) || ((head is JsonArray) && TryComponentIndex(member: path.Segments[1], index: out _)))
        );
    }
    // Its own method so the closure is built only for an array, never for every member value on the way past.
    private static ArrayExpressionNode OperandElements(ArrayExpressionNode array, DocumentValueForm form, DocumentScope scope) =>
        (array with { Elements = [.. array.Elements.Select(selector: element => Operand(form: form, scope: scope, value: element))] });

    /// <summary>Refuses every argument of <paramref name="call"/> that is not written in its one spelling.</summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <remarks>Generic call lowering asks this itself; a vocabulary that lowers a call by hand asks it for that
    /// call.</remarks>
    public static void RefuseMisspelledArguments(CallExpressionNode call, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: call);
        ArgumentNullException.ThrowIfNull(argument: scope);

        var arm = scope.Vocabulary.CallContext(callName: call.Name, context: MemberContext(scope: scope));

        for (var index = 0; (index < call.Arguments.Count); index++) {
            var argument = call.Arguments[index];

            if ((argument.Name ?? scope.Vocabulary.NameCallArgument(callName: call.Name, positionalIndex: index)) is { } name) {
                RefuseMisspelledMember(
                    form: scope.Vocabulary.ClassifyMember(context: arm, memberName: name),
                    holderName: call.Name,
                    memberName: name,
                    scope: scope,
                    value: argument.Value
                );
            }
        }
    }

    // A member has one spelling: a name, a key, an expression and a closed word are bare, and text is a string
    // literal. An interpolated string computes one name, one key or text at compile time; an expression is never
    // built as text, so it takes an interpolated string only as an atom inside its bare spelling.
    private static void RefuseMisspelledMember(string? holderName, string memberName, DocumentValueForm form, ExpressionNode value, DocumentScope scope, bool element = false) {
        if (form == DocumentValueForm.Unclassified) {
            return;
        }
        if (value is ArrayExpressionNode array) {
            foreach (var item in array.Elements) {
                RefuseMisspelledMember(element: true, form: form, holderName: holderName, memberName: memberName, scope: scope, value: item);
            }

            return;
        }

        var member = ((holderName is null) ? $"'{memberName}'" : $"'{memberName}' of '{holderName}'");

        if (form == DocumentValueForm.Text) {
            if (
                (value is IdentifierExpressionNode { Name: not ("null" or "true" or "false" or "auto") } word) &&
                // A binding whose arithmetic has no value is declared; its read is refused where it is evaluated.
                !scope.TryEvaluateBinding(fieldKey: null, name: word.Name, noValue: out var noValue, value: out _) && (noValue is null) &&
                !TryReadQualifiedHead(name: word.Name, scope: scope, head: out _, path: out _)
            ) {
                scope.Diagnostics.ReportError(
                    code: PuckDiagnosticCodes.ArgumentWrittenQuoted,
                    message: DiagnosticText.Compose(
                        fix: $"If it is text, quote it: '{memberName}: \"{word.Name}\"'. If it is a constant, declare it with 'let {word.Name} = ...'",
                        problem: $"'{word.Name}' is written where text belongs, and no constant of that name is declared"
                    ),
                    span: word.Span
                );
            }

            return;
        }

        var holds = (form switch {
            DocumentValueForm.Name => "a name",
            DocumentValueForm.Key => "a cell key",
            DocumentValueForm.Expression => "a value expression",
            _ => "one word of a closed vocabulary",
        });

        if ((form == DocumentValueForm.Expression) && (value is InterpolatedStringNode built)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.ExpressionBuiltAsText,
                message: DiagnosticText.Compose(
                    fix: $"Write the expression itself: '{memberName}: {BareInterpolation(interpolated: built)}'. An interpolated string computes a name, a key, a number or text, never an expression",
                    problem: $"{member} holds {holds}, and an interpolated string is written instead"
                ),
                span: value.Span
            );

            return;
        }

        // The empty string names nothing, as `null` does, and no bare word spells it.
        if (value is LiteralExpressionNode { Value: string { Length: > 0 } written }) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.ArgumentWrittenBare,
                message: DiagnosticText.Compose(
                    fix: $"Write it bare: {(element ? $"'{BareSpelling(form: form, written: written)}' in the list" : $"'{memberName}: {BareSpelling(form: form, written: written)}'")}",
                    problem: $"{member} holds {holds}, and a quoted string is written instead"
                ),
                span: value.Span
            );
        } else if ((form == DocumentValueForm.Name) && (value is ObjectExpressionNode)) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.ArgumentWrittenBare,
                message: DiagnosticText.Compose(
                    fix: "Name a pool field as 'binding.field'",
                    problem: $"{member} holds {holds}, and an object is written instead"
                ),
                span: value.Span
            );
        }
    }

    /// <summary>Returns the bare spelling of what a document holds in an argument of the given form.</summary>
    /// <param name="form">The argument's form.</param>
    /// <param name="written">The document's spelling.</param>
    /// <returns>The text an author writes.</returns>
    public static string BareSpelling(DocumentValueForm form, string written) {
        ArgumentNullException.ThrowIfNull(argument: written);

        // A bare `null` holds nothing, so a row or key that is named null is written as a computed name.
        if ((form is DocumentValueForm.Name or DocumentValueForm.Key) && string.Equals(a: written, b: "null", comparisonType: StringComparison.Ordinal)) {
            return "$\"null\"";
        }
        if (form == DocumentValueForm.Name) {
            // Punctuation alone does not make a name a channel or an expression: `cards(active)` is also a
            // legal literal row name. Only a parsed channel may keep its call syntax here.
            if (written.Contains(value: '`')) {
                return ("$" + Parsing.PuckStrings.Write(value: written.Replace(comparisonType: StringComparison.Ordinal, newValue: "{{", oldValue: "{").Replace(comparisonType: StringComparison.Ordinal, newValue: "}}", oldValue: "}")));
            }
            // A channel prints as its call, which quotes an argument a bare word cannot carry
            // (`contacts("display-shapes-screen")`): its colon spelling respelled in place would read the hyphen as
            // a minus.
            if ((Puck.State.StateChannelRef.Parse(spelling: written).Call is not null) &&
                Puck.State.ExpressionSpelling.TryPrintSource(program: new Puck.State.ExpressionProgram(Instructions: [Puck.State.Instruction.Operand(name: written)]), text: out var call)) {
                return call;
            }
            if ((Puck.State.StateChannelRef.Parse(spelling: written).Call is not null) || long.TryParse(provider: System.Globalization.CultureInfo.InvariantCulture, result: out _, s: written, style: System.Globalization.NumberStyles.Integer)) {
                return Puck.State.ExpressionSpelling.ToSourceDialect(text: written);
            }

            var printed = Puck.State.ExpressionSpelling.PrintName(name: written);

            // A name that prints bare is written in the source dialect, which respells a reserved colon spelling.
            return ((printed.Length == written.Length)
                ? Puck.State.ExpressionSpelling.ToSourceDialect(text: written)
                : printed
            );
        }
        if (form != DocumentValueForm.Key) {
            return Puck.State.ExpressionSpelling.ToSourceDialect(text: written);
        }

        var into = new System.Text.StringBuilder();

        Puck.State.ExpressionSpelling.AppendSourceKey(into: into, key: written);

        return into.ToString();
    }

    private static JsonNode? EvaluateBinary(BinaryExpressionNode bin, DocumentScope scope, string? fieldKey) {
        // The left side of a coalescence is an optional read: a member or element it does not find is absent, never
        // refused, and the right side is read only then.
        if (bin.Operator == "??") {
            var read = (IsReadShape(expression: bin.Left, scope: scope)
                ? EvaluateRead(expr: bin.Left, fieldKey: fieldKey, optional: true, owned: out _, scope: scope)
                : EvaluateValue(expr: bin.Left, scope: scope, fieldKey: fieldKey));

            return (read ?? EvaluateValue(
                expr: bin.Right,
                scope: scope,
                fieldKey: fieldKey
            ));
        }
        var leftNode = EvaluateValue(
            expr: bin.Left,
            scope: scope,
            fieldKey: fieldKey
        );

        if (bin.Operator is "and" or "or") {
            if (IsRefusedRead(value: leftNode)) { return leftNode; }
            var left = IsTruthy(node: leftNode);

            if (ShortCircuits(left: left, symbol: bin.Operator)) { return JsonValue.Create(value: (left ? 1L : 0L)); }
            var right = EvaluateValue(bin.Right, scope, fieldKey);

            return (IsRefusedRead(value: right) ? right : JsonValue.Create(value: (IsTruthy(node: right) ? 1L : 0L)));
        }

        return ApplyBinary(
            bin: bin,
            leftNode: leftNode,
            rightNode: EvaluateValue(
                expr: bin.Right,
                scope: scope,
                fieldKey: fieldKey
            ),
            scope: scope
        );
    }

    /// <summary>Returns whether <c>and</c> or <c>or</c> is decided by its left operand's truth, so its right operand is
    /// never read and the operation's value is the left operand's truth.</summary>
    /// <param name="left">The left operand's truth.</param>
    /// <param name="symbol">The operator, <c>and</c> or <c>or</c>.</param>
    /// <returns><see langword="true"/> for a false left operand of <c>and</c> or a true one of <c>or</c>.</returns>
    internal static bool ShortCircuits(bool left, string symbol) => ((symbol == "and") != left);
    /// <summary>Applies an arithmetic, comparison or equality operator to two operands already evaluated: the one
    /// fold an operator's expression and a collection builtin's reduction (<c>sum</c>, <c>scan</c>, <c>dot</c>) share,
    /// so a list folds exactly as the same operator written between its elements does.</summary>
    /// <param name="bin">The operator node: its <see cref="BinaryExpressionNode.Operator"/> and span name the fold and
    /// place its refusals; its operands are not read.</param>
    /// <param name="leftNode">The evaluated left operand.</param>
    /// <param name="rightNode">The evaluated right operand.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The folded value, or a refusal's placeholder (<see cref="IsRefusedRead"/>) after a refusal reported
    /// into the scope.</returns>
    internal static JsonNode? ApplyBinary(BinaryExpressionNode bin, JsonNode? leftNode, JsonNode? rightNode, DocumentScope scope) {
        // A refused operand was reported where it was read; the operation stands for the same refusal.
        if (FirstRefused(first: leftNode, second: rightNode) is { } refused) { return refused; }
        // The operator's row is the one description of what it means, in a value as in a rule. A binary node the
        // table does not spell was built by something other than the parser, and it has no value to fold to.
        if (
            !ExpressionOperators.TryFindSymbol(
                descriptor: out var row,
                symbol: bin.Operator
            ) ||
            (row!.Binding == 0)
        ) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: "Use one of the expression language's operators (+ - * / % == != < <= > >= and or, and the bitwise & | ^ << >>)",
                    problem: $"'{bin.Operator}' is not an infix operator of the expression language"
                ),
                span: bin.Span
            );
        }

        // `true` and a true comparison are one value, 1, as they are in a rule; a JSON truth is that number to every
        // operator.
        leftNode = TruthAsNumber(value: leftNode);
        rightNode = TruthAsNumber(value: rightNode);
        // An operator the table defines over Int alone is the engine's to evaluate, as an integer function is
        // (DocumentScalars), so a value and a rule cannot disagree on it.
        if (row.Signature == ExpressionSignature.Int) {
            return EvaluateIntegerBinary(
                bin: bin,
                leftNode: leftNode,
                operation: row.Operation,
                rightNode: rightNode,
                scope: scope
            );
        }

        if ((row.Operation is ExpressionOp.Add or ExpressionOp.Subtract or ExpressionOp.Multiply or ExpressionOp.Divide or ExpressionOp.Remainder) && ((leftNode is JsonArray) || (rightNode is JsonArray))) {
            return EvaluateArrayBinary(bin: bin, leftNode: leftNode, rightNode: rightNode, row: row, scope: scope);
        }
        // Equality reads any two values; two numbers compare as numbers (`1 == 1.0`, `true == 1`). Anything else is equal
        // when it is the same value (DocumentValueEqualityComparer.Values): two strings ordinally, arrays element by
        // element and objects member by member under the same rule, and `null` (an absent optional, `foot = null`) only
        // to `null`.
        if ((row.Operation is ExpressionOp.Equal or ExpressionOp.NotEqual) && !(TryReadNumber(node: leftNode, number: out _) && TryReadNumber(node: rightNode, number: out _))) {
            var equal = DocumentValueEqualityComparer.Values.Equals(x: leftNode, y: rightNode);

            return JsonValue.Create(value: (((row.Operation == ExpressionOp.Equal) == equal) ? 1L : 0L));
        }
        return EvaluateNumberBinary(bin: bin, leftNode: leftNode, rightNode: rightNode, row: row, scope: scope);
    }

    // Arithmetic over numeric arrays is element-wise: two arrays of one length pair their elements, and a number meets
    // every element of an array (`2 * p`, `p * 2`, `p / 2`; a number over an array is refused as meaningless). Nested
    // arrays recurse, so a list of points scales as one value.
    private static JsonNode? EvaluateArrayBinary(BinaryExpressionNode bin, ExpressionOperator row, DocumentScope scope, JsonNode? leftNode, JsonNode? rightNode) {
        var leftArray = (leftNode as JsonArray);
        var rightArray = (rightNode as JsonArray);

        if ((leftArray is not null) && (rightArray is not null) && (leftArray.Count != rightArray.Count)) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: "Give both arrays the same number of elements",
                    problem: $"'{bin.Operator}' works on two arrays element by element, and these have {leftArray.Count.ToString(provider: CultureInfo.InvariantCulture)} and {rightArray.Count.ToString(provider: CultureInfo.InvariantCulture)} elements"
                ),
                span: bin.Span
            );
        }
        if ((leftArray is null) && (row.Operation is not ExpressionOp.Multiply)) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: "Write the array first, or use '*', which scales an array from either side",
                    problem: $"'{bin.Operator}' with a number on the left and an array on the right has no meaning"
                ),
                span: bin.Span
            );
        }
        if ((rightArray is null) && (row.Operation is ExpressionOp.Add or ExpressionOp.Subtract)) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: $"Give '{bin.Operator}' two arrays of equal length, or use 'map' to apply it to each element",
                    problem: $"'{bin.Operator}' requires another array on the right when the left operand is an array"
                ),
                span: bin.Span
            );
        }

        var count = (leftArray ?? rightArray)!.Count;

        scope.Budget.Collection(count: count, span: bin.Span);
        var result = new JsonArray();

        for (var index = 0; (index < count); index++) {
            var left = ((leftArray is null) ? leftNode : leftArray[index]);
            var right = ((rightArray is null) ? rightNode : rightArray[index]);

            result.AppendNode(item: (((left is JsonArray) || (right is JsonArray))
                ? EvaluateArrayBinary(bin: bin, leftNode: left, rightNode: right, row: row, scope: scope)
                : EvaluateNumberBinary(bin: bin, leftNode: left, rightNode: right, row: row, scope: scope)));
        }

        return result;
    }
    private static JsonNode? EvaluateIntegerBinary(BinaryExpressionNode bin, ExpressionOp operation, JsonNode? leftNode, JsonNode? rightNode, DocumentScope scope) {
        if (
            !DocumentNumbers.TryInteger(
                node: leftNode,
                number: out var left
            ) ||
            !DocumentNumbers.TryInteger(
                node: rightNode,
                number: out var right
            )
        ) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                fix: "Use whole numbers that the compiler can compute, such as literals and 'let' constants",
                problem: $"'{bin.Operator}' takes signed 64-bit whole numbers known at compile time, and an operand is not one"
            ),
                span: bin.Span
            );
        }
        if (!ExpressionArithmetic.TryBinary(
            kind: CellKind.Int,
            left: left,
            operation: operation,
            right: right,
            value: out var value
        )) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                fix: "Shift by a count from 0 to 63",
                problem: $"'{bin.Operator}' is not defined for {left.ToString(provider: CultureInfo.InvariantCulture)} and {right.ToString(provider: CultureInfo.InvariantCulture)}"
            ),
                span: bin.Span
            );
        }

        return JsonValue.Create(value: value);
    }
    // The arithmetic of a document value: a number held as a whole number, an authored decimal or a computed double, an
    // operator meaning what its row means over the reals. Whole operands with a whole result evaluate through the Int
    // arm of the rule evaluator itself, and `/` of two whole numbers whose quotient is not whole is the real quotient.
    // Every place the document itself reads takes this real value (a shape's size, and also a range bound, an index or
    // a family size, which refuse one that is not whole rather than truncate it). A cell of kind Int or Fixed folds its
    // value in its kind (DocumentLowering.Kinds), and a rule operand reads a let as its expression, so `7 / 2` is 3
    // where an Int cell holds it.
    private static JsonNode? EvaluateNumberBinary(BinaryExpressionNode bin, ExpressionOperator row, DocumentScope scope, JsonNode? leftNode, JsonNode? rightNode) {
        if (FirstRefused(first: leftNode, second: rightNode) is { } refused) { return refused; }
        leftNode = TruthAsNumber(value: leftNode);
        rightNode = TruthAsNumber(value: rightNode);
        if (
            !TryReadNumber(
            node: leftNode,
            number: out var lNum
        ) ||
            !TryReadNumber(
            node: rightNode,
            number: out var rNum
        )
        ) {
            var joiningText = row.Operation == ExpressionOp.Add &&
                leftNode is JsonValue leftText && leftText.TryGetValue<string>(value: out _) &&
                rightNode is JsonValue rightText && rightText.TryGetValue<string>(value: out _);

            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: joiningText
                        ? "Join strings with interpolation, such as $\"{a}{b}\""
                        : "Use numbers the compiler can compute: literals, 'let' constants and compile-time function results",
                    problem: $"'{bin.Operator}' needs numbers known at compile time, and an operand is not one"
                ),
                span: bin.Span
            );
        }

        // A comparison is worth 1 or 0, never a JSON boolean — the rule language has no boolean either, so this is
        // what keeps `cleared + (row > 0)` meaning the same thing on both sides of the compiler. `IsTruthy` reads a
        // non-zero number as true, so a comparison still reads as a condition wherever one is wanted. The exact
        // order of the two numbers is compared against zero by the rule evaluator's own comparison.
        if (row.Signature == ExpressionSignature.Comparison) {
            _ = ExpressionArithmetic.TryBinary(
                kind: CellKind.Int,
                left: DocumentNumbers.Compare(
                    left: leftNode,
                    right: rightNode
                ),
                operation: row.Operation,
                right: 0L,
                value: out var verdict
            );

            return JsonValue.Create(value: verdict);
        }
        if (row.Operation is not (ExpressionOp.Add or ExpressionOp.Subtract or ExpressionOp.Multiply or ExpressionOp.Divide or ExpressionOp.Remainder)) {
            throw new InvalidOperationException(message: $"The operator table gained the numeric infix operator '{row.Symbol}', which a document value does not fold.");
        }

        // A zero divisor leaves no quotient and no remainder; the rule evaluator faults on one, and a value refuses it.
        // A let of arithmetic being evaluated holds the fault instead (DocumentScope.HoldsNoValue), so it is refused
        // only where it is read.
        if ((row.Operation is ExpressionOp.Divide or ExpressionOp.Remainder) && (rNum == 0)) {
            var message = DiagnosticText.Compose(
                fix: "Change the divisor so it cannot be zero",
                problem: $"'{bin.Operator}' by zero has no value"
            );

            if (DocumentScope.HoldsNoValue) {
                throw new DocumentEvaluationException(message, bin.Span, PuckDiagnosticCodes.InvalidValue) { NoValue = true };
            }
            return Refuse(code: PuckDiagnosticCodes.InvalidValue, message: message, scope: scope, span: bin.Span);
        }

        if (
            DocumentNumbers.TryInteger(
                node: leftNode,
                number: out var left
            ) &&
            DocumentNumbers.TryInteger(
                node: rightNode,
                number: out var right
            ) &&
            ((row.Operation != ExpressionOp.Divide) || (right == -1L) || ((left % right) == 0L))
        ) {
            if (!ExpressionArithmetic.TryBinary(
                kind: CellKind.Int,
                left: left,
                operation: row.Operation,
                right: right,
                value: out var whole
            )) {
                throw new DocumentEvaluationException(
                    "Integer arithmetic exceeds the signed 64-bit range.",
                    bin.Span,
                    PuckDiagnosticCodes.InvalidValue
                ) { NoValue = true };
            }

            return JsonValue.Create(value: whole);
        }

        // Arithmetic on exact operands stays decimal when a decimal holds the result
        // exactly, so `x * (1 / 65536)` folds as `x * 0.0000152587890625` does. One a decimal would overflow on or
        // round (a product too small for its scale, a quotient with no finite decimal such as `pi / 12`) is computed
        // in double below, which keeps the magnitude a rounded decimal would lose.
        if (
            DocumentNumbers.TryExact(
                node: leftNode,
                number: out var exactLeft
            ) &&
            DocumentNumbers.TryExact(
                node: rightNode,
                number: out var exactRight
            ) &&
            DocumentNumberSpelling.TryExactArithmetic(
                left: exactLeft,
                operation: row.Operation,
                result: out var exactResult,
                right: exactRight
            )
        ) {
            return DocumentNumberSpelling.ExactNode(number: exactResult);
        }

        return NumberNode(
            value: row.Operation switch {
                ExpressionOp.Add => (lNum + rNum),
                ExpressionOp.Subtract => (lNum - rNum),
                ExpressionOp.Multiply => (lNum * rNum),
                ExpressionOp.Divide => (lNum / rNum),
                // There is no `//`: it opens a line comment. `floorDivide(a, b)` is the floored quotient in both
                // languages. `/` in an Int cell or rule truncates toward zero, while `floor(a / b)` in a document value
                // floors the real quotient, so the two differ for a negative quotient: -7 / 2 is -3 in an Int cell,
                // and floor(-7 / 2) is -4 in a value.
                _ => (lNum % rNum),
            },
            span: bin.Span
        );
    }
    /// <summary>Maps a vector component name (<c>x</c>, <c>y</c>, <c>z</c>, <c>w</c>) to its zero-based index, so
    /// documents, shade programs and operands all read <c>t.x</c> through the same index path as <c>t[0]</c>.</summary>
    /// <param name="member">The member name.</param>
    /// <param name="index">The zero-based index when <paramref name="member"/> is a component name.</param>
    /// <returns><see langword="true"/> when <paramref name="member"/> is <c>x</c>, <c>y</c>, <c>z</c> or <c>w</c>.</returns>
    public static bool TryComponentIndex(string member, out int index) {
        index = ((member.Length == 1) ? ComponentNames.IndexOf(value: member[0]) : -1);

        return (index >= 0);
    }
    // The component names in index order: `.x` reads element 0.
    private const string ComponentNames = "xyzw";
    // The operand is lowered under the SAME fieldKey, so a unit inside it converts against the field the sign is
    // written for; the sign is then applied to the converted number.
    private static JsonNode? EvaluateUnary(UnaryExpressionNode un, DocumentScope scope, string? fieldKey) =>
        ApplyUnary(operand: EvaluateValue(un.Operand, scope, fieldKey), @operator: un.Operator, scope: scope, span: un.Span);
    // A run of one prefix operator applies it once per writing, innermost first, over its operand evaluated once.
    private static JsonNode? EvaluatePrefixes(PrefixChainExpressionNode prefixes, DocumentScope scope, string? fieldKey) {
        var value = EvaluateValue(prefixes.Operand, scope, fieldKey);

        for (var index = 0; (index < prefixes.Count); index++) {
            value = ApplyUnary(operand: value, @operator: prefixes.Operator, scope: scope, span: prefixes.Span);
        }
        return value;
    }
    // A run of one operator level folds left to right as the operations it stands for (ChainExpressionNode.Link), each
    // operator applied by the one binary fold, and `and`/`or` stop where what is folded so far decides them.
    private static JsonNode? EvaluateChain(ChainExpressionNode chain, DocumentScope scope, string? fieldKey) {
        var value = EvaluateValue(expr: chain.Operands[0], scope: scope, fieldKey: fieldKey);

        for (var index = 0; (index < chain.Operators.Count); index++) {
            var symbol = chain.Operators[index];

            if (symbol is "and" or "or") {
                if (IsRefusedRead(value: value)) { return value; }
                var truth = IsTruthy(node: value);

                if (ShortCircuits(left: truth, symbol: symbol)) {
                    value = JsonValue.Create(value: (truth ? 1L : 0L));
                    continue;
                }
                var right = EvaluateValue(expr: chain.Operands[index + 1], scope: scope, fieldKey: fieldKey);

                value = (IsRefusedRead(value: right) ? right : JsonValue.Create(value: (IsTruthy(node: right) ? 1L : 0L)));
                continue;
            }
            value = ApplyBinary(
                bin: chain.Link(index: index, left: chain.Operands[index]),
                leftNode: value,
                rightNode: EvaluateValue(expr: chain.Operands[index + 1], scope: scope, fieldKey: fieldKey),
                scope: scope
            );
        }
        return value;
    }
    private static JsonNode? ApplyUnary(JsonNode? operand, string @operator, SourceSpan span, DocumentScope scope) {
        if (IsRefusedRead(value: operand)) { return operand; }
        if (@operator == "not") { return JsonValue.Create(value: (IsTruthy(node: operand) ? 0L : 1L)); }
        operand = TruthAsNumber(value: operand);
        // A sign applies to every element of a numeric array, as arithmetic does (EvaluateArrayBinary), so `-p` is the
        // point opposite `p`; nested arrays recurse.
        if ((@operator is "-" or "+") && (operand is JsonArray elements)) {
            scope.Budget.Collection(count: elements.Count, span: span);
            var signed = new JsonArray();

            foreach (var element in elements) {
                signed.AppendNode(item: ApplyUnary(operand: element, @operator: @operator, span: span, scope: scope));
            }
            return signed;
        }

        if (@operator == "~") {
            if (
                !DocumentNumbers.TryInteger(
                    node: operand,
                    number: out var bits
                ) ||
                !ExpressionArithmetic.TryUnary(
                    kind: CellKind.Int,
                    operand: bits,
                    operation: ExpressionOp.BitNot,
                    value: out var complement
                )
            ) {
                return Refuse(
                    scope: scope,
                    code: PuckDiagnosticCodes.InvalidValue,
                    message: DiagnosticText.Compose(
                    fix: "Use a whole number the compiler can compute",
                    problem: "'~' takes a signed 64-bit whole number known at compile time, and its operand is not one"
                ),
                    span: span
                );
            }

            return JsonValue.Create(value: complement);
        }

        if (DocumentNumbers.TryInteger(
            node: operand,
            number: out var integer
        )) {
            if (
                (@operator == "-") &&
                (integer == long.MinValue)
            ) {
                throw new DocumentEvaluationException(
                    "Integer negation exceeds the signed 64-bit range.",
                    span,
                    PuckDiagnosticCodes.InvalidValue
                );
            }
            return JsonValue.Create(((@operator == "-")
                ? -integer
                : integer));
        }
        if (DocumentNumbers.TryExact(
            node: operand,
            number: out var exact
        )) {
            return DocumentNumberSpelling.ExactNode(number: ((@operator == "-")
                ? -exact
                : exact));
        }
        if (!TryReadNumber(
            node: operand,
            number: out var number
        )) {
            return Refuse(
                scope: scope,
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                fix: "Apply it to a number",
                problem: "A unary numeric operator ('-' or '+') is applied to a value that is not a number"
            ),
                span: span
            );
        }

        return NumberNode(
            value: ((@operator == "-")
            ? -number
            : number),
            span: span
        );
    }

    // A hole's value as it reads inside a string. A whole number prints without a decimal point, so
    // `$"row-{floor(i / 4)}"` reads "row-1" rather than "row-1.0".
    internal static string FormatHole(JsonNode? node) {
        if (node is not JsonValue value) {
            return (node?.ToJsonString() ?? string.Empty);
        }

        // Asking a number for text boxes it, so only a value that is text is asked.
        if ((value.GetValueKind() == System.Text.Json.JsonValueKind.String) && value.TryGetValue<string>(value: out var text)) {
            return text;
        }

        if (value.TryGetValue<bool>(value: out var flag)) {
            return (flag
                ? "true"
                : "false"
            );
        }

        if (value.TryGetValue<long>(value: out var whole)) {
            return whole.ToString(provider: CultureInfo.InvariantCulture);
        }

        return DocumentNumberSpelling.Canonical(node: value)!.ToJsonString();
    }

    private static JsonNode? LowerLiteral(LiteralExpressionNode lit, string? fieldKey, DocumentScope scope) {
        if (lit.Value is null) {
            return null;
        }

        if (lit.Value is bool b) {
            return JsonValue.Create(value: b);
        }

        if (lit.Value is string s) {
            var literalText = JsonValue.Create(value: s);

            scope.Vocabulary.NoteWrittenString(scope: scope, value: literalText);
            return literalText;
        }

        var numVal = lit.Value switch {
            long l => l,
            double d => d,
            int i => i,
            _ => Convert.ToDouble(
            value: lit.Value,
            provider: CultureInfo.InvariantCulture
        ),
        };
        // A literal that kept its text lowers as the decimal it spells, so no digit an author wrote is lost to a
        // binary approximation on the way to a decimal field.
        decimal? authored = ((lit.Value is decimal exactValue) ? exactValue : ((lit.Value is long integer)
            ? integer
            : (DecimalValues.TryAuthored(
                authored: out var spelled,
                literal: lit
            )
                ? spelled
                : null
            )
        ));

        if (lit.Unit is not null) {
            return LowerUnitLiteral(
                authored: authored,
                numVal: numVal,
                unit: lit.Unit,
                fieldKey: fieldKey,
                span: lit.Span,
                scope: scope
            );
        }

        if (authored is { } exact) {
            return DocumentNumberSpelling.ExactNode(number: exact);
        }

        if (!double.IsFinite(d: numVal)) {
            throw new DocumentEvaluationException(
                "The literal is outside the finite numeric range.",
                lit.Span,
                PuckDiagnosticCodes.InvalidValue
            );
        }
        return JsonValue.Create(value: numVal);
    }
    // A number with a unit lowers to its value in the canonical units: metres, seconds, lumens, candela, kelvin, and an
    // angle in degrees where the field holds degrees and in radians everywhere else. Whether the value's dimension
    // belongs in its field is DocumentDimensions' judgement, made on the whole expression the field receives, so a
    // unit here only converts; a unit no suffix spells is refused.
    private static JsonNode LowerUnitLiteral(double numVal, decimal? authored, string unit, string? fieldKey, SourceSpan span, DocumentScope scope) {
        if (!UnitConversion.TryRead(
            degrees: (DocumentDimensions.DestinationOf(fieldKey: fieldKey, scope: scope)?.Degrees == true),
            unit: unit,
            value: out var read
        )) {
            DocumentDimensions.ReportUnknownUnit(scope: scope, span: span, unit: unit);

            return JsonValue.Create(value: numVal);
        }

        if ((authored is { } exact) && (read.Exact is { } worth) && UnitConversion.TryScaleExact(scaled: out var scaled, value: exact, worth: worth)) {
            return DocumentNumberSpelling.ExactNode(number: scaled);
        }

        return NumberNode(
            span: span,
            value: UnitConversion.Scale(factor: read.Factor, value: numVal)
        );
    }
    // A block or row declaration whose bare NAME is a template parameter or one of the template's own lets takes the
    // text it holds as its name, so one template can declare a differently named row per invocation, at any depth of
    // the body (`prototypes { prototype id { } }` as `prototype id { }`). A quoted name is a literal and is never looked
    // up, and a name a loop or a `let` between the body and the statement binds is that binding's and is left as
    // written. A row declaration's interpolated name directly in the body is computed here, under the invocation's
    // arguments, so the template's index of what it declares reads the name the row takes; a nested one is computed
    // where its section lowers it, in the scope its loops bind.
    private static StatementNode Rename(StatementNode statement, DocumentScope scope, ImmutableHashSet<string> names) {
        var resolved = ResolveDeclarationName(scope: scope, statement: statement);

        return (names.IsEmpty ? resolved : RenameNested(names: names, scope: scope, shadowed: [], statement: RenameDeclared(names: names, scope: scope, shadowed: [], statement: resolved)));
    }
    // The names a template body's declarations may be renamed by: its parameters and the lets written directly in it.
    private static ImmutableHashSet<string> RenamingNames(TemplateNode template) => [
        .. template.Parameters.Select(selector: static parameter => parameter.Name),
        .. template.Body.Statements.OfType<LetNode>().Select(selector: static binding => binding.Name),
    ];
    private static StatementNode RenameNested(StatementNode statement, DocumentScope scope, ImmutableHashSet<string> names, ImmutableHashSet<string> shadowed) {
        switch (statement) {
            case BlockNode block:
                return ((Children(parent: block, statements: block.Statements) is { } statements) ? (block with { Statements = statements }) : block);
            case ForStatementNode loop:
                return ((Children(parent: loop, statements: loop.Body) is { } body) ? (loop with { Body = body }) : loop);
            case ConditionalStatementNode branch: {
                    var then = Children(parent: branch, statements: branch.Then);
                    var otherwise = ((branch.Else is { } written) ? Children(parent: branch, statements: written) : null);

                    return (((then is null) && (otherwise is null)) ? branch : (branch with { Then = (then ?? branch.Then), Else = (otherwise ?? branch.Else) }));
                }
            default:
                return statement;
        }

        // The statements with each renamed, or null when none changes, so an unchanged body keeps its nodes.
        List<StatementNode>? Children(StatementNode parent, IReadOnlyList<StatementNode> statements) {
            List<StatementNode>? changed = null;

            for (var index = 0; (index < statements.Count); index++) {
                var child = statements[index];
                var hidden = shadowed.Union(other: SyntaxScopes.Binds(child: child, node: parent, vocabulary: scope.Vocabulary).Select(selector: static binder => binder.Name));
                var renamed = RenameNested(names: names, scope: scope, shadowed: hidden, statement: RenameDeclared(names: names, scope: scope, shadowed: hidden, statement: child));

                if ((changed is null) && !ReferenceEquals(objA: renamed, objB: child)) {
                    changed = [.. statements.Take(count: index)];
                }
                changed?.Add(item: renamed);
            }
            return changed;
        }
    }
    // A bare name one of `names` binds to text, unless a binding between the template body and the statement hides it.
    private static StatementNode RenameDeclared(StatementNode statement, DocumentScope scope, ImmutableHashSet<string> names, ImmutableHashSet<string> shadowed) {
        var written = (statement switch {
            StateTableDeclarationNode table => table.Name,
            StateSlotDeclarationNode slot => slot.Name,
            StatePileDeclarationNode pile => pile.Name,
            StateGridDeclarationNode grid => grid.Name,
            BlockNode { NameQuoted: false } block => block.Name,
            RuleBlockNode { NameQuoted: false } rule => rule.Name,
            _ => null,
        });

        if (
            string.IsNullOrEmpty(value: written) ||
            !names.Contains(item: written) ||
            shadowed.Contains(item: written) ||
            !scope.TryReadBinding(written, out var bound) ||
            (bound is not JsonValue text) ||
            !text.TryGetValue<string>(value: out var renamed) ||
            (renamed.Length == 0)
        ) {
            return statement;
        }

        return (statement switch {
            BlockNode block => (block with { Name = renamed }),
            RuleBlockNode rule => (rule with { Name = renamed }),
            _ => NamedDeclaration(name: renamed, statement: statement),
        });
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
            } else if ((target[name], member) is (JsonArray, JsonArray) or (JsonObject, JsonObject) || !target.ContainsKey(propertyName: name)) {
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
                if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofInsertion(table: origins, key: target); }
                origins[target] = members;
            }
            if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteProofAssignment(table: members, key: key); }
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
            var metadataOrder = (right == "$type").CompareTo(left == "$type");
            return ((metadataOrder != 0) ? metadataOrder : string.CompareOrdinal(strA: left, strB: right));
        }
    }
    /// <summary>Expands a <c>for</c> block, emitting its body once per element of the sequence.</summary>
    /// <param name="loop">The loop as written.</param>
    /// <param name="target">The object the body's statements land in.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="sink">The vocabulary's own statement processor.</param>
    /// <param name="bindLets">Whether to evaluate and bind compile-time <c>let</c> statements inside the loop body.</param>
    /// <remarks>Compile-time: the document carries the statements produced, never the loop. The bound names are
    /// locals, so they shadow a constant of the same name for the length of one iteration and are gone after.</remarks>
    public static void ExpandFor(ForStatementNode loop, JsonObject target, DocumentScope scope, Action<StatementNode, JsonObject, DocumentScope> sink, bool bindLets = true) {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sink);

        foreach (var (statement, iteration) in ExpandForStatements(
            bindLets: bindLets,
            loop: loop,
            scope: scope
        )) {
            sink(
                statement,
                target,
                iteration
            );
        }
    }
    /// <summary>Flattens a <c>for</c> into the statements it produces, each paired with the scope its bindings are
    /// live in, for a section whose rows a dedicated dispatcher reads.</summary>
    /// <param name="loop">The loop as written.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="bindLets">Whether to evaluate and bind compile-time <c>let</c> statements inside the loop body
    /// rather than yielding them (false for vocabularies such as <c>shade</c> whose <c>let</c>s hold runtime
    /// expressions).</param>
    /// <param name="ruleBody">Whether the loop stands in a rule body, where a bound <c>let</c> shadows a rule local of
    /// its name (<see cref="DocumentScope.WithRuleBinders"/>).</param>
    /// <returns>Each produced statement and the scope to lower it under.</returns>
    public static IEnumerable<(StatementNode Statement, DocumentScope Scope)> ExpandForStatements(ForStatementNode loop, DocumentScope scope, bool bindLets = true, bool ruleBody = false) {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(scope);
        using var expansion = scope.Budget.Expand(label: "Expanded 'for' loop here.", sourcePath: scope.SourcePath, span: loop.Span);

        if (!ValidateForBody(
            loop: loop,
            scope: scope
        )) {
            yield break;
        }

        foreach (var iteration in IterateForSequence(
            indexName: loop.Index,
            itemName: loop.Item,
            scope: scope,
            sequenceExpr: loop.Sequence,
            span: loop.Span
        )) {
            var active = iteration;

            foreach (var statement in loop.Body) {
                scope.Budget.Spend(
                    count: 1,
                    span: statement.Span
                );
                if (bindLets && (statement is LetNode binding)) {
                    active = BindLocalLet(binding: binding, ruleBody: ruleBody, scope: active);
                    continue;
                }
                yield return (statement, active);
            }
        }
    }
    /// <summary>Expands a compile-time <c>if</c>, emitting the statements of the branch its condition selects.</summary>
    /// <param name="branch">The conditional as written.</param>
    /// <param name="target">The object the branch's statements land in.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="sink">The vocabulary's own statement processor.</param>
    /// <param name="bindLets">Whether to evaluate and bind compile-time <c>let</c> statements inside the branch.</param>
    public static void ExpandConditional(ConditionalStatementNode branch, JsonObject target, DocumentScope scope, Action<StatementNode, JsonObject, DocumentScope> sink, bool bindLets = true) {
        ArgumentNullException.ThrowIfNull(sink);

        foreach (var (statement, active) in ExpandConditionalStatements(bindLets: bindLets, branch: branch, scope: scope)) {
            sink(statement, target, active);
        }
    }
    /// <summary>Flattens a compile-time <c>if</c> into the statements of the branch its condition selects, each paired
    /// with the scope its bindings are live in. The condition reads as a truth value (zero and absence are false), and
    /// the branch it rules out is never lowered, as <c>for k in range(0, cond ? 1 : 0)</c> never lowers its body. A
    /// branch is written once, so unlike a <c>for</c> body it may hold field assignments.</summary>
    /// <param name="branch">The conditional as written.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="bindLets">Whether to evaluate and bind compile-time <c>let</c> statements inside the branch rather
    /// than yielding them.</param>
    /// <param name="ruleBody">Whether the branch stands in a rule body, where a bound <c>let</c> shadows a rule local
    /// of its name (<see cref="DocumentScope.WithRuleBinders"/>).</param>
    /// <returns>Each produced statement and the scope to lower it under.</returns>
    public static IEnumerable<(StatementNode Statement, DocumentScope Scope)> ExpandConditionalStatements(ConditionalStatementNode branch, DocumentScope scope, bool bindLets = true, bool ruleBody = false) {
        ArgumentNullException.ThrowIfNull(branch);
        ArgumentNullException.ThrowIfNull(scope);
        using var expansion = scope.Budget.Expand(label: "Expanded 'if' branch here.", sourcePath: scope.SourcePath, span: branch.Span);

        var chosen = (IsTruthy(node: EvaluateValue(expr: branch.Condition, scope: scope)) ? branch.Then : branch.Else);
        var active = scope;

        foreach (var statement in (chosen ?? [])) {
            scope.Budget.Spend(count: 1, span: statement.Span);
            if (bindLets && (statement is LetNode binding)) {
                active = BindLocalLet(binding: binding, ruleBody: ruleBody, scope: active);
                continue;
            }
            if (statement is ConditionalStatementNode nested) {
                foreach (var produced in ExpandConditionalStatements(bindLets: bindLets, branch: nested, ruleBody: ruleBody, scope: active)) {
                    yield return produced;
                }
                continue;
            }
            yield return (statement, active);
        }
    }

    // The one iteration walk shared by statement `for` (`ExpandForStatements`) and list `for` (`AppendForExpression`).
    private static IEnumerable<DocumentScope> IterateForSequence(ExpressionNode sequenceExpr, string itemName, string? indexName, SourceSpan span, DocumentScope scope) {
        // A bare name no binding holds (a row, a rule local, a word) is no text to walk, even though it evaluates as
        // its own spelling where a word is a value: only a written string, or a binding holding one, is walked.
        var unbound = (sequenceExpr is IdentifierExpressionNode { Name: var name } &&
            !name.Contains(value: QualifiedName.Separator) && !scope.TryGetRefusedBinding(name: name, refusal: out _) &&
            !scope.TryEvaluateBinding(name, null, out _, out var noValue) && (noValue is null));
        var value = (unbound ? null : EvaluateValue(expr: sequenceExpr, scope: scope));

        if (DocumentBuiltins.AsSequence(value: value, scope: scope, span: sequenceExpr.Span) is not { } sequence) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.ForSequenceRefused,
                message: DiagnosticText.Compose(
                    example: "'for item in [1, 2, 3] { ... }', or 'for i in range(0, 4) { ... }'",
                    fix: "Walk an array or string literal, a 'let' bound to one, or a collection function such as 'range'",
                    problem: "A 'for' needs an array or a string known at compile time"
                ),
                span: sequenceExpr.Span
            );

            yield break;
        }

        for (var index = 0; (index < sequence.Count); ++index) {
            scope.Budget.Spend(
                count: 1,
                span: span
            );

            yield return ((indexName is { } ordinal)
                ? scope.WithLocals(first: itemName, firstValue: sequence[index], second: ordinal, secondValue: JsonValue.Create(value: ((long)index)))
                : scope.WithLocal(name: itemName, value: sequence[index]));
        }
    }

    /// <summary>Binds one block- or loop-scoped <c>let</c> into a derived child scope, by need as a document
    /// <c>let</c> is (<see cref="BindLazily"/>): evaluated in <paramref name="scope"/>, with the loop variables in
    /// flight there, when first read, once per iteration, and never when nothing reads it. A <c>let</c> holding a
    /// function or a lambda is called by its name.</summary>
    /// <param name="binding">The <c>let</c> declaration.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="ruleBody">Whether the <c>let</c> stands in a rule body, where it shadows a rule local of its name
    /// (<see cref="DocumentScope.WithRuleBinders"/>).</param>
    /// <returns>The child scope carrying the binding.</returns>
    public static DocumentScope BindLocalLet(LetNode binding, DocumentScope scope, bool ruleBody = false) {
        ArgumentNullException.ThrowIfNull(binding);
        ArgumentNullException.ThrowIfNull(scope);

        var bound = BindLazily(name: binding.Name, scope: scope, value: binding.Value);

        return (ruleBody ? bound.WithRuleBinders(names: [binding.Name]) : bound);
    }
    /// <summary>Binds a name by need: the returned scope reads <paramref name="name"/> as <paramref name="value"/>
    /// evaluated in <paramref name="scope"/>, once for each field it fills, when it is first read, and never when nothing
    /// reads it; a function or lambda it holds is called by the name. A <c>let … in</c> and a block's <c>let</c> are
    /// bound here; a call's arguments are bound by need the same way, once each (<see cref="BindCall"/>).</summary>
    /// <param name="scope">The scope the value is written in.</param>
    /// <param name="name">The bound name.</param>
    /// <param name="value">The value as written.</param>
    /// <returns>The child scope carrying the binding.</returns>
    /// <remarks>A name a local of <paramref name="scope"/> already bears is bound as a local evaluated now, since a
    /// local hides every binding of its name.</remarks>
    public static DocumentScope BindLazily(DocumentScope scope, string name, ExpressionNode value) {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        if (scope.Locals.ContainsKey(key: name)) {
            return scope.WithLocal(name: name, value: (IsCallable(expression: value, scope: scope) ? null : EvaluateValue(expr: value, scope: scope)));
        }
        var bound = scope.WithConstants(invocationConstants: scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals);

        bound.BindArgument(caller: scope, expression: new LazyLet(ByNeed: new DocumentByNeed(boundAt: DocumentBindingSerials.Next()), Name: name, Scope: scope, Source: value), name: name);
        return bound;
    }

    private static void AppendArrayElements(IReadOnlyList<ExpressionNode> elements, JsonArray into, string? fieldKey, DocumentScope scope) {
        for (var index = 0; (index < elements.Count); index++) {
            var element = elements[index];

            if (element is ForExpressionNode loop) {
                AppendForExpression(
                    fieldKey: fieldKey,
                    into: into,
                    loop: loop,
                    scope: scope
                );
                continue;
            }

            into.AppendNode(item: LowerElement(
                element: element,
                fieldKey: fieldKey,
                index: into.Count,
                scope: scope
            ));
        }
    }
    private static void AppendForExpression(ForExpressionNode loop, JsonArray into, string? fieldKey, DocumentScope scope) {
        using var expansion = scope.Budget.Expand(label: "Expanded 'for' loop here.", sourcePath: scope.SourcePath, span: loop.Span);

        foreach (var iteration in IterateForSequence(
            indexName: loop.Index,
            itemName: loop.Item,
            scope: scope,
            sequenceExpr: loop.Sequence,
            span: loop.Span
        )) {
            var active = iteration;

            foreach (var binding in loop.Bindings) {
                scope.Budget.Spend(
                    count: 1,
                    span: binding.Span
                );
                active = BindLocalLet(binding: binding, scope: active);
            }

            AppendArrayElements(
                elements: loop.Body,
                fieldKey: fieldKey,
                into: into,
                scope: active
            );
        }
    }

    /// <summary>Expands a template invocation, binding its arguments and feeding each statement of its body to
    /// <paramref name="sink"/> under a scope carrying those bindings as constants.</summary>
    /// <param name="call">The invocation as written.</param>
    /// <param name="target">The object the expanded statements land in.</param>
    /// <param name="scope">The invoking scope.</param>
    /// <param name="sink">The vocabulary's own statement processor.</param>
    /// <param name="annotations">An optional isolated annotation set for this expansion.</param>
    /// <param name="bindArgument">An optional transform applied after type validation and before an argument is
    /// bound. A vocabulary can use this to preserve reference provenance through later document rewrites.</param>
    /// <param name="initializeInvocation">An optional initializer run after declarations and arguments are bound,
    /// before the body is lowered.</param>
    /// <param name="inRuleBody">Whether the call stands in a rule body, the one place a <c>rule template</c> is
    /// called and a document template is not.</param>
    public static void ExpandTemplate(
        CallExpressionNode call,
        JsonObject target,
        DocumentScope scope,
        Action<StatementNode, JsonObject, DocumentScope> sink,
        DocumentAnnotations? annotations = null,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, ExpressionNode>? bindArgument = null,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation = null,
        bool inRuleBody = false
    ) {
        ArgumentNullException.ThrowIfNull(call);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(sink);
        using var invocation = BindTemplate(annotations: annotations, bindArgument: bindArgument, call: call, inRuleBody: inRuleBody, initializeInvocation: initializeInvocation, scope: scope);

        if (invocation is null) { return; }
        ExpandInvocation(invocation: invocation, scope: scope, sink: sink, target: target);
    }

    /// <summary>Expands a statement-position template into an isolated overlay, serving its kept expansion when its
    /// reads still stand.</summary>
    /// <param name="call">The invocation as written.</param>
    /// <param name="overlay">The fresh object to lower into, replaced by a copy when served.</param>
    /// <param name="scope">The caller's scope.</param>
    /// <param name="sink">The vocabulary's statement lowerer.</param>
    /// <param name="entries">The overlay's isolated source map entries.</param>
    /// <param name="context">The vocabulary's additional inputs at this position, or null when they cannot be replayed.</param>
    /// <param name="landing">The target the vocabulary merges the overlay into.</param>
    /// <param name="replay">Reopens this door at a parent's proof site.</param>
    /// <param name="proving">Whether only the expansion's stamp and catalog effects are needed.</param>
    /// <returns>The child's stamp when an enclosing expansion needs it and the child can be kept.</returns>
    public static DocumentKeptEvaluations.ExpansionStamp? ExpandTemplateOverlay(CallExpressionNode call, ref JsonObject overlay, DocumentScope scope, Action<StatementNode, JsonObject, DocumentScope> sink, SourceMap.IsolatedEntries? entries, string? context, JsonObject landing, DocumentKeptEvaluations.ReplayExpansion replay, bool proving) {
        var target = overlay;
        var stamp = (context is null ? Expand(false)
            : DocumentKeptEvaluations.ExpandChild(call: call, calling: scope, landing: landing, replay: replay, proving: proving, expand: Expand));

        overlay = target;
        return stamp;

        DocumentKeptEvaluations.ExpansionStamp? Expand(bool stamping) {
            using var invocation = BindTemplate(annotations: null, bindArgument: null, call: call, inRuleBody: false, initializeInvocation: null, scope: scope);
            if (invocation is null) { return null; }

            if ((context is not null) && (scope.Budget.Kept is { } kept)) {
                var expanded = kept.Expand(call: call, calling: scope, context: context, entries: entries, evaluate: Evaluate, invocation: invocation, overlay: target, proving: proving, replay: replay, stamping: stamping);

                target = expanded.Value;
                return expanded.Stamp;
            }
            if (!proving) { _ = Evaluate(); }
            return null;

            JsonNode Evaluate() {
                ExpandInvocation(invocation: invocation, scope: scope, sink: sink, target: target);
                return target;
            }
        }
    }
    // Feeds each statement of a bound invocation's body to the vocabulary's sink, under the invocation's scope.
    private static void ExpandInvocation(TemplateInvocation invocation, JsonObject target, DocumentScope scope, Action<StatementNode, JsonObject, DocumentScope> sink) {
        foreach (var statement in invocation.Body) {
            scope.Budget.Spend(count: 1, span: statement.Span);
            try {
                sink(statement, target, invocation.Scope);
            } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
                throw scope.Diagnostics.Attribute(error: error);
            }
        }
    }

    /// <summary>A template invocation bound before any statement of its body expands: its arguments validated and
    /// bound and its body's declarations indexed, under the expansion level, the defining source's
    /// origin and the diagnostics' source it holds until it is disposed. A kept expansion's record begins after the
    /// invocation is bound (<see cref="BoundAt"/>), so its parameters are bindings the expansion made, never reads of a
    /// scope older than it, as a kept call's are (<see cref="DocumentKeptEvaluations"/>).</summary>
    internal sealed class TemplateInvocation : IDisposable {
        private readonly DocumentEvaluationBudget.DepthScope m_expansion;
        private IDisposable? m_definitionOrigin;
        private IDisposable? m_templateSource;
        private bool m_disposed;

        internal TemplateInvocation(TemplateNode template, string name, DocumentEvaluationBudget.DepthScope expansion, long boundAt, DocumentScope definition, DocumentScope scope) =>
            (Template, Name, m_expansion, BoundAt, Definition, Scope) = (template, name, expansion, boundAt, definition, scope);

        /// <summary>Gets the template invoked.</summary>
        public TemplateNode Template { get; }
        /// <summary>Gets the name the template was found under (the call's, or the name a binding of it held).</summary>
        public string Name { get; }
        /// <summary>Gets the serial taken before the invocation's scope was made, on this thread's clock
        /// (<see cref="DocumentBindingSerials"/>): every binding the invocation made is at or after it.</summary>
        public long BoundAt { get; }
        /// <summary>Gets the scope the body's statements lower in, its parameters bound as constants.</summary>
        public DocumentScope Scope { get; }
        internal DocumentScope Definition { get; }
        /// <summary>Gets the body's statements, renamed as the invocation names them.</summary>
        public IReadOnlyList<StatementNode> Body => (field ??= RenameBody());

        private StatementNode[] RenameBody() {
            var statements = Template.Body.Statements;
            var names = RenamingNames(template: Template);
            var body = new StatementNode[statements.Count];

            try {
                for (var index = 0; (index < body.Length); index++) {
                    body[index] = Rename(names: names, scope: Scope, statement: statements[index]);
                }
            } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
                throw Scope.Diagnostics.Attribute(error: error);
            }
            return body;
        }

        internal void Hold(IDisposable? definitionOrigin) => m_definitionOrigin = definitionOrigin;
        internal void HoldSource(IDisposable? templateSource) => m_templateSource = templateSource;

        /// <summary>Releases what the invocation holds, the innermost first.</summary>
        public void Dispose() {
            if (m_disposed) { return; }
            m_disposed = true;
            m_templateSource?.Dispose();
            m_definitionOrigin?.Dispose();
            m_expansion.Dispose();
        }
    }

    private static IEnumerable<(StatementNode Statement, DocumentScope Scope)> TemplateStatements(
        CallExpressionNode call,
        DocumentScope scope,
        DocumentAnnotations? annotations,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, ExpressionNode>? bindArgument,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation,
        bool inRuleBody
    ) {
        using var invocation = BindTemplate(annotations: annotations, bindArgument: bindArgument, call: call, inRuleBody: inRuleBody, initializeInvocation: initializeInvocation, scope: scope);

        if (invocation is null) { yield break; }
        foreach (var statement in invocation.Body) {
            scope.Budget.Spend(count: 1, span: statement.Span);
            yield return (statement, invocation.Scope);
        }
    }

    // Binds a template invocation (TemplateInvocation): null after a refusal, which is reported at the call.
    private static TemplateInvocation? BindTemplate(
        CallExpressionNode call,
        DocumentScope scope,
        DocumentAnnotations? annotations,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, ExpressionNode>? bindArgument,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation,
        bool inRuleBody
    ) {
        var namedArgumentSeen = false;
        foreach (var argument in call.Arguments) {
            if (argument.Name is not null) {
                namedArgumentSeen = true;
            } else if (namedArgumentSeen) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.TemplateArgument,
                    message: "A positional argument cannot follow a named argument. Put positional arguments first or name this argument.",
                    span: argument.Span);
                return null;
            }
        }
        // The invocation holds the level until it is disposed; the scopes it hands out carry it, so a caller that
        // collects the statements re-enters it for the lowering (DocumentScope.EnterOrigin).
        var expansion = scope.Budget.Expand(level: new ExpansionLevel(label: $"Expanded '{call.Name}' here.", sourcePath: scope.SourcePath, span: call.Span));
        TemplateInvocation? bound = null;

        try {
            bound = BindTemplate(call: call, scope: scope, annotations: annotations, bindArgument: bindArgument, initializeInvocation: initializeInvocation, inRuleBody: inRuleBody, expansion: expansion);
        } finally {
            if (bound is null) { expansion.Dispose(); }
        }
        return bound;
    }
    // BindTemplate under the expansion level it took: the invocation owns the level from when it is made, and a refusal
    // before then leaves the caller to release it.
    private static TemplateInvocation? BindTemplate(
        CallExpressionNode call,
        DocumentScope scope,
        DocumentAnnotations? annotations,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, ExpressionNode>? bindArgument,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation,
        bool inRuleBody,
        DocumentEvaluationBudget.DepthScope expansion
    ) {
        var templateName = call.Name;

        if (TryHeldReference(member: DocumentCallableReference.TemplateMember, name: call.Name, referenced: out var referenced, scope: scope)) {
            templateName = referenced;
        }

        if (!scope.TryTemplate(
            name: templateName,
            template: out var template
        )) {
            if (scope.Diagnostics.MayComeFromFailedImport(name: templateName)) { return null; }
            var suggestion = DocumentNearestNames.Suggestion(
                candidates: scope.Templates.Keys,
                name: call.Name
            );

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.UnknownTemplate,
                message: $"{DiagnosticText.Compose(problem: $"'{call.Name}' is not a template or module in scope")}{suggestion} {DiagnosticText.Compose(problem: "Declare it with 'template', or add the 'import' that provides it")}",
                span: call.Span
            );
            return null;
        }
        if (template.IsRuleBody != inRuleBody) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.InvalidValue,
                message: (template.IsRuleBody
                    ? DiagnosticText.Compose(
                        fix: "Call it from inside a rule body, or declare it with 'template' instead of 'rule template' to use it in the document",
                        problem: $"'{templateName}' is a rule template, whose locals, gate and effects splice into a rule body, and it is called outside one")
                    : DiagnosticText.Compose(
                        fix: "Declare a 'rule template' for statements a rule body calls",
                        problem: $"'{templateName}' is a document template, and a rule body can only call a rule template")),
                span: call.Span
            );
            return null;
        }
        var definitionOrigin = scope.SourceMap?.PushOrigin(sourcePath: template.DefinitionPath);
        IDisposable? templateSourceGuard = null;
        TemplateInvocation? invocation = null;

        try {
            invocation = BindTemplateBody(call: call, scope: scope, annotations: annotations, bindArgument: bindArgument, initializeInvocation: initializeInvocation, template: template, templateName: templateName, expansion: expansion, templateSourceGuard: out templateSourceGuard);
        } finally {
            if (invocation is null) {
                templateSourceGuard?.Dispose();
                definitionOrigin?.Dispose();
            } else {
                invocation.Hold(definitionOrigin: definitionOrigin);
                invocation.HoldSource(templateSource: templateSourceGuard);
            }
        }
        return invocation;
    }
    // BindTemplate once the template is found, under its defining source's origin: null after a refusal. The source the
    // diagnostics read the body against (`templateSourceGuard`) is pushed once the arguments are bound.
    private static TemplateInvocation? BindTemplateBody(
        CallExpressionNode call,
        DocumentScope scope,
        DocumentAnnotations? annotations,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, ExpressionNode>? bindArgument,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation,
        TemplateNode template,
        string templateName,
        DocumentEvaluationBudget.DepthScope expansion,
        out IDisposable? templateSourceGuard
    ) {
        templateSourceGuard = null;
        var definitionScope = scope.TemplateDefinitionScope(name: templateName);

        if (template.DefinitionPath is not null) { definitionScope = definitionScope.WithBasePath(basePath: Path.GetDirectoryName(path: template.DefinitionPath)); }
        // Every binding the invocation makes (its parameters, its body's declarations) is at or after this serial.
        var boundAt = DocumentBindingSerials.Next();
        var invocationScope = definitionScope.WithConstants(
            annotations: (annotations ?? scope.Annotations),
            invocationConstants: definitionScope.Constants.Derive(),
            diagnostics: scope.Diagnostics,
            sourcePath: template.DefinitionPath
        ).WithActiveTemplateParameters(names: template.Parameters.Select(selector: static parameter => parameter.Name));
        // A template writes into the caller's document position. A module builds its own document before merging.
        invocationScope.CurrentPointer = template.IsModule ? string.Empty : scope.CurrentPointer;
        var consumed = new HashSet<int>();
        var boundArgIndices = new int[template.Parameters.Count];
        var kind = (template.IsModule ? "Module" : "Template");
        var parameterNames = template.Parameters.Select(selector: static parameter => parameter.Name).ToArray();
        var parameterList = ((parameterNames.Length == 0) ? "none" : string.Join(separator: ", ", values: parameterNames));
        var declarationLink = ((template.Span.Line > 0)
            ? new DiagnosticRelated(Message: $"{kind} '{templateName}' declared here.", SourcePath: template.DefinitionPath, Span: template.Span)
            : null);
        var argumentError = false;

        Array.Fill(array: boundArgIndices, value: -1);

        for (var index = 0; (index < template.Parameters.Count); ++index) {
            var param = template.Parameters[index];
            ExpressionNode? boundValue = null;
            var boundArgIndex = -1;

            for (var argumentIndex = 0; (argumentIndex < call.Arguments.Count); ++argumentIndex) {
                var arg = call.Arguments[argumentIndex];

                if (string.Equals(
                    a: arg.Name,
                    b: param.Name,
                    comparisonType: StringComparison.Ordinal
                )) {
                    if (boundValue is not null) {
                        var earlierArg = ((boundArgIndex >= 0)
                            ? new DiagnosticRelated(Message: $"Earlier argument for '{param.Name}' passed here.", SourcePath: scope.SourcePath, Span: call.Arguments[boundArgIndex].Span)
                            : declarationLink);

                        scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                            code: PuckDiagnosticCodes.TemplateArgument,
                            message: DiagnosticText.Compose(
                                fix: $"Pass it once. The parameters are: {parameterList}",
                                problem: $"{kind} '{templateName}' receives the argument '{param.Name}' more than once"
                            ),
                            span: arg.Span
                        ) with { Related = earlierArg });
                        consumed.Add(item: argumentIndex);
                        argumentError = true;
                        continue;
                    }
                    boundValue = arg.Value;
                    boundArgIndex = argumentIndex;
                    boundArgIndices[index] = argumentIndex;
                    consumed.Add(item: argumentIndex);
                }
            }

            if (
                (boundValue is null) &&
                (index < call.Arguments.Count) &&
                (call.Arguments[index].Name is null)
            ) {
                boundValue = call.Arguments[index].Value;
                boundArgIndices[index] = index;
                consumed.Add(item: index);
            }

            var isDefault = (boundValue is null);

            boundValue ??= param.DefaultValue;

            if (boundValue is not null) {
                var argScope = (isDefault ? invocationScope : scope);
                using var argSourceGuard = scope.Diagnostics.PushSource(sourcePath: argScope.SourcePath);

                try {
                    if (!ValidateModuleArgument(lowered: out var typed, parameter: param, scope: argScope, value: boundValue)) {
                        return null;
                    }
                    // A Point or an Angle is converted where it is passed (metres, degrees), so the module reads a plain
                    // number wherever it uses the parameter, as a field of that kind would have read the argument.
                    var boundArgument = (((param.Kind is "Point" or "Angle") && (typed is not null)) ? Formatting.PuckPrinter.ValueSyntax(value: typed) : boundValue);

                    if (param.Unit is { } paramUnit) {
                        var annotated = new UnitAnnotationNode(
                            Column: boundValue.Column,
                            Length: boundValue.Length,
                            Line: boundValue.Line,
                            Offset: boundValue.Offset,
                            Unit: paramUnit,
                            Value: boundValue
                        );

                        _ = DocumentDimensions.ReadsInUnit(annotation: annotated, scope: argScope);
                        boundArgument = annotated;
                    }
                    invocationScope.BindArgument(
                        param.Name,
                        (bindArgument?.Invoke(param, boundArgument, argScope) ?? boundArgument),
                        argScope,
                        requiredExports: (param.Kind == "Module" && boundValue is IdentifierExpressionNode forwarded)
                            ? [.. param.RequiredExports.Union(second: argScope.RequiredModuleExports(name: forwarded.Name), comparer: StringComparer.Ordinal)]
                            : param.RequiredExports,
                        templateBoundAt: boundAt
                    );
                } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
                    throw scope.Diagnostics.Attribute(error: error);
                }
            } else {
                var paramLink = ((param.Span.Line > 0)
                    ? new DiagnosticRelated(Message: $"Parameter '{param.Name}' declared here.", SourcePath: template.DefinitionPath, Span: param.Span)
                    : declarationLink);

                scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                    code: PuckDiagnosticCodes.TemplateArgument,
                    message: DiagnosticText.Compose(
                        fix: $"Pass it, or give the parameter a default ('{param.Name} = ...') in the declaration",
                        problem: $"{kind} '{templateName}' requires the argument '{param.Name}', and the call does not pass it"
                    ),
                    span: call.Span
                ) with { Related = paramLink });
                argumentError = true;
            }
        }

        if (consumed.Count != call.Arguments.Count) {
            for (var argumentIndex = 0; (argumentIndex < call.Arguments.Count); ++argumentIndex) {
                if (consumed.Contains(item: argumentIndex)) {
                    continue;
                }
                var arg = call.Arguments[argumentIndex];

                if (arg.Name is { } named) {
                    var suggestion = DocumentNearestNames.Suggestion(
                        candidates: parameterNames,
                        name: named
                    );

                    scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                        code: PuckDiagnosticCodes.TemplateArgument,
                        message: $"{DiagnosticText.Compose(problem: $"{kind} '{templateName}' has no parameter '{named}'")}{suggestion} {DiagnosticText.Compose(problem: $"Its parameters are: {parameterList}")}",
                        span: arg.Span
                    ) with { Related = declarationLink });
                } else if (argumentIndex < template.Parameters.Count) {
                    var namedArgIndex = boundArgIndices[argumentIndex];
                    var namedArgLink = ((namedArgIndex >= 0)
                        ? new DiagnosticRelated(Message: $"Named argument for '{template.Parameters[argumentIndex].Name}' passed here.", SourcePath: scope.SourcePath, Span: call.Arguments[namedArgIndex].Span)
                        : declarationLink);

                    scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                        code: PuckDiagnosticCodes.TemplateArgument,
                        message: DiagnosticText.Compose(
                            fix: $"Pass it once, either by position or by name. The parameters are: {parameterList}",
                            problem: $"{kind} '{templateName}' receives the parameter '{template.Parameters[argumentIndex].Name}' both by position and by name"
                        ),
                        span: arg.Span
                    ) with { Related = namedArgLink });
                } else {
                    scope.Diagnostics.Report(diagnostic: Diagnostic.Error(
                        code: PuckDiagnosticCodes.TemplateArgument,
                        message: DiagnosticText.Compose(
                            fix: $"Remove the extra arguments. The parameters are: {parameterList}",
                            problem: $"{kind} '{templateName}' takes at most {template.Parameters.Count.ToString(provider: CultureInfo.InvariantCulture)} arguments, and the call passes more"
                        ),
                        span: arg.Span
                    ) with { Related = declarationLink });
                }
            }
            argumentError = true;
        }

        if (argumentError) {
            return null;
        }

        var useSite = ((template.DefinitionPath is not null)
            ? new DiagnosticRelated(Message: $"Expanded from '{templateName}' here.", SourcePath: scope.SourcePath, Span: call.Span)
            : null);

        invocationScope = invocationScope.WithOriginRelated(related: useSite).WithLevel(level: expansion.Level!);

        templateSourceGuard = scope.Diagnostics.PushSource(related: useSite, sourcePath: template.DefinitionPath);

        var invocation = new TemplateInvocation(boundAt: boundAt, definition: definitionScope, expansion: expansion, name: templateName, scope: invocationScope, template: template);
        try {
            invocationScope.IndexDeclarations(statements: template.Body.Statements, bound: null, templateBoundAt: boundAt);
            initializeInvocation?.Invoke(invocationScope, invocation.Body);
        } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
            throw scope.Diagnostics.Attribute(error: error);
        }
        return invocation;
    }
    private static bool ValidateModuleArgument(TemplateParameterNode parameter, ExpressionNode value, DocumentScope scope, out JsonNode? lowered) {
        lowered = null;
        if (parameter.Kind is null) {
            return true;
        }
        // A Point reads in metres and an Angle in degrees, as the field of that kind it stands in for converts it.
        lowered = AtDestination(
            destination: parameter.Kind switch { "Point" => FieldUnit.Meters, "Angle" => FieldUnit.DegreesAngle, _ => ActiveDestination },
            lower: () => EvaluateValue(value, scope, parameter.Kind switch { "Point" => "position", "Angle" => "yawDegrees", _ => null })
        );
        var valid = parameter.Kind switch {
            "Point" => ((lowered is JsonArray point) && (point.Count is 2 or 3) && point.All(predicate: IsNumber)),
            "Angle" => ((lowered is JsonValue angle) && (angle.TryGetValue<long>(value: out _) || angle.TryGetValue<double>(value: out _) || angle.TryGetValue<decimal>(value: out _))),
            "Asset" => ((lowered is JsonValue asset) && asset.TryGetValue<string>(value: out var assetPath) && (assetPath.Length > 0)),
            "Pool" => IsDeclaredReference(catalog: scope.DeclaredPools, lowered: lowered),
            "Row" => IsDeclaredReference(catalog: scope.DeclaredRows, lowered: lowered),
            "Gate" => (((lowered is JsonValue gate) && gate.TryGetValue<bool>(value: out _)) || IsDeclaredReference(catalog: scope.DeclaredGates, lowered: lowered)),
            "Module" => ValidateModuleSurface(lowered: lowered, parameter: parameter, scope: scope),
            _ => false,
        };

        if (!valid) {
            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.InvalidValue,
                message: DiagnosticText.Compose(
                    fix: $"Pass {DiagnosticText.Article(noun: (parameter.Kind ?? "value"))} here, as the parameter is declared '{parameter.Name}: {parameter.Kind}'",
                    problem: $"The argument for '{parameter.Name}' is not {DiagnosticText.Article(noun: (parameter.Kind ?? "value"))}{((parameter.RequiredExports.Count == 0) ? string.Empty : $" exporting {string.Join(separator: ", ", values: parameter.RequiredExports)}")}"
                ),
                span: value.Span
            );
        }
        return valid;

        static bool IsNumber(JsonNode? node) => ((node is JsonValue number) &&
            (number.TryGetValue<long>(value: out _) || number.TryGetValue<double>(value: out _) || number.TryGetValue<decimal>(value: out _)));
    }
    private static bool IsDeclaredReference(JsonNode? lowered, DocumentCatalogView<bool> catalog) =>
        ((lowered is JsonValue value) && value.TryGetValue<string>(value: out var name) && catalog.ContainsKey(key: name));
    private static bool ValidateModuleSurface(TemplateParameterNode parameter, JsonNode? lowered, DocumentScope scope) =>
        lowered is JsonValue value && value.TryGetValue<string>(value: out var name) &&
        scope.TryTemplate(name: name, template: out var module) && module.IsModule &&
        (parameter.RequiredExports.Count == 0 || module.Parameters.Any(predicate: static argument => (argument.DefaultValue is null)) ||
            scope.Vocabulary.ModuleExports(name: name, required: parameter.RequiredExports, span: parameter.Span, scope: scope));

    /// <summary>Reads a node as a truth value: the condition a conditional branches on and `filter` keeps by. A boolean is
    /// itself; a number is true when non-zero, which is how a comparison's 1/0 reads; a string is true when non-empty;
    /// and a present container is true.</summary>
    /// <param name="node">The lowered node.</param>
    /// <returns><see langword="true"/> when the node reads as true.</returns>
    public static bool IsTruthy(JsonNode? node) {
        if (node is not JsonValue value) {
            return (node is not null);
        }

        if (value.TryGetValue<bool>(value: out var flag)) {
            return flag;
        }

        if (TryReadNumber(
            node: node,
            number: out var number
        )) {
            return (number != 0);
        }

        return (
            value.TryGetValue<string>(value: out var text) &&
            (text.Length > 0)
        );
    }
    /// <summary>Reads a lowered value as an object key: a string as itself, a number by the spelling a document writes
    /// it in (<see cref="DocumentNumberSpelling.Canonical"/>), and anything else as nothing.</summary>
    /// <param name="node">The lowered node.</param>
    /// <returns>The key text, or <see langword="null"/> when the value cannot key an object.</returns>
    public static string? KeyText(JsonNode? node) {
        if (node is not JsonValue value) {
            return null;
        }

        if (value.TryGetValue<string>(value: out var text)) {
            return text;
        }

        if (DocumentNumbers.TryInteger(
            node: node,
            number: out var integer
        )) {
            return integer.ToString(provider: CultureInfo.InvariantCulture);
        }
        return (TryReadNumber(
            node: node,
            number: out _
        )
            ? DocumentNumberSpelling.Canonical(node: node)!.ToJsonString()
            : null
        );
    }
    /// <summary>Lowers one expression to JSON.</summary>
    /// <param name="expr">The expression to lower.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <param name="fieldKey">The enclosing JSON key this expression fills — a property name, or a call argument's
    /// resolved <c>call.argument</c> key — threaded down so a unit-suffixed literal reachable from it (directly, or
    /// through an array, object, range, arithmetic or <c>let</c> indirection) validates against the field it
    /// actually lands on. <see langword="null"/> when no such key applies.</param>
    /// <param name="form">The vocabulary's operand form when the expression fills a classified position.</param>
    /// <returns>The lowered node, or <see langword="null"/> for a null literal or an unrecognized expression.</returns>
    /// <remarks>A value the evaluation built itself goes into output as it stands; only a borrowed one is copied.
    /// Either way the budget is charged for the whole value.</remarks>
    public static JsonNode? LowerValue(ExpressionNode expr, DocumentScope scope, string? fieldKey = null, DocumentValueForm form = DocumentValueForm.Unclassified) {
        var value = Evaluate(
            expr: Operand(form: form, scope: scope, value: expr),
            fieldKey: fieldKey,
            owned: out var owned,
            scope: scope
        );

        return IsRefusedRead(value) ? RefusedRead() : scope.Budget.Take(value: value, owned: owned, span: expr.Span);
    }
    /// <summary>Narrows an integral result back to a long, so arithmetic and a written literal reach the document as
    /// the same JSON kind.</summary>
    /// <param name="value">The folded number.</param>
    /// <param name="span">The expression responsible for the result.</param>
    /// <returns>A long-valued node when the value is integral, a double-valued one otherwise.</returns>
    public static JsonNode NumberNode(double value, SourceSpan span = default) {
        if (!double.IsFinite(d: value)) {
            throw new DocumentEvaluationException(
                code: PuckDiagnosticCodes.InvalidValue,
                message: "The calculation is outside the finite numeric range.",
                span: span
            ) { NoValue = true };
        }
        if (
            (value >= long.MinValue) &&
            (value < 9223372036854775808d) &&
            (Math.Truncate(d: value) == value)
        ) {
            return JsonValue.Create(value: ((long)value));
        }

        return JsonValue.Create(value: value);
    }
    /// <summary>Returns a block's name, resolving an interpolated header.</summary>
    /// <param name="block">The block.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The resolved name, or <see langword="null"/> when the block carries none.</returns>
    public static string? ResolveBlockName(BlockNode block, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(block);
        ArgumentNullException.ThrowIfNull(scope);

        return ResolveHeaderName(
            nameExpression: block.NameExpression,
            scope: scope,
            written: block.Name
        );
    }
    /// <summary>Returns a rule's name, resolving an interpolated header the way a block's is.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="scope">The lowering scope.</param>
    /// <returns>The resolved name, or the written one when the header carries no interpolation.</returns>
    public static string? ResolveRuleName(RuleBlockNode rule, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(scope);

        return ResolveHeaderName(
            nameExpression: rule.NameExpression,
            scope: scope,
            written: rule.Name
        );
    }
    /// <summary>Returns a local's name, resolving an interpolated name the way a rule's is.</summary>
    /// <param name="local">The local statement.</param>
    /// <param name="scope">The lowering scope, carrying any loop bindings the name reads.</param>
    /// <returns>The resolved name, or the written one when the statement carries no interpolation.</returns>
    public static string ResolveLocalName(LocalStatementNode local, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(scope);

        return (ResolveHeaderName(
            nameExpression: local.NameExpression,
            scope: scope,
            written: local.Name
        ) ?? local.Name);
    }
    /// <summary>Flattens a block or rule body's compile-time <c>let</c>, <c>if</c>, <c>for</c>, and template
    /// invocations into the statements they produce, each paired with the scope its bindings are live in.</summary>
    /// <param name="statements">The body as written.</param>
    /// <param name="scope">The enclosing scope.</param>
    /// <param name="inRuleBody">Whether the body stands inside a rule or effect list: <c>for</c> refuses repeated rule
    /// members, loop/template binders shadow rule locals, and only <c>rule template</c> calls expand as templates (so
    /// action effect calls pass through).</param>
    /// <param name="initializeInvocation">An optional vocabulary initializer run on each template invocation.</param>
    /// <param name="indexedTopLevel">Whether top-level <c>let</c> declarations in <paramref name="statements"/> were
    /// already indexed lazily into <paramref name="scope"/>'s constants (as at document root or a template body).</param>
    /// <param name="foldIf">Optional fold of a rule-body <see cref="IfStatementNode"/>'s condition, run once per
    /// <c>if</c>: when it answers a choice, the chosen branch expands in place; otherwise the node is yielded for runtime
    /// lowering with its condition replaced by the fold's residual and marked
    /// <see cref="IfStatementNode.ConditionFolded"/>, so nothing folds it a second time.</param>
    /// <returns>The statements in order, compile-time constructs expanded recursively.</returns>
    public static IEnumerable<(StatementNode Statement, DocumentScope Scope)> ExpandBody(
        IReadOnlyList<StatementNode> statements,
        DocumentScope scope,
        bool inRuleBody = true,
        Action<DocumentScope, IReadOnlyList<StatementNode>>? initializeInvocation = null,
        bool indexedTopLevel = false,
        Func<PredicateNode, DocumentScope, (bool? Chosen, PredicateNode? Residual)>? foldIf = null
    ) {
        ArgumentNullException.ThrowIfNull(statements);
        ArgumentNullException.ThrowIfNull(scope);

        var active = scope;

        foreach (var statement in statements) {
            switch (statement) {
                case ErrorStatementNode:
                case TemplateNode:
                    continue;

                case LetNode binding:
                    if (!indexedTopLevel) {
                        active = BindLocalLet(binding: binding, ruleBody: inRuleBody, scope: active);
                    }
                    continue;

                case ConditionalStatementNode branch:
                    foreach (var (produced, chosen) in ExpandConditionalStatements(branch: branch, ruleBody: inRuleBody, scope: active)) {
                        foreach (var flattened in ExpandBody(
                            statements: [produced],
                            scope: chosen,
                            inRuleBody: inRuleBody,
                            initializeInvocation: initializeInvocation,
                            foldIf: foldIf
                        )) {
                            yield return flattened;
                        }
                    }
                    continue;

                case IfStatementNode { ConditionFolded: false } branch when (foldIf is not null): {
                        var (decided, residual) = foldIf(branch.Condition, active);

                        if (decided is { } chosen) {
                            using var expansion = active.Budget.Expand(label: "Expanded 'if' branch here.", sourcePath: active.SourcePath, span: branch.Span);

                            foreach (var flattened in ExpandBody(
                                statements: (chosen ? branch.Then : (branch.Else ?? [])),
                                scope: active,
                                inRuleBody: inRuleBody,
                                initializeInvocation: initializeInvocation,
                                foldIf: foldIf
                            )) {
                                yield return flattened;
                            }
                            continue;
                        }

                        yield return ((residual is null) ? branch : (branch with { Condition = residual, ConditionFolded = true }), active);
                        continue;
                    }

                case ExpressionStatementNode { IsUse: false, Expression: CallExpressionNode call }: {
                        var resolvedName = call.Name;

                        if (TryHeldReference(member: DocumentCallableReference.TemplateMember, name: call.Name, referenced: out var heldTemplate, scope: active)) {
                            // A parameter or binding holding a template (a rule template passed by name) splices the
                            // template it holds, as BindTemplate expands it.
                            resolvedName = heldTemplate;
                        } else if (active.TryReadBinding(call.Name, out var indirectName) && (indirectName is JsonValue indirectValue) && indirectValue.TryGetValue<string>(value: out var boundName)) {
                            resolvedName = boundName;
                        }
                        if (inRuleBody) {
                            if (!active.TryTemplate(name: resolvedName, template: out var ruleTemplate) || !ruleTemplate.IsRuleBody) {
                                yield return (statement, active);
                                continue;
                            }
                            string[] binders = [
                                .. active.RuleBinders,
                                .. ruleTemplate.Parameters.Select(selector: static parameter => parameter.Name),
                                .. ruleTemplate.Body.Statements.OfType<LetNode>().Select(selector: static binding => binding.Name),
                            ];

                            foreach (var (member, invocation) in TemplateStatements(call, active, annotations: null, bindArgument: null, initializeInvocation: initializeInvocation, inRuleBody: true)) {
                                if (member is LetNode or TemplateNode) {
                                    continue;
                                }
                                foreach (var flattened in ExpandBody(
                                    statements: [member],
                                    scope: invocation.WithRuleBinders(names: binders),
                                    inRuleBody: true,
                                    initializeInvocation: initializeInvocation,
                                    indexedTopLevel: false,
                                    foldIf: foldIf
                                )) {
                                    yield return flattened;
                                }
                            }
                            continue;
                        }

                        foreach (var (member, invocation) in TemplateStatements(call, active, annotations: null, bindArgument: null, initializeInvocation: initializeInvocation, inRuleBody: false)) {
                            if (member is LetNode or TemplateNode) {
                                continue;
                            }
                            foreach (var flattened in ExpandBody(
                                statements: [member],
                                scope: invocation,
                                inRuleBody: false,
                                initializeInvocation: initializeInvocation,
                                indexedTopLevel: false,
                                foldIf: foldIf
                            )) {
                                yield return flattened;
                            }
                        }
                        continue;
                    }

                case ForStatementNode loop: {
                        if (inRuleBody) {
                            foreach (var member in loop.Body) {
                                if (member is WhenStatementNode or DecisionBlockNode or RuleBlockNode) {
                                    active.Diagnostics.ReportError(
                                        code: PuckDiagnosticCodes.ForRepeatsARuleMember,
                                        message: (member switch {
                                            WhenStatementNode => DiagnosticText.Compose(
                                                fix: "Write the condition in the rule's own 'when', or in an 'if' inside the loop",
                                                problem: "A 'for' inside a rule repeats its locals and effects, and a rule has one 'when', so a 'when' cannot be repeated"),
                                            DecisionBlockNode => DiagnosticText.Compose(
                                                fix: "Write the decision beside the loop, inside the rule",
                                                problem: "A 'for' inside a rule repeats its locals and effects, and a rule has one 'decision', so a 'decision' cannot be repeated"),
                                            _ => DiagnosticText.Compose(
                                                fix: "Stamp rules with a 'for' outside any rule body",
                                                problem: "A 'for' inside a rule repeats its locals and effects, so it cannot repeat a nested 'rule'"),
                                        }),
                                        span: member.Span
                                    );
                                }
                            }
                        }

                        string[] loopBinders = (inRuleBody ? [.. ((IEnumerable<string?>)[loop.Item, loop.Index]).OfType<string>()] : []);

                        foreach (var (produced, iteration) in ExpandForStatements(loop: loop, ruleBody: inRuleBody, scope: active)) {
                            if (inRuleBody && (produced is WhenStatementNode or DecisionBlockNode or RuleBlockNode)) {
                                continue;
                            }
                            foreach (var flattened in ExpandBody(
                                statements: [produced],
                                scope: (inRuleBody ? iteration.WithRuleBinders(names: loopBinders) : iteration),
                                inRuleBody: inRuleBody,
                                initializeInvocation: initializeInvocation,
                                foldIf: foldIf
                            )) {
                                yield return flattened;
                            }
                        }
                        continue;
                    }

                default:
                    yield return (statement, active);
                    continue;
            }
        }
    }

    private static string? ResolveHeaderName(ExpressionNode? nameExpression, string? written, DocumentScope scope) {
        if (nameExpression is null) {
            return written;
        }

        return (((LowerValue(
            expr: nameExpression,
            scope: scope
        ) is JsonValue value) && value.TryGetValue<string>(value: out var text))
            ? text
            : written
        );
    }

    /// <summary>Returns a value with a JSON truth replaced by the number it is: <c>true</c> is 1 and <c>false</c> is 0,
    /// as a comparison's result is, so equality and every operator read the two spellings of one truth alike. A
    /// field the document types as a truth turns a number back into one where the value lands.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The number for a truth; any other value as it stands.</returns>
    public static JsonNode? TruthAsNumber(JsonNode? value) => (((value is JsonValue scalar) && scalar.TryGetValue<bool>(value: out var truth))
        ? JsonValue.Create(value: (truth ? 1L : 0L))
        : value);
    /// <summary>Reads a lowered number whatever JSON numeric kind it landed as.</summary>
    /// <param name="node">The node to read.</param>
    /// <param name="number">The value read, or zero.</param>
    /// <returns><see langword="true"/> when the node held a number.</returns>
    /// <remarks>A lowered number reaches a caller as a long whenever it came out integral, so a reader that asks
    /// only for a double refuses every whole number.</remarks>
    public static bool TryReadNumber(JsonNode? node, out double number) {
        number = 0;

        if (node is not JsonValue value) {
            return false;
        }
        // `true` is 1 and `false` 0, the values a comparison gives, so a truth is the same number to every reader.
        if (value.TryGetValue<bool>(value: out var truth)) {
            number = (truth ? 1d : 0d);
            return true;
        }

        if (value.TryGetValue<double>(value: out var asDouble)) {
            number = asDouble;

            return true;
        }

        if (value.TryGetValue<long>(value: out var asLong)) {
            number = asLong;

            return true;
        }

        if (value.TryGetValue<int>(value: out var asInt)) {
            number = asInt;
            return true;
        }
        if (value.TryGetValue<decimal>(value: out var exact)) {
            number = ((double)exact);
            return true;
        }

        return false;
    }
    /// <summary>Refuses a <c>for</c> body that assigns a field instead of emitting a row or a member under a computed
    /// name.</summary>
    /// <param name="loop">The loop as written.</param>
    /// <param name="scope">The scope refusals are reported into.</param>
    /// <returns><see langword="true"/> when every body statement is admissible.</returns>
    /// <remarks>
    /// <para>A <c>for</c> EMITS ROWS. Building a value out of a sequence is <c>map</c>'s job, in value position, and
    /// the two are not interchangeable: a row goes through its section's own sugar, defaults and refusals, while a
    /// value is the JSON it lowers to and nothing else.</para>
    /// <para>Assigning a field from a loop body had no honest reading. A scalar (<c>scalars: p</c>) kept the last
    /// iteration and silently dropped every earlier one. An array (<c>curve [p, 0]</c>) went through
    /// <see cref="AssignOrExtend"/>, whose extend exists so <c>shapes:</c> can merge with the array the row sugar
    /// already built — so each iteration's elements were spliced into the field rather than appended to it,
    /// flattening <c>[[1,0],[2,0]]</c> to <c>[1,0,2,0]</c> and corrupting any array the document had authored above
    /// it. Both were silent. Refusing is what keeps one syntax from meaning append-element here and merge-lists
    /// there, which is a distinction no reader could recover from the source.</para>
    /// </remarks>
    public static bool ValidateForBody(ForStatementNode loop, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(loop);
        ArgumentNullException.ThrowIfNull(scope);

        var admissible = true;

        // A member whose name is computed names a different member each iteration, which is what a loop over a map's
        // entries writes.
        foreach (var statement in loop.Body) {
            if (statement is not PropertyNode { NameExpression: null } property) {
                continue;
            }

            scope.Diagnostics.ReportError(
                code: PuckDiagnosticCodes.ForAssignsAField,
                message: DiagnosticText.Compose(
                    example: $"'{property.Name}: map(range(0, 4), i => ...)'",
                    fix: "Build the value with 'map' where the field is written",
                    problem: $"A 'for' emits rows, and '{property.Name}' is a field assignment, so every iteration would write the same field"
                ),
                span: property.Span
            );

            admissible = false;
        }

        return admissible;
    }
}
