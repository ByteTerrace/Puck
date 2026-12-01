using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Rewriting;

namespace Puck.Transpiler.Lowering;

public static partial class DocumentLowering {
    /// <summary>Writes out calls before a rule or machine operand lowers to its runtime program.</summary>
    /// <param name="expression">The expression as written.</param>
    /// <param name="scope">Its lexical scope.</param>
    /// <returns>The expression in the operand vocabulary, with resolved function calls inlined.</returns>
    public static ExpressionNode InlineFunctions(ExpressionNode expression, DocumentScope scope) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);
        return new FunctionInliner(scope).Apply(expression: expression);
    }
    /// <summary>Runs one function body under its declaration's source and the shared recursion guard.</summary>
    /// <param name="call">The invocation.</param>
    /// <param name="callee">The resolved authored callable.</param>
    /// <param name="scope">The calling scope.</param>
    /// <param name="lower">Lowers the bound body.</param>
    /// <param name="refused">The result if the expansion is refused.</param>
    /// <typeparam name="T">The body's lowering result.</typeparam>
    /// <returns>The lowered body, or the refused result.</returns>
    public static T InlineCall<T>(CallExpressionNode call, DocumentCallable callee, DocumentScope scope, Func<T> lower, T refused) {
        var source = (callee.DefinitionPath ?? (DocumentScope.DefinitionPathOf(value: callee.Declaration) ?? callee.Scope.SourcePath));
        var related = ((source == scope.SourcePath) ? null : new DiagnosticRelated(Message: $"Called '{call.Name}' here.", SourcePath: scope.SourcePath, Span: call.Span));

        return ExpandFunction(callee.Declaration, call.Name, call.Span, scope, () => {
            using var origin = scope.Diagnostics.PushSource(related: related, sourcePath: source);

            try {
                return lower();
            } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
                throw scope.Diagnostics.Attribute(error: error);
            }
        }, refused);
    }

    private sealed record OperandArgument(ExpressionNode Source, DocumentScope Scope, SyntaxNode[] Expanding, bool InBody, IReadOnlySet<string>? Shadowed)
        : DocumentBoundExpression(Source, Scope);
    private sealed class FunctionInliner(DocumentScope scope, bool inBody = false, IReadOnlySet<string>? shadowed = null) : PuckSyntaxRewriter {
        public ExpressionNode Apply(ExpressionNode expression) => RewriteExpression(expression: expression);

        protected override PuckSyntaxRewriter Within(SyntaxNode parent, SyntaxNode child) {
            var binders = SyntaxScopes.Binds(child: child, node: parent);

            if (binders.Count == 0) { return this; }
            var inner = new HashSet<string>(collection: (((IEnumerable<string>?)shadowed) ?? []), comparer: StringComparer.Ordinal);

            foreach (var binder in binders) { inner.Add(item: binder.Name); }
            return new FunctionInliner(inBody: inBody, scope: scope, shadowed: inner);
        }
        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            using var evaluation = scope.Budget.Enter(span: expression.Span);

            switch (expression) {
                case OperandArgument argument:
                    return ExpandAsBound(argument.Scope, argument.Expanding,
                        () => new FunctionInliner(argument.Scope, argument.InBody, argument.Shadowed).Apply(expression: argument.Source));
                case DocumentBoundExpression argument:
                    return new FunctionInliner(argument.Scope, inBody: true).Apply(expression: argument.Source);
                case IdentifierExpressionNode id when (inBody && (shadowed?.Contains(item: id.Name) != true)):
                    if (scope.Locals.TryGetValue(key: id.Name, value: out var value)) { return PuckPrinter.ValueSyntax(value: value); }
                    if (scope.TryGetExpression(id.Name, out var bound, out _) && (bound is DocumentBoundExpression)) {
                        var replacement = Apply(expression: bound);

                        return replacement with { Parenthesized = (id.Parenthesized || replacement.Parenthesized) };
                    }
                    break;
                case LetExpressionNode let when ((shadowed?.Contains(item: ((let.Value as IdentifierExpressionNode)?.Name ?? "")) != true) && IsCallable(let.Value, scope)): {
                        var body = scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals);

                        body.BindArgument(let.Name, let.Value, scope);
                        return new FunctionInliner(inBody: inBody, scope: body, shadowed: shadowed).Apply(expression: let.Body);
                    }
                case CallExpressionNode { IsBuiltin: false } call when
                    ((shadowed?.Contains(item: call.Name) != true) && (CallableNamed(call.Name, scope, deferFactoryArguments: true) is { } callee)):
                    return ApplyCall(call: call, callee: callee);
                case CallExpressionNode fold when ListFolds.Shaped(arguments: fold.Arguments.Count, name: fold.Name, secondIsLambda: true):
                    return base.RewriteExpression(expression: InlineFoldCallbacks(fold: fold));
            }
            return base.RewriteExpression(expression: expression);
        }

        private CallExpressionNode InlineFoldCallbacks(CallExpressionNode fold) {
            ArgumentNode[]? changed = null;
            var last = (((fold.Name == "first") && (fold.Arguments.Count == 4)) ? 2 : 1);

            for (var index = 1; (index <= last); index++) {
                var argument = fold.Arguments[index];

                if ((argument.Value is LambdaExpressionNode) ||
                    ((argument.Value is IdentifierExpressionNode id) && (shadowed?.Contains(item: id.Name) == true)) ||
                    (ResolveCallable(expression: argument.Value, name: null, scope: scope, bind: true, builtinName: null, deferFactoryArguments: true) is not { } callable)) { continue; }
                var arity = ((callable.Builtin is { } builtin) ? ExpressionVocabulary.Functions.GetValueOrDefault(key: builtin)?.Arity : callable.Parameters.Count);

                if (arity != 1) { continue; }
                var binder = ((callable.Builtin is null) ? callable.Parameters[0].Name : "item");
                var call = fold with { Name = (((argument.Value as IdentifierExpressionNode)?.Name) ?? "callback"), Arguments = [new(Name: null, Value: new IdentifierExpressionNode(binder))] };

                (changed ??= [.. fold.Arguments])[index] = argument with { Value = new LambdaExpressionNode([binder], ApplyCall(call: call, callee: callable)) };
            }
            return ((changed is null) ? fold : fold with { Arguments = changed });
        }
        private ExpressionNode ApplyCall(CallExpressionNode call, DocumentCallable callee) {
            if (callee.Builtin is not null) { return base.RewriteExpression(expression: callee.BuiltinCall(call: call)); }
            var refused = new LiteralExpressionNode(0m, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column);
            var bodyScope = BindCall(call, callee, scope,
                (argument, lexical) => new OperandArgument(argument, lexical, ExpandingFunctions(scope: lexical), inBody, (ReferenceEquals(objA: lexical, objB: scope) ? shadowed : null)));

            if (bodyScope is null) { return refused; }
            var result = InlineCall(call, callee, scope, () => new FunctionInliner(bodyScope, inBody: true).Apply(expression: callee.Body), ((ExpressionNode)refused));

            return result with { Parenthesized = (call.Parenthesized || result.Parenthesized) };
        }
    }
}
