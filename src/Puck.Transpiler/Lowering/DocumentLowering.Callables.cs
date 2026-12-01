using System.Text.Json.Nodes;
using Puck.Assets.Documents;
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
);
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
    /// <summary>Returns the callable a call's name names in a scope: a declared function, or a lambda the name holds,
    /// followed through the names and bound arguments that pass it on. A local is a value, never a callable.</summary>
    /// <param name="name">The called name.</param>
    /// <param name="scope">The scope the call stands in.</param>
    /// <returns>The callable, or <see langword="null"/> when the name holds no function.</returns>
    public static DocumentCallable? CallableNamed(string name, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ResolveCallable(bind: true, expression: null, name: name, scope: scope);
    }
    /// <summary>Returns the callable an expression stands for: a lambda, a name holding a function, or a call of a
    /// function whose body is a lambda, whose arguments the lambda then reads as it would a parameter's.</summary>
    /// <param name="expression">The expression, such as an argument.</param>
    /// <param name="scope">The scope it was written in.</param>
    /// <returns>The callable, or <see langword="null"/> when the expression is a value.</returns>
    /// <remarks>A call of a function returning a lambda evaluates that call's arguments, so a caller asking only
    /// whether an expression is a function asks <see cref="IsCallable"/>, which evaluates nothing.</remarks>
    public static DocumentCallable? CallableOf(ExpressionNode expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return ResolveCallable(bind: true, expression: expression, name: null, scope: scope);
    }
    /// <summary>Returns whether an expression stands for a function rather than a value (<see cref="CallableOf"/>),
    /// evaluating nothing.</summary>
    /// <param name="expression">The expression, such as an argument.</param>
    /// <param name="scope">The scope it was written in.</param>
    /// <returns><see langword="true"/> when the expression is a function.</returns>
    public static bool IsCallable(ExpressionNode expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);

        return (ResolveCallable(bind: false, expression: expression, name: null, scope: scope) is not null);
    }

    /// <summary>Refuses, by name, splicing a function whose body calls one of its own parameters into a program written
    /// out as syntax (a rule operand, a cartridge operand): a splice substitutes arguments for names and has no call of a
    /// function value to substitute, which a document value and a shade program inline instead.</summary>
    /// <param name="function">The declared function a call names.</param>
    /// <param name="name">The name the call wrote, for the refusal.</param>
    /// <param name="span">The call's span.</param>
    /// <param name="scope">The lowering scope, whose diagnostics take the refusal.</param>
    /// <returns><see langword="true"/> when the function was refused.</returns>
    public static bool RefuseSplicingPassedFunction(FunctionExpressionNode function, string name, SourceSpan span, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: function);
        ArgumentNullException.ThrowIfNull(argument: scope);
        if (!CallsParameter(node: function.Body)) { return false; }
        scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.LambdaAsValue, message: DiagnosticText.Compose(
            fix: $"Write the given function out where '{name}' is called, or have '{name}' call a declared function by name",
            problem: $"'{name}' calls a function it is given, and a rule or machine operand splices only declared functions"
        ), span: span);
        return true;

        bool CallsParameter(SyntaxNode node) => (((node is CallExpressionNode called) && function.Parameters.Any(predicate: parameter => (parameter.Name == called.Name))) ||
            node.Children().Any(predicate: CallsParameter));
    }

    // The one walk from a name or an expression to the function it stands for. A name hands on to what it binds in the
    // scope that wrote it, a bound argument to its source, and a call of a function whose body is a lambda to that
    // lambda, in the function's body scope with the call's arguments bound (only when `bind`; otherwise the lambda in
    // the function's own scope stands for "a function"). Every hop reads a binding written earlier, so the walk ends;
    // the bound is the depth of names a binding may pass a function through.
    private static DocumentCallable? ResolveCallable(ExpressionNode? expression, string? name, DocumentScope scope, bool bind) {
        for (var hops = 0; (hops < DocumentEvaluationBudget.DepthLimit); hops++) {
            if (name is not null) {
                // Every call a document evaluates asks this of its name, so a name bound to a value answers before its
                // lexical scope, which a scope holding locals derives anew, is looked up.
                if (scope.Locals.ContainsKey(key: name) || !scope.Constants.TryGetValue(key: name, value: out var declared)) { return null; }
                switch (declared) {
                    case FunctionExpressionNode function:
                        return new DocumentCallable(Body: function.Body, Captures: false, Declaration: function, Parameters: function.Parameters, Scope: scope);
                    case LambdaExpressionNode or IdentifierExpressionNode or CallExpressionNode or DocumentBoundExpression:
                        _ = scope.TryGetExpression(name, out _, out var lexical);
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
                    break;
                case CallExpressionNode call when (ResolveCallable(bind: false, expression: null, name: call.Name, scope: scope) is { Body: LambdaExpressionNode } factory):
                    if (!bind) { (expression, scope) = (factory.Body, factory.Scope); break; }
                    return ((CallableNamed(name: call.Name, scope: scope) is { } named) && (BodyScope(call: call, callee: named, scope: scope) is { } body))
                        ? ResolveCallable(bind: true, expression: named.Body, name: null, scope: body)
                        : null;
                default:
                    return null;
            }
        }
        return null;
    }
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
    private static DocumentScope? BodyScope(CallExpressionNode call, DocumentCallable callee, DocumentScope scope) {
        if (BindFunctionArguments(argumentNames: [.. call.Arguments.Select(selector: static argument => argument.Name)], name: call.Name, parameters: callee.Parameters, scope: scope, span: call.Span) is not { } bound) {
            return null;
        }
        var locals = (callee.Captures ? callee.Scope.Locals.Derive() : new DocumentBindings<JsonNode?>());
        var lexical = callee.Scope;
        var functions = false;

        for (var at = 0; (at < bound.Length); at++) {
            var parameter = callee.Parameters[at].Name;
            var argument = ((bound[at] >= 0) ? call.Arguments[bound[at]].Value : callee.Parameters[at].DefaultValue!);

            if (!IsCallable(expression: argument, scope: scope)) {
                var value = EvaluateValue(expr: argument, fieldKey: DocumentDimensions.ArgumentPosition, scope: scope);

                DocumentDimensions.Carry(argument: argument, scope: scope, value: value);
                locals[parameter] = value;
                continue;
            }
            if (callee.Captures && callee.Scope.Locals.ContainsKey(key: parameter)) {
                scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: DiagnosticText.Compose(
                    fix: $"Rename the parameter '{parameter}'",
                    problem: $"A lambda's parameter '{parameter}' is given a function and has the name of a value the lambda captures"
                ), span: call.Span);
                return null;
            }
            if (!functions) {
                lexical = lexical.WithConstants(invocationConstants: lexical.Constants.Derive());
                functions = true;
            }
            lexical.BindArgument(caller: scope, expression: argument, name: parameter);
        }
        return lexical.WithLocals(lambdaLocals: locals);
    }
}
