using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>
/// What a <c>///</c> says and where one stands (spec/lang.md, "Documentation"): on what another module sees, with each name in it a name that is there.
/// It is checked by itself at every save, since no build key has it.
/// </summary>
public sealed partial class Words {
    /// <summary>What may have words: the item, what holds it, and its module.</summary>
    readonly record struct Place(Syntax Item, Syntax Holder, Syntax Module);

    readonly Tree tree;
    readonly IReadOnlyDictionary<string, ModuleInterface?> faces;
    readonly Diagnostics diagnostics;
    readonly Action<string, Reference>? mention;
    /// <summary>The places by their first token, and those on one line by their last.</summary>
    readonly Dictionary<int, Place> above = [], beside = [];

    /// <summary>Checks a file's words. <paramref name="faces"/> has what each module exports, or null for one that did not check; <paramref name="mention"/> is told each name of an item, with its module.</summary>
    public static void Check(Tree tree, IReadOnlyDictionary<string, ModuleInterface?> faces, Diagnostics diagnostics, Action<string, Reference>? mention = null) {
        if (tree.Source.Text.Contains("///", StringComparison.Ordinal)) {
            new Words(tree, faces, diagnostics, mention).Check();
        }
    }

    Words(Tree tree, IReadOnlyDictionary<string, ModuleInterface?> faces, Diagnostics diagnostics, Action<string, Reference>? mention) {
        (this.tree, this.faces, this.diagnostics, this.mention) = (tree, faces, diagnostics, mention);
        foreach (var top in tree.Root.Nodes) {
            if (top.Kind is SyntaxKind.Module or SyntaxKind.Interface) {
                above[top.First] = new(top, top, top);
            }
            foreach (var item in Seen(top)) {
                foreach (var (n, holder) in Members(item).Select(m => (m, item)).Append((item, top))) {
                    above[n.First] = new(n, holder, top);
                    if (!n.Text.Contains('\n')) {
                        beside[n.End - 1] = new(n, holder, top);
                    }
                }
            }
        }
    }

    /// <summary>What others see of a module, an interface or a world.</summary>
    internal static IEnumerable<Syntax> Seen(Syntax top) => top.Nodes.Where(n => top.Kind switch {
        SyntaxKind.Module => n.Exported, SyntaxKind.Interface => n.Kind == SyntaxKind.InterfaceFunction, _ => n.Kind == SyntaxKind.Export,
    });

    static IEnumerable<Syntax> Members(Syntax item) => item.Kind is SyntaxKind.Struct or SyntaxKind.Enum ? item.Nodes.Where(n => n.Kind is SyntaxKind.Member or SyntaxKind.EnumValue) : [];

    // ---- the comments

    /// <summary>The lines of <c>///</c> before a token: those that end the line before it, then each run of lines above it.</summary>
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

    void Check() {
        for (var i = 0; i < tree.Tokens.Count; i++) {
            if (tree.Tokens[i].Trivia < 3) {
                continue;
            }
            foreach (var (aside, lines) in Comments(tree, i)) {
                if ((aside ? beside : above).TryGetValue(aside ? i - 1 : i, out var place)) {
                    Read(place, lines);
                } else {
                    diagnostics.Rewrite("D001", tree.Source, new Span(lines[0].Start, lines[^1].End), "/// tells another module what an export, its module or a member is, and this stands on none of them; // is for who reads the code",
                        [.. lines.Select(l => new Edit(new Span(l.Start, l.Start + 3), "//"))]);
                }
            }
        }
    }

    [GeneratedRegex(@"""(?:[^""\\]|\\.)*""|(?<![\w.])(?<name>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)(?!\s*=[^=]|\w)")] private static partial Regex Name();
    [GeneratedRegex(@"(?<![\w/:.`-])(?<name>[A-Za-z]\w*_\w+)(?![\w/`])")] private static partial Regex Underscored();

    /// <summary>The words of one comment: the names between its backticks, which a line may part, and the words that look like names outside them.</summary>
    void Read(Place place, List<Span> lines) {
        var code = false;
        foreach (var line in lines) {
            var (from, text) = (line.Start + 3, tree.Source.Slice(new Span(line.Start + 3, line.End)));
            if (text.StartsWith("    ", StringComparison.Ordinal)) {
                continue;  // an example as it is
            }
            foreach (var part in text.Split('`')) {
                if (!code) {
                    foreach (var g in Underscored().Matches(part).Select(m => m.Groups["name"]).Where(g => !Free(g.Value))) {
                        var known = Known(place, g.Value.Split('.'));
                        diagnostics.Add("D003", tree.Source, new Span(from + g.Index, from + g.Index + g.Length), $"'{g.Value}' is a name of the code, so it stands in backticks, or it is said in words",
                            new Edit(new Span(from + g.Index, from + g.Index + g.Length), known ? $"`{g.Value}`" : g.Value.Replace('_', ' '), !known));
                    }
                } else if (part.Contains(' ') || !part.Contains('/')) {  // a path is none
                    foreach (var g in Name().Matches(part).Select(m => m.Groups["name"]).Where(g => g.Success && !Free(g.Value))) {
                        if (Known(place, g.Value.Split('.'))) {
                            Mentioned(place, g.Value.Split('.'), new Span(from + g.Index, from + g.Index + g.Length));
                            continue;
                        }
                        var near = Nearest.To(g.Value, Near(place));
                        diagnostics.Add("D002", tree.Source, new Span(from + g.Index, from + g.Index + g.Length),
                            $"'{g.Value}' is no parameter here, and no name of this module or of one it imports" + (near is null ? "" : $"; did you mean '{near}'?"),
                            near is not null ? new Edit(new Span(from + g.Index, from + g.Index + g.Length), near) : new Edit(new Span(from - 1, from + part.Length + 1), part.Replace('_', ' '), true));
                    }
                }
                from += part.Length + 1;
                code = !code;
            }
            code = !code;  // a line's end is no backtick
        }
    }

    // ---- the names

    /// <summary>CAPITALS are the system's.</summary>
    static bool Free(string name) => !name.Any(char.IsAsciiLetterLower);

    bool Known(Place p, string[] path) =>
        Checker.Language.Contains(path[0])
        || Parameters(p.Item).FirstOrDefault(x => Checker.NameOf(x, 0) == path[0]) is { Tree: not null } given && (path.Length == 1 || Holds(p.Module, given.Nodes[^1], path[1..]))
        || Members(p.Holder).Any(m => Checker.NameOf(m, 0) == path[0])
        || Members(p.Item).Any(m => Checker.NameOf(m, 0) == path[0])
        || path[0] == Checker.NameOf(p.Module, 1) && (path.Length == 1 || Declares(p.Module, path[1..]))
        || Declares(p.Module, path)
        || Checker.ImportsOf(p.Module).Any(i => i.Name == path[0]) && (path.Length == 1 || !faces.TryGetValue(path[0], out var face) || face is null || Exports(face, path[1..]));

    /// <summary>Tells of a name that is an item's, and no parameter or member beside the words.</summary>
    void Mentioned(Place p, string[] path, Span at) {
        var away = !Declares(p.Module, path) && path.Length > 1 && Checker.ImportsOf(p.Module).Any(i => i.Name == path[0]);
        if (mention is not null && (away || Declares(p.Module, path)) && Parameters(p.Item).All(x => Checker.NameOf(x, 0) != path[0])) {
            mention(Checker.NameOf(p.Module, 1)!, new Reference(p.Item == p.Module ? "" : (p.Holder == p.Module ? p.Item : p.Holder) is var of && of.Declared is { } d ? of.TextOf(d) : "", away ? path[0] : "", path[away ? 1 : 0], path.ElementAtOrDefault(away ? 2 : 1), Uses.Mentions, at));
        }
    }

    static IEnumerable<Syntax> Parameters(Syntax item) => item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? [];

    /// <summary>The module's own names, of the items and of what stands in its state and its foreign blocks.</summary>
    static IEnumerable<(string? Name, Syntax Item)> Own(Syntax module) => module.Nodes.SelectMany(n => n.Kind is SyntaxKind.State or SyntaxKind.Foreign
        ? n.Nodes.Select(f => (f.Kind == SyntaxKind.Field ? Checker.NameOf(f, 0) : f.Declared is { } d ? f.TextOf(d) : null, f)) : [(n.Declared is { } of ? n.TextOf(of) : null, n)]);

    static bool Declares(Syntax module, string[] path) => Own(module).Any(o => o.Name == path[0] && (path.Length == 1 || Members(o.Item).ToList() is var members && (members.Count == 0 || members.Any(m => Checker.NameOf(m, 0) == path[1]))));

    /// <summary>Whether a parameter's type has a member, where it is a struct this module or an import declares.</summary>
    bool Holds(Syntax module, Syntax type, string[] path) => type.Text.TrimStart('&').Split('.') is var of && (of.Length == 1
        ? of[0] == "Host" ? Puck.Formats.HostTable.Entries.Any(e => e.Name == path[0]) : of[0] == "State" || Declares(module, [of[0], path[0]]) : !faces.TryGetValue(of[0], out var face) || face is null || Exports(face, [of[1], path[0]]));

    static bool Exports(ModuleInterface face, string[] path) => face.Type(path[0]) switch {
        Ty.Enum e => path.Length == 1 || e.Values.Any(v => v.Name == path[1]),
        Ty.Record r => path.Length == 1 || r.Find(path[1]) >= 0,
        _ => face.Names.Contains(path[0]),
    };

    IEnumerable<string> Near(Place p) => Parameters(p.Item).Select(x => Checker.NameOf(x, 0)).Concat(Members(p.Holder).Concat(Members(p.Item)).Select(m => Checker.NameOf(m, 0))).Concat(Own(p.Module).Select(o => o.Name)).OfType<string>()
        .Concat(Checker.ImportsOf(p.Module).SelectMany(i => faces.GetValueOrDefault(i.Name) is { } face ? face.Names.Select(n => $"{i.Name}.{n}").Append(i.Name) : [i.Name]));

    /// <summary>What is said of an item, a paragraph to a line.</summary>
    internal static string Said(Syntax item) {
        var (tree, text) = (item.Tree, new StringBuilder());
        var lines = Comments(tree, item.First).Where(c => !c.Beside).TakeLast(1).Concat(Comments(tree, item.End).Where(c => c.Beside)).SelectMany(c => c.Lines);
        foreach (var l in lines.Select(l => tree.Source.Slice(new Span(l.Start + 3, l.End)))) {
            text.Append(l.Length == 0 ? "\n\n" : l.StartsWith("    ", StringComparison.Ordinal) ? $"\n{l}" : text.Length == 0 || text[^1] == '\n' ? l.Trim() : $" {l.Trim()}");
        }
        return text.ToString();
    }
}
