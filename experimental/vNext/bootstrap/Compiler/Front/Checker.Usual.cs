using System.Collections;
using Puck.Formats;

namespace Puck.Compiler;

// `workload` blocks (spec/lang.md §Documentation): representative inputs used to estimate a function's execution time.
sealed partial class Checker {
    /// <summary>Returns whether <paramref name="s"/> is a <c>workload</c> block (including parser-corrected aliases).</summary>
    internal static bool IsUsual(Syntax s) => s.Kind == SyntaxKind.Example && s.Operator is { } keyword && s.TextOf(keyword) == "workload";

    /// <summary>True while binding the final call of a <c>workload</c> block so its result stays unnamed.</summary>
    bool bare;

    /// <summary>Span of the final call in the active <c>workload</c> block and the name of its enclosing function.</summary>
    (Span Call, string Beside)? usual;

    /// <summary>Checks all <c>workload</c> blocks in a module, ensuring each follows its function or sibling blocks.</summary>
    void Usuals(List<Syntax> items) {
        var named = new Dictionary<string, List<(Syntax Block, string? Name)>>(StringComparer.Ordinal);
        foreach (var (s, i) in items.Select((s, i) => (s, i)).Where(x => IsUsual(x.s))) {
            var at = i - 1;
            while (at >= 0 && items[at].Kind == SyntaxKind.Example) at--;
            if (at < 0 || items[at].Kind != SyntaxKind.Function || items[at].Declared is not { } n || s.Child(SyntaxKind.Block) is not { } block) {
                Error("X001", s.Operator!.Value.Span, new("`workload` block must follow its function") {
                    Note = "Place `workload` blocks directly after their function or its `property`, `example`, and `workload` blocks.",
                    Help = "Move this `workload` block directly after the function it measures.",
                }, Stand(s.Span, ""));
                continue;
            }
            var beside = items[at].TextOf(n);
            var name = s.Declared is { } d ? s.TextOf(d) : null;
            (named.TryGetValue(beside, out var all) ? all : named[beside] = []).Add((s, name));
            Usual(s, beside, name, block);
        }
        foreach (var (beside, all) in named.Where(b => b.Value.Count > 1)) {
            foreach (var (s, name) in all.Where(b => b.Name is null || all.Count(o => o.Name == b.Name) > 1)) {
                Error("X009", s.Operator!.Value.Span, new($"`{beside}` has {all.Count} `workload` blocks; each requires a distinct name") {
                    Note = "Each `workload` block is measured separately by name.",
                    Help = "Add a unique name after `workload`, such as `workload walking(...)`.",
                }, Stand(s.Span, ""));
            }
        }
    }

    /// <summary>Returns whether <paramref name="t"/> can be drawn uniformly within its range by a <c>workload</c> block.</summary>
    static bool Drawn(Ty t) => t is Ty.Plain { Type: var p } && (p.Element.IsInt || p.Element.IsFixed || p.Kind == Kind.Bool);

    /// <summary>
    /// Builds the sampler <c>f'usual</c> and the measured wrapper <c>f'usual'call</c>. The sampler runs preparatory
    /// statements and invokes the wrapper, which forwards literals directly to <c>f</c> and receives drawn values as
    /// untyped-range parameters of <c>f</c>'s parameter types so drawn ranges do not leak into <c>f</c>.
    /// </summary>
    void Usual(Syntax s, string beside, string? named, Syntax block) {
        var f = new FunctionSymbol(beside + FunctionSymbol.Usual + (named is null ? "" : "." + named), s) { Node = "it draws the cases of a `workload` block" };
        Header(f);
        foreach (var (p, at) in f.Parameters.Select((p, at) => (p, at)).Where(x => !x.p.Type.IsUnknown && !Drawn(x.p.Type)).ToList()) {
            Error("X007", p.Span, new($"`workload` cannot draw `{p.Type}` values for parameter `{p.Name}`") {
                Note = "`workload` draws integers, fixed-point numbers, `bool`, and their vectors uniformly within their ranges.",
                Help = "Draw numeric parameters and construct the value with `let` inside the block.",
            }, Stand(s.Span, ""));
            f.Parameters[at] = new Variable(p.Name, Ty.Unknown, VariableKind.Parameter, p.Span, at);
        }
        functions[f.Name] = f;
        f.Parameters.Add(new Variable("example.report", Ty.Ptr, VariableKind.Parameter, s.Span, f.Parameters.Count));
        if (block.Nodes.Count == 0) {
            Error("X008", block.Span, new($"`workload` block must end with a call to `{beside}`") {
                Help = $"Add a final call to `{beside}(...)`.",
            }, Stand(block.Span, ""));
            return;
        }
        Body(f, "workload", () => {
            (showing, usual) = (true, (block.Nodes[^1].Span, beside));
            Code(f, block, Where.Function);
            (showing, usual) = (false, null);
            // A line that fails or returns draws another case; the call returns 0.
            f.Body = f.Body.Append(new Leave(Constant(Ty.U32, 1))).ToArray();
        });
        f.Result = Ty.U32;
        if (Beyond(f, []) is { } far) {
            Error("X002", far.At, new(far.In == f ? $"Operation cannot run in a `workload` block because {far.In.Beyond!.Value.Why}"
                    : $"`workload` block cannot call {FunctionSymbol.Said(far.In.Name)} because {far.In.Beyond!.Value.Why}") {
                Note = "`workload` blocks run in isolation like `example` blocks.",
                Help = "Call only pure simulation functions inside a `workload` block.",
            }, Stand(block.Nodes.First(l => l.Span.Start <= far.At.Start && far.At.End <= l.Span.End).Span, ""));
        }
    }

    /// <summary>Checks the final line of a <c>workload</c> block and generates the measured wrapper function.</summary>
    Statement? UsualCall(Syntax s) {
        var beside = usual!.Value.Beside;
        var said = s.Nodes[^1];
        // Allow a typed `let` such as `let m: u64 = low_mask(count = count)` to select a generic overload by return type.
        var want = s.Kind == SyntaxKind.Let && s.Nodes[0].Kind.ToString().EndsWith("Type", StringComparison.Ordinal) ? Type(s.Nodes[0]) : null;
        if (s.Kind == SyntaxKind.Let && s.Token(TokenKind.Name, 1) is { } named) Noted(named.Span, "local", $"{named.Span.Start}", s.TextOf(named), Uses.Reads);
        if (said.Kind != SyntaxKind.Invoke || said.Nodes.Count == 0 || said.Nodes[0].Text != beside && !(LedBy(said) is { Home.Length: 0 } && said.TextOf(NamedIn(said)) == beside)) {
            Error("X008", said.Span, new($"`workload` block must end with a call to `{beside}`") {
                Note = "Only the final call is timed; earlier lines prepare its arguments.",
                Help = $"End the block with a call to `{beside}(...)`.",
            }, Stand(said.Span, ""));
            return null;
        }
        // Keep the result unnamed (including `none`) so range-binding temporaries do not capture the wrapper call.
        bare = true;
        alone = said.Span;
        var bound = Opened(BindPlace(said, want));
        bare = false;
        // Hoist preparatory statements ahead of the wrapper call and drop any temporary storing its result.
        var first = new List<Puck.Compiler.Statement>();
        for (; bound is Sequence { } sequence; bound = sequence.Then) first.AddRange(sequence.First);
        var call = Within(bound, beside);
        foreach (var line in before ?? []) {
            if (call is null && line is Store { Value: var kept } && Within(kept, beside) is { } found) call = found;
            else first.Add(line);
        }
        before = null;
        if (call is not { Callee: Callee.Local(var g, var with) }) {
            if (!bound.Type.IsUnknown) Error("X008", said.Span, new($"`workload` block must end with a call to `{beside}`") { Help = $"End the block with a direct call to `{beside}(...)`." }, Stand(said.Span, ""));
            return null;
        }
        // Arguments reading no locals or parameters stay as compile-time constants in the wrapper; all others are passed in,
        // even when their range contains a single value.
        var drawn = call.Args.Select((a, k) => (a, k)).Where(x => x.a is not Handed && Roots(x.a).Any()).Select(x => x.k).ToList();
        // A block goes into the wrapper as it is, so the variables around it that it names are passed in under their own names.
        Variable[] around = [.. call.Args.OfType<Handed>().SelectMany(Roots).Distinct().Where(locals.ContainsValue)];
        var copy = new FunctionSymbol(current.Name + FunctionSymbol.Copy, s) { Node = "it is the copy of a call that a `workload` block prices", Result = call.Type };
        foreach (var k in drawn) copy.Parameters.Add(new Variable(g.Parameters[k].Name, with is null ? g.Parameters[k].Type : g.Parameters[k].Type.Closed(with), VariableKind.Parameter, said.Span, copy.Parameters.Count));
        copy.Parameters.AddRange(around);
        var args = call.Args.Select((a, k) => drawn.IndexOf(k) is var at && at >= 0 ? new Read(Whole(copy.Parameters[at])) : a).ToArray();
        copy.Body = new Statement[] { new Leave(new Invoke(call.Callee, args)) };
        copy.Calls.Add((g, said.Span));
        copy.Kept = new KeptBody { Symbol = copy, Module = module, Calls = [new(g, said.Span)], Node = copy.Node };
        Did(new KeptBody.Deed.Copied(copy.Kept));
        functions[copy.Name] = copy;
        module.Functions.Add(copy);
        current.Calls.Add((copy, said.Span));
        flow.Dead = true;
        Puck.Compiler.Statement[] lines = [.. first, new Do(new Invoke(new Callee.Local(copy), drawn.Select(k => call.Args[k]).Concat(around.Select(v => new Read(Whole(v)))).ToArray())), new Leave(Constant(Ty.U32, 0))];
        return new Branch(Constant(Ty.Bool, 1), lines, Seq<Puck.Compiler.Statement>.Empty);
    }

    /// <summary>Returns the call to <paramref name="beside"/> inside an expression tree, or null.</summary>
    static Invoke? Within(object? e, string beside) => e switch {
        Invoke { Callee: Callee.Local(var g, _) } call when g.Name == beside || g.Name.StartsWith(beside + "'", StringComparison.Ordinal) => call,
        Expr => e.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0 && typeof(Expr).IsAssignableFrom(p.PropertyType)).Select(p => Within(p.GetValue(e), beside)).FirstOrDefault(c => c is not null),
        _ => null,
    };

    /// <summary>Returns the parameters and locals that <paramref name="e"/> names.</summary>
    static IEnumerable<Variable> Roots(object? e) => e switch {
        null or Ty or string => [],
        Place p => p.Root.Kind is VariableKind.Local or VariableKind.Parameter ? [p.Root] : [],
        IEnumerable many => many.Cast<object?>().SelectMany(Roots),
        Expr or Puck.Compiler.Statement => e.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.Name is not ("Type" or "Range" or "Exact"))
            .Where(p => !p.PropertyType.IsValueType || typeof(Place).IsAssignableFrom(p.PropertyType)).SelectMany(p => Roots(p.GetValue(e))),
        _ => [],
    };
}
