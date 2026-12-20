using Puck.Formats;

namespace Puck.Compiler;

/// <summary>Lists built-in programs and world directories in a checkout so CLI commands need no explicit paths. A <c>*</c> matches files in one directory.</summary>
public static class Programs {
    static readonly string[] Ours = [
        "src/node src/std src/os src/gpu",
        "src/stub/*.puck src/stub/win src/stub/test-root src/std",
        "src/stub/*.puck src/stub/linux src/stub/test-root src/std",
        "src/selector src/std src/stub/gates.puck src/stub/cas.puck src/stub/http.puck src/stub/records.puck src/stub/terminal.puck src/stub/win",
    ];

    /// <summary>Returns the vNext root containing <c>bootstrap/Compiler/Compiler.csproj</c> at or above <paramref name="start"/> (or the current directory), or <see langword="null"/> outside a checkout.</summary>
    public static string? Home(string? start = null) {
        for (var at = new DirectoryInfo(start ?? Environment.CurrentDirectory); at is not null; at = at.Parent) {
            foreach (var d in new[] { at.FullName, Path.Combine(at.FullName, "experimental", "vNext") }) {
                if (File.Exists(Path.Combine(d, "bootstrap", "Compiler", "Compiler.csproj"))) return d;
            }
        }
        return null;
    }

    /// <summary>Path to the standard-library directory (<c>src/std</c>), or <see langword="null"/> outside a checkout.</summary>
    public static string? Standard { get; } = (Home() ?? Home(AppContext.BaseDirectory)) is { } home ? Path.Combine(home, "src", "std") : null;

    /// <summary>Capitalized names of standard-library modules, used for spelling and import suggestions.</summary>
    public static IEnumerable<string> StandardNames => Standard is null ? [] : Directory.EnumerateFiles(Standard, "*.puck").Select(f => Path.GetFileNameWithoutExtension(f)).Select(n => char.ToUpperInvariant(n[0]) + n[1..]);

    public static List<IReadOnlyList<string>> All(string home) {
        IEnumerable<string> Found(string path) => !path.Contains('*') ? [Path.Combine(home, path)] : Directory.GetFiles(Path.Combine(home, Path.GetDirectoryName(path)!), Path.GetFileName(path));
        return [.. Ours.Select(l => (IReadOnlyList<string>)[.. l.Split(' ').SelectMany(Found)]),
            .. Directory.GetDirectories(Path.Combine(home, "worlds")).Select(w => (IReadOnlyList<string>)[w, Path.Combine(home, "src", "std")])];
    }
}

public sealed partial class ReferencePages {
    /// <summary>Declared symbol with its defining <paramref name="Page"/>, module-qualified <paramref name="Path"/>, and syntax node.</summary>
    readonly record struct Named(Page Page, string[] Path, Syntax Item) {
        public string Text => string.Join('.', Path.Where(p => p.Length > 0));
        /// <summary>Returns whether this qualified path ends with <paramref name="path"/>, allowing <c>state</c> to be omitted for state fields.</summary>
        public bool Ends(string[] path) => new[] { Path.Where(p => p.Length > 0), Path.Where(p => p is not ("" or "state")) }.Any(all => all.TakeLast(path.Length).SequenceEqual(path));
    }

    IEnumerable<Named> Names(bool parameters = false) {
        foreach (var p in pages.Values) {
            yield return new(p, [p.Name], p.Syntax);
            foreach (var item in p.Syntax.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n])) {
                if (item.Kind != SyntaxKind.Import && item.Declared is { } d) yield return new(p, [p.Name, item.TextOf(d)], item);
                if (parameters && item.Declared is { } g) {
                    foreach (var x in item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []) yield return new(p, [p.Name, item.TextOf(g), "", Checker.NameOf(x, 0)!], x);
                }
                var of = item.Kind == SyntaxKind.State ? "state" : item.Declared is { } t ? item.TextOf(t) : "";
                foreach (var m in item.Kind is SyntaxKind.State or SyntaxKind.Struct or SyntaxKind.Enum ? item.Nodes : []) {
                    if (m.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue && Checker.NameOf(m, 0) is { } name) yield return new(p, [p.Name, of, name], m);
                }
            }
        }
    }

    readonly Dictionary<(Page, string, ulong?), Cost> priced = [];

    /// <summary>Returns the <see cref="Cost"/> model for <paramref name="function"/> including imported callees, picking the slowest implementation for interface calls. Unknown-bound loops use <paramref name="elements"/> iterations when set.</summary>
    Cost Priced(Page page, string function, ulong? elements = null) {
        if (!priced.TryGetValue((page, function, elements), out var cost)) {
            // Price functions present in the module image directly; compile inlined-only functions standalone.
            priced.Add((page, function, elements), cost = new(page.Machine is { } image && image.Functions.Any(f => f.Name == function) ? image : X64.Linker.Compile(Inliner.Run(Lowering.Lower(page.Symbol!), [function]), [function], false)) {
                Elements = elements, Others = e => pages.Values.Where(p => p.Symbol is { } s && (s.Name == e.Library || s.Implements == e.Library)).Select(p => Priced(p, e.Symbol, elements)).MaxBy(c => c.Time(e.Symbol, false)),
            });
        }
        return cost;
    }

    static string Told(ulong usual, ulong longest) => $"{Told(usual)}, longest {Told(Math.Max(usual, longest))}";
    static string Told(ulong picoseconds) => picoseconds switch { ulong.MaxValue => "unbounded time", < 1_000_000 => $"{picoseconds / 1e3:0.#} ns", < 1_000_000_000 => $"{picoseconds / 1e6:0.#} us", < 1_000_000_000_000 => $"{picoseconds / 1e9:0.#} ms", _ => $"{picoseconds / 1e12:0.#} s" };

    /// <summary>Prints declaration location, doc comment, effect, callees, estimated Steam Deck time, and references for every symbol whose path ends with <paramref name="asked"/>.</summary>
    public static IReadOnlyList<Diagnostic> Ask(IReadOnlyList<IReadOnlyList<string>> programs, string asked, Action<string> say) {
        var made = new ReferencePages(true);
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) return wrong;
        var (all, path) = (made.Names().Concat(made.pages.Values.SelectMany(p => p.Syntax.Nodes.Where(n => n.Kind is SyntaxKind.Begin or SyntaxKind.Tick).Select(t => new Named(p, [p.Name, t.Kind == SyntaxKind.Tick ? "tick" : "begin"], t)))).ToList(), asked.Split('.'));
        var found = all.Where(n => n.Ends(path)).ToList();
        if (found.Count == 0) {
            say($"No symbol named `{asked}`" + (Nearest.To(asked, all.Select(n => string.Join('.', n.Path[^Math.Min(path.Length, n.Path.Length)..])).Distinct()) is { } near ? $"; did you mean `{near}`?" : ""));
        }
        string Where(Page p, int at) => $"{Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, p.File)).Replace('\\', '/')}:{p.Syntax.Tree.Source.Position(at).Line}";
        foreach (var forms in found.GroupBy(n => (n.Page, n.Text))) {
            var n = forms.First();
            var head = n.Item.Child(SyntaxKind.Block) is { } body ? n.Item.Tree.Source.Slice(new Span(n.Item.Span.Start, body.Span.Start)) : n.Path.Length == 1 ? $"module {n.Text}" : n.Item.Text;
            say($"{Where(n.Page, n.Item.Span.Start)}  {n.Text}");
            if (found.Count > 12) continue;
            // Shader (float) overloads share the same name and incoming references.
            foreach (var form in forms.Skip(1)) say($"  {Where(form.Page, form.Item.Span.Start)}  shader overload: {Words.Said(form.Item)}");
            say($"  {head.TrimEnd().ReplaceLineEndings("\n  ")}");
            if (Words.Said(n.Item) is { Length: > 0 } words) say($"  {words.ReplaceLineEndings("\n  ")}");
            var name = n.Path.Length > 1 ? n.Path[1] : null;
            if (n.Path.Length == 2 && n.Item.Child(SyntaxKind.Where) is not null && n.Page.Symbol is { } several) {
                // Exported generics compile a specialization for every allowed type; filter to those called.
                var called = several.Functions.Append(several.Tick).Append(several.Begin).OfType<FunctionSymbol>().SelectMany(f => f.Calls).Select(c => c.Callee.Name)
                    .Concat(made.pages.Values.SelectMany(p => p.Symbol?.Externals ?? []).Where(e => e.Library == several.Name).Select(e => e.Symbol)).ToHashSet();
                var versions = several.Functions.Where(f => f.Of?.Name == name && called.Contains(f.Name)).ToList();
                say(versions.Count == 0 ? "  No callers instantiate this generic function." : $"  Instantiated for {string.Join(", ", versions.Select(f => f.Effect.HasFlag(Pir.Effect.Gpu) || made.Priced(n.Page, f.Name) is not { IsUnknown: false } cost ? f.Chosen!.Value.Kind.Name
                    : $"{f.Chosen!.Value.Kind.Name} ({Told(cost.Time(f.Name, false), cost.Time(f.Name, true))})"))}.");
            }
            if (n.Path.Length == 2 && n.Page.Symbol?.Functions.Append(n.Page.Symbol.Tick).Append(n.Page.Symbol.Begin).FirstOrDefault(f => f?.Name == name) is { } function) {
                say($"  This function {Does(function.Effect)}.");
                var calls = n.Page.Out.Where(o => o.Name.Owner == name && o.Name.Use == Uses.Calls).Select(o => o.To == n.Page ? o.Name.Name : $"{o.To.Name}.{o.Name.Name}").Distinct().ToList();
                if (calls.Count > 0) say($"  Calls: {string.Join(", ", calls)}.");
                if (!function.Effect.HasFlag(Pir.Effect.Gpu)) {
                    var cost = made.Priced(n.Page, name!);
                    var of = n.Page.Syntax.Tree.Source;
                    ulong Time(bool longest) => cost.Time(name!, longest);
                    var time = Told(Time(false), Time(true));
                    if (cost.IsUnknown) {
                        (cost, var more) = (made.Priced(n.Page, name!, 100), made.Priced(n.Page, name!, 200));
                        ulong Each(bool longest) => (more.Time(name!, longest) - Time(longest)) / 100;
                        ulong Call(bool longest) => Time(longest) - Math.Min(100 * Each(longest), Time(longest));
                        time = Each(true) > 0 ? $"{Told(Call(false), Call(true))}, plus {Told(Each(false), Each(true))} per element" : Told(Time(false), Time(true));
                    }
                    if (n.Page.Symbol.Numbers.Count > 0 && name is "tick" or "begin") time += " (using default module numbers; run `puckc compose` for per-instance estimates)";
                    say($"  Estimated Steam Deck time (spec/budget.md §2): {time}. Top lines by estimated time:");
                    var lines = cost.Lines(name!);
                    foreach (var line in lines.Select(l => l.Key == 0 ? new(n.Item.Span.Start, l.Value) : l)  // Instructions before the first statement map to offset 0; attribute them to the declaration line.
                        .GroupBy(l => of.Position(l.Key).Line, (line, all) => (Line: line, Time: all.Sum(a => a.Value), At: all.Min(a => a.Key))).OrderByDescending(l => l.Time).Take(5)) {
                        say($"    {line.Time / lines.Values.Sum(),4:P0}  {Where(n.Page, line.At)}  {of.Text[line.At..].Split('\n')[0].TrimEnd()}");
                    }
                }
            }
            var uses = n.Page.In.Where(u => (name is not null || u.From != n.Page) && Is(n, u.Name)).ToList();
            say(uses.Count == 0 ? "  No references in the loaded programs." : $"  {uses.Count} {(uses.Count == 1 ? "reference" : "references")}, by line:");
            foreach (var by in uses.GroupBy(u => u.Name.Use).OrderBy(g => g.Key)) {
                say($"  {by.Key.ToString().ToLowerInvariant()}");
                foreach (var m in by.GroupBy(u => u.From).OrderBy(g => g.Key.File, StringComparer.Ordinal)) {
                    say($"    {Where(m.Key, m.Min(u => u.Name.At.Start))}  " + string.Join("; ", m.OrderBy(u => u.Name.At.Start).GroupBy(u => u.Name.Owner).Select(o => $"{(o.Key.Length == 0 ? m.Key.Name : o.Key)} {string.Join(' ', o.Select(u => m.Key.Syntax.Tree.Source.Position(u.Name.At.Start).Line).Distinct())}")));
                }
            }
        }
        return [];
    }
}
