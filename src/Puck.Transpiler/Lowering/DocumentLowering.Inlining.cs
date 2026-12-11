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
    /// <param name="bindsOnce">Whether a parameter its body reads more than once, given an argument the compiler does not
    /// know, is bound by a <c>let</c> around the inlined body (whose consumer evaluates it once), rather than written
    /// in at every read.</param>
    /// <returns>The expression in the operand vocabulary, with resolved function calls inlined.</returns>
    public static ExpressionNode InlineFunctions(ExpressionNode expression, DocumentScope scope, bool bindsOnce = false) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);
        return new FunctionInliner(scope, bindsOnce: bindsOnce, outer: scope).Apply(expression: expression);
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

    private sealed record OperandArgument(ExpressionNode Source, DocumentScope Scope, SyntaxNode[] Expanding, bool InBody, bool CaptureConstants, IReadOnlySet<string>? Shadowed)
        : DocumentBoundExpression(Source, Scope);
    // `outer` is the scope the inlined operand is lowered in afterwards, where every name the inliner leaves is read.
    private sealed class FunctionInliner(DocumentScope scope, bool inBody = false, IReadOnlySet<string>? shadowed = null, bool captureConstants = false, bool bindsOnce = false, DocumentScope? outer = null) : PuckSyntaxRewriter {
        // Internal parameter names use reserved syntax that source binders cannot declare.
        [ThreadStatic]
        private static int Fresh;

        public ExpressionNode Apply(ExpressionNode expression) => RewriteExpression(expression: expression);

        protected override PuckSyntaxRewriter Within(SyntaxNode parent, SyntaxNode child) {
            var binders = SyntaxScopes.Binds(child: child, node: parent, vocabulary: scope.Vocabulary);

            if (binders.Count == 0) { return this; }
            var inner = new HashSet<string>(collection: (((IEnumerable<string>?)shadowed) ?? []), comparer: StringComparer.Ordinal);

            foreach (var binder in binders) { inner.Add(item: binder.Name); }
            return new FunctionInliner(inBody: inBody, scope: scope, shadowed: inner, captureConstants: captureConstants, bindsOnce: bindsOnce, outer: outer);
        }
        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            using var evaluation = scope.Budget.Enter(span: expression.Span);

            switch (expression) {
                case OperandArgument argument:
                    return ExpandAsBound(argument.Scope, argument.Expanding,
                        () => new FunctionInliner(argument.Scope, argument.InBody, argument.Shadowed, argument.CaptureConstants, bindsOnce, outer).Apply(expression: argument.Source));
                case DocumentBoundExpression argument:
                    return new FunctionInliner(argument.Scope, inBody: true, captureConstants: (argument is LazyArgument { IsDefault: true }), bindsOnce: bindsOnce, outer: outer).Apply(expression: argument.Source);
                case IndexExpressionNode { Target: IdentifierExpressionNode target, Index: LiteralExpressionNode } index when
                    (captureConstants && (shadowed?.Contains(item: target.Name) != true) &&
                     scope.TryReadBinding(name: target.Name, value: out var indexed) && (indexed is System.Text.Json.Nodes.JsonArray or System.Text.Json.Nodes.JsonObject)):
                    return PuckPrinter.ValueSyntax(value: EvaluateValue(expr: index, scope: scope));
                case IdentifierExpressionNode id when (inBody && (shadowed?.Contains(item: id.Name) != true)):
                    if (scope.Locals.TryGetValue(key: id.Name, value: out var value)) { return PuckPrinter.ValueSyntax(value: value); }
                    if (scope.TryGetExpression(id.Name, out var bound, out _) && (bound is DocumentBoundExpression)) {
                        var replacement = Apply(expression: bound);

                        return replacement with { Parenthesized = (id.Parenthesized || replacement.Parenthesized) };
                    }
                    // A default reads its definition's constants before an operand can capture their names.
                    if (captureConstants && scope.Constants.ContainsKey(key: id.Name) &&
                        scope.TryReadBinding(name: id.Name, value: out var constant) && (constant is null or System.Text.Json.Nodes.JsonValue)) {
                        return PuckPrinter.ValueSyntax(value: constant);
                    }
                    if (!id.Name.StartsWith(value: '`') && !id.Name.StartsWith(value: '$') &&
                        (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path) &&
                        (shadowed?.Contains(item: path.Head) != true)) {
                        if (scope.Locals.TryGetValue(key: path.Head, value: out var headValue)) {
                            var walked = headValue;
                            var resolved = true;

                            foreach (var segment in path.Segments.Skip(count: 1)) {
                                if ((walked is System.Text.Json.Nodes.JsonObject obj) && obj.TryGetPropertyValue(jsonNode: out var next, propertyName: segment)) {
                                    walked = next;
                                } else {
                                    resolved = false;
                                    break;
                                }
                            }
                            if (resolved) { return PuckPrinter.ValueSyntax(value: walked); }
                        }
                        if (scope.TryGetExpression(path.Head, out var headBound, out _) && (headBound is DocumentBoundExpression)) {
                            var target = Apply(expression: headBound);

                            foreach (var segment in path.Segments.Skip(count: 1)) {
                                if (SelectedMember(member: segment, target: target) is { } selected) {
                                    target = selected;
                                    continue;
                                }
                                if (target is not (IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode or CallExpressionNode or LiteralExpressionNode or ColorExpressionNode or ArrayExpressionNode)) {
                                    target = target with { Parenthesized = true };
                                }
                                target = new MemberAccessExpressionNode(Target: target, Member: segment, Offset: id.Offset, Length: id.Length, Line: id.Line, Column: id.Column);
                            }
                            return target with { Parenthesized = (id.Parenthesized || target.Parenthesized) };
                        }
                        if (captureConstants && TryReadQualifiedHead(name: id.Name, scope: scope, head: out _, path: out _)) {
                            return PuckPrinter.ValueSyntax(value: EvaluateValue(expr: id, scope: scope));
                        }
                    }
                    // A name the scope it was written in leaves free (a row, a vocabulary word) is read where the operand
                    // lowers: kept as written, so a binder of the same name there cannot capture it.
                    if ((outer is not null) && !id.Name.StartsWith(value: '`') && !id.Name.StartsWith(value: '$') &&
                        !QualifiedName.Parse(text: id.Name).IsQualified && !Binds(scope: scope, name: id.Name) && Binds(scope: outer, name: id.Name)) {
                        return id with { Name = $"`{id.Name}`" };
                    }
                    break;
                case LetExpressionNode let when ((shadowed?.Contains(item: ((let.Value as IdentifierExpressionNode)?.Name ?? "")) != true) && IsCallable(let.Value, scope)): {
                        var body = scope.WithConstants(scope.Constants.Derive()).WithLocals(lambdaLocals: scope.Locals);

                        body.BindArgument(let.Name, let.Value, scope);
                        return new FunctionInliner(inBody: inBody, scope: body, shadowed: shadowed, captureConstants: captureConstants, bindsOnce: bindsOnce, outer: outer).Apply(expression: let.Body);
                    }
                case CallExpressionNode { IsBuiltin: false } call when
                    ((shadowed?.Contains(item: call.Name) != true) && (CallableNamed(call.Name, scope) is { } callee)):
                    return ApplyCall(call: call, callee: callee);
                case CallExpressionNode fold when ListFolds.Shaped(arguments: fold.Arguments.Count, name: fold.Name, secondIsLambda: true):
                    return base.RewriteExpression(expression: InlineFoldCallbacks(fold: KnownFoldList(fold: fold)));
                case MemberAccessExpressionNode:
                    var rewritten = base.RewriteExpression(expression: expression);

                    return (((rewritten is MemberAccessExpressionNode access) && (SelectedMember(member: access.Member, target: access.Target) is { } member))
                        ? member with { Parenthesized = (access.Parenthesized || member.Parenthesized) }
                        : rewritten);
            }
            return base.RewriteExpression(expression: expression);
        }
        // The value a member read selects from an object the compiler wrote in as a literal (a constant record a
        // function's body captured, an argument bound to one), written in place of the read: `{ hold: 20 }.hold` is the
        // value `20`, as the same read through a `let` of that record is, so a record chosen at run time between
        // literals costs its members alone. Null where the target is no such literal, names its keys by computed
        // expressions, or holds no such key; the first of a duplicated key stands (ObjectMembers).
        private static ExpressionNode? SelectedMember(ExpressionNode target, string member) {
            if (target is not ObjectExpressionNode record) { return null; }
            ExpressionNode? selected = null;

            foreach (var property in record.Properties) {
                if (property.NameExpression is not null) { return null; }
                if ((selected is null) && (property.Name == member)) { selected = property.Value; }
            }
            return selected;
        }

        // A fold's list that an authored function computes from values the compiler knows, evaluated as the document
        // value it is and written in as a list literal, so the fold unrolls over it as over a `let`. Inlined instead, the
        // function's body (a map or filter over lambdas) would stand in an operand the rule language cannot hold.
        private CallExpressionNode KnownFoldList(CallExpressionNode fold) {
            if ((fold.Arguments[0] is not { Name: null, Value: CallExpressionNode { IsBuiltin: false } list } argument) ||
                (shadowed?.Contains(item: list.Name) == true) ||
                (CallableNamed(list.Name, scope) is not { Builtin: null } callee) ||
                !list.Arguments.All(predicate: item => Known(expression: item.Value, scope: scope, binders: shadowed)) ||
                !Known(expression: callee.Body, scope: callee.Scope, binders: ParameterNames(callee: callee)) ||
                callee.Parameters.Any(predicate: parameter => ((parameter.DefaultValue is { } fallback) && !Known(expression: fallback, scope: callee.Scope, binders: null))) ||
                (LowerValue(list, scope) is not System.Text.Json.Nodes.JsonArray value)) {
                return fold;
            }
            var arguments = fold.Arguments.ToArray();

            arguments[0] = argument with { Value = PuckPrinter.ValueSyntax(value: value) };
            return fold with { Arguments = arguments };
        }
        private CallExpressionNode InlineFoldCallbacks(CallExpressionNode fold) {
            ArgumentNode[]? changed = null;
            var last = (((fold.Name == "first") && (fold.Arguments.Count == 4)) ? 2 : 1);

            for (var index = 1; (index <= last); index++) {
                var argument = fold.Arguments[index];

                if ((argument.Value is LambdaExpressionNode) ||
                    ((argument.Value is IdentifierExpressionNode id) && (shadowed?.Contains(item: id.Name) == true)) ||
                    (ResolveCallable(expression: argument.Value, name: null, scope: scope, bind: true, builtinName: null) is not { } callable)) { continue; }
                var arity = ((callable.Builtin is { } builtin) ? ExpressionVocabulary.Functions.GetValueOrDefault(key: builtin)?.Arity : callable.Parameters.Count);

                if (arity != 1) { continue; }
                var binder = ((callable.Builtin is null) ? callable.Parameters[0].Name : "item");
                var call = fold with { Name = (((argument.Value as IdentifierExpressionNode)?.Name) ?? "callback"), Arguments = [new(Name: null, Value: new IdentifierExpressionNode(binder))] };

                (changed ??= [.. fold.Arguments])[index] = argument with { Value = new LambdaExpressionNode([binder], ApplyCall(call: call, callee: callable)) };
            }
            return ((changed is null) ? fold : fold with { Arguments = changed });
        }
        private ExpressionNode ApplyCall(CallExpressionNode call, DocumentCallable callee) {
            if (callee.Builtin is not null) {
                var builtin = callee.BuiltinCall(call: call);

                return base.RewriteExpression(expression: (ListFolds.Shaped(arguments: builtin.Arguments.Count, name: builtin.Name, secondIsLambda: true) ? KnownFoldList(fold: builtin) : builtin));
            }
            var refused = new LiteralExpressionNode(0m, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column);
            List<(string Name, ExpressionNode Value)>? once = null;
            var bodyScope = BindCall(call, callee, scope, (formal, argument, lexical, isDefault) => {
                var bound = new OperandArgument(argument, lexical, ExpandingFunctions(scope: lexical), (isDefault || inBody), (isDefault || captureConstants), (isDefault ? null : shadowed));

                if (!bindsOnce || Reads(name: formal.Name, node: callee.Body, vocabulary: scope.Vocabulary) < 2 ||
                    Known(expression: argument, scope: lexical, binders: (isDefault ? null : shadowed))) {
                    return bound;
                }
                // Read more than once and unknown to the compiler: bound once by a let around the body, which the
                // operand compiler gives lexical slots, under a name nothing else in the body spells.
                var name = $"$argument:{++Fresh}";

                (once ??= []).Add(item: (name, Apply(expression: bound)));
                return new OperandArgument(new IdentifierExpressionNode(Name: name), lexical, [], false, false, null);
            });

            if (bodyScope is null) { return refused; }
            // The body reads its constants where it was declared, as a default does: a name left for the operand to
            // resolve would be read where the call stands, so a caller's binder of the same name would capture it.
            var result = InlineCall(call, callee, scope, () => new FunctionInliner(bodyScope, inBody: true, captureConstants: true, bindsOnce: bindsOnce, outer: outer).Apply(expression: callee.Body), ((ExpressionNode)refused));

            for (var at = ((once?.Count ?? 0) - 1); (at >= 0); at--) {
                result = new LetExpressionNode(Name: once![at].Name, Value: once[at].Value, Body: result, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column) { Parenthesized = true };
            }
            return result with { Parenthesized = (call.Parenthesized || result.Parenthesized) };
        }
        // Whether a scope gives a name a meaning of its own: a local, a bound argument or a constant.
        private static bool Binds(DocumentScope scope, string name) => (scope.Locals.ContainsKey(key: name) ||
            scope.Constants.ContainsKey(key: name) || (scope.TryGetExpression(name, out var bound, out _) && (bound is not null)));
        // How many times an expression reads a name, as itself or as the head of a dotted name, where nothing it binds
        // hides the name.
        private static int Reads(string name, SyntaxNode node, IDocumentVocabulary vocabulary) {
            var count = ((node is IdentifierExpressionNode id) && ((id.Name == name) || (QualifiedName.Parse(text: id.Name) is { IsQualified: true } path && (path.Head == name)))) ? 1 : 0;

            foreach (var child in node.Children()) {
                if (SyntaxScopes.Binds(child: child, node: node, vocabulary: vocabulary).Any(predicate: binder => (binder.Name == name))) { continue; }
                count += Reads(name: name, node: child, vocabulary: vocabulary);
            }
            return count;
        }
    }

    // Whether the compiler knows an expression's value in a scope: every name it reads is a literal, a constant, a
    // binder the expression or its caller bound, or an argument bound to such a value, and every call is a builtin or an
    // authored function over such values. A name the scope does not bind (a row, a rule's subject, a register) makes it a
    // value the rule reads, which is never evaluated here.
    private static bool Known(ExpressionNode expression, DocumentScope scope, IReadOnlySet<string>? binders) {
        switch (expression) {
            case LiteralExpressionNode or ColorExpressionNode:
                return true;
            case IdentifierExpressionNode id:
                // A dotted name (`avatar.forms`) reads through its root.
                var name = ((id.Name.IndexOf(value: '.') is var dot and > 0) ? id.Name[..dot] : id.Name);

                if ((binders?.Contains(item: name) == true) || scope.Locals.ContainsKey(key: name) || DocumentBuiltins.NamedConstants.ContainsKey(key: name)) {
                    return true;
                }
                if (!scope.TryGetExpression(expression: out var bound, lexical: out _, name: name) || (bound is null)) {
                    return false;
                }
                return ((bound is not DocumentBoundExpression argument) || Known(expression: argument.Source, scope: argument.Scope, binders: null));
            case MemberAccessExpressionNode access:
                return Known(expression: access.Target, scope: scope, binders: binders);
            case IndexExpressionNode index:
                return (Known(expression: index.Target, scope: scope, binders: binders) && Known(expression: index.Index, scope: scope, binders: binders));
            case UnaryExpressionNode unary:
                return Known(expression: unary.Operand, scope: scope, binders: binders);
            case BinaryExpressionNode binary:
                return (Known(expression: binary.Left, scope: scope, binders: binders) && Known(expression: binary.Right, scope: scope, binders: binders));
            case ChainExpressionNode chain:
                return chain.Operands.All(predicate: operand => Known(expression: operand, scope: scope, binders: binders));
            case PrefixChainExpressionNode prefixes:
                return Known(expression: prefixes.Operand, scope: scope, binders: binders);
            case ConditionalExpressionNode conditional:
                return (Known(expression: conditional.Condition, scope: scope, binders: binders) && Known(expression: conditional.WhenTrue, scope: scope, binders: binders) &&
                    Known(expression: conditional.WhenFalse, scope: scope, binders: binders));
            case ArrayExpressionNode array:
                return array.Elements.All(predicate: item => Known(binders: binders, expression: item, scope: scope));
            case LambdaExpressionNode lambda:
                return Known(expression: lambda.Body, scope: scope, binders: new HashSet<string>(collection: (binders ?? Enumerable.Empty<string>()).Concat(second: lambda.Parameters), comparer: StringComparer.Ordinal));
            case CallExpressionNode call when call.Arguments.All(predicate: item => Known(expression: item.Value, scope: scope, binders: binders)):
                return ((binders?.Contains(item: call.Name) == true) || DocumentBuiltins.Names.Contains(item: call.Name) ||
                    ListFolds.Shaped(arguments: call.Arguments.Count, name: call.Name, secondIsLambda: ((call.Arguments.Count > 1) && (call.Arguments[1].Value is LambdaExpressionNode))) ||
                    ((CallableNamed(call.Name, scope) is { Builtin: null } callee) &&
                     Known(expression: callee.Body, scope: callee.Scope, binders: ParameterNames(callee: callee))));
            default:
                return false;
        }
    }
    private static HashSet<string> ParameterNames(DocumentCallable callee) => new(collection: callee.Parameters.Select(selector: static parameter => parameter.Name), comparer: StringComparer.Ordinal);
}
