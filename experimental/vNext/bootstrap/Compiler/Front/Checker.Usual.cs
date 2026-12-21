using System.Collections;
using Puck.Formats;

namespace Puck.Compiler;

// `usual` blocks (spec/lang.md, "Documentation"): the cases a function usually gets, for its estimated time.
sealed partial class Checker {
    /// <summary>True for a <c>usual</c> block, also one spelled with a word for which the parser said "did you mean `usual`".</summary>
    static bool IsUsual(Syntax s) => s.Kind == SyntaxKind.Example && s.Child(SyntaxKind.Parameters) is not null && s.Text.Split('(', ' ')[0] is "usual" or "bench" or "benchmark" or "workload" or "typical" or "profile";

    /// <summary>True while binding the call of a <c>usual</c> block: the call stays a call, and its result gets no name.</summary>
    bool bare;

    /// <summary>Set while checking a <c>usual</c> block: the span of its last line, which calls the function it stands beside.</summary>
    (Span Call, string Beside)? usual;

    /// <summary>Checks the <c>usual</c> blocks of a module. Each stands after its function or after that function's other blocks.</summary>
    void Usuals(List<Syntax> items) {
        var named = new Dictionary<string, List<(Syntax Block, string? Name)>>(StringComparer.Ordinal);
        foreach (var (s, i) in items.Select((s, i) => (s, i)).Where(x => IsUsual(x.s))) {
            var at = i - 1;
            while (at >= 0 && items[at].Kind == SyntaxKind.Example) at--;
            if (at < 0 || items[at].Kind != SyntaxKind.Function || items[at].Declared is not { } n || s.Child(SyntaxKind.Block) is not { } block) {
                Error("X001", s.Operator!.Value.Span, new("`usual` block must follow its function or that function's other blocks"), Stand(s.Span, ""));
                continue;
            }
            var beside = items[at].TextOf(n);
            var name = s.Declared is { } d ? s.TextOf(d) : null;
            (named.TryGetValue(beside, out var all) ? all : named[beside] = []).Add((s, name));
            Usual(s, beside, name, block);
        }
        foreach (var (beside, all) in named.Where(b => b.Value.Count > 1)) {
            foreach (var (s, name) in all.Where(b => b.Name is null || all.Count(o => o.Name == b.Name) > 1)) {
                Error("X009", s.Operator!.Value.Span, new($"`{beside}` has {all.Count} `usual` blocks, and this one needs a name of its own") {
                    Note = "Each block is priced alone, by its name.",
                    Help = "Write a name after `usual`, as in `usual walking(...)`.",
                }, Stand(s.Span, ""));
            }
        }
    }

    /// <summary>Draws integers, fixed-point numbers and <c>bool</c>, and vectors of them, evenly within their ranges.</summary>
    static bool Drawn(Ty t) => t is Ty.Plain { Type: var p } && (p.Element.IsInt || p.Element.IsFixed || p.Kind == Kind.Bool);

    /// <summary>
    /// Makes the function that draws a case, <c>f'usual</c>, and the copy that a caller gets, <c>f'usual'call</c>. The first runs the block's lines and calls
    /// the second with what they worked out. The second calls <c>f</c> with the numbers written in the call and takes the rest as parameters of <c>f</c>'s own
    /// types, so that no range of a drawn value reaches <c>f</c>.
    /// </summary>
    void Usual(Syntax s, string beside, string? named, Syntax block) {
        var f = new FunctionSymbol(beside + FunctionSymbol.Usual + (named is null ? "" : "." + named), s) { Node = "it draws the cases of a `usual` block" };
        Header(f);
        foreach (var (p, at) in f.Parameters.Select((p, at) => (p, at)).Where(x => !x.p.Type.IsUnknown && !Drawn(x.p.Type)).ToList()) {
            Error("X007", p.Span, new($"`usual` cannot draw `{p.Type}` values for parameter `{p.Name}`") {
                Note = "It draws integers, fixed-point numbers, `bool` and their vectors, evenly within their ranges.",
                Help = "Draw numbers and build the value from them in a `let`.",
            }, Stand(s.Span, ""));
            f.Parameters[at] = new Variable(p.Name, Ty.Unknown, VariableKind.Parameter, p.Span, at);
        }
        functions[f.Name] = f;
        f.Parameters.Add(new Variable("example.report", Ty.Ptr, VariableKind.Parameter, s.Span, f.Parameters.Count));
        if (block.Nodes.Count == 0) {
            Error("X008", block.Span, new($"`usual` block must end by calling `{beside}`"), Stand(block.Span, ""));
            return;
        }
        (showing, usual) = (true, (block.Nodes[^1].Span, beside));
        Code(f, block, Where.Function);
        (showing, usual) = (false, null);
        f.Result = Ty.U32;
        // A line that fails or returns draws another case; the call returns 0.
        f.Body = f.Body.Append(new Leave(Constant(Ty.U32, 1))).ToArray();
        if (Beyond(f, []) is { } far) {
            Error("X002", far.At, new(far.In == f ? $"This operation cannot run in a `usual` block because {far.In.Beyond!.Value.Why}"
                    : $"A `usual` block cannot run {FunctionSymbol.Said(far.In.Name)} because {far.In.Beyond!.Value.Why}") {
                Note = "Its cases run in isolation, as examples do.",
            }, Stand(block.Nodes.First(l => l.Span.Start <= far.At.Start && far.At.End <= l.Span.End).Span, ""));
        }
    }

    /// <summary>Checks the last line of a <c>usual</c> block, which calls the function beside it, and makes the copy that is priced.</summary>
    Statement? UsualCall(Syntax s) {
        var beside = usual!.Value.Beside;
        var said = s.Nodes[^1];
        // `let m: u64 = low_mask(count = count)`: where only the result says which version of a function is meant, a `let` with a type says it.
        var want = s.Kind == SyntaxKind.Let && s.Nodes.FirstOrDefault(n => n.Kind.ToString().EndsWith("Type", StringComparison.Ordinal)) is { } typed ? Type(typed) : null;
        if (said.Kind != SyntaxKind.Invoke || said.Nodes.Count == 0 || said.Nodes[0].Text != beside) {
            Error("X008", said.Span, new($"`usual` block must end by calling `{beside}`") {
                Note = "Only that call is timed. The lines before it work out its arguments.",
            }, Stand(said.Span, ""));
            return null;
        }
        // Its result is kept, and may be `none`: bind it as `return` binds a call that gives an optional value.
        // Its result is kept by the copy: no name for it, which a call whose result ends at an argument would otherwise get.
        bare = true;
        var bound = Opened(BindPlace(said, want));
        bare = false;
        // Binding may put lines before the call, and keep the call's result in a name there to say its range: keep the other lines, find the call, and
        // leave out the store of its result, since only the copy calls it.
        var first = new List<Puck.Compiler.Statement>();
        for (; bound is Sequence { } sequence; bound = sequence.Then) first.AddRange(sequence.First);
        var call = Within(bound, beside);
        foreach (var line in before ?? []) {
            if (call is null && line is Store { Value: var kept } && Within(kept, beside) is { } found) call = found;
            else first.Add(line);
        }
        before = null;
        if (call is not { Callee: Callee.Local(var g) }) {
            if (!bound.Type.IsUnknown) Error("X008", said.Span, new($"`usual` block must end by calling `{beside}`"), Stand(said.Span, ""));
            return null;
        }
        // An argument that reads nothing of the block is written: a number or a constant, compiled into the copy. Any other is drawn, worked out first and
        // passed. A range that leaves one value does not make a drawn value written.
        var drawn = call.Args.Select((a, k) => (a, k)).Where(x => Plants.Has(Plants.DrawnAsWritten) ? x.a.Exact is null : Reads(x.a)).Select(x => x.k).ToList();
        var copy = new FunctionSymbol(current.Name + FunctionSymbol.Copy, s) { Node = "it is the copy of a call that a `usual` block prices", Result = call.Type };
        foreach (var k in drawn) copy.Parameters.Add(new Variable(g.Parameters[k].Name, g.Parameters[k].Type, VariableKind.Parameter, said.Span, copy.Parameters.Count));
        var args = call.Args.Select((a, k) => drawn.IndexOf(k) is var at && at >= 0 ? new Read(Whole(copy.Parameters[at])) : a).ToArray();
        copy.Body = new Statement[] { new Leave(new Invoke(call.Callee, args)) };
        copy.Calls.Add((g, said.Span));
        functions[copy.Name] = copy;
        module.Functions.Add(copy);
        current.Calls.Add((copy, said.Span));
        flow.Dead = true;
        Puck.Compiler.Statement[] lines = [.. first, new Do(new Invoke(new Callee.Local(copy), drawn.Select(k => call.Args[k]).ToArray())), new Leave(Constant(Ty.U32, 0))];
        return new Branch(Constant(Ty.Bool, 1), lines, Seq<Puck.Compiler.Statement>.Empty);
    }

    /// <summary>The call of <paramref name="beside"/> in an expression, through what wraps it.</summary>
    static Invoke? Within(object? e, string beside) => e switch {
        Invoke { Callee: Callee.Local(var g) } call when g.Name == beside || g.Name.StartsWith(beside + "'", StringComparison.Ordinal) => call,
        Expr => e.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0 && typeof(Expr).IsAssignableFrom(p.PropertyType)).Select(p => Within(p.GetValue(e), beside)).FirstOrDefault(c => c is not null),
        _ => null,
    };

    /// <summary>True if an expression reads a parameter or local of the function being checked.</summary>
    static bool Reads(object? e) => e switch {
        null or Ty or string => false,
        Read { Place.Root.Kind: VariableKind.Local or VariableKind.Parameter } => true,
        Place p => p.Root.Kind is VariableKind.Local or VariableKind.Parameter,
        IEnumerable many => many.Cast<object?>().Any(Reads),
        Expr or Puck.Compiler.Statement => e.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0 && p.Name is not ("Type" or "Range" or "Exact"))
            .Any(p => p.PropertyType.IsValueType && !typeof(Place).IsAssignableFrom(p.PropertyType) ? false : Reads(p.GetValue(e))),
        _ => false,
    };
}

/// <summary>
/// Faults that a law plants in the compiler, to see that it notices them. None is set outside laws. A plant holds in the flow of work that
/// set it alone: laws run side by side, and another law's compile must never see it (prices/board).
/// </summary>
public static class Plants {
    public const string DrawnAsWritten = "drawn as written", RedrawAsCase = "redraw as a case", Blended = "blended";
    /// <summary>Ranges that claim too little (front/ranges-hold): a widened range left in steps of its unit, a guard `<` that takes off one too many, a rounded
    /// range whose greatest end is rounded down, a polynomial's bound without its last coefficient, and a loop's gain without its last turn.</summary>
    public const string InSteps = "in steps", GuardShort = "guard short", RoundedDown = "rounded down", CoefficientShort = "coefficient short", TurnShort = "turn short";
    /// <summary>Machine code of trials that subtracts where the function adds (front/examples).</summary>
    public const string OtherCode = "other code";
    static readonly AsyncLocal<string?> now = new();
    public static string? Now { get => now.Value; set => now.Value = value; }
    public static bool Has(string plant) => Now == plant;
}
