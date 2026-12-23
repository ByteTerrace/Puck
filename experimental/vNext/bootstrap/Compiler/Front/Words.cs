using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>Checks comments: where <c>///</c> may stand, and that each link <c>[Module.name]</c> leads to a declaration (see <c>spec/lang.md</c>, "Documentation").</summary>
/// <remarks>Checked independently of build keys so editing comments does not invalidate compiled products.</remarks>
public sealed partial class Words {
    readonly Tree tree;
    readonly Func<string, Syntax?> modules;
    readonly IEnumerable<string> names;
    readonly Diagnostics diagnostics;
    readonly Action<Syntax, Reference>? mention;
    /// <summary>What <c>///</c> may document, by the index of its first token and of its last.</summary>
    readonly Dictionary<int, Syntax> above = [], beside = [];

    /// <summary>Checks the comments of <paramref name="tree"/> outside regions affected by parser recovery.</summary>
    /// <param name="modules">Finds a module or an interface by its name, also one that the program does not hold.</param>
    /// <param name="names">The names that a module may have, to suggest one.</param>
    /// <param name="mention">Receives the module around each name in a link, and what it refers to.</param>
    public static void Check(Tree tree, Func<string, Syntax?> modules, IEnumerable<string> names, Diagnostics diagnostics, Action<Syntax, Reference>? mention = null) {
        new Words(tree, modules, names, diagnostics, mention).Check();
        Shorter(tree, diagnostics);
    }

    /// <summary>Remarks on <c>all(a == b)</c> and <c>any(a != b)</c>, which say what <c>a == b</c> and <c>a != b</c> say by themselves.</summary>
    static void Shorter(Tree tree, Diagnostics diagnostics) {
        if (tree.Lost.Count > 0) return;
        var places = new List<(Span At, string Word, string Sign, Edit Fix)>();
        foreach (var call in Parts(tree.Root).Where(n => n.Kind == SyntaxKind.Invoke)) {
            if (call.Nodes is not [{ Kind: SyntaxKind.Name, Text: "all" or "any" } name, ..]
                || call.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument).ToList() is not [var arg] || arg.Token(TokenKind.Assign) is not null
                || arg.Nodes[^1] is not { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } asked
                || op.Kind != (name.Text == "all" ? TokenKind.Equal : TokenKind.NotEqual)
                || tree.Root.Nodes.SelectMany(m => m.Nodes).Any(f => f.Kind == SyntaxKind.Function && f.Declared is { } own && f.TextOf(own) == name.Text)) {
                continue;
            }
            // Comparisons do not chain, so one that is compared itself keeps parentheses.
            var chained = call.First > 0 && Compares(tree.TokenKindAt(call.First - 1)) || call.End < tree.TokenCount && Compares(tree.TokenKindAt(call.End));
            var (sign, other) = name.Text == "all" ? ("==", "!=") : ("!=", "==");
            // `not all(a == b)` is `a != b`.
            var turned = call.First > 0 && tree.Source.Slice(tree.TokenAt(call.First - 1).Span) is "not" ? tree.TokenAt(call.First - 1).Start : (int?)null;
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
        static bool Compares(TokenKind k) => k is TokenKind.Equal or TokenKind.NotEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual;
    }

    Words(Tree tree, Func<string, Syntax?> modules, IEnumerable<string> names, Diagnostics diagnostics, Action<Syntax, Reference>? mention) {
        (this.tree, this.modules, this.names, this.diagnostics, this.mention) = (tree, modules, names, diagnostics, mention);
        foreach (var top in tree.Root.Nodes) {
            if (top.Kind is SyntaxKind.Module or SyntaxKind.Interface) {
                above[top.First] = beside[AfterHead(top) - 1] = top;
            }
            foreach (var n in Seen(top).SelectMany(item => Members(item).Append(item))) above[n.First] = beside[n.End - 1] = n;
        }
    }

    /// <summary>Returns the externally visible items of a module, interface, or world.</summary>
    internal static IEnumerable<Syntax> Seen(Syntax top) => top.Nodes.Where(n => top.Kind switch {
        SyntaxKind.Module => n.Exported, SyntaxKind.Interface => n.Kind == SyntaxKind.InterfaceFunction, _ => n.Kind == SyntaxKind.Export,
    });

    internal static IEnumerable<Syntax> Members(Syntax item) => item.Kind is SyntaxKind.Struct or SyntaxKind.Enum or SyntaxKind.State ? item.Nodes.Where(n => n.Kind is SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Field) : [];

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

    /// <summary>The code of a remark that waits until the program has no error, since what starts the script may stand there.</summary>
    internal const string Unstarted = "E018";

    /// <summary>Remarks on a script that its module never starts. Unlike a `tick`, it does nothing by itself, and only code of its module or, if it is exported, a world that asks can start it.</summary>
    void Idle() {
        if (tree.Lost.Count > 0) return;
        foreach (var module in tree.Root.Nodes.Where(n => n.Kind == SyntaxKind.Module)) {
            foreach (var script in module.All(SyntaxKind.Script).Where(s => !s.Exported && s.Declared is not null)) {
                var (at, name) = (script.Declared!.Value.Span, script.TextOf(script.Declared.Value));
                var started = false;
                for (var i = 0; i + 1 < tree.TokenCount && !started; i++) {
                    var token = tree.TokenAt(i);
                    started = token.Kind == TokenKind.Name && tree.TokenAt(i + 1).Kind == TokenKind.OpenParen && module.Span.Start <= token.Start && token.Start < module.Span.End
                        && (token.Start < script.Span.Start || token.Start >= script.Span.End) && tree.Source.Slice(token.Span) == name;
                }
                if (started) continue;
                diagnostics.Remark(Unstarted, tree.Source, at, new($"Nothing starts script `{name}`") {
                    Note = "A script runs only after something in its module starts it.",
                    Help = script.ScriptOwner() is not null ? $"Start it for one element or member, as in `cars[i].{name}(...)`." : $"Start it in `begin`, or in `tick` with `if not {name}.running {{ {name}({(script.Child(SyntaxKind.Parameters)?.Nodes.Count > 0 ? "..." : "")}) }}`.",
                });
            }
        }
    }

    void Check() {
        Idle();
        var documented = tree.Source.Text.Contains("///", StringComparison.Ordinal);
        for (var i = 0; i < tree.TokenCount; i++) {
            var token = tree.TokenAt(i);
            if (token.Trivia < 3) {
                continue;
            }
            foreach (var (aside, lines) in documented ? Comments(tree, i) : []) {
                if ((aside ? beside : above).ContainsKey(aside ? i - 1 : i)) {
                    continue;
                }
                // Skip doc checks in regions where parser recovery lost track of enclosing items.
                if (tree.Lost.Count > 0 && Lost(tree.Root.Nodes.SelectMany(n => n.Nodes).Select(n => n.Span).Append(lines[0]).First(s => s.Start <= lines[0].Start && lines[0].Start <= s.End))) {
                    continue;
                }
                diagnostics.Remark("D001", tree.Source, new Span(lines[0].Start, lines[^1].End), new("Doc comment `///` does not document an export, module, interface, or member") { Help = "Use `//` for implementation comments." },
                    [.. lines.Select(l => new Edit(new Span(l.Start, l.Start + 3), "//", Trust.Fix))]);
            }
            // What parser recovery lost, no link can find.
            if (tree.Lost.Count == 0 && tree.Source.Text.AsSpan(token.Start - token.Trivia, token.Trivia) is var trivia && trivia.IndexOfAny('[', '_') >= 0) {
                Read(i, $"{trivia}", token.Start - token.Trivia);
            }
        }
    }

    // Code in backticks, which may go on in the next line of the comment, the code of an indented block and what a case says are no prose.
    [GeneratedRegex(@"`(?:[^`\n]|\n[ \t]*//)*`|///    .*|// says [A-Z][0-9]{3}\b.*|\[(?<link>[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\](?!\()|(?<![\w/:.`-])(?<bare>(?:[A-Za-z_]\w*\.)*[A-Za-z]\w*_\w+)(?![\w/`])")]
    private static partial Regex Marked();

    /// <summary>Follows the links in the comments before token <paramref name="i"/>, and finds names in <c>///</c> that only an underscore shows to be code.</summary>
    void Read(int i, string comments, int start) {
        foreach (Match m in Marked().Matches(comments)) {
            // A comment on the line of the token before speaks of that one.
            var token = i > 0 && !comments.AsSpan(0, m.Index).Contains('\n') ? i - 1 : i;
            if (m.Groups["link"] is { Success: true } link) {
                Follow(token, link.Value, start + link.Index);
            } else if (m.Groups["bare"] is { Success: true } bare && bare.Value.Any(char.IsAsciiLetterLower) && comments[(comments.LastIndexOf('\n', m.Index) + 1)..m.Index].TrimStart().StartsWith("///")) {
                var (name, at) = (bare.Value, new Span(start + bare.Index, start + bare.Index + bare.Length));
                var (known, word) = (Led(token, name, at.Start, null, out _, out _), Tokens.Language.Contains(name));
                diagnostics.Add("D003", tree.Source, at, new($"Possible code identifier `{name}` lacks brackets or backticks in doc comment") {
                    Help = known ? $"Write `[{name}]`, a link that the compiler checks." : word ? $"Wrap `{name}` in backticks." : $"Wrap `{name}` in backticks if it is code, or write it in plain words.",
                }, new Edit(at, known ? $"[{name}]" : word ? $"`{name}`" : name.Replace('_', ' '), known || word ? Trust.Fix : Trust.Suggestion));
            }
        }
    }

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
