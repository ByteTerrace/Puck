using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Lowering;

/// <summary>A function a call can name: a declared <c>function</c>, or a lambda that a name holds (a <c>let</c>, a
/// function's or template's parameter, or a call of a function whose body is a lambda), with the scope its body reads.
/// Rule operands can share a callable's body. The expansion guard refuses recursion in every destination
/// (<see cref="DocumentLowering.ExpandFunction"/>).</summary>
/// <param name="Declaration">The node that declares it, a <see cref="FunctionExpressionNode"/> or a
/// <see cref="LambdaExpressionNode"/>: its identity, which a call of itself is refused by.</param>
/// <param name="Parameters">The parameters, a lambda's without defaults.</param>
/// <param name="Body">The expression a call stands for.</param>
/// <param name="Scope">The scope the body's free names resolve in: where a declared function's name resolved, or where
/// a lambda was written.</param>
/// <param name="Captures">Whether the body reads <paramref name="Scope"/>'s locals: a lambda's does (the loop variable or
/// parameter it was written beside), a declared function's reads only its own parameters.</param>
public sealed record DocumentCallable(
    ExpressionNode Declaration,
    IReadOnlyList<TemplateParameterNode> Parameters,
    ExpressionNode Body,
    DocumentScope Scope,
    bool Captures
) {
    /// <summary>The builtin's spelling when the callable is a builtin reference.</summary>
    public string? Builtin { get; internal init; }

    internal string? DefinitionPath { get; init; }
    // The functions being expanded where a lambda passed as an argument was written, so a call of it runs as if at its
    // call site (DocumentLowering.ExpandAsBound): a function used inside its own lambda argument is two calls, never a
    // recursion. Null for a callable not passed as an argument.
    internal IReadOnlyCollection<SyntaxNode>? Expanding { get; init; }

    /// <summary>Invokes a resolved builtin with the original arguments and source location.</summary>
    /// <param name="call">The invocation as written.</param>
    /// <returns>The direct builtin call.</returns>
    public CallExpressionNode BuiltinCall(CallExpressionNode call) => call with { Name = Builtin!, IsBuiltin = true };
}
/// <summary>A declared function or template held as a compile-time value: what a name that declares one evaluates to
/// outside a schema position, so a record, a list or a binding can hold it and a call of the binding or member that holds
/// it calls it (<c>let item = { shapes: hatShapes, paints: hatPaints }</c>, then <c>item.shapes()</c>). A reference names
/// the callable by its declared name, which an import's rename rewrites with every other read of it, and resolves where it
/// is called; it is never a field's value.</summary>
public static class DocumentCallableReference {
    /// <summary>The member a template reference holds its template's name under.</summary>
    public const string TemplateMember = "$template";
    /// <summary>The member a function reference holds its function's name under.</summary>
    public const string FunctionMember = "$function";

    /// <summary>Returns a reference to the template declared as <paramref name="name"/>.</summary>
    /// <param name="name">The template's declared name.</param>
    /// <returns>The reference.</returns>
    public static DocumentObject Template(string name) => DocumentObject.Of(members: [KeyValuePair.Create(key: TemplateMember, value: ((DocumentValue?)name))]);
    /// <summary>Returns a reference to the function declared as <paramref name="name"/>.</summary>
    /// <param name="name">The function's declared name.</param>
    /// <returns>The reference.</returns>
    public static DocumentObject Function(string name) => DocumentObject.Of(members: [KeyValuePair.Create(key: FunctionMember, value: ((DocumentValue?)name))]);
    /// <summary>Reads the callable a value refers to.</summary>
    /// <param name="value">The value.</param>
    /// <param name="member">The kind of reference read: <see cref="TemplateMember"/> or <see cref="FunctionMember"/>.</param>
    /// <param name="name">The referenced callable's declared name, or empty when the value is no such reference.</param>
    /// <returns><see langword="true"/> when the value is a reference of that kind.</returns>
    public static bool TryRead(DocumentValue? value, string member, out string name) {
        if ((value is DocumentObject { Count: 1 } reference) && (reference[member] is DocumentPrimitive held) && held.TryGetValue<string>(value: out var named)) {
            name = named;
            return true;
        }
        name = string.Empty;
        return false;
    }
}
/// <summary>An expression bound with the scope it is lowered in: a vocabulary's lazily lowered argument. It stands in a
/// tree as a leaf, and whatever reads it reads <see cref="Source"/> under <see cref="Scope"/>, never where it stands.</summary>
/// <param name="Source">The bound expression.</param>
/// <param name="Scope">The scope it was written in.</param>
public abstract record DocumentBoundExpression(ExpressionNode Source, DocumentScope Scope) : ExpressionNode {
    /// <inheritdoc/>
    public sealed override IReadOnlyList<SyntaxNode> Children() => [];
    /// <inheritdoc/>
    public sealed override SyntaxNode MapChildren(ISyntaxMap map) => this;
}
public static partial class DocumentLowering {
    // A call's argument bound by need (BodyScope): read where the call wrote it, as if at the call (Expanding, the
    // functions being expanded there; Context, the position the call fills), so `f(f(x))` is two calls, never a
    // recursion, and a member's spelling is judged where the author wrote it. Its value is evaluated once, at the first
    // read, at no field (an angle in radians, any dimension in its canonical unit), and every later read of the call,
    // whatever field it fills, reads that value.
    // Its value is evaluated only through the by-need door (DocumentKeptEvaluations.ByNeed), which tells a kept evaluation
    // whether it saw the reads behind the value.
    private sealed record LazyArgument(ExpressionNode Source, DocumentScope Scope, bool IsDefault, SyntaxNode[] Expanding, object? Context, DocumentByNeed ByNeed, string Name) : DocumentBoundExpression(Source, Scope) {
        public DocumentBindingValue Value { get; set; }
    }
    // A block's `let` bound by need (BindLazily): evaluated where it was written, once for each field it is read for (a
    // unit converts into the field it fills, as a document-level let's does), and never if nothing reads it.
    private sealed record LazyLet(ExpressionNode Source, DocumentScope Scope, DocumentByNeed ByNeed, string Name) : DocumentBoundExpression(Source, Scope) {
        public Dictionary<string, DocumentBindingValue> Values { get; } = new(comparer: StringComparer.Ordinal);
    }

    /// <summary>Returns what a kept evaluation reads of a value bound by need (<see cref="IsCallArgument"/>).</summary>
    /// <param name="expression">The bound expression.</param>
    /// <returns>The binding's state, or <see langword="null"/> for any other expression.</returns>
    internal static DocumentByNeed? ByNeedOf(ExpressionNode expression) => expression switch {
        LazyArgument argument => argument.ByNeed,
        LazyLet let => let.ByNeed,
        _ => null,
    };

    /// <summary>Returns whether a bound expression is a document value bound by need (a function call's argument or a
    /// block's <c>let</c>), whose read is its value, evaluated where it was written, as opposed to a vocabulary's own
    /// lazily lowered argument.</summary>
    /// <param name="expression">The bound expression.</param>
    /// <returns><see langword="true"/> for a value bound by need.</returns>
    public static bool IsCallArgument(DocumentBoundExpression expression) => (expression is LazyArgument or LazyLet);

    private sealed record CallbackBody(DocumentCallable Callable, CallExpressionNode Call) : ExpressionNode {
        public override IReadOnlyList<SyntaxNode> Children() => [];
        public override SyntaxNode MapChildren(ISyntaxMap map) => this;
    }

    internal static LambdaExpressionNode? DocumentCallback(ExpressionNode expression, DocumentScope scope, int minimum, int maximum) {
        if (expression is LambdaExpressionNode literal) { return literal; }
        if (CallableOf(expression, scope) is not { } callable) { return null; }
        var arity = ((callable.Builtin is { } builtin)
            ? (ExpressionVocabulary.Functions.GetValueOrDefault(key: builtin)?.Arity ?? minimum)
            : callable.Parameters.Count);

        if ((arity < minimum) || (arity > maximum)) { return null; }
        var names = Enumerable.Range(count: arity, start: 0).Select(selector: static index => $"$callback{index}").ToArray();
        var call = new CallExpressionNode(Name: (callable.Builtin ?? "callback"), Arguments: [.. names.Select(selector: static name => new ArgumentNode(null, new IdentifierExpressionNode(name)))],
            Offset: expression.Offset, Length: expression.Length, Line: expression.Line, Column: expression.Column);

        return new LambdaExpressionNode(Parameters: names, Body: new CallbackBody(Call: call, Callable: callable), Offset: expression.Offset, Length: expression.Length, Line: expression.Line, Column: expression.Column);
    }

    /// <summary>Returns the callable a call's name names in a scope: a declared function, or a lambda the name holds,
    /// followed through the names and bound arguments that pass it on. A local is a value, never a callable.</summary>
    /// <param name="name">The called name.</param>
    /// <param name="scope">The scope the call stands in.</param>
    /// <param name="builtinName">A vocabulary's additional builtin spellings, resolved to their canonical name.</param>
    /// <returns>The callable, or <see langword="null"/> when the name holds no function.</returns>
    public static DocumentCallable? CallableNamed(string name, DocumentScope scope, Func<string, string?>? builtinName = null) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ResolveCallable(bind: true, builtinName: builtinName, expression: null, name: name, scope: scope);
    }
    /// <summary>Returns the callable an expression stands for: a lambda, a name holding a function, or a call of a
    /// function whose body is a lambda, whose arguments the lambda then reads as it would a parameter's.</summary>
    /// <param name="expression">The expression, such as an argument.</param>
    /// <param name="scope">The scope it was written in.</param>
    /// <param name="builtinName">A vocabulary's additional builtin spellings, resolved to their canonical name.</param>
    /// <returns>The callable, or <see langword="null"/> when the expression is a value.</returns>
    public static DocumentCallable? CallableOf(ExpressionNode expression, DocumentScope scope, Func<string, string?>? builtinName = null) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ResolveCallable(bind: true, builtinName: builtinName, expression: expression, name: null, scope: scope);
    }
    /// <summary>Returns whether an expression stands for a function rather than a value (<see cref="CallableOf"/>),
    /// evaluating nothing.</summary>
    /// <param name="expression">The expression, such as an argument.</param>
    /// <param name="scope">The scope it was written in.</param>
    /// <param name="builtinName">A vocabulary's additional builtin spellings, resolved to their canonical name.</param>
    /// <returns><see langword="true"/> when the expression is a function.</returns>
    public static bool IsCallable(ExpressionNode expression, DocumentScope scope, Func<string, string?>? builtinName = null) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return (ResolveCallable(bind: false, builtinName: builtinName, expression: expression, name: null, scope: scope) is not null);
    }

    // The declared name of the callable of `member`'s kind a binding, or a member under one, holds as a reference
    // (`hat`, `item.shapes`). Nothing is read when the name's head binds nothing, so a call of a declared name pays no
    // evaluation.
    private static bool TryHeldReference(string name, DocumentScope scope, string member, out string referenced) {
        referenced = string.Empty;
        var head = QualifiedName.Parse(text: name).Head;

        if (!scope.Locals.ContainsKey(key: head) && !scope.Constants.ContainsKey(key: head)) { return false; }
        var held = (QualifiedName.HasMember(text: name)
            ? EvaluateOptional(expression: new IdentifierExpressionNode(Name: name), scope: scope)
            : (scope.TryReadBinding(name, out var value) ? value : null));

        return DocumentCallableReference.TryRead(member: member, name: out referenced, value: held);
    }
    // The one walk from a name or an expression to the function it stands for. A name hands on to what it binds in the
    // scope that wrote it, a bound argument to its source, and a call of a function whose body is a lambda to that
    // lambda, in the function's body scope with the call's arguments bound (only when `bind`; otherwise the lambda in
    // the function's own scope stands for "a function"). Every hop reads a binding written earlier, so the walk ends;
    // the bound is the depth of names a binding may pass a function through.
    private static DocumentCallable? ResolveCallable(ExpressionNode? expression, string? name, DocumentScope scope, bool bind, Func<string, string?>? builtinName) {
        var allowBuiltin = false;
        IReadOnlyCollection<SyntaxNode>? expanding = null;

        for (var hops = 0; (hops < DocumentEvaluationBudget.DepthLimit); hops++) {
            if (name is not null) {
                // Every call a document evaluates asks this of its name, so a name bound to a value answers before its
                // lexical scope, which a scope holding locals derives anew, is looked up.
                // A local is a value; one holding a function reference, or a member under a binding holding one, calls the
                // function it names.
                if (scope.Locals.TryGetValue(key: name, value: out var local)) {
                    if (!DocumentCallableReference.TryRead(member: DocumentCallableReference.FunctionMember, name: out var localReference, value: local)) { return null; }
                    (name, allowBuiltin) = (localReference, false);
                    continue;
                }
                if (!scope.Constants.TryGetValue(key: name, value: out var declared)) {
                    if (TryHeldReference(member: DocumentCallableReference.FunctionMember, name: name, referenced: out var heldReference, scope: scope)) {
                        (name, allowBuiltin) = (heldReference, false);
                        continue;
                    }
                    if (!allowBuiltin || ((builtinName?.Invoke(name) ?? ((DocumentBuiltins.Names.Contains(item: name) || (name == "first")) ? DocumentBuiltins.Canonical(name: name) : null)) is not { } builtin)) {
                        return null;
                    }
                    var identifier = ((IdentifierExpressionNode)expression!);

                    return new DocumentCallable(identifier, [], identifier, scope, Captures: false) { Builtin = builtin };
                }
                switch (declared) {
                    case FunctionExpressionNode function:
                        _ = scope.TryGetExpression(expression: out _, lexical: out var definition, name: name);
                        return new DocumentCallable(Body: function.Body, Captures: false, Declaration: function, Parameters: function.Parameters, Scope: definition);
                    case LambdaExpressionNode or IdentifierExpressionNode or CallExpressionNode or DocumentBoundExpression:
                        _ = scope.TryGetExpression(expression: out _, lexical: out var lexical, name: name);
                        (expression, name, scope) = (declared, null, lexical);
                        continue;
                    // A binding that selects an element (`let f = fns[0]`) holds whatever that element is, which a list of
                    // functions holds as references, so the element is read and a reference calls the function it names.
                    case IndexExpressionNode selection:
                        _ = scope.TryGetExpression(expression: out _, lexical: out var selecting, name: name);
                        if (!DocumentCallableReference.TryRead(member: DocumentCallableReference.FunctionMember, name: out var selected, value: EvaluateValue(expr: selection, scope: selecting))) {
                            return null;
                        }
                        (name, scope, allowBuiltin) = (selected, selecting, false);
                        continue;
                    default:
                        return null;
                }
            }
            switch (expression) {
                case LambdaExpressionNode lambda:
                    return new DocumentCallable(Body: lambda.Body, Captures: true, Declaration: lambda, Parameters: ParametersOf(lambda: lambda), Scope: scope) { Expanding = expanding };
                case DocumentBoundExpression bound:
                    expanding = (((bound as LazyArgument)?.Expanding) ?? expanding);
                    (expression, scope) = (bound.Source, bound.Scope);
                    break;
                case IdentifierExpressionNode id:
                    name = id.Name;
                    allowBuiltin = true;
                    break;
                // A member read (`item.paints`) names what its binding holds there, a function reference or not.
                case MemberAccessExpressionNode access when (QualifiedName.From(expression: access) is { } dotted):
                    name = dotted.ToString();
                    break;
                case CallExpressionNode { IsBuiltin: false } call:
                    using (scope.Budget.Enter(span: call.Span)) {
                        if (ResolveCallable(expression: null, name: call.Name, scope: scope, bind: bind, builtinName: builtinName) is not { Body: LambdaExpressionNode lambda } factory) {
                            return null;
                        }
                        if (!bind) { (expression, scope) = (factory.Body, factory.Scope); break; }
                        var body = BodyScope(call: call, callee: factory, scope: scope);

                        return ((body is null) ? null : new DocumentCallable(lambda, ParametersOf(lambda: lambda), lambda.Body, body, Captures: true) {
                            DefinitionPath = (factory.DefinitionPath ?? (DocumentScope.DefinitionPathOf(value: factory.Declaration) ?? factory.Scope.SourcePath)),
                        });
                    }
                default:
                    return null;
            }
        }
        return null;
    }

    /// <summary>Binds a call's source arguments for one inlining of its body.</summary>
    /// <param name="call">The call as written.</param>
    /// <param name="callee">The resolved function.</param>
    /// <param name="scope">The scope of the call's arguments.</param>
    /// <param name="bind">Wraps each argument, given the parameter it fills, the argument, its lexical scope and whether
    /// it came from a default.</param>
    /// <returns>The body scope, or null after reporting a refused argument list.</returns>
    public static DocumentScope? BindCall(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, Func<TemplateParameterNode, ExpressionNode, DocumentScope, bool, ExpressionNode> bind) =>
        BodyScope(bind: bind, call: call, callee: callee, scope: scope);

    private static TemplateParameterNode[] ParametersOf(LambdaExpressionNode lambda) {
        var parameters = new TemplateParameterNode[lambda.Parameters.Count];

        for (var at = 0; (at < parameters.Length); at++) {
            parameters[at] = new TemplateParameterNode(Column: lambda.Column, DefaultValue: null, Length: lambda.Length, Line: lambda.Line, Name: lambda.Parameters[at], Offset: lambda.Offset);
        }
        return parameters;
    }
    // The scope a callable's body evaluates in for one call: its own scope with each parameter bound by need
    // (BindParameters), as a template's are. A declared function's body reads its parameters and nothing the caller
    // binds; a lambda's reads what it captured too. Null after a refusal, which is reported at the call.
    private static DocumentScope? BodyScope(CallExpressionNode call, DocumentCallable callee, DocumentScope scope,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, bool, ExpressionNode>? bind = null) => BodyScope(bind: bind, boundAt: out _, call: call, callee: callee, scope: scope);
    // `boundAt` is the serial every parameter is bound at (DocumentByNeed.BoundAt), taken before any of its bindings.
    private static DocumentScope? BodyScope(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, out long boundAt,
        Func<TemplateParameterNode, ExpressionNode, DocumentScope, bool, ExpressionNode>? bind = null) {
        boundAt = DocumentBindingSerials.Next();
        if (BindFunctionArguments(arguments: call.Arguments, name: call.Name, parameters: callee.Parameters, scope: scope, span: call.Span) is not { } bound) {
            return null;
        }
        var invocation = callee.Scope.WithConstants(invocationConstants: callee.Scope.Constants.Derive());
        var locals = (callee.Captures ? callee.Scope.Locals.Derive() : new DocumentBindings<DocumentValue?>());

        for (var at = 0; (at < bound.Length); at++) {
            var formal = callee.Parameters[at];
            var isDefault = (bound[at] < 0);
            var written = (isDefault ? invocation : scope);
            var argument = Annotated(argument: (isDefault ? formal.DefaultValue! : call.Arguments[bound[at]].Value), parameter: formal);

            // A captured local of the parameter's name would hide a binding by need, so the argument is a local, read
            // now.
            if (callee.Captures && callee.Scope.Locals.ContainsKey(key: formal.Name)) {
                if (IsCallable(expression: argument, scope: written)) {
                    scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: DiagnosticText.Compose(
                        fix: $"Rename the parameter '{formal.Name}'",
                        problem: $"A lambda's parameter '{formal.Name}' has the name of a value the lambda captures"
                    ), span: call.Span);
                    return null;
                }
                locals[formal.Name] = EvaluateValue(expr: argument, scope: written);
                continue;
            }
            invocation.BindArgument(
                caller: written,
                expression: (bind?.Invoke(formal, argument, written, isDefault) ?? new LazyArgument(ByNeed: new DocumentByNeed(boundAt: boundAt), Context: MemberContext(scope: scope), Expanding: ExpandingFunctions(scope: written), IsDefault: isDefault, Name: formal.Name, Scope: written, Source: argument)),
                name: formal.Name
            );
        }
        return invocation.WithLocals(lambdaLocals: locals);
    }
    // An argument as the parameter it fills reads it: in the parameter's unit when the parameter declares one.
    private static ExpressionNode Annotated(ExpressionNode argument, TemplateParameterNode parameter) => ((parameter.Unit is { } unit)
        ? new UnitAnnotationNode(Column: argument.Column, Length: argument.Length, Line: argument.Line, Offset: argument.Offset, Unit: unit, Value: argument)
        : argument);
    // The values a kept call is keyed by (DocumentKeptEvaluations.Call), when every argument is one whose value reading
    // it cannot refuse and no field it lands in converts (a literal with no unit, a colour, a local's value): reading
    // those for the key changes nothing a call by need reads. Null for any other call, which is evaluated as it stands.
    private static DocumentValue?[]? KeyArguments(CallExpressionNode call, DocumentCallable callee, int[] bound, DocumentScope scope) {
        var values = new DocumentValue?[bound.Length];

        for (var at = 0; (at < bound.Length); at++) {
            var formal = callee.Parameters[at];
            var written = ((bound[at] < 0) ? callee.Scope : scope);

            if (formal.Unit is not null) { return null; }
            switch ((bound[at] < 0) ? formal.DefaultValue : call.Arguments[bound[at]].Value) {
                case LiteralExpressionNode { Unit: null } or ColorExpressionNode:
                case IdentifierExpressionNode { Name: var name } when written.Locals.ContainsKey(key: name):
                    values[at] = EvaluateValue(expr: ((bound[at] < 0) ? formal.DefaultValue! : call.Arguments[bound[at]].Value), scope: written);
                    break;
                default:
                    return null;
            }
        }
        return values;
    }
}
