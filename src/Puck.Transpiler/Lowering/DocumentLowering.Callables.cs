using System.Text.Json.Nodes;
using Puck.Assets.Documents;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;

namespace Puck.Transpiler.Lowering;

/// <summary>A function a call can name: a declared <c>function</c>, or a lambda that a name holds (a <c>let</c>, a
/// function's or template's parameter, or a call of a function whose body is a lambda), with the scope its body reads.
/// Every callable is inlined where it is called and none recurs (<see cref="DocumentLowering.ExpandFunction"/>).</summary>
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

    /// <summary>Invokes a resolved builtin with the original arguments and source location.</summary>
    /// <param name="call">The invocation as written.</param>
    /// <returns>The direct builtin call.</returns>
    public CallExpressionNode BuiltinCall(CallExpressionNode call) => call with { Name = Builtin!, IsBuiltin = true };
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
    private sealed record LazyArgument(ExpressionNode Source, DocumentScope Scope, bool IsDefault) : DocumentBoundExpression(Source, Scope);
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
        var call = new CallExpressionNode((callable.Builtin ?? "callback"), [.. names.Select(selector: static name => new ArgumentNode(null, new IdentifierExpressionNode(name)))],
            expression.Offset, expression.Length, expression.Line, expression.Column);

        return new LambdaExpressionNode(names, new CallbackBody(Call: call, Callable: callable), expression.Offset, expression.Length, expression.Line, expression.Column);
    }

    /// <summary>Returns the callable a call's name names in a scope: a declared function, or a lambda the name holds,
    /// followed through the names and bound arguments that pass it on. A local is a value, never a callable.</summary>
    /// <param name="name">The called name.</param>
    /// <param name="scope">The scope the call stands in.</param>
    /// <param name="builtinName">A vocabulary's additional builtin spellings, resolved to their canonical name.</param>
    /// <param name="deferFactoryArguments">Whether a factory may capture runtime operand expressions.</param>
    /// <returns>The callable, or <see langword="null"/> when the name holds no function.</returns>
    public static DocumentCallable? CallableNamed(string name, DocumentScope scope, Func<string, string?>? builtinName = null, bool deferFactoryArguments = false) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ResolveCallable(bind: true, builtinName: builtinName, deferFactoryArguments: deferFactoryArguments, expression: null, name: name, scope: scope);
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

        return ResolveCallable(bind: true, expression: expression, name: null, scope: scope, builtinName: builtinName);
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

        return (ResolveCallable(bind: false, expression: expression, name: null, scope: scope, builtinName: builtinName) is not null);
    }

    // The one walk from a name or an expression to the function it stands for. A name hands on to what it binds in the
    // scope that wrote it, a bound argument to its source, and a call of a function whose body is a lambda to that
    // lambda, in the function's body scope with the call's arguments bound (only when `bind`; otherwise the lambda in
    // the function's own scope stands for "a function"). Every hop reads a binding written earlier, so the walk ends;
    // the bound is the depth of names a binding may pass a function through.
    private static DocumentCallable? ResolveCallable(ExpressionNode? expression, string? name, DocumentScope scope, bool bind, Func<string, string?>? builtinName, bool deferFactoryArguments = false) {
        var allowBuiltin = false;

        for (var hops = 0; (hops < DocumentEvaluationBudget.DepthLimit); hops++) {
            if (name is not null) {
                // Every call a document evaluates asks this of its name, so a name bound to a value answers before its
                // lexical scope, which a scope holding locals derives anew, is looked up.
                if (scope.Locals.ContainsKey(key: name)) { return null; }
                if (!scope.Constants.TryGetValue(key: name, value: out var declared)) {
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
                    default:
                        return null;
                }
            }
            switch (expression) {
                case LambdaExpressionNode lambda:
                    return new DocumentCallable(Body: lambda.Body, Captures: true, Declaration: lambda, Parameters: ParametersOf(lambda: lambda), Scope: scope);
                case DocumentBoundExpression bound:
                    (expression, scope) = (bound.Source, bound.Scope);
                    break;
                case IdentifierExpressionNode id:
                    name = id.Name;
                    allowBuiltin = true;
                    break;
                case CallExpressionNode { IsBuiltin: false } call:
                    using (scope.Budget.Enter(span: call.Span)) {
                        if (ResolveCallable(expression: null, name: call.Name, scope: scope, bind: bind, builtinName: builtinName, deferFactoryArguments: deferFactoryArguments) is not { Body: LambdaExpressionNode lambda } factory) {
                            return null;
                        }
                        if (!bind) { (expression, scope) = (factory.Body, factory.Scope); break; }
                        var body = (deferFactoryArguments
                            ? BindCall(call, factory, scope, static (argument, lexical, isDefault) => new LazyArgument(Scope: lexical, Source: argument, IsDefault: isDefault))
                            : BodyScope(builtinName: builtinName, call: call, callee: factory, scope: scope));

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
    /// <param name="bind">Wraps each argument with its lexical scope and whether it came from a default.</param>
    /// <returns>The body scope, or null after reporting a refused argument list.</returns>
    public static DocumentScope? BindCall(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, Func<ExpressionNode, DocumentScope, bool, ExpressionNode> bind) =>
        BodyScope(call: call, callee: callee, scope: scope, bind: bind);

    private static TemplateParameterNode[] ParametersOf(LambdaExpressionNode lambda) {
        var parameters = new TemplateParameterNode[lambda.Parameters.Count];

        for (var at = 0; (at < parameters.Length); at++) {
            parameters[at] = new TemplateParameterNode(Column: lambda.Column, DefaultValue: null, Length: lambda.Length, Line: lambda.Line, Name: lambda.Parameters[at], Offset: lambda.Offset);
        }
        return parameters;
    }
    // The scope a callable's body evaluates in for one call: its own scope with each parameter bound to its argument
    // (or its default), a value as a local the body reads and a function as a binding a call in the body names. A
    // declared function's body reads its parameters and nothing the caller binds; a lambda's reads what it captured
    // too. Null after a refusal, which is reported at the call.
    private static DocumentScope? BodyScope(CallExpressionNode call, DocumentCallable callee, DocumentScope scope,
        Func<string, string?>? builtinName = null, Func<ExpressionNode, DocumentScope, bool, ExpressionNode>? bind = null) {
        if ((BindFunctionArguments(arguments: call.Arguments, name: call.Name, parameters: callee.Parameters, scope: scope, span: call.Span) is not { } bound) ||
            (BindArguments(defer: (bind is not null), bound: bound, builtinName: builtinName, call: call, callee: callee, functions: out var functions, scope: scope) is not { } values)) {
            return null;
        }
        return BodyOf(bind: bind, bound: bound, call: call, callee: callee, functions: functions, scope: scope, values: values);
    }
    // One call's arguments in parameter order: each value evaluated where it was written (the call, or the callee for a
    // default) and carrying its dimension into the body. Callable and deferred arguments keep their syntax and scope.
    // Null after a refusal, which is reported at the call.
    private static JsonNode?[]? BindArguments(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, int[] bound,
        Func<string, string?>? builtinName, bool defer, out bool[]? functions) {
        var values = new JsonNode?[bound.Length];

        functions = null;
        for (var at = 0; (at < bound.Length); at++) {
            var formal = callee.Parameters[at];
            var parameter = formal.Name;
            var argument = ((bound[at] >= 0) ? call.Arguments[bound[at]].Value : formal.DefaultValue!);
            var written = ((bound[at] >= 0) ? scope : callee.Scope);
            var annotated = ((formal.Unit is { } paramUnit)
                ? new UnitAnnotationNode(
                    Column: argument.Column,
                    Length: argument.Length,
                    Line: argument.Line,
                    Offset: argument.Offset,
                    Unit: paramUnit,
                    Value: argument
                )
                : argument);

            if (!defer && !IsCallable(builtinName: builtinName, expression: argument, scope: written)) {
                var value = EvaluateValue(expr: annotated, fieldKey: DocumentDimensions.ArgumentPosition, scope: written);

                DocumentDimensions.Carry(argument: annotated, scope: written, value: value);
                values[at] = value;
                continue;
            }
            if (callee.Captures && callee.Scope.Locals.ContainsKey(key: parameter)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: DiagnosticText.Compose(
                    fix: $"Rename the parameter '{parameter}'",
                    problem: $"A lambda's parameter '{parameter}' has the name of a value the lambda captures"
                ), span: call.Span);
                return null;
            }
            (functions ??= new bool[bound.Length])[at] = true;
        }
        return values;
    }
    // The body scope of bound arguments (BindArguments): the values as locals, each function as a constant evaluated in
    // the scope that wrote it.
    private static DocumentScope BodyOf(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, int[] bound, JsonNode?[] values, bool[]? functions,
        Func<ExpressionNode, DocumentScope, bool, ExpressionNode>? bind) {
        var locals = (callee.Captures ? callee.Scope.Locals.Derive() : new DocumentBindings<JsonNode?>());
        DocumentScope? lexical = null;

        for (var at = 0; (at < bound.Length); at++) {
            var parameter = callee.Parameters[at].Name;

            if ((functions is null) || !functions[at]) {
                locals[parameter] = values[at];
                continue;
            }
            var formal = callee.Parameters[at];
            var argument = ((bound[at] >= 0) ? call.Arguments[bound[at]].Value : formal.DefaultValue!);
            var written = ((bound[at] >= 0) ? scope : callee.Scope);
            var annotated = ((formal.Unit is { } paramUnit)
                ? new UnitAnnotationNode(
                    Column: argument.Column,
                    Length: argument.Length,
                    Line: argument.Line,
                    Offset: argument.Offset,
                    Unit: paramUnit,
                    Value: argument
                )
                : argument);

            lexical ??= callee.Scope.WithConstants(invocationConstants: callee.Scope.Constants.Derive());
            lexical.BindArgument(caller: written, expression: (bind?.Invoke(annotated, written, (bound[at] < 0)) ?? annotated), name: parameter);
        }
        return (lexical ?? callee.Scope).WithLocals(lambdaLocals: locals);
    }
}
