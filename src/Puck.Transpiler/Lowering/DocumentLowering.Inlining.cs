using Puck.Assets.Documents;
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
    /// <param name="shareFunctions">Whether the consumer can lower shared rule functions.</param>
    /// <param name="traceOrigins">Whether every node an inlined body brings carries where it was authored
    /// (<see cref="ExpressionNode.Origin"/>): the body's own source and span, with the calls that inlined it as related
    /// locations. A node written where the expression stands, an argument included, carries none, so an expression
    /// that inlines nothing comes back as itself. A shared body is written once, so its nodes name the call that
    /// first wrote it.</param>
    /// <returns>The expression in the operand vocabulary, with resolved function calls inlined.</returns>
    public static ExpressionNode InlineFunctions(ExpressionNode expression, DocumentScope scope, bool bindsOnce = false, bool shareFunctions = false, bool traceOrigins = false) {
        ArgumentNullException.ThrowIfNull(argument: expression);
        ArgumentNullException.ThrowIfNull(argument: scope);
        return new FunctionInliner(scope, bindsOnce: bindsOnce, outer: scope, outlines: (shareFunctions ? new(expression: expression) : null), trace: traceOrigins).Apply(expression: expression);
    }

    /// <summary>The internal binding name prefix for a shared rule function and its invocation.</summary>
    public const string SharedFunctionPrefix = "$function:";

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

        return ExpandFunction(function: callee.Declaration, name: call.Name, span: call.Span, scope: scope, expand: () => {
            using var origin = scope.Diagnostics.PushSource(related: related, sourcePath: source);

            try {
                return lower();
            } catch (DocumentEvaluationException error) when (!error.SourceAttributed) {
                throw scope.Diagnostics.Attribute(error: error);
            }
        }, refused: refused);
    }

    private sealed record OperandArgument(ExpressionNode Source, DocumentScope Scope, SyntaxNode[] Expanding, bool InBody, bool CaptureConstants, IReadOnlySet<string>? Shadowed, SourceOrigin? Written)
        : DocumentBoundExpression(Source, Scope);

    // The origin an argument written where the traced expression stands carries: no place of its own, so an inlined body
    // around it does not claim it.
    private static readonly SourceOrigin WrittenInPlace = new(ModuleInstancePath: null, SourcePath: null, Span: SourceSpan.None);

    // `outer` is the scope the inlined operand is lowered in afterwards, where every name the inliner leaves is read.
    // Under `trace`, `own` is where the nodes this inliner writes were authored (an inlined body's source, with the calls
    // that inlined it), or null for the traced expression's own nodes, which stay as written.
    private sealed class FunctionInliner(DocumentScope scope, bool inBody = false, IReadOnlySet<string>? shadowed = null, bool captureConstants = false, bool bindsOnce = false, DocumentScope? outer = null, FunctionOutlines? outlines = null, bool trace = false, SourceOrigin? own = null) : PuckSyntaxRewriter {
        // Internal parameter names use reserved syntax that source binders cannot declare.
        [ThreadStatic]
        private static int Fresh;

        public ExpressionNode Apply(ExpressionNode expression) => RewriteExpression(expression: expression);

        protected override PuckSyntaxRewriter Within(SyntaxNode parent, SyntaxNode child) {
            var binders = SyntaxScopes.Binds(child: child, node: parent, vocabulary: scope.Vocabulary);

            if (binders.Count == 0) { return this; }
            var inner = new HashSet<string>(collection: (((IEnumerable<string>?)shadowed) ?? []), comparer: StringComparer.Ordinal);

            foreach (var binder in binders) { inner.Add(item: binder.Name); }
            return new FunctionInliner(bindsOnce: bindsOnce, captureConstants: captureConstants, inBody: inBody, outer: outer, outlines: outlines, own: own, scope: scope, shadowed: inner, trace: trace);
        }
        // Each node keeps the origin a nearer inlining gave it: an argument's, written by the inliner its caller binds it
        // to, or an inner call's body. Every other node this inliner writes stands where `own` says.
        protected override ExpressionNode RewriteExpression(ExpressionNode expression) {
            var rewritten = RewriteOwn(expression: expression);

            return (((own is null) || (rewritten.Origin is not null))
                ? rewritten
                : (rewritten with { Origin = (ReferenceEquals(objA: own, objB: WrittenInPlace) ? own : (own with { Span = rewritten.Span })) }));
        }

        // Where the arguments of a call this inliner inlines were written: where its own nodes stand.
        private SourceOrigin? ArgumentOrigin => (trace ? (own ?? WrittenInPlace) : null);

        private ExpressionNode RewriteOwn(ExpressionNode expression) {
            using var evaluation = scope.Budget.Enter(span: expression.Span);

            switch (expression) {
                case OperandArgument argument:
                    return ExpandAsBound(scope: argument.Scope, atBinding: argument.Expanding,
                        expand: () => new FunctionInliner(scope: argument.Scope, inBody: argument.InBody, shadowed: argument.Shadowed, captureConstants: argument.CaptureConstants, bindsOnce: bindsOnce, outer: outer, outlines: outlines, trace: trace, own: argument.Written).Apply(expression: argument.Source));
                case DocumentBoundExpression argument:
                    return new FunctionInliner(argument.Scope, inBody: true, captureConstants: (argument is LazyArgument { IsDefault: true }), bindsOnce: bindsOnce, outer: outer, outlines: outlines, trace: trace, own: ArgumentOrigin).Apply(expression: argument.Source);
                case IndexExpressionNode { Target: IdentifierExpressionNode target, Index: LiteralExpressionNode } index when
                    (captureConstants && (shadowed?.Contains(item: target.Name) != true) &&
                     scope.TryReadBinding(name: target.Name, value: out var indexed) && (indexed is DocumentArray or DocumentObject)):
                    return PuckPrinter.ValueSyntax(value: EvaluateValue(expr: index, scope: scope));
                case IdentifierExpressionNode id when (inBody && (shadowed?.Contains(item: id.Name) != true)):
                    if (scope.Locals.TryGetValue(key: id.Name, value: out var value)) { return PuckPrinter.ValueSyntax(value: value); }
                    if (scope.TryGetExpression(name: id.Name, expression: out var bound, lexical: out _) && (bound is DocumentBoundExpression)) {
                        var replacement = Apply(expression: bound);

                        return replacement with { Parenthesized = (id.Parenthesized || replacement.Parenthesized) };
                    }
                    // A default reads its definition's constants before an operand can capture their names.
                    if (captureConstants && scope.Constants.ContainsKey(key: id.Name) &&
                        scope.TryReadBinding(name: id.Name, value: out var constant) && (constant is null or DocumentPrimitive)) {
                        return PuckPrinter.ValueSyntax(value: constant);
                    }
                    if (!id.Name.StartsWith(value: '`') && !id.Name.StartsWith(value: '$') &&
                        (QualifiedName.Parse(text: id.Name) is { IsQualified: true, IsWellFormed: true } path) &&
                        (shadowed?.Contains(item: path.Head) != true)) {
                        if (scope.Locals.TryGetValue(key: path.Head, value: out var headValue)) {
                            var walked = headValue;
                            var resolved = true;

                            foreach (var segment in path.Segments.Skip(count: 1)) {
                                if ((walked is DocumentObject obj) && obj.TryGetValue(name: segment, value: out var next)) {
                                    walked = next;
                                } else {
                                    resolved = false;
                                    break;
                                }
                            }
                            if (resolved) { return PuckPrinter.ValueSyntax(value: walked); }
                        }
                        if (scope.TryGetExpression(name: path.Head, expression: out var headBound, lexical: out _) && (headBound is DocumentBoundExpression)) {
                            var target = Primary(node: Apply(expression: headBound));

                            foreach (var segment in path.Segments.Skip(count: 1)) {
                                target = Selected(read: new MemberAccessExpressionNode(Target: target, Member: segment, Offset: id.Offset, Length: id.Length, Line: id.Line, Column: id.Column));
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
                        return new FunctionInliner(bindsOnce: bindsOnce, captureConstants: captureConstants, inBody: inBody, outer: outer, outlines: outlines, own: own, scope: body, shadowed: shadowed, trace: trace).Apply(expression: let.Body);
                    }
                case CallExpressionNode { IsBuiltin: false } call when
                    ((shadowed?.Contains(item: call.Name) != true) && (CallableNamed(call.Name, scope) is { } callee)):
                    return ApplyCall(call: call, callee: callee);
                case CallExpressionNode fold when ListFolds.Shaped(arguments: fold.Arguments.Count, name: fold.Name, secondIsLambda: true): {
                        var written = InlineFoldCallbacks(fold: KnownFoldList(fold: fold));

                        return (RefusesUnboundList(fold: written)
                            ? new LiteralExpressionNode(0m, Offset: fold.Offset, Length: fold.Length, Line: fold.Line, Column: fold.Column)
                            : base.RewriteExpression(expression: written));
                    }
            }
            return Selected(read: base.RewriteExpression(expression: expression));
        }
        // A member or literal index read of a record or list written out in the operand (a value the compiler knows,
        // written in by ValueSyntax) is the element it selects, and through a runtime choice or a let it is the choice or
        // let of the elements selected. The rule language holds no record or list, so this is the one spelling an
        // inlined read of a known record can lower to, the same as the values written by hand.
        private ExpressionNode Selected(ExpressionNode read) {
            var (target, key, array) = read switch {
                MemberAccessExpressionNode access => (access.Target, access.Member, false),
                IndexExpressionNode { Index: LiteralExpressionNode { Value: string member } } index => (index.Target, member, false),
                IndexExpressionNode { Index: LiteralExpressionNode { Value: long or ulong or int or decimal } literal } index when
                    ((DecimalValues.FromLiteral(literal: literal) is var at) && decimal.IsInteger(value: at) && (at >= 0m) && (at <= int.MaxValue)) =>
                    (index.Target, ((int)at).ToString(provider: System.Globalization.CultureInfo.InvariantCulture), true),
                _ => (null, null, false),
            };

            return (((target is not null) && TrySelect(target: target, key: key!, array: array, selected: out var selected))
                ? (selected with { Parenthesized = (read.Parenthesized || selected.Parenthesized) })
                : read);
        }
        private bool TrySelect(ExpressionNode target, string key, bool array, out ExpressionNode selected) {
            switch (target) {
                case ArrayExpressionNode or ObjectExpressionNode when (((target is ArrayExpressionNode) == array) && (WrittenElements(expr: target, scope: scope) is { } elements)):
                    foreach (var element in elements) {
                        if (string.Equals(a: element.Key, b: key, comparisonType: StringComparison.Ordinal)) {
                            selected = Primary(node: element.Expression);
                            return true;
                        }
                    }
                    break;
                case ConditionalExpressionNode choice when (TrySelect(target: choice.WhenTrue, key: key, array: array, selected: out var whenTrue) &&
                    TrySelect(target: choice.WhenFalse, key: key, array: array, selected: out var whenFalse)):
                    selected = (choice with { WhenTrue = whenTrue, WhenFalse = whenFalse, Parenthesized = true });
                    return true;
                case LetExpressionNode let when TrySelect(target: let.Body, key: key, array: array, selected: out var body):
                    selected = (let with { Body = body, Parenthesized = true });
                    return true;
            }
            selected = target;
            return false;
        }
        // An expression in an operator's or a read's place, grouped unless it is a primary, so its operators keep their
        // own precedence.
        private static ExpressionNode Primary(ExpressionNode node) =>
            ((node is IdentifierExpressionNode or MemberAccessExpressionNode or IndexExpressionNode or CallExpressionNode or LiteralExpressionNode or ColorExpressionNode or ArrayExpressionNode)
                ? node : (node with { Parenthesized = true }));
        // A fold whose body indexes its element reads a list the compiler knows, since a fold over a row's cells reads
        // each cell as one number. Over a bare name nothing binds, it is refused at that name, in the source it was
        // written in (an inlined body's own), rather than where the operand lowers.
        private bool RefusesUnboundList(CallExpressionNode fold) {
            if ((fold.Arguments is not [{ Name: null, Value: IdentifierExpressionNode list }, { Name: null, Value: LambdaExpressionNode { Parameters: [var element, ..] } lambda }, ..]) ||
                list.Name.StartsWith(value: '`') || list.Name.StartsWith(value: '$') || QualifiedName.Parse(text: list.Name).IsQualified ||
                (shadowed?.Contains(item: list.Name) == true) || Binds(scope: scope, name: list.Name) || ((outer is not null) && Binds(scope: outer, name: list.Name)) ||
                (Reads(name: element, node: lambda.Body, vocabulary: scope.Vocabulary, indexed: true) == 0) || scope.TryReadBinding(name: list.Name, value: out _)) {
                return false;
            }
            scope.Diagnostics.ReportError(code: PuckDiagnosticCodes.OperandParse, message: DiagnosticText.Compose(
                fix: $"Bind '{list.Name}' with a 'let', a parameter or a loop, or fold a row's cells with a body that reads '{element}' as a number",
                problem: $"'{fold.Name}' indexes its element '{element}', so it folds a list the compiler knows, and no let, parameter or loop variable holds '{list.Name}'"
            ), span: list.Span);
            return true;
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
                (PlaceValue(list, scope) is not DocumentArray value)) {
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
            if ((outlines is not null) && (TryOutline(call: call, callee: callee) is { } shared)) { return shared; }
            var refused = new LiteralExpressionNode(0m, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column);
            List<(string Name, ExpressionNode Value)>? once = null;
            var bodyScope = BindCall(call: call, callee: callee, scope: scope, bind: (formal, argument, lexical, isDefault) => {
                var bound = new OperandArgument(Source: argument, Scope: lexical, Expanding: ExpandingFunctions(scope: lexical), InBody: (isDefault || inBody), CaptureConstants: (isDefault || captureConstants), Shadowed: (isDefault ? null : shadowed), Written: ArgumentOrigin);

                if (!bindsOnce || (Reads(name: formal.Name, node: callee.Body, vocabulary: scope.Vocabulary) < 2) ||
                    Known(binders: (isDefault ? null : shadowed), expression: argument, scope: lexical)) {
                    return bound;
                }
                // Read more than once and unknown to the compiler: bound once by a let around the body, which the
                // operand compiler gives lexical slots, under a name nothing else in the body spells.
                var name = $"$argument:{++Fresh}";

                (once ??= []).Add(item: (name, Apply(expression: bound)));
                return new OperandArgument(Source: new IdentifierExpressionNode(Name: name), Scope: lexical, Expanding: [], InBody: false, CaptureConstants: false, Shadowed: null, Written: ArgumentOrigin);
            });

            if (bodyScope is null) { return refused; }
            // The body reads its constants where it was declared, as a default does: a name left for the operand to
            // resolve would be read where the call stands, so a caller's binder of the same name would capture it.
            var result = InlineCall(call: call, callee: callee, scope: scope, lower: () => new FunctionInliner(bodyScope, inBody: true, captureConstants: true, bindsOnce: bindsOnce, outer: outer, outlines: outlines,
                trace: trace, own: (trace ? BodyOrigin(call: call, callee: callee) : null)).Apply(expression: callee.Body), refused: ((ExpressionNode)refused));

            for (var at = ((once?.Count ?? 0) - 1); (at >= 0); at--) {
                result = new LetExpressionNode(Name: once![at].Name, Value: once[at].Value, Body: result, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column) { Parenthesized = true };
            }
            return result with { Parenthesized = (call.Parenthesized || result.Parenthesized) };
        }
        // Where an inlined body's nodes were authored: the source the callee was declared in, each node at its own span,
        // with this call as the nearest related location ahead of the calls that inlined the caller.
        private SourceOrigin BodyOrigin(CallExpressionNode call, DocumentCallable callee) {
            var caller = (own?.SourcePath ?? scope.SourcePath);

            return new SourceOrigin(
                ModuleInstancePath: null,
                SourcePath: (callee.DefinitionPath ?? (DocumentScope.DefinitionPathOf(value: callee.Declaration) ?? callee.Scope.SourcePath)),
                Span: SourceSpan.None
            ) { Related = new DiagnosticRelated(Message: $"Called '{call.Name}' here.", Next: own?.Related, SourcePath: caller, Span: call.Span) };
        }
        private ExpressionNode? TryOutline(CallExpressionNode call, DocumentCallable callee) {
            if (call.Name.Contains(value: '.') || (callee.Parameters.Count is 0 or > 16) ||
                callee.Parameters.Any(predicate: parameter => ((parameter.DefaultValue is not null) || (parameter.Unit is not null) ||
                    (callee.Captures && callee.Scope.Locals.ContainsKey(key: parameter.Name)))) ||
                !outlines!.WorthSharing(callee: callee, name: call.Name, repeated: (shadowed is not null))) {
                return null;
            }
            var key = (callee.Declaration, callee.Scope);
            var cached = outlines.Bodies.GetValueOrDefault(key: key);
            var parameters = (cached?.Parameters ?? callee.Parameters.Select(selector: static _ => $"$parameter:{++Fresh}").ToArray());
            var arguments = new List<ArgumentNode>();
            var at = 0;
            var bodyScope = BindCall(call: call, callee: callee with { Scope = callee.Scope.WithDiagnostics(diagnostics: scope.Diagnostics) }, scope: scope, bind: (formal, argument, lexical, _) => {
                var index = at++;
                var read = (Reads(formal.Name, callee.Body, scope.Vocabulary) != 0);

                arguments.Add(item: new(null, (read
                    ? Apply(expression: new OperandArgument(Source: argument, Scope: lexical, Expanding: ExpandingFunctions(scope: lexical), InBody: inBody, CaptureConstants: captureConstants, Shadowed: shadowed, Written: ArgumentOrigin))
                    : new LiteralExpressionNode(0m))));
                return new OperandArgument(Source: new IdentifierExpressionNode(parameters[index]), Scope: lexical, Expanding: [], InBody: false, CaptureConstants: false, Shadowed: null, Written: null);
            });

            if ((bodyScope is null) || arguments.Any(predicate: static argument => (argument.Value is ArrayExpressionNode or ObjectExpressionNode or LambdaExpressionNode or LiteralExpressionNode { Value: string or null }))) {
                return null;
            }
            if (cached is null) {
                var body = InlineCall<ExpressionNode?>(call: call, callee: callee, scope: scope,
                    lower: () => new FunctionInliner(bodyScope, inBody: true, captureConstants: true, bindsOnce: bindsOnce, outer: outer, outlines: outlines,
                        trace: trace, own: (trace ? BodyOrigin(call: call, callee: callee) : null)).Apply(expression: callee.Body), refused: null);

                if ((body is null) || !ScalarBody(body: body, parameters: parameters)) { return null; }
                var name = (((SharedFunctionPrefix + (++Fresh).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)) + ":") + call.Name);

                outlines.Bodies[key] = cached = new(Body: body, Name: name, Parameters: parameters);
            }
            return new LetExpressionNode(Name: cached.Name, Value: new LambdaExpressionNode(cached.Parameters, cached.Body),
                Body: call with { Arguments = arguments }, Offset: call.Offset, Length: call.Length, Line: call.Line, Column: call.Column) { Parenthesized = call.Parenthesized };
        }
        private bool ScalarBody(ExpressionNode body, IReadOnlyList<string> parameters) {
            return ((body is not (ArrayExpressionNode or ObjectExpressionNode or LambdaExpressionNode or LiteralExpressionNode { Value: string or null })) &&
                !Refuses(node: body));

            bool Refuses(SyntaxNode node) {
                if (((node is IndexExpressionNode { Target: IdentifierExpressionNode target }) && parameters.Contains(value: target.Name)) ||
                    ((node is MemberAccessExpressionNode { Target: IdentifierExpressionNode member }) && parameters.Contains(value: member.Name)) ||
                    ((node is InterpolatedStringNode) && parameters.Any(predicate: name => (Reads(name, node, scope.Vocabulary) > 0)))) {
                    return true;
                }
                return node.Children().Any(predicate: Refuses);
            }
        }
        // Whether a scope gives a name a meaning of its own: a local, a bound argument or a constant.
        private static bool Binds(DocumentScope scope, string name) => (scope.Locals.ContainsKey(key: name) ||
            scope.Constants.ContainsKey(key: name) || (scope.TryGetExpression(name: name, expression: out var bound, lexical: out _) && (bound is not null)));
    }
    private sealed record FunctionOutline(string Name, string[] Parameters, ExpressionNode Body);
    private sealed class FunctionOutlines(ExpressionNode expression) {
        private const int LargeBody = 64;
        private const int RepeatedBody = 24;

        private readonly Dictionary<SyntaxNode, int> m_cost = new(comparer: ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, int> m_occurrences = Occurrences(node: expression);

        public Dictionary<(SyntaxNode, DocumentScope), FunctionOutline> Bodies { get; } = [];

        public bool WorthSharing(DocumentCallable callee, string name, bool repeated) {
            if (!m_cost.TryGetValue(key: callee.Declaration, value: out var cost)) {
                m_cost.Add(key: callee.Declaration, value: cost = Size(node: callee.Body, scope: callee.Scope, expanding: [callee.Declaration]));
            }
            return ((cost > LargeBody) || ((repeated || (m_occurrences.GetValueOrDefault(key: name) > 1)) && (cost > RepeatedBody)));
        }

        private static Dictionary<string, int> Occurrences(SyntaxNode node) {
            var counts = new Dictionary<string, int>(comparer: StringComparer.Ordinal);

            Count(current: node);
            return counts;

            void Count(SyntaxNode current) {
                if (current is CallExpressionNode call) { counts[call.Name] = (counts.GetValueOrDefault(key: call.Name) + 1); }
                foreach (var child in current.Children()) { Count(current: child); }
            }
        }
        private static int Size(SyntaxNode node, DocumentScope scope, IReadOnlyList<ExpressionNode> expanding) {
            var count = node switch {
                BinaryExpressionNode or UnaryExpressionNode or ConditionalExpressionNode or IdentifierExpressionNode or
                    LiteralExpressionNode or IndexExpressionNode or CallExpressionNode => 1,
                ChainExpressionNode chain => chain.Operators.Count,
                PrefixChainExpressionNode chain => chain.Count,
                _ => 0,
            };

            foreach (var child in node.Children()) {
                count += Size(expanding: expanding, node: child, scope: scope);
                if (count > LargeBody) { return count; }
            }
            if ((node is CallExpressionNode { IsBuiltin: false } call) &&
                (CallableNamed(call.Name, scope) is { Builtin: null } callee) &&
                !expanding.Any(predicate: function => ReferenceEquals(objA: function, objB: callee.Declaration))) {
                if (expanding.Count > LargeBody) { return (LargeBody + 1); }
                count += Size(node: callee.Body, scope: callee.Scope, expanding: [.. expanding, callee.Declaration]);
            }
            return count;
        }
    }

    /// <summary>Counts how many times an expression reads a name, as itself or as the head of a dotted name
    /// (<c>place.side</c> reads <c>place</c>), where nothing the expression binds hides the name
    /// (<see cref="SyntaxScopes.Binds"/>).</summary>
    /// <param name="name">The name.</param>
    /// <param name="node">The expression.</param>
    /// <param name="vocabulary">The vocabulary whose forms bind names.</param>
    /// <param name="indexed">Whether only the reads a bracket indexes count (<c>name[key]</c>), each the name bare.</param>
    /// <returns>The number of reads.</returns>
    public static int Reads(string name, SyntaxNode node, IDocumentVocabulary vocabulary, bool indexed = false) {
        var count = ((indexed
            ? ((node is IndexExpressionNode { Target: IdentifierExpressionNode target }) && (target.Name == name))
            : ((node is IdentifierExpressionNode id) && ((id.Name == name) || ((QualifiedName.Parse(text: id.Name) is { IsQualified: true } path) && (path.Head == name))))) ? 1 : 0);

        foreach (var child in node.Children()) {
            if (SyntaxScopes.Binds(child: child, node: node, vocabulary: vocabulary).Any(predicate: binder => (binder.Name == name))) { continue; }
            count += Reads(indexed: indexed, name: name, node: child, vocabulary: vocabulary);
        }
        return count;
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
                return chain.Operands.All(predicate: operand => Known(binders: binders, expression: operand, scope: scope));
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
