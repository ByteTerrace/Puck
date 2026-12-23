using Puck.Formats;

namespace Puck.Compiler;

/// <summary>What the `property` and `example` blocks of a module can reach, by the calls in its checked bodies. Nothing runs for it.</summary>
/// <param name="Asked">The `tick`, the scripts and the exported functions that a block could call.</param>
/// <param name="Scripts">The scripts among <paramref name="Asked"/>.</param>
/// <param name="Tested">Whether the module has a `property` or an `example`.</param>
/// <param name="Calls">What each function calls, as <c>Module.function</c>. The blocks and constants of the module stand under an empty name.</param>
/// <param name="Starts">The scripts that each function starts.</param>
sealed record Reach(string Module, string[] Asked, string[] Scripts, bool Tested, (string From, string[] To)[] Calls, (string From, string[] To)[] Starts) {
    /// <summary>The most names that `puckc check` lists.</summary>
    const int Named = 6;

    /// <summary>The name a function was written with, without what the compiler added for a version or an entry.</summary>
    internal static string Written(string name) => name.Split(Pir.Function.Made)[0];

    /// <summary>Whether only shaders call the function: the overload that takes `float32`.</summary>
    internal static bool Shades(Syntax f) => f.Child(SyntaxKind.Parameters) is { } takes && Within(takes).Any(t => t.Kind == SyntaxKind.NamedType && t.Text.StartsWith("float32", StringComparison.Ordinal));

    internal static IEnumerable<Syntax> Within(Syntax n) => n.Nodes.SelectMany(Within).Prepend(n);

    /// <summary>The names of values and functions in <paramref name="n"/>, also of a function in <c>x.f(...)</c>.</summary>
    internal static IEnumerable<string> Names(Syntax n) => Within(n).Select(n => n.Kind == SyntaxKind.Name ? n.Text
        : n is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Select } callee, ..] } ? callee.Name() : null).OfType<string>();

    /// <summary>The scripts that each function (or `""` for tests) starts or stops.</summary>
    internal static (string From, string[] To)[] StartsOf(ModuleSymbol m) {
        string Own(string name) => $"{m.Name}.{Written(name)}";
        var functions = m.Functions.Union(new[] { m.Begin, m.Tick, m.Migrate }.OfType<FunctionSymbol>()).ToList();
        return [.. functions.GroupBy(f => f.Test is null ? Own(f.Name) : "")
            .Select(g => (g.Key, To: g.SelectMany(f => f.Starts.Select(s => Own(s.Script))).Distinct().ToArray())).Where(g => g.To.Length > 0)];
    }

    public static Reach Of(ModuleSymbol m, (string From, string[] To)[] starts) {
        string Own(string name) => $"{m.Name}.{Written(name)}";
        // The blocks that the engine calls stand beside the functions.
        var functions = m.Functions.Union(new[] { m.Begin, m.Tick, m.Migrate }.OfType<FunctionSymbol>()).ToList();
        var node = functions.Where(f => f.Node is not null || f.Beyond is not null || f.Shades is not null).Select(f => Written(f.Name)).ToHashSet(StringComparer.Ordinal);
        var scripts = functions.Where(f => f.Steps).Select(f => Written(f.Name)).ToHashSet(StringComparer.Ordinal);
        var exports = m.Syntax.All(SyntaxKind.Function).Where(f => f.Exported && f.Declared is not null && !Shades(f)).Select(f => f.TextOf(f.Declared!.Value));
        var asked = exports.Concat(scripts).Concat(m.Tick is null ? [] : ["tick"]).Where(n => !node.Contains(n)).Distinct().Select(Own).ToArray();
        // A constant is worked out by calling what it names.
        var constants = m.Syntax.All(SyntaxKind.Constant).SelectMany(Names).Select(Own);
        (string, string[])[] Each(Func<FunctionSymbol, IEnumerable<string>> to) => [.. functions.GroupBy(f => f.Test is null ? Own(f.Name) : "")
            .Select(g => (g.Key, To: g.SelectMany(to).Distinct().ToArray())).Where(g => g.To.Length > 0)];
        return new(m.Name, asked, [.. scripts.Select(Own)], m.Functions.Any(f => f.Test is not null),
            [.. Each(f => f.Calls.Select(c => Own(c.Callee.Name)).Concat(f.OutsideCalls.Select(c => $"{c.Callee.Library}.{Written(c.Callee.Symbol)}"))), ("", [.. constants.Distinct()])],
            starts);
    }

    /// <summary>The same of what the checker in Puck handed over. A call that the source names may be worked out and gone from the code, and one that only the code has stands for an operator.</summary>
    /// <param name="pir">The module with its blocks.</param>
    public static Reach Of(string module, Syntax syntax, Pir.Module pir, IEnumerable<Reference> names, Inside inside, (string From, string[] To)[] starts) {
        string Own(string name) => $"{module}.{Written(name)}";
        string From(string function) => Trials.IsTestBlock(function) || Usuals.IsBlock(function) ? "" : Own(function);
        var node = inside.Functions.Where(f => f.Effect.HasFlag(Pir.Effect.Node)).Select(f => Written(f.Name)).ToHashSet(StringComparer.Ordinal);
        var scripts = syntax.All(SyntaxKind.Script).Where(s => s.Declared is not null).Select(s => s.TextOf(s.Declared!.Value)).ToHashSet(StringComparer.Ordinal);
        var exports = syntax.All(SyntaxKind.Function).Where(f => f.Exported && f.Declared is not null && !Shades(f)).Select(f => f.TextOf(f.Declared!.Value));
        var asked = exports.Concat(scripts).Concat(syntax.Child(SyntaxKind.Tick) is null ? [] : ["tick"]).Where(n => !node.Contains(n)).Distinct().Select(Own).ToArray();
        var items = syntax.Nodes.Where(n => n.Kind is not SyntaxKind.Foreign).Select(n => (n.Span, From: n.Kind switch {
            SyntaxKind.Function or SyntaxKind.Script when n.Declared is { } d => Own(n.TextOf(d)), SyntaxKind.Tick => Own("tick"), SyntaxKind.Begin => Own("begin"), SyntaxKind.Migrate => Own("migrate"), _ => "",
        })).ToArray();
        var others = pir.Externals.Where(e => e.Convention == Convention.Puck).ToDictionary(e => e.Name, e => $"{e.Library}.{Written(e.Symbol)}", StringComparer.Ordinal);
        var written = names.Where(r => r.Use == Uses.Calls && r.Module is not ("local" or "host")).Select(r => (From: items.LastOrDefault(i => i.Span.Start <= r.At.Start).From ?? "", To: r.Module.Length == 0 ? Own(r.Name) : $"{r.Module}.{r.Name}"));
        var made = pir.Functions.SelectMany(f => Pir.Rewrite.All(f.Body).OfType<Pir.Call>().Select(c => (From: From(f.Name), To: others.GetValueOrDefault(c.Callee) ?? Own(c.Callee))));
        return new(module, asked, [.. scripts.Select(Own)], pir.Functions.Any(f => From(f.Name).Length == 0), [.. written.Concat(made).Distinct().GroupBy(c => c.From, c => c.To).Select(g => (g.Key, g.ToArray()))], starts);
    }

    /// <summary>Returns the functions of <paramref name="of"/> that no block of <paramref name="all"/> reaches. A script also has to be started.</summary>
    static List<string> Missed(IReadOnlyList<Reach> all, IReadOnlyList<Reach> of) {
        ILookup<string, string> By(Func<Reach, (string From, string[] To)[]> edges) => all.SelectMany(r => edges(r)).SelectMany(e => e.To.Select(to => (e.From, To: to))).ToLookup(e => e.From, e => e.To);
        var (calls, starts) = (By(r => r.Calls), By(r => r.Starts));
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var waiting = new Stack<string>([""]);
        while (waiting.TryPop(out var from)) {
            foreach (var to in calls[from].Where(reached.Add)) waiting.Push(to);
        }
        var started = reached.Append("").SelectMany(f => starts[f]).ToHashSet(StringComparer.Ordinal);
        var scripts = all.SelectMany(r => r.Scripts).ToHashSet(StringComparer.Ordinal);
        return [.. of.SelectMany(r => r.Asked).Where(n => !reached.Contains(n) || scripts.Contains(n) && !started.Contains(n))];
    }

    /// <summary>Names what no block reaches in the modules that <paramref name="ours"/> picks, or gives an empty text. A module without a block is not among them.</summary>
    public static string Told(Compiled result, Func<Source, bool> ours) {
        var all = result.Modules.Values.Where(m => m.Reached is not null).Select(m => m.Reached!).ToList();
        var of = result.Modules.Values.Where(m => m.Reached is { Tested: true } && m.Source is { } s && ours(s)).Select(m => m.Reached!).ToList();
        var missed = Missed(all, of);
        if (missed.Count == 0) return "";
        // The way to a function can lead through a module that has no block of its own.
        var between = result.Modules.Values.Where(m => m.Reached is null && m.Source is { } s && ours(s) && m.Symbol is not null).Select(m => Of(m.Symbol!, StartsOf(m.Symbol!))).ToList();
        if (between.Count > 0) missed = Missed([.. all, .. between], of);
        if (missed.Count == 0) return "";
        var names = string.Join(", ", missed.Take(Named).Select(n => $"`{n}`")) + (missed.Count > Named ? $" and {missed.Count - Named} more" : "");
        return $" No `property` and no `example` reaches {names}.";
    }

    static ByteWriter Write(ByteWriter w, (string From, string[] To)[] edges) => w.Each(edges, static (w, e) => w.Text(e.From).Each(e.To, static (w, t) => w.Text(t)));
    static string[] Texts(ref ByteReader r) => r.Each(static (ref ByteReader r) => r.Text());
    static (string, string[])[] Edges(ref ByteReader r) => r.Each(static (ref ByteReader r) => (r.Text(), Texts(ref r)));
    public ByteWriter To(ByteWriter w) => Write(Write(w.Text(Module).Each(Asked, static (w, t) => w.Text(t)).Each(Scripts, static (w, t) => w.Text(t)).U8(Tested ? 1 : 0), Calls), Starts);
    public static Reach From(ref ByteReader r) => new(r.Text(), Texts(ref r), Texts(ref r), r.U8("whether it has tests") != 0, Edges(ref r), Edges(ref r));
}
