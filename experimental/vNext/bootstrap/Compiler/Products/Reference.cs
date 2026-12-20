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
        public ModuleInterface? Face { get; set; }
        public ModuleSymbol? Symbol { get; set; }
        public X64.MachineCode? Machine { get; set; }
        /// <summary>All resolved references in this module, including locals.</summary>
        public HashSet<Reference> Notes { get; } = [];
        /// <summary>Outgoing and incoming cross-item references across loaded programs.</summary>
        public HashSet<(Page To, Reference Name)> Out { get; } = [];
        public HashSet<(Page From, Reference Name)> In { get; } = [];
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
        if (made.Load(programs, out _) is { Count: > 0 } wrong) {
            return wrong;
        }
        foreach (var p in made.pages.Values) {
            var path = Path.Combine(directory, Path.GetDirectoryName(p.File)!, $"{p.Name}.md");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, made.Text(p), new UTF8Encoding(false));
            wrote(path);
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
                page.Face ??= faces.GetValueOrDefault(page.Name);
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
            from.Out.Add((p, name));
            p.In.Add((from, name));
        }
    }

    // ---- page rendering

    static string First(string words) => words.Split('\n')[0] is var line && line.IndexOf(". ", StringComparison.Ordinal) is >= 0 and var end ? line[..(end + 1)] : line;

    static string Does(Effect effect) => effect.HasFlag(Effect.Node) ? "is node code (cannot be called from ticks or shaders)" : effect.HasFlag(Effect.Floats) ? "has a floating-point effect (cannot be called from ticks)"
        : effect.HasFlag(Effect.Sim) ? "has a simulation effect (callable from ticks)" : "is pure (callable from ticks)";

    string Text(Page p) {
        var (text, items) = (new StringBuilder($"# {p.Name}\n"), Words.Seen(p.Syntax).ToList());
        void Say(string words) => text.Append(words.Length == 0 ? "" : $"\n{words}\n");
        Say(Words.Said(p.Syntax));
        var effects = p.Face?.Exports.ToDictionary(e => e.Name, e => Does(e.Effect), StringComparer.Ordinal) ?? [];
        foreach (var g in p.Face?.Generics ?? Seq<InterfaceGeneric>.Empty) {
            var does = g.Versions.GroupBy(v => Does(v.As.Effect), v => v.Choice.Kind.Name).Select(d => (d.Key, Types: d.Distinct().ToList())).ToList();
            effects[g.Name] = does is [var one] ? one.Key : string.Join("; ", does.Select(d => $"for {string.Join(" and ", d.Types)} {d.Key}"));
        }
        var alike = effects.Values.Distinct().Count() == 1 && effects.Count > 1;
        Say(alike ? $"Every listed export with effect information {effects.Values.First()}." : "");
        if (p.Syntax.Child(SyntaxKind.Entry) is not null) {
            Say($"A program. Its entry calls {Counted(p.Out.Where(o => o.Name.Owner == "entry" && o.Name.Use == Uses.Calls).Select(o => (o.To, o.Name.Name)))}.");
        }
        if (items.Count > 0) {
            text.Append("\n| Name | |\n|---|---|\n").Append(string.Concat(items.Select(i => $"| [`{NameOf(i)}`](#{NameOf(i).ToLowerInvariant()}) | {First(Words.Said(i)).Replace("|", "\\|", StringComparison.Ordinal)} |\n")));
        }
        foreach (var item in items) {
            var name = NameOf(item);
            var head = item.Child(SyntaxKind.Block) is { } body ? item.Tree.Source.Slice(new Span(item.Span.Start, body.Span.Start)).TrimEnd() : item.Text;
            text.Append($"\n## {name}\n\n```puck\n{head}\n```\n");
            Say(Words.Said(item));
            Say(Given(p, item));
            foreach (var example in p.Syntax.Nodes.SkipWhile(n => n.First < item.End).TakeWhile(n => n.Kind == SyntaxKind.Example)) {
                Say($"```puck\n{example.Text}\n```");
            }
            // The second declaration sharing a name is its float overload for shaders.
            var form = items.First(i => NameOf(i) == name).First == item.First ? name : name + FunctionSymbol.Float;
            Say(alike || !effects.TryGetValue(form, out var does) ? "" : $"It {does}.");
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
        var of = path.Length == 1 ? p : p.Out.Select(o => o.To).FirstOrDefault(o => o.Name == path[0]);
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
        if (mine.Count == 0 && entered.Length == 0) {
            yield return "No references from other named items were recorded.";
        }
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
