using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class ReferencePages {
    sealed partial class Page {
        public string Folder => Path.GetDirectoryName(File)?.Replace('\\', '/') is { Length: > 0 } folder ? folder : ".";
        public string PathName => Folder == "." ? FileName : Path.Combine(Folder, FileName);
        public string FileName { get; set; } = $"{Checker.NameOf(syntax, 1)}.md";
        public string Label { get; set; } = Checker.NameOf(syntax, 1) ?? "";
    }

    string output = "", home = "";

    /// <summary>Writes module and interface pages after checking all programs. Returns the first failing program’s errors. Write failures can leave partial output.</summary>
    public static IReadOnlyList<Diagnostic> Write(IReadOnlyList<IReadOnlyList<string>> programs, string directory, Action<string> wrote) {
        var made = new ReferencePages();
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            return wrong;
        }
        (made.output, made.home) = (directory, root);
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

    // ---- page rendering

    static string First(string words) => words.Split('\n')[0] is var line && line.IndexOf(". ", StringComparison.Ordinal) is >= 0 and var end ? line[..(end + 1)] : line;

    static string Does(Effect effect) => effect.HasFlag(Effect.Node) ? "is node code (cannot be called from ticks or shaders)" : effect.HasFlag(Effect.Floats) ? "has a floating-point effect (cannot be called from ticks)"
        : effect.HasFlag(Effect.Sim) ? "has a simulation effect (callable from ticks)" : "is pure (callable from ticks)";

    static string Url(string path) => string.Join('/', path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));
    string Summary(Entry entry, string folder) {
        var item = entry.Item;
        if (First(Prose(entry.Page, item, folder)) is { Length: > 0 } words) return words.Replace("|", "\\|", StringComparison.Ordinal);
        if (entry.Function) return entry.Forms.FirstOrDefault() is { } f && f.Result != Ty.None ? $"Returns `{f.Result}`." : "Function";
        return item.Kind == SyntaxKind.Constant ? $"Constant of type `{item.Nodes[0].Text}`." : item.Kind.ToString();
    }

    sealed record Entry(Page Page, Syntax[] Items, string Name, bool Clash) {
        public Syntax Item => Items[0];
        public bool Function => Item.Kind is SyntaxKind.Function or SyntaxKind.InterfaceFunction;
        public Marks Evidence { get; init; }
        public string Heading => Clash ? $"{Name} ({Item.Kind.ToString().ToLowerInvariant()})" : Name;
        public string Anchor => "#" + Heading.ToLowerInvariant().Replace(" (", "-", StringComparison.Ordinal).TrimEnd(')');
        public string Link => $"{Url(Page.PathName)}{Anchor}";
        public IEnumerable<InterfaceExport> Forms => Page.Face is not { } face ? [] :
            face.Generics.FirstOrDefault(g => g.Name == Name)?.Versions.Select(v => v.As)
                ?? face.Exports.Where(f => f.Name == Name || f.Name == Name + FunctionSymbol.Float);
    }

    static IEnumerable<Entry> Entries(Page page) {
        var headings = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { page.Name };
        foreach (var group in Words.Seen(page.Syntax).GroupBy(NameOf)) {
            yield return new(page, [.. group], group.Key, !headings.Add(group.Key));
        }
    }

    static IEnumerable<string> Runs(InterfaceExport f) {
        if (f.Effect.HasFlag(Effect.Node)) yield return "node code";
        else {
            if (!f.Effect.HasFlag(Effect.Floats)) yield return "ticks";
            if (Effect.Gpu.HasFlag(f.Effect) && f.OutsideGpu is null) yield return "shaders";
            else if (f.Effect.HasFlag(Effect.Floats)) yield return "outside ticks";
        }
    }

    static string Section(Page p, IEnumerable<Entry> entries) {
        if (!p.Syntax.Tree.Source.Standard) return p.Folder.StartsWith("worlds/", StringComparison.Ordinal) ? "Worlds" : "Engine";
        if (p.Folder.EndsWith("std/crypto", StringComparison.Ordinal)) return "Cryptography";
        if (p.Face?.Raw == true) return "Raw modules";
        var runs = entries.SelectMany(e => e.Forms).SelectMany(Runs).ToHashSet();
        return runs.Count == 0 || runs.Contains("ticks") || runs.Contains("shaders") ? "For worlds" : "Outside ticks";
    }

    static string Revision(string root) {
        try {
            using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", ["rev-parse", "--short=12", "HEAD"]) {
                WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (git != null) {
                var hash = git.StandardOutput.ReadToEnd().Trim();
                git.WaitForExit();
                if (git.ExitCode == 0) return $"commit `{hash}`";
            }
        } catch (System.ComponentModel.Win32Exception) {
            // Standalone exports can run without Git.
        }
        return "local sources (commit unavailable)";
    }

    string Index(List<Entry> entries) {
        var text = new StringBuilder($"Run `puckc reference` to rebuild these pages, generated from {Revision(home)}.\n\n# Puck reference\n\n[Modules](#modules) · [Names](#names) · [Inputs and results](types.md)\n\nSteam Deck estimates show the usual time and the longest time when it differs.\n\n## Modules\n");
        var byPage = entries.ToLookup(e => e.Page);
        var groups = pages.Values.ToLookup(p => Section(p, byPage[p]));
        foreach (var section in new[] { "For worlds", "Worlds", "Raw modules", "Outside ticks", "Cryptography", "Engine" }) {
            if (!groups.Contains(section)) continue;
            text.Append($"\n### {section}\n\n");
            foreach (var folder in groups[section].GroupBy(p => section == "Engine" ? p.Folder : "").OrderBy(g => g.Key, StringComparer.Ordinal)) {
                if (folder.Key.Length > 0) text.Append($"#### {folder.Key}\n\n");
                foreach (var p in folder.OrderBy(p => p.Name, StringComparer.Ordinal)) {
                    var summary = First(Prose(p, p.Syntax, "."));
                    if (section == "Worlds") summary = $"`{p.File}` {summary}".TrimEnd();
                    var shaders = section == "For worlds" && byPage[p].SelectMany(e => e.Forms).SelectMany(Runs).Contains("shaders");
                    text.Append($"- [{p.Name}]({Url(p.PathName)}){(shaders ? " (also in shaders)" : "")}{(summary.Length > 0 ? " " + summary : "")}\n");
                }
                text.Append('\n');
            }
        }
        text.Append("## Names\n\n");
        var letters = entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ThenBy(e => e.Page.Name, StringComparer.Ordinal)
            .GroupBy(e => char.ToUpperInvariant(e.Name[0])).ToList();
        text.AppendJoin(" · ", letters.Select(g => $"[{g.Key}](#{char.ToLowerInvariant(g.Key)})")).Append('\n');
        foreach (var letter in letters) {
            text.Append($"\n### {letter.Key}\n\n| Name | Module | Description |\n|---|---|---|\n");
            foreach (var e in letter) {
                text.Append($"| [`{e.Name}`]({e.Link}) | {e.Page.Label} | {Summary(e, ".")} |\n");
            }
        }
        return text.ToString();
    }

    static string Types(List<Entry> entries) {
        var uses = new List<(string Type, string Direction, string Link)>();
        var byPage = entries.ToLookup(e => e.Page);
        var world = entries.Select(e => e.Page).Distinct().Where(p => Section(p, byPage[p]) == "For worlds").ToHashSet();
        var declarations = entries.Where(e => e.Item.Kind is SyntaxKind.Struct or SyntaxKind.Enum)
            .ToLookup(e => $"{e.Page.Name}.{e.Name}");
        var common = declarations.Where(g => g.Any(e => world.Contains(e.Page))).Select(g => g.Key).ToHashSet();
        foreach (var e in entries.Where(e => e.Function)) {
            foreach (var f in e.Forms) {
                string Type(Ty t) {
                    var type = t.Bare.Homed(e.Page.Name).ToString()!;
                    if (world.Contains(e.Page) || t.Bare is Ty.Plain && t.Bare != Ty.Ptr) common.Add(type.TrimStart('&'));
                    return type;
                }
                var link = $"[`{e.Page.Label}.{e.Name}`]({e.Link})";
                foreach (var group in f.Parameters.GroupBy(Type)) {
                    uses.Add((group.Key, "Takes", group.Count() == 1 ? link : $"{link} ×{group.Count()}"));
                }
                if (f.Result != Ty.None) uses.Add((Type(f.Result), "Returns", link));
            }
        }
        var text = new StringBuilder("# Inputs and results\n\n[Reference](index.md) · ×2 means two parameters of this type.\n");
        var byType = uses.Distinct().ToLookup(u => u.Type);
        var names = byType.Select(g => g.Key).Union(common.Where(declarations.Contains));
        foreach (var section in names.GroupBy(t => common.Contains(t.TrimStart('&'))).OrderByDescending(g => g.Key)) {
            text.Append(section.Key ? "\n## World types\n" : "\n## Engine types\n");
            foreach (var type in section.OrderBy(t => t.Contains('.')).ThenBy(t => t.Contains('[')).ThenBy(t => t.Contains(';'))
                .ThenBy(t => t.TrimStart('&'), StringComparer.OrdinalIgnoreCase).ThenBy(t => t.StartsWith('&'))) {
                text.Append($"\n### `{type}`\n");
                foreach (var e in declarations[type]) text.Append($"\n[Declaration in {e.Page.Label}]({e.Link})\n");
                foreach (var group in byType[type].GroupBy(u => u.Direction).OrderByDescending(g => g.Key, StringComparer.Ordinal)) {
                    text.Append($"\n**{group.Key}** ").AppendJoin(", ", group.Select(u => u.Link).Order(StringComparer.OrdinalIgnoreCase)).Append('\n');
                }
            }
        }
        return text.ToString();
    }

    static Page? Declaring(Page page, string[] path) => path.Length == 1 ? page : page.Out.Select(o => o.To).FirstOrDefault(o => o.Name == path[0]);

    static string Signature(Page page, Syntax item) {
        var end = item.Child(SyntaxKind.Block)?.Span.Start ?? item.Span.End;
        var source = item.Tree.Source;
        var start = item.Span.Start;
        if (item.Exported) start = item.Tree.TokenAt(item.First + 1).Start;
        var head = source.Slice(new Span(start, end)).TrimEnd();
        // Without a check nobody knows how many values a formula gives. It is short, or cut for its lines.
        if (item.Kind == SyntaxKind.Constant && (page.Face is { } face ? face.Constant(NameOf(item)) is { Values.Count: > 16 } : item.Nodes is [.., { Kind: SyntaxKind.List, Nodes.Count: > 16 }] || head.Count(c => c == '\n') > 16)) head = head.Split('=')[0].TrimEnd();
        return head;
    }

    static string Value(Entry e) {
        if (e.Item.Kind != SyntaxKind.Constant || e.Page.Face?.Constant(e.Name) is not { Values.Count: > 0 and <= 16 } c) return "";
        var element = c.Type is Ty.Table table ? table.Flat.Element : c.Type;
        if (element.Held is not { } held) return "";
        var values = string.Join(", ", c.Values.Chunk(held.IsWide ? PType.WideWords : held.Lanes).SelectMany(v => Literals.Numbers(held, v)).Select(n => Edges.Spelled(held.Element, n)));
        return values == e.Item.Text.Split('=').Last().Trim() ? "" : $"Value: `{(c.Type is Ty.Table ? $"[{values}]" : values)}`.";
    }

    string Price(Entry e) {
        // No tick runs the compiler, and the model walks its loops in loops for minutes.
        if (e.Page.Product is null || e.Page.Face is not { } face || e.Item.Kind != SyntaxKind.Function || IsCompiler(e.Page)) return "";
        const string label = "Steam Deck estimate";
        if (e.Item.Child(SyntaxKind.Where) is not null) {
            if (face.Generics.FirstOrDefault(g => g.Name == e.Name) is not { } generic) return "";
            var versions = generic.Versions.Where(v => !v.As.Effect.HasFlag(Effect.Gpu) && !v.As.Effect.HasFlag(Effect.Node));
            var times = string.Join(", ", versions.Select(v => Version(e.Page, generic.Type.Length > 0, v.Choice, v.As.Name, v.As.Effect)));
            return times.Length == 0 ? "" : $"{label} {times}";
        }
        return face.Exports.FirstOrDefault(f => f.Name == e.Name) is { } function && !function.Effect.HasFlag(Effect.Gpu) && !function.Effect.HasFlag(Effect.Node)
            ? $"{label} {Estimate(e.Page, e.Name).Time}" : "";
    }

    /// <summary>The machine code of a function of the library that calls nothing. Of the versions of a generic one, that of the widest type of at most 64 bits.</summary>
    string Machine(Entry e) {
        if (e.Page.Product is null || !e.Page.Syntax.Tree.Source.Standard || e.Page.Face is not { } face || e.Item.Kind != SyntaxKind.Function) return "";
        var function = e.Item.Child(SyntaxKind.Where) is null ? face.Exports.FirstOrDefault(f => f.Name == e.Name)
            : face.Generics.FirstOrDefault(g => g.Name == e.Name)?.Versions.Where(v => PType.Of(v.Choice.Kind).Width <= 64).MaxBy(v => PType.Of(v.Choice.Kind).Width).As;
        return function is null || function.Effect.HasFlag(Effect.Gpu) || function.Effect.HasFlag(Effect.Node) ? "" : CodeListing.Folded(e.Page.Symbol!, function.Name, Priced(e.Page, function.Name, false, Cost.Few), n => pages.Values.FirstOrDefault(p => p.Name == n) is { Symbol: { } s } page ? (s, page.Notes) : null);
    }

    [Flags]
    enum Marks { None = 0, Proved = 1, Checked = 2, Timed = 4 }

    string Text(Page p, List<Entry> items, string directory, string root) {
        var text = new StringBuilder($"# {p.Name}\n");
        var back = Url(Relative(p.Folder, "."));
        var source = Url(Relative(Path.Combine(directory, p.Folder), Path.Combine(root, p.File)));
        text.Append($"\n[Reference]({back}/index.md) · [Inputs and results]({back}/types.md)\n");
        void Say(string words) => text.Append(words.Length == 0 ? "" : $"\n{words}\n");
        var functions = items.Where(e => e.Function).ToList();
        var effects = functions.ToDictionary(e => e, e => e.Forms.SelectMany(Runs).Distinct().ToList());
        var node = functions.Count > 0 && effects.Values.All(v => v is ["node code"]);
        Say((node ? "Node code. " : "") + Prose(p, p.Syntax, p.Folder));
        if (p.Syntax.Child(SyntaxKind.Entry) is not null) Say(Relations(p, "entry"));
        var types = items.Where(e => !e.Function).OrderBy(e => e.Item.Kind == SyntaxKind.Constant).ToList();
        void Table(string heading, List<Entry> entries) {
            if (entries.Count == 0) return;
            text.Append($"\n| {heading} | Description |\n|---|---|\n");
            foreach (var e in entries) text.Append($"| [`{e.Name}`]({e.Anchor}) | {Summary(e, p.Folder)} |\n");
        }
        Table(types.Any(e => e.Item.Kind == SyntaxKind.Constant) ? "Types and constants" : "Types", types);
        Table("Functions", functions);
        foreach (var e in types.Concat(functions)) {
            text.Append($"\n## {e.Heading}\n");
            foreach (var item in e.Items) {
                Say($"```puck\n{Signature(p, item)}\n```");
                Say(Prose(p, item, p.Folder));
            }
            Say(Value(e));
            var examples = e.Items.SelectMany(item => p.Syntax.Nodes.SkipWhile(n => n.First < item.End)
                .TakeWhile(n => n.Kind == SyntaxKind.Example)).ToList();
            foreach (var example in examples.Where(n => !n.Text.StartsWith("property", StringComparison.Ordinal))) {
                Say($"```puck\n{example.Text}\n```");
            }
            foreach (var every in examples.Where(n => n.Text.StartsWith("property", StringComparison.Ordinal))) {
                Say($"<details>\n<summary>What always holds</summary>\n\n```puck\n{every.Text}\n```\n\n</details>");
            }
            Say(Given(p, e.Item));
            var facts = new[] {
                Price(e), node || !e.Function ? "" : string.Join(" · ", effects[e]),
                p.Entered.Contains(e.Name) ? "node entry" : "",
                e.Evidence == Marks.None ? "" : e.Evidence.ToString().ToLowerInvariant(),
                string.Join(" · ", e.Items.Select(i => p.Line(i.Span.Start)).Select(line => $"[{p.File}:{line}]({source}#L{line})")),
            };
            Say(string.Join(" · ", facts.Where(f => f.Length > 0)));
            Say(Machine(e));
            Say(Relations(p, e.Name));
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
            ? string.Join('\n', given.All(SyntaxKind.EnumValue).Select(v => $"- `{path[^1]}.{Checker.NameOf(v, 0)}`{(Prose(of, v, p.Folder) is { Length: > 0 } said ? $": {said}" : "")}")) : "";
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

    string Prose(Page p, Syntax item, string folder) => Words.Said(item, line => {
        var source = item.Tree.Source;
        var text = new StringBuilder();
        var start = line.Start;
        // A parameter has no place of its own on the page, so its link is shown as code.
        foreach (var (to, note) in p.Out.Select(o => ((Page?)o.To, o.Name)).Concat(p.Notes.Where(r => r.Module == "local").Select(r => ((Page?)null, r)))
            .Where(o => o.Item2.At.Start >= line.Start && o.Item2.At.End < line.End && Ends(p, o.Item2)).OrderBy(o => o.Item2.At.Start)) {
            var open = source.Text.LastIndexOf('[', note.At.Start);
            if (open < start) continue;
            var label = $"`{source.Slice(new Span(open + 1, note.At.End))}`";
            var link = to is null ? null : note.Name.Length == 0 ? Url(Relative(folder, to.PathName)) : declarations.ContainsKey((to, note.Name)) ? Destination(folder, (to, note.Name), note.Member) : null;
            text.Append(source.Slice(new Span(start, open))).Append(link is null ? label : $"[{label}]({link})");
            start = note.At.End + 1;
        }
        return text.Append(source.Slice(new Span(start, line.End))).ToString();
    });

    string Destination(string folder, (Page Page, string Name) key, string? member = null) {
        var to = key.Page;
        if (exported.TryGetValue(key, out var entry)) {
            return Url(Relative(folder, to.PathName)) + entry.Anchor;
        }
        var file = Url(Relative(Path.Combine(output, folder), Path.Combine(home, to.File)));
        var target = declarations[key];
        if (member != null && target.Nodes.FirstOrDefault(n => n.Kind is SyntaxKind.Member or SyntaxKind.Field or SyntaxKind.EnumValue
            && Checker.NameOf(n, 0) == member) is { Tree: not null } field) {
            target = field;
        }
        return $"{file}#L{to.Line(target.Span.Start)}";
    }

    string Relations(Page page, string name) {
        var from = page.Out.Where(o => o.Name.Owner == name);
        var to = page.In.Where(i => i.Name.Name == name);
        var uses = from.Where(o => o.Name.Use != Uses.Links && exported.ContainsKey((o.To, o.Name.Name))).Select(o => (o.To, o.Name.Name));
        var used = to.Where(i => i.Name.Use != Uses.Links).Select(i => (i.From, i.Name.Owner));
        var also = from.Where(o => o.Name.Use == Uses.Links).Select(o => (o.To, o.Name.Name))
            .Concat(to.Where(i => i.Name.Use == Uses.Links).Select(i => (i.From, i.Name.Owner)));
        return string.Join("\n\n", new[] { Show("Used in worlds", used.Where(u => u.From.Folder.StartsWith("worlds/", StringComparison.Ordinal))),
            Show("Uses", uses), Show("Used by", used.Where(u => !u.From.Folder.StartsWith("worlds/", StringComparison.Ordinal))), Show("See also", also.Except(uses).Except(used)) }.Where(s => s.Length > 0));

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
                var links = string.Join(", ", group.Select(n => $"[`{n.Name}`]({Destination(page.Folder, n)})"));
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
