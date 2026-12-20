using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Generates per-module Markdown reference pages by merging checker references (<see cref="ModuleSymbol.References"/>) across programs.</summary>
public sealed partial class ReferencePages {
    /// <summary>A module or interface collected from one or more programs.</summary>
    sealed class Page(string file, Syntax syntax) {
        public string File { get; } = file;
        public Syntax Syntax { get; } = syntax;
        public string Name { get; } = Checker.NameOf(syntax, 1) ?? "";
        public string Folder => Path.GetDirectoryName(File)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : ".";
        public string PathName => Folder == "." ? FileName : Path.Combine(Folder, FileName);
        public string FileName { get; set; } = $"{Checker.NameOf(syntax, 1)}.md";
        public string Label { get; set; } = Checker.NameOf(syntax, 1) ?? "";
        public int Line(int at) => Syntax.Tree.Source.Position(at).Line;
        public ModuleInterface? Face { get; set; }
        public ModuleSymbol? Symbol { get; set; }
        public X64.MachineCode? Machine { get; set; }
        /// <summary>All resolved references in this module, including locals.</summary>
        public HashSet<Reference> Notes { get; } = [];
        /// <summary>Outgoing and incoming cross-item references across loaded programs.</summary>
        public HashSet<(Page To, Reference Name)> Out { get; } = [];
        public HashSet<(Page From, Reference Name)> In { get; } = [];
        public HashSet<Page> Imports { get; } = [];
        /// <summary>Entry functions invoked by a node.</summary>
        public HashSet<string> Entered { get; } = [];
    }

    readonly Dictionary<(string File, string Name), Page> pages = [];
    /// <summary>Loaded program source lists and all top-level syntax nodes.</summary>
    List<List<Source>> loaded = [];
    readonly List<Syntax> tops = [];

    /// <summary>Writes module and interface pages after checking all programs. Returns the first failing program’s errors. Write failures can leave partial output.</summary>
    public static IReadOnlyList<Diagnostic> Write(IReadOnlyList<IReadOnlyList<string>> programs, string directory, Action<string> wrote) {
        var made = new ReferencePages();
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            return wrong;
        }
        void Save(string file, string content) {
            var path = Path.Combine(directory, file);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            wrote(path);
        }
        foreach (var group in made.pages.Values.GroupBy(p => p.Name).Where(g => g.Count() > 1)) {
            foreach (var p in group) p.Label = $"{p.Folder}/{p.Name}";
        }
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "index.md", "types.md" };
        foreach (var page in made.pages.Values) {
            for (var suffix = 2; !files.Add(page.PathName); suffix++) page.FileName = $"{page.Name}-{suffix}.md";
        }
        var entries = made.pages.Values.SelectMany(Entries).ToList();
        made.Locate(entries);
        Save("index.md", made.Index(entries));
        Save("types.md", Types(entries));
        var byPage = entries.ToLookup(e => e.Page);
        foreach (var p in made.pages.Values) {
            Save(p.PathName, made.Text(p, byPage[p].ToList(), directory, root));
        }
        return [];
    }

    ReferencePages() { }

    /// <summary>Checks all programs and merges their symbol references, returning the common root in <paramref name="root"/>.</summary>
    IReadOnlyList<Diagnostic> Load(IReadOnlyList<IReadOnlyList<string>> programs, out string root) {
        var all = programs.Select(Files.Find).ToList();
        var from = root = Files.Root([.. all.SelectMany(f => f)]);
        var read = new (List<Source> Sources, Compiled Made)[all.Count];
        Parallel.For(0, all.Count, i => {
            var sources = all[i].Select(f => Files.Read(from, f)).ToList();
            read[i] = (sources, new Session().Check(sources));
        });
        if (read.FirstOrDefault(r => r.Made.All.Count > 0) is { Made: { } wrong }) {
            return wrong.All;
        }
        loaded = [.. read.Select(r => r.Sources)];
        foreach (var (page, name, names) in read.SelectMany(r => Read(r.Sources, r.Made)).ToList()) {
            Join(page, name, names);
        }
        return [];
    }

    /// <summary>Collects one program's modules and resolved references; interfaces map to all implementing modules.</summary>
    List<(Page, Reference, Dictionary<string, List<Page>>)> Read(List<Source> sources, Compiled c) {
        var (names, told) = (new Dictionary<string, List<Page>>(StringComparer.Ordinal), new List<(Page, Reference, Dictionary<string, List<Page>>)>());
        var faces = c.Modules.ToDictionary(m => m.Key, m => (ModuleInterface?)m.Value.Interface, StringComparer.Ordinal);
        var trees = sources.Select(s => Parser.Parse(s, new Diagnostics())).ToList();
        foreach (var top in trees.SelectMany(t => t.Root.Nodes)) {
            tops.Add(top);
            if (top.Kind is SyntaxKind.Module or SyntaxKind.Interface) {
                var key = (top.Tree.Source.Path, Checker.NameOf(top, 1)!);
                if (!pages.TryGetValue(key, out var page)) {
                    pages.Add(key, page = new Page(key.Path, top));
                }
                page.Face ??= top.Kind == SyntaxKind.Interface ? InterfaceChecker.Check(top, new Diagnostics())?.Face : faces.GetValueOrDefault(page.Name);
                names.TryAdd(page.Name, []);
                names[page.Name].Add(page);
                if (c.Modules.GetValueOrDefault(page.Name)?.Symbol is { } symbol) {
                    page.Symbol ??= symbol;
                    page.Machine ??= c.Modules[page.Name].Machine;
                    var notes = symbol.References.Concat(c.Modules[page.Name].Examples?.References ?? []).Select(r => r.Name.EndsWith(FunctionSymbol.Float, StringComparison.Ordinal) ? r with { Name = r.Name[..^FunctionSymbol.Float.Length] } : r).ToHashSet();
                    page.Notes.UnionWith(notes);
                    told.AddRange(notes.Where(r => r.Module != "local").Select(r => (page, r, names)));
                    if (symbol.Implements is { } face) {
                        names.TryAdd(face, []);
                        names[face].Add(page);
                    }
                }
            }
            foreach (var entry in top.All(SyntaxKind.NodeEntry).Select(e => e.Child(SyntaxKind.Instance)!.Value)) {
                names.GetValueOrDefault(Checker.NameOf(entry, entry.Token(TokenKind.Colon) is null ? 0 : 1)!)?.ForEach(p => p.Entered.Add("run"));
            }
        }
        foreach (var tree in trees) {
            Words.Check(tree, faces, new Diagnostics(), (module, name) => told.Add((pages[(tree.Source.Path, module)], name, names)));
        }
        return told;
    }

    void Join(Page from, Reference name, Dictionary<string, List<Page>> names) {
        // Resolve `host` references to the `Host` declaration when loaded in the same program set.
        var to = name.Module switch { "" => [from], "host" => pages.Values.Where(p => p.Name == "Host").ToList(), var m => names.GetValueOrDefault(m) ?? [] };
        foreach (var p in to) {
            from.Imports.Add(p);
            from.Out.Add((p, name));
            p.In.Add((from, name));
        }
    }

    // ---- page rendering

    static string First(string words) => words.Split('\n')[0] is var line && line.IndexOf(". ", StringComparison.Ordinal) is >= 0 and var end ? line[..(end + 1)] : line;

    static string Does(Effect effect) => effect.HasFlag(Effect.Node) ? "is node code (cannot be called from ticks or shaders)" : effect.HasFlag(Effect.Floats) ? "has a floating-point effect (cannot be called from ticks)"
        : effect.HasFlag(Effect.Sim) ? "has a simulation effect (callable from ticks)" : "is pure (callable from ticks)";

    static string Relative(string from, string to) => Path.GetRelativePath(from, to).Replace('\\', '/');
    static string Url(string path) => string.Join('/', path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));
    static string Summary(Syntax item) {
        if (First(Words.Said(item)) is { Length: > 0 } words) return words.Replace("|", "\\|", StringComparison.Ordinal);
        if (item.Kind is SyntaxKind.Function or SyntaxKind.InterfaceFunction) {
            var inputs = item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Select(p => p.Nodes[^1].Text) ?? [];
            var result = item.Nodes.FirstOrDefault(n => n.Kind is not (SyntaxKind.Parameters or SyntaxKind.Block or SyntaxKind.Where));
            return $"`({string.Join(", ", inputs)}){(result.Tree is null ? "" : $" -> {result.Text}")}`".Replace("|", "\\|", StringComparison.Ordinal);
        }
        return item.Kind == SyntaxKind.Constant ? $"Constant of type `{item.Nodes[0].Text}`." : item.Kind.ToString();
    }

    sealed record Entry(Page Page, Syntax Item, string Name, bool Shader, bool Clash) {
        public Marks Evidence { get; init; }
        public string Form => Shader ? Name + FunctionSymbol.Float : Name;
        public string Heading => Shader ? $"{Name} (shader)" : Clash ? $"{Name} ({Item.Kind.ToString().ToLowerInvariant()})" : Name;
        public string Anchor => "#" + Name.ToLowerInvariant() + (Shader ? "-shader" : Clash ? "-" + Item.Kind.ToString().ToLowerInvariant() : "");
        public string Link => $"{Url(Page.PathName)}{Anchor}";
    }

    static IEnumerable<Entry> Entries(Page page) {
        var seen = new HashSet<string>();
        var headings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Words.Seen(page.Syntax)) {
            var name = NameOf(item);
            yield return new(page, item, name, !seen.Add(name), !headings.Add(name));
        }
    }

    string Index(List<Entry> entries) {
        var text = new StringBuilder("# Puck reference\n\n[Modules](#modules) · [Names](#names) · [Inputs and results](types.md)\n\nSteam Deck estimates show the usual time and the longest time when it differs.\n\n## Modules\n");
        foreach (var folder in pages.Values.GroupBy(p => p.Folder).OrderBy(g => g.Key, StringComparer.Ordinal)) {
            text.Append($"\n### {folder.Key}\n\n");
            foreach (var p in folder.OrderBy(p => p.Name, StringComparer.Ordinal)) {
                var summary = First(Words.Said(p.Syntax));
                if (summary.Length == 0) summary = $"Defined in `{p.File}`.";
                text.Append($"- [{p.Name}]({Url(p.PathName)}) {summary}\n");
            }
        }
        text.Append("\n## Names\n\n");
        var letters = entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Page.Name, StringComparer.Ordinal)
            .GroupBy(e => char.ToUpperInvariant(e.Name[0])).ToList();
        text.AppendJoin(" · ", letters.Select(g => $"[{g.Key}](#{char.ToLowerInvariant(g.Key)})")).Append('\n');
        foreach (var letter in letters) {
            text.Append($"\n### {letter.Key}\n\n| Name | Module | Description |\n|---|---|---|\n");
            foreach (var e in letter) {
                text.Append($"| [`{e.Heading}`]({e.Link}) | {e.Page.Label} | {Summary(e.Item)} |\n");
            }
        }
        return text.ToString();
    }

    static string Types(List<Entry> entries) {
        var uses = new List<(string Type, string Direction, string Link)>();
        foreach (var e in entries.Where(e => e.Item.Kind is SyntaxKind.Function or SyntaxKind.InterfaceFunction)) {
            if (e.Page.Face is not { } face) continue;
            var forms = face.Generics.FirstOrDefault(g => g.Name == e.Name)?.Versions.Select(v => v.As)
                ?? face.Exports.Where(f => f.Name == e.Form);
            foreach (var f in forms) {
                string Type(Ty t) => t.Bare.Homed(e.Page.Name).ToString()!;
                var link = $"[`{e.Page.Label}.{e.Heading}`]({e.Link})";
                foreach (var group in f.Parameters.GroupBy(Type)) {
                    uses.Add((group.Key, "Takes", group.Count() == 1 ? link : $"{link} ×{group.Count()}"));
                }
                if (f.Result != Ty.None) uses.Add((Type(f.Result), "Gives", link));
            }
        }
        var text = new StringBuilder("# Inputs and results\n\n[Reference](index.md) · ×2 means two parameters of this type.\n");
        foreach (var type in uses.Distinct().GroupBy(u => u.Type).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)) {
            text.Append($"\n## `{type.Key}`\n");
            foreach (var group in type.GroupBy(u => u.Direction).OrderByDescending(g => g.Key, StringComparer.Ordinal)) {
                text.Append($"\n**{group.Key}** ").AppendJoin(", ", group.Select(u => u.Link).Order(StringComparer.OrdinalIgnoreCase)).Append('\n');
            }
        }
        return text.ToString();
    }

    static Page? Declaring(Page page, string[] path) => path.Length == 1 ? page : page.Out.Select(o => o.To).FirstOrDefault(o => o.Name == path[0]);

    string Signature(Entry e, string directory, string root) {
        var item = e.Item;
        var end = item.Child(SyntaxKind.Block)?.Span.Start ?? item.Span.End;
        var source = item.Tree.Source;
        var start = item.Span.Start;
        var head = source.Slice(new Span(start, end)).TrimEnd();
        if (item.Kind is not (SyntaxKind.Function or SyntaxKind.InterfaceFunction)) {
            if (item.Kind == SyntaxKind.Constant && e.Page.Face?.Constant(e.Name) is { Values.Count: > 16 }) head = head.Split('=')[0].TrimEnd();
            return $"```puck\n{head}\n```";
        }
        static IEnumerable<Syntax> NamesIn(Syntax n) => n.Kind == SyntaxKind.NamedType ? [n] : n.Nodes.SelectMany(NamesIn);
        var text = new StringBuilder();
        foreach (var type in item.Nodes.Where(n => n.Kind != SyntaxKind.Block).SelectMany(NamesIn)) {
            var path = type.Text.Split('.');
            if (Declaring(e.Page, path) is not { } to) continue;
            var key = (to, path[^1]);
            if (!declarations.ContainsKey(key) && path[^1] == "State") key = (to, "state");
            if (!declarations.TryGetValue(key, out var declared) || declared.Kind is not (SyntaxKind.State or SyntaxKind.Struct or SyntaxKind.Enum)) continue;
            var file = Destination(e.Page, key, directory, root);
            text.Append($"`{source.Slice(new Span(start, type.Span.Start))}`[`{type.Text}`]({file})");
            start = type.Span.End;
        }
        if (start < item.Span.Start + head.Length) text.Append($"`{head[(start - item.Span.Start)..]}`");
        return text.ToString();
    }

    static string Value(Entry e) {
        if (e.Item.Kind != SyntaxKind.Constant || e.Page.Face?.Constant(e.Name) is not { Values.Count: > 0 and <= 16 } c) return "";
        var element = c.Type is Ty.Table table ? table.Element : c.Type;
        if (element.Held is not { } held) return "";
        var values = string.Join(", ", c.Values.Select(v => Literals.Print(held.Element, v)));
        return values == e.Item.Text.Split('=').Last().Trim() ? "" : $"Value: `{(c.Type is Ty.Table ? $"[{values}]" : values)}`.";
    }

    string Price(Entry e) {
        if (e.Page.Symbol is not { } symbol || e.Item.Kind != SyntaxKind.Function) return "";
        const string label = "Steam Deck estimate";
        if (e.Item.Child(SyntaxKind.Where) is not null) {
            var versions = Versions(e.Name, symbol).Select(v => v.Function).Where(f => !f.Effect.HasFlag(Effect.Gpu));
            var times = string.Join(", ", versions.Select(f => Version(e.Page, f)));
            return times.Length == 0 ? "" : $"{label} {times}";
        }
        return symbol.Functions.FirstOrDefault(f => f.Name == e.Form) is { } function && !function.Effect.HasFlag(Effect.Gpu)
            ? $"{label} {Estimate(e.Page, e.Form).Time}" : "";
    }

    [Flags]
    enum Marks { None = 0, Proved = 1, Checked = 2, Timed = 4 }

    string Text(Page p, List<Entry> items, string directory, string root) {
        var text = new StringBuilder($"# Module {p.Name}\n");
        var back = Url(Relative(p.Folder, "."));
        var source = Url(Relative(Path.Combine(directory, p.Folder), Path.Combine(root, p.File)));
        text.Append($"\n[Reference]({back}/index.md) · [Inputs and results]({back}/types.md)\n");
        void Say(string words) => text.Append(words.Length == 0 ? "" : $"\n{words}\n");
        static string Runs(Effect effect) => effect.HasFlag(Effect.Node) ? "node code" : effect.HasFlag(Effect.Gpu) ? "shader code"
            : effect.HasFlag(Effect.Floats) ? "outside ticks" : "runs in ticks";
        var effects = p.Face?.Exports.ToDictionary(e => e.Name, e => Runs(e.Effect), StringComparer.Ordinal) ?? [];
        foreach (var g in p.Face?.Generics ?? Seq<InterfaceGeneric>.Empty) {
            var does = g.Versions.GroupBy(v => Runs(v.As.Effect), v => v.Kind.Name).ToList();
            effects[g.Name] = does is [var one] ? one.Key : string.Join("; ", does.Select(d => $"for {string.Join(" and ", d)} {d.Key}"));
        }
        var node = effects.Count > 0 && effects.Values.All(v => v == "node code");
        Say((node ? "Node code. " : "") + Words.Said(p.Syntax));
        if (p.Syntax.Child(SyntaxKind.Entry) is not null) Say(Relations(p, "entry", directory, root));
        if (items.Count > 0) {
            text.Append("\n| Name | Description |\n|---|---|\n");
            foreach (var e in items) text.Append($"| [`{e.Heading}`]({e.Anchor}) | {Summary(e.Item)} |\n");
        }
        foreach (var e in items) {
            var (item, name) = (e.Item, e.Name);
            var line = p.Line(item.Span.Start);
            text.Append($"\n## {e.Heading}\n");
            Say(Signature(e, directory, root));
            Say(Value(e));
            Say(Words.Said(item));
            Say(Given(p, item));
            foreach (var example in p.Syntax.Nodes.SkipWhile(n => n.First < item.End).TakeWhile(n => n.Kind == SyntaxKind.Example)) {
                Say($"```puck\n{example.Text}\n```");
            }
            var facts = new[] {
                Price(e), node ? "" : effects.GetValueOrDefault(e.Form, ""),
                p.Entered.Contains(name) ? "node entry" : "",
                e.Evidence == Marks.None ? "" : e.Evidence.ToString().ToLowerInvariant(),
                $"[{p.File}:{line}]({source}#L{line})",
            };
            Say(string.Join(" · ", facts.Where(f => f.Length > 0)));
            Say(Relations(p, name, directory, root));
        }
        return text.ToString();
    }

    /// <summary>Returns the display name of <paramref name="item"/> (<c>State</c> for exported state blocks).</summary>
    static string NameOf(Syntax item) => item.Declared is { } name ? item.TextOf(name) : "State";

    /// <summary>Formats enum variant doc comments when <paramref name="item"/> returns an enum type.</summary>
    string Given(Page p, Syntax item) {
        if (item.Kind is not (SyntaxKind.Function or SyntaxKind.InterfaceFunction) || item.Nodes.LastOrDefault(n => n.Kind == SyntaxKind.NamedType) is not { Tree: not null } result) {
            return "";
        }
        var path = result.Text.Split('.');
        var of = Declaring(p, path);
        return of?.Syntax.Nodes.FirstOrDefault(n => n.Kind == SyntaxKind.Enum && n.Declared is { } d && n.TextOf(d) == path[^1]) is { Tree: not null } given
            ? string.Join('\n', given.All(SyntaxKind.EnumValue).Select(v => $"- `{path[^1]}.{Checker.NameOf(v, 0)}`{(Words.Said(v) is { Length: > 0 } said ? $": {said}" : "")}")) : "";
    }

    readonly Dictionary<(Page, string), Syntax> declarations = [];
    readonly Dictionary<(Page, string), Entry> exported = [];

    void Locate(List<Entry> entries) {
        foreach (var e in entries) exported.TryAdd((e.Page, e.Name), e);
        foreach (var p in pages.Values) {
            foreach (var item in p.Syntax.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n])) {
                var name = item.Kind switch {
                    SyntaxKind.Example or SyntaxKind.Import => null,
                    SyntaxKind.Begin => "begin", SyntaxKind.Tick => "tick", SyntaxKind.Entry => "entry",
                    SyntaxKind.Migrate => "migrate", SyntaxKind.State => "state",
                    _ => item.Declared is { } d ? item.TextOf(d) : null,
                };
                if (name != null) declarations.TryAdd((p, name), item);
                if (item.Kind == SyntaxKind.State && item.Exported) declarations.TryAdd((p, "State"), item);
            }
        }
    }

    string Destination(Page from, (Page Page, string Name) key, string directory, string root) {
        var to = key.Page;
        if (exported.TryGetValue(key, out var entry)) {
            return (from == to ? "" : Url(Relative(from.Folder, to.PathName))) + entry.Anchor;
        }
        var file = Url(Relative(Path.Combine(directory, from.Folder), Path.Combine(root, to.File)));
        return $"{file}#L{to.Line(declarations[key].Span.Start)}";
    }

    string Relations(Page page, string name, string directory, string root) {
        var from = page.Out.Where(o => o.Name.Owner == name);
        var to = page.In.Where(i => i.Name.Name == name);
        var uses = from.Where(o => o.Name.Use != Uses.Mentions).Select(o => (o.To, o.Name.Name));
        var used = to.Where(i => i.Name.Use != Uses.Mentions).Select(i => (i.From, i.Name.Owner));
        var also = from.Where(o => o.Name.Use == Uses.Mentions).Select(o => (o.To, o.Name.Name))
            .Concat(to.Where(i => i.Name.Use == Uses.Mentions).Select(i => (i.From, i.Name.Owner)));
        return string.Join("\n\n", new[] { Show("Uses", uses), Show("Used by", used), Show("See also", also) }.Where(s => s.Length > 0));

        string Show(string title, IEnumerable<(Page Page, string Name)> names) {
            var all = names.Distinct().Where(n => n != (page, name) && declarations.ContainsKey(n))
                .OrderBy(n => declarations[n].First).ToList();
            if (all.Count == 0) return "";
            var groups = all.GroupBy(n => n.Page).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.Label, StringComparer.Ordinal).ToList();
            var fold = all.Count > 6;
            var lines = new List<string>();
            foreach (var group in groups) {
                var p = group.Key;
                var module = Url(Relative(page.Folder, p.PathName));
                var links = string.Join(", ", group.Select(n => $"[`{n.Name}`]({Destination(page, n, directory, root)})"));
                var label = $"[{p.Label}]({module})";
                lines.Add(fold ? $"- {label}: {links}" : p == page ? links : $"{links} in {label}");
            }
            if (!fold) return $"**{title}** {string.Join("; ", lines)}";
            var what = all.All(n => declarations[n].Kind is SyntaxKind.Function or SyntaxKind.InterfaceFunction) ? "functions" : "places";
            var where = groups.Count == 1 ? "1 module" : $"{groups.Count} modules";
            return $"<details>\n<summary><b>{title}</b> {all.Count} {what} in {where}</summary>\n\n{string.Join('\n', lines)}\n\n</details>";
        }
    }
}
