
namespace Puck.Compiler;

/// <summary>Which sources make a program here, so that nobody types them: the node, the launcher on each system, the selector, and each world.</summary>
public static class Programs {
    static readonly string[] Lists = [
        "src/node src/std src/os src/gpu", "src/stub/*.puck src/stub/win src/stub/test-root src/std", "src/stub/*.puck src/stub/linux src/stub/test-root src/std",
        "src/selector src/std src/stub/gates.puck src/stub/cas.puck src/stub/http.puck src/stub/records.puck src/stub/terminal.puck src/stub/win",
    ];

    /// <summary>The directory that holds <c>src</c> and <c>bootstrap</c>, from here upwards; null outside of it.</summary>
    public static string? Home() {
        for (var at = new DirectoryInfo(Environment.CurrentDirectory); at is not null; at = at.Parent) {
            foreach (var d in new[] { at.FullName, Path.Combine(at.FullName, "experimental", "vNext") }) {
                if (File.Exists(Path.Combine(d, "bootstrap", "Compiler", "README.md"))) return d;
            }
        }
        return null;
    }

    public static List<IReadOnlyList<string>> All(string home) {
        IEnumerable<string> Found(string path) => !path.Contains('*') ? [Path.Combine(home, path)] : Directory.GetFiles(Path.Combine(home, Path.GetDirectoryName(path)!), Path.GetFileName(path));
        return [.. Lists.Select(l => (IReadOnlyList<string>)[.. l.Split(' ').SelectMany(Found)]),
            .. Directory.GetDirectories(Path.Combine(home, "worlds")).Select(w => (IReadOnlyList<string>)[w, Path.Combine(home, "src", "std")])];
    }
}

public sealed partial class ReferencePages {
    /// <summary>A name that some module declares: its path from the module on, and where.</summary>
    readonly record struct Named(Page Page, string[] Path, Syntax Item) {
        public string Text => string.Join('.', Path.Where(p => p.Length > 0));
        /// <summary>Whether a path ends as this one does. A field of the state may go without that word.</summary>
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

    /// <summary>Says what is known of a name: where it stands and its line, its words, what it does and calls, and what uses it. Any end of its path will do.</summary>
    public static IReadOnlyList<Diagnostic> Ask(IReadOnlyList<IReadOnlyList<string>> programs, string asked, Action<string> say) {
        var made = new ReferencePages(true);
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) return wrong;
        var (all, path) = (made.Names().ToList(), asked.Split('.'));
        var found = all.Where(n => n.Ends(path)).ToList();
        if (found.Count == 0) {
            say($"nothing is named '{asked}'" + (Nearest.To(asked, all.Select(n => string.Join('.', n.Path[^Math.Min(path.Length, n.Path.Length)..])).Distinct()) is { } near ? $"; did you mean '{near}'?" : ""));
        }
        string Where(Page p, int at) => $"{Path.GetRelativePath(Environment.CurrentDirectory, Path.Combine(root, p.File)).Replace('\\', '/')}:{p.Syntax.Tree.Source.Position(at).Line}";
        foreach (var forms in found.GroupBy(n => (n.Page, n.Text))) {
            var n = forms.First();
            var head = n.Item.Child(SyntaxKind.Block) is { } body ? n.Item.Tree.Source.Slice(new Span(n.Item.Span.Start, body.Span.Start)) : n.Path.Length == 1 ? $"module {n.Text}" : n.Item.Text;
            say($"{Where(n.Page, n.Item.Span.Start)}  {n.Text}");
            if (found.Count > 12) continue;
            // A float form has the same name, so its uses are the same too.
            foreach (var form in forms.Skip(1)) say($"  {Where(form.Page, form.Item.Span.Start)}  in a shader: {Words.Said(form.Item)}");
            say($"  {head.TrimEnd().ReplaceLineEndings("\n  ")}");
            if (Words.Said(n.Item) is { Length: > 0 } words) say($"  {words.ReplaceLineEndings("\n  ")}");
            var name = n.Path.Length > 1 ? n.Path[1] : null;
            if (n.Path.Length == 2 && n.Page.Symbol?.Functions.FirstOrDefault(f => f.Name == name) is { } function) {
                say($"  It {Does(function.Effect)}.");
                var calls = n.Page.Out.Where(o => o.Name.Owner == name && o.Name.Use == Uses.Calls).Select(o => o.To == n.Page ? o.Name.Name : $"{o.To.Name}.{o.Name.Name}").Distinct().ToList();
                if (calls.Count > 0) say($"  It calls {string.Join(", ", calls)}.");
            }
            var uses = n.Page.In.Where(u => (name is not null || u.From != n.Page) && Is(n, u.Name)).ToList();
            say(uses.Count == 0 ? "  Nothing in these programs uses it." : $"  {uses.Count} uses, by line:");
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
