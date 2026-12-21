using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>Validates <c>///</c> doc comment placement and backticked code references (see <c>spec/lang.md</c>, "Documentation").</summary>
/// <remarks>Checked independently of build keys so editing comments does not invalidate compiled products.</remarks>
public sealed partial class Words {
    /// <summary>A documentable declaration, its enclosing item, and its owning module.</summary>
    readonly record struct Place(Syntax Item, Syntax Holder, Syntax Module);

    readonly Tree tree;
    readonly IReadOnlyDictionary<string, ModuleInterface?> faces;
    readonly Diagnostics diagnostics;
    readonly Action<string, Reference>? mention;
    /// <summary>Documentable targets keyed by first token index and by last token index.</summary>
    readonly Dictionary<int, Place> above = [], beside = [];

    /// <summary>Checks <c>///</c> blocks outside regions affected by parser recovery in <paramref name="tree"/>.</summary>
    /// <param name="faces">Module interfaces by name, with null entries for modules that failed to check.</param>
    /// <param name="mention">Receives the containing module and each recorded reference to a local or imported declaration.</param>
    public static void Check(Tree tree, IReadOnlyDictionary<string, ModuleInterface?> faces, Diagnostics diagnostics, Action<string, Reference>? mention = null) {
        if (tree.Source.Text.Contains("///", StringComparison.Ordinal)) {
            new Words(tree, faces, diagnostics, mention).Check();
        }
        Shorter(tree, diagnostics);
    }

    /// <summary>Remarks on <c>all(a == b)</c> and <c>any(a != b)</c>, which say what <c>a == b</c> and <c>a != b</c> say by themselves.</summary>
    static void Shorter(Tree tree, Diagnostics diagnostics) {
        if (tree.Lost.Count > 0) return;
        var places = new List<(Span At, string Word, string Sign, Edit Fix)>();
        foreach (var call in Parts(tree.Root).Where(n => n.Kind == SyntaxKind.Invoke)) {
            if (call.Nodes is not [{ Kind: SyntaxKind.Name, Text: "all" or "any" } name, ..] || Checker.ArgumentsOf(call) is not [{ Name: null, Value: var asked }]
                || asked is not { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } || Checker.CompareOf(op.Kind) != (name.Text == "all" ? Pir.Cmp.Eq : Pir.Cmp.Ne)
                || tree.Root.Nodes.SelectMany(m => m.Nodes).Any(f => f.Kind == SyntaxKind.Function && f.Declared is { } own && f.TextOf(own) == name.Text)) {
                continue;
            }
            // Comparisons do not chain, so one that is compared itself keeps parentheses.
            var chained = call.First > 0 && Checker.CompareOf(tree.Tokens[call.First - 1].Kind) is not null || call.End < tree.Tokens.Count && Checker.CompareOf(tree.Tokens[call.End].Kind) is not null;
            var (sign, other) = name.Text == "all" ? ("==", "!=") : ("!=", "==");
            // `not all(a == b)` is `a != b`.
            var turned = call.First > 0 && tree.Source.Slice(tree.Tokens[call.First - 1].Span) is "not" ? tree.Tokens[call.First - 1].Start : (int?)null;
            var said = turned is null ? asked.Text : $"{asked.Nodes[0].Text} {other} {asked.Nodes[^1].Text}";
            places.Add((call.Span, name.Text, sign, new Edit(new Span(turned ?? call.Span.Start, call.Span.End), chained ? $"({said})" : said, Trust.Fix)));
        }
        // Said once for each file, with all its places.
        if (places is not [var first, ..]) return;
        diagnostics.Remark("T043", tree.Source, first.At, new($"`{first.Word}(...)` around `{first.Sign}` is not needed") {
            Note = first.Sign == "==" ? "`a == b` holds if every lane is equal." : "`a != b` holds if any lane differs.",
            Help = places.Count == 1 ? null : $"This file has {places.Count} such places. `puckc check --fix` shortens them all.",
        }, [.. places.Select(p => p.Fix)]);

        static IEnumerable<Syntax> Parts(Syntax s) => s.Nodes.SelectMany(Parts).Prepend(s);
    }

    Words(Tree tree, IReadOnlyDictionary<string, ModuleInterface?> faces, Diagnostics diagnostics, Action<string, Reference>? mention) {
        (this.tree, this.faces, this.diagnostics, this.mention) = (tree, faces, diagnostics, mention);
        foreach (var top in tree.Root.Nodes) {
            if (top.Kind is SyntaxKind.Module or SyntaxKind.Interface) {
                above[top.First] = beside[AfterHead(top) - 1] = new(top, top, top);
            }
            foreach (var item in Seen(top)) {
                foreach (var (n, holder) in Members(item).Select(m => (m, item)).Append((item, top))) {
                    above[n.First] = new(n, holder, top);
                    beside[n.End - 1] = new(n, holder, top);
                }
            }
        }
    }

    /// <summary>Returns the externally visible items of a module, interface, or world.</summary>
    internal static IEnumerable<Syntax> Seen(Syntax top) => top.Nodes.Where(n => top.Kind switch {
        SyntaxKind.Module => n.Exported, SyntaxKind.Interface => n.Kind == SyntaxKind.InterfaceFunction, _ => n.Kind == SyntaxKind.Export,
    });

    static IEnumerable<Syntax> Members(Syntax item) => item.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.State ? item.Nodes.Where(n => n.Kind is SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Field) : [];

    // ---- the comments

    // Trailing comments on the last export belong to that export; a module's header ends before its first item.
    static int AfterHead(Syntax item) => item.Kind == SyntaxKind.Module && item.Nodes.FirstOrDefault(n => n.Kind is not (SyntaxKind.Raw or SyntaxKind.Takes)) is { Tree: not null } first ? first.First : item.End;

    /// <summary>Yields <c>///</c> comment blocks preceding <paramref name="token"/>: trailing comments from the previous line, then blocks above it.</summary>
    static IEnumerable<(bool Beside, List<Span> Lines)> Comments(Tree tree, int token) {
        var (t, text) = (tree.TokenAt(token), tree.Source.Text);
        var (at, run) = (t.Start - t.Trivia, new List<Span>());
        var ends = token > 0;
        while (at < t.Start) {
            var line = text.IndexOf('\n', at, t.Start - at) is >= 0 and var n ? n : t.Start;
            var comment = text.IndexOf("//", at, line - at, StringComparison.Ordinal);
            if (comment >= 0 && text.AsSpan(comment, line - comment).StartsWith("///")) {
                run.Add(new Span(comment, comment + text.AsSpan(comment, line - comment).TrimEnd().Length));
            }
            if (run.Count > 0 && (ends || comment < 0)) {
                yield return (ends, run);
                run = [];
            }
            (at, ends) = (line + 1, false);
        }
        if (run.Count > 0) {
            yield return (false, run);
        }
    }

    bool Lost(Span of) => tree.Lost.Any(l => l.Start <= of.End && (of.Start <= l.End || !tree.Source.Slice(new Span(l.End, of.Start)).Contains('\n')));
    IEnumerable<Span> Items => tree.Root.Nodes.SelectMany(n => n.Nodes).Select(n => n.Span);

    void Check() {
        for (var i = 0; i < tree.Tokens.Count; i++) {
            if (tree.Tokens[i].Trivia < 3) {
                continue;
            }
            foreach (var (aside, lines) in Comments(tree, i)) {
                var stands = (aside ? beside : above).TryGetValue(aside ? i - 1 : i, out var place);
                // Skip doc checks in regions where parser recovery lost track of enclosing items.
                if (tree.Lost.Count > 0 && Lost(stands ? new Span(lines[0].Start, place.Item.Span.End) : Items.Append(lines[0]).First(s => s.Start <= lines[0].Start && lines[0].Start <= s.End))) {
                    continue;
                }
                if (stands) {
                    Read(place, lines);
                } else {
                    diagnostics.Remark("D001", tree.Source, new Span(lines[0].Start, lines[^1].End), new("Doc comment `///` does not document an export, module, interface, or member") { Help = "Use `//` for implementation comments." },
                        [.. lines.Select(l => new Edit(new Span(l.Start, l.Start + 3), "//", Trust.Fix))]);
                }
            }
        }
    }

    internal const string Quoted = @"""(?:[^""\\]|\\.)*""|'(?:[^'\\]|\\.)*'";
    [GeneratedRegex(Quoted + @"|(?<![\w.])(?<name>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)(?!\s*=[^=]|\w)")] private static partial Regex Name();
    [GeneratedRegex(@"(?<![\w/:.`-])(?<name>(?:[A-Za-z_]\w*\.)*[A-Za-z]\w*_\w+)(?![\w/`])")] private static partial Regex Underscored();

    /// <summary>Checks names inside backtick spans, which can cross lines, and flags unquoted words containing underscores.</summary>
    void Read(Place place, List<Span> lines) {
        var code = false;
        foreach (var line in lines) {
            var (from, text) = (line.Start + 3, tree.Source.Slice(new Span(line.Start + 3, line.End)));
            if (text.StartsWith("    ", StringComparison.Ordinal)) {
                continue;  // Indented code block.
            }
            foreach (var part in text.Split('`')) {
                if (!code) {
                    foreach (var g in Underscored().Matches(part).Select(m => m.Groups["name"]).Where(g => !Free(g.Value))) {
                        var known = Known(place, g.Value.Split('.'));
                        diagnostics.Add("D003", tree.Source, new Span(from + g.Index, from + g.Index + g.Length), new($"Possible code identifier `{g.Value}` lacks backticks in doc comment") { Help = known ? $"Wrap `{g.Value}` in backticks." : $"Wrap `{g.Value}` in backticks if it is code, or write it in plain words." },
                            new Edit(new Span(from + g.Index, from + g.Index + g.Length), known ? $"`{g.Value}`" : g.Value.Replace('_', ' '), known ? Trust.Fix : Trust.Suggestion));
                    }
                } else if (part.Contains(' ') || !part.Contains('/')) {  // Skip file paths such as a/b.
                    foreach (var g in Name().Matches(part).Select(m => m.Groups["name"]).Where(g => g.Success && !Free(g.Value))) {
                        if (Known(place, g.Value.Split('.'))) {
                            Mentioned(place, g.Value.Split('.'), new Span(from + g.Index, from + g.Index + g.Length));
                            continue;
                        }
                        var near = Nearest.To(g.Value, Near(place));
                        diagnostics.Add("D002", tree.Source, new Span(from + g.Index, from + g.Index + g.Length),
                            new($"Unknown name `{g.Value}` in doc comment") { Name = g.Value.Split('.')[^1], Note = "Doc comments may reference parameters, members, module declarations, imports or language items.", Help = near is null ? "Check the spelling or remove the backticks if this is prose." : $"Did you mean `{near}`?" },
                            near is not null ? new Edit(new Span(from + g.Index, from + g.Index + g.Length), near) : new Edit(new Span(from - 1, from + part.Length + 1), part.Replace('_', ' '), Trust.Placeholder));
                    }
                }
                from += part.Length + 1;
                code = !code;
            }
            code = !code;  // Undo the toggle after the last part. A line break does not close a backtick span.
        }
    }

    // ---- name resolution

    /// <summary>Returns whether <paramref name="name"/> has no lowercase ASCII letters and is exempt from lookup (such as OS constants).</summary>
    static bool Free(string name) => !name.Any(char.IsAsciiLetterLower);

    bool Known(Place p, string[] path) {
        var first = path[0];
        if (Parameters(p.Item).Concat(Members(p.Holder)).Concat(Members(p.Item)).FirstOrDefault(x => Checker.NameOf(x, 0) == first) is { Tree: not null } local) {
            return Holds(p.Module, local, path.AsSpan(1));
        }
        if (Checker.ImportsOf(p.Module).Any(i => i.Name == first)) {
            return path.Length == 1 || !faces.TryGetValue(first, out var face) || face is null
                || face.Untold.Contains(path[1]) || (path.Length == 2 ? face.Names.Contains(path[1]) : Holds(face.Type(path[1]), path.AsSpan(2)));
        }
        var at = first == Checker.NameOf(p.Module, 1) ? 1 : 0;
        if (at == path.Length || path.Length == 1 && Checker.Language.Contains(first)) {
            return true;
        }
        var item = Own(p.Module).FirstOrDefault(o => o.Name == path[at]).Item;
        return item.Tree is not null && Holds(p.Module, item, path.AsSpan(at + 1));
    }

    /// <summary>Reports a resolved doc reference to <see cref="mention"/> when it targets a declaration rather than a local parameter or member.</summary>
    void Mentioned(Place p, string[] path, Span at) {
        if (mention is null || Parameters(p.Item).Concat(Members(p.Holder)).Concat(Members(p.Item)).Any(x => Checker.NameOf(x, 0) == path[0])) {
            return;
        }
        var module = Checker.NameOf(p.Module, 1)!;
        var away = Checker.ImportsOf(p.Module).Any(i => i.Name == path[0]);
        var name = away || path[0] == module ? path[1..] : path;
        if (name.Length > 0 && (away || Own(p.Module).Any(o => o.Name == name[0]))) {
            var owner = p.Item == p.Module ? default(Token?) : (p.Holder == p.Module ? p.Item : p.Holder).Declared;
            mention(module, new Reference(owner is { } d ? p.Module.TextOf(d) : "", away ? path[0] : "", name[0], name.ElementAtOrDefault(1), Uses.Mentions, at));
        }
    }

    /// <summary>The parameters of a function, and those of a behaviour that it takes.</summary>
    static IEnumerable<Syntax> Parameters(Syntax item) =>
        (item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []).SelectMany(p => p.Child(SyntaxKind.BehaviourType) is { } takes ? Parameters(takes).Prepend(p) : [p]);

    /// <summary>Returns top-level declarations, state fields, and foreign functions declared in <paramref name="module"/>.</summary>
    static IEnumerable<(string? Name, Syntax Item)> Own(Syntax module) => module.Nodes.Where(n => n.Kind != SyntaxKind.Import).SelectMany(n => n.Kind is SyntaxKind.State or SyntaxKind.Foreign
        ? n.Nodes.Select(f => (f.Kind == SyntaxKind.Field ? Checker.NameOf(f, 0) : f.Declared is { } d ? f.TextOf(d) : null, f)) : [(n.Declared is { } of ? n.TextOf(of) : null, n)]);

    /// <summary>Resolves member path <paramref name="path"/> through local declarations and, when needed, imported types.</summary>
    bool Holds(Syntax module, Syntax item, ReadOnlySpan<string> path) {
        while (!path.IsEmpty) {
            if (item.Kind is SyntaxKind.Parameter or SyntaxKind.Member or SyntaxKind.Field) {
                var type = item.Nodes.FirstOrDefault();
                if (type is { Tree: not null, Kind: SyntaxKind.ReferenceType }) {
                    type = type.Nodes.FirstOrDefault();
                }
                if (type.Tree is null || type.Kind != SyntaxKind.NamedType || Checker.NameOf(type, 0) is not { } name) {
                    return false;
                }
                if (Checker.NameOf(type, 1) is { } imported) {
                    return !faces.TryGetValue(name, out var face) || face is null || Holds(face.Type(imported), path);
                }
                if (name == "Host") {
                    var entry = path[0];
                    return path.Length == 1 && Puck.Formats.HostTable.Entries.Any(e => e.Name == entry);
                }
                item = module.Nodes.FirstOrDefault(n => n.Kind is SyntaxKind.Struct or SyntaxKind.Enum && Checker.NameOf(n, n.Exported ? 2 : 1) == name);
                if (item.Tree is null && name == "State") {
                    item = module.Child(SyntaxKind.State) ?? default;
                }
                if (item.Tree is null) { return false; }
            }
            var member = path[0];
            item = (item.Kind == SyntaxKind.State ? item.All(SyntaxKind.Field) : Members(item)).FirstOrDefault(m => Checker.NameOf(m, 0) == member);
            if (item.Tree is null) { return false; }
            path = path[1..];
        }
        return true;
    }

    static bool Holds(Ty? type, ReadOnlySpan<string> path) {
        while (!path.IsEmpty) {
            if (type is Ty.Enum e) { return path.Length == 1 && e.Find(path[0]) != null; }
            if (type is not Ty.Record r || r.Find(path[0]) is not (>= 0 and var at)) { return false; }
            type = r.Members[at].Type;
            path = path[1..];
        }
        return true;
    }

    IEnumerable<string> Near(Place p) => Parameters(p.Item).Select(x => Checker.NameOf(x, 0)).Concat(Members(p.Holder).Concat(Members(p.Item)).Select(m => Checker.NameOf(m, 0))).Concat(Own(p.Module).Select(o => o.Name)).OfType<string>()
        .Concat(Checker.ImportsOf(p.Module).SelectMany(i => faces.GetValueOrDefault(i.Name) is { } face ? face.Names.Select(n => $"{i.Name}.{n}").Append(i.Name) : [i.Name]));

    /// <summary>Returns the doc comment text attached to <paramref name="item"/>, joining wrapped lines per paragraph.</summary>
    internal static string Said(Syntax item, Func<Span, string>? render = null) {
        var (tree, text) = (item.Tree, new StringBuilder());
        var lines = Comments(tree, item.First).Where(c => !c.Beside).TakeLast(1).Concat(Comments(tree, AfterHead(item)).Where(c => c.Beside)).SelectMany(c => c.Lines);
        foreach (var l in lines.Select(l => (render ?? tree.Source.Slice)(new Span(l.Start + 3, l.End)))) {
            text.Append(l.Length == 0 ? "\n\n" : l.StartsWith("    ", StringComparison.Ordinal) ? text.Length > 0 && text[^1] == '\n' ? l : $"\n{l}" : text.Length == 0 || text[^1] == '\n' ? l.Trim() : $" {l.Trim()}");
        }
        return text.ToString();
    }
}
