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
        public string PathName => Path.Combine(Folder, $"{Name}.md");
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
    readonly bool places;
    /// <summary>Loaded program source lists and all top-level syntax nodes.</summary>
    List<List<Source>> loaded = [];
    readonly List<Syntax> tops = [];

    /// <summary>Writes module and interface pages after checking all programs. Returns the first failing program’s errors. Write failures can leave partial output.</summary>
    public static IReadOnlyList<Diagnostic> Write(IReadOnlyList<IReadOnlyList<string>> programs, string directory, bool places, Action<string> wrote) {
        var made = new ReferencePages(places);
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
        var entries = made.pages.Values.SelectMany(Entries).ToList();
        Save("index.md", made.Index(entries));
        Save("types.md", Types(entries));
        var byPage = entries.ToLookup(e => e.Page);
        foreach (var p in made.pages.Values) {
            Save(p.PathName, made.Text(p, byPage[p].ToList(), directory, root));
        }
        return [];
    }

    ReferencePages(bool places) => this.places = places;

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

    sealed record Entry(Page Page, Syntax Item, string Name, bool Shader) {
        public Marks Evidence { get; init; }
        public string Form => Shader ? Name + FunctionSymbol.Float : Name;
        public string Heading => Shader ? $"{Name} (shader)" : Name;
        public string Anchor => "#" + Name.ToLowerInvariant() + (Shader ? "-shader" : "");
        public string Link => $"{Url(Page.PathName)}{Anchor}";
    }

    static IEnumerable<Entry> Entries(Page page) {
        var seen = new HashSet<string>();
        foreach (var item in Words.Seen(page.Syntax)) {
            var name = NameOf(item);
            yield return new(page, item, name, !seen.Add(name));
        }
    }

    string Index(List<Entry> entries) {
        var text = new StringBuilder("# Puck reference\n\n[Modules](#modules) · [Names](#names) · [Inputs and results](types.md)\n\n## Modules\n");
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

    static string Signature(Entry e) {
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
            if (Declaring(e.Page, path) is not { } to || !Words.Seen(to.Syntax).Any(t => NameOf(t) == path[^1])) continue;
            var file = to == e.Page ? "" : Url(Relative(e.Page.Folder, to.PathName));
            text.Append($"`{source.Slice(new Span(start, type.Span.Start))}`[`{type.Text}`]({file}#{path[^1].ToLowerInvariant()})");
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
        const string label = "Estimated Steam Deck time (usual first)";
        if (e.Item.Child(SyntaxKind.Where) is not null) {
            var versions = Versions(e.Name, symbol).Select(v => v.Function).Where(f => !f.Effect.HasFlag(Effect.Gpu));
            var times = string.Join("; ", versions.Select(f => Version(e.Page, f)));
            return times.Length == 0 ? "" : $"{label}: {times}.";
        }
        return symbol.Functions.FirstOrDefault(f => f.Name == e.Form) is { } function && !function.Effect.HasFlag(Effect.Gpu)
            ? $"{label}: {Estimate(e.Page, e.Form).Time}." : "";
    }

    [Flags]
    enum Marks { None = 0, Proved = 1, Checked = 2, Timed = 4 }

    string Text(Page p, List<Entry> items, string directory, string root) {
        var text = new StringBuilder($"# Module {p.Name}\n");
        var back = Url(Relative(p.Folder, "."));
        var source = Url(Relative(Path.Combine(directory, p.Folder), Path.Combine(root, p.File)));
        text.Append($"\n[Reference]({back}/index.md) · [Inputs and results]({back}/types.md)\n");
        void Say(string words) => text.Append(words.Length == 0 ? "" : $"\n{words}\n");
        Say(Words.Said(p.Syntax));
        var effects = p.Face?.Exports.ToDictionary(e => e.Name, e => Does(e.Effect), StringComparer.Ordinal) ?? [];
        foreach (var g in p.Face?.Generics ?? Seq<InterfaceGeneric>.Empty) {
            var does = g.Versions.GroupBy(v => Does(v.As.Effect), v => v.Kind.Name).ToList();
            effects[g.Name] = does is [var one] ? one.Key : string.Join("; ", does.Select(d => $"for {string.Join(" and ", d)} {d.Key}"));
        }
        var alike = effects.Values.Distinct().Count() == 1 && effects.Count > 1;
        if (p.Syntax.Child(SyntaxKind.Entry) is not null) {
            Say($"A program. Its entry calls {Counted(p.Out.Where(o => o.Name.Owner == "entry" && o.Name.Use == Uses.Calls).Select(o => (o.To, o.Name.Name)))}.");
        }
        if (items.Count > 0) {
            text.Append("\n| Name | Description |\n|---|---|\n");
            foreach (var e in items) text.Append($"| [`{e.Heading}`]({e.Anchor}) | {Summary(e.Item)} |\n");
        }
        foreach (var e in items) {
            var (item, name) = (e.Item, e.Name);
            var line = p.Line(item.Span.Start);
            text.Append($"\n## {e.Heading}\n\n[{p.File}:{line}]({source}#L{line})\n");
            Say(Signature(e));
            Say(Value(e));
            Say(Words.Said(item));
            Say(Given(p, item));
            foreach (var example in p.Syntax.Nodes.SkipWhile(n => n.First < item.End).TakeWhile(n => n.Kind == SyntaxKind.Example)) {
                Say($"```puck\n{example.Text}\n```");
            }
            Say(Price(e));
            if (e.Evidence != Marks.None) Say(e.Evidence.ToString().ToLowerInvariant());
            Say(alike || !effects.TryGetValue(e.Form, out var does) ? "" : $"It {does}.");
            Say(string.Join("\n\n", Links(p, item, name).Where(l => l.Length > 0)));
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

    /// <summary>Yields outgoing calls, incoming references, address-taken sites, and doc mentions for <paramref name="item"/>.</summary>
    IEnumerable<string> Links(Page p, Syntax item, string name) {
        var function = item.Kind is SyntaxKind.Function or SyntaxKind.InterfaceFunction;
        string[] takes = [.. item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Select(x => x.Nodes[^1].Text) ?? []];
        // Exclude ownerless references such as examples, and references from the item itself.
        var mine = p.In.Where(u => u.Name.Name == name && (u.From != p || u.Name.Owner != name) && u.Name.Owner != "").ToList();
        var entered = p.Entered.Contains(name) ? "Node entry point invoked by the launcher." : mine.Count == 0 && takes is ["Host", "ptr" or "&State", "u64"] ? "Possible thread entry point based on parameters (`host.thread`)." : "";
        yield return entered;
        yield return Line("Calls", p.Out.Where(o => o.Name.Owner == name && o.Name.Use == Uses.Calls).Select(o => (o.To, o.Name.Name, o.Name, p)), function);
        yield return Line(function ? "Called by" : "Used by", mine.Where(u => function ? u.Name.Use == Uses.Calls : u.Name.Use != Uses.Mentions).Select(u => (u.From, u.Name.Owner, u.Name, u.From)), true);
        yield return Line("Address taken by", mine.Where(u => function && u.Name.Use == Uses.Addresses).Select(u => (u.From, u.Name.Owner, u.Name, u.From)), function);
        yield return Line("Mentioned by", mine.Where(u => u.Name.Use == Uses.Mentions).Select(u => (u.From, u.Name.Owner, u.Name, u.From)), true);
    }

    string Line(string what, IEnumerable<(Page Module, string Item, Reference Name, Page In)> links, bool wanted) {
        var all = links.ToList();
        if (!wanted || all.Count == 0) {
            return "";
        }
        var line = $"{what} {Counted(all.Select(l => (l.Module, l.Item)))}.";
        return !places ? line : line + "\n" + string.Concat(all.Select(l => (l.In.File, l.In.Syntax.Tree.Source.Position(l.Name.At.Start).Line, l.Name)).OrderBy(x => x.File, StringComparer.Ordinal).ThenBy(x => x.Line)
            .Select(x => $"\n- {x.File}:{x.Line}, `{x.Name.Owner}` {x.Name.Use.ToString().ToLowerInvariant()} {(x.Name.Member is { } m ? $"`{x.Name.Name}.{m}`" : $"`{x.Name.Name}`")}"));
    }

    /// <summary>Formats reference counts grouped by module with up to 8 referencing item names each.</summary>
    static string Counted(IEnumerable<(Page Module, string Item)> links) => string.Join("; ", links.GroupBy(l => l.Module).OrderByDescending(g => g.Count()).ThenBy(g => g.Key.File, StringComparer.Ordinal).Select(g => {
        var items = g.Select(l => l.Item).Distinct().ToList();
        return $"{g.Key.Name} {g.Count()} ({string.Join(", ", items.Take(8).Select(i => $"`{i}`"))}{(items.Count > 8 ? $" and {items.Count - 8} more" : "")})";
    }));
}
