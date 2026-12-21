using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>The compiler's modules in Puck (<c>src/compiler</c>) give what the C# front end gives: the same formatted text, and the same messages at the same places.</summary>
static class CompilerLaws {
    /// <summary>What is put into a text to break it.</summary>
    static readonly string[] Odd = ["(", ")", "{", "}", "[", "]", ",", "if", "else", "fn", "let", " = ", ":", "->", "..", "// a\n", "\n", "\n\n\n", "state", "tick", "export", "+", "not", "'", "\"", "1", "x", ".", "&", "?", "match", "for", "in", "script", "wait", "é"];

    public static void Same() => Same(1);

    public static void Same(int seed) {
        static IEnumerable<string> Under(string folder) => Directory.GetFiles(Path.Combine(Paths.Root, folder), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        // The front end in Puck that is compared here is the seed that puckc was built with: it has to be what src/compiler says now.
        Assert.True(Front.Keywords(1).ToHashSet().SetEquals(Parser.Reserved) && Front.Keywords(2).Order().SequenceEqual(Parser.Items.Order()), $"the table of keywords names other words than the C# lists: reserved {string.Join(' ', Front.Keywords(1).Except(Parser.Reserved).Concat(Parser.Reserved.Except(Front.Keywords(1))))}; items {string.Join(' ', Front.Keywords(2).Except(Parser.Items).Concat(Parser.Items.Except(Front.Keywords(2))))}");
        Assert.True(Front.Grown(Paths.Root) == Front.Seed, "src/compiler/seed/front.pir is not what this compiler makes of src/compiler: run `puckc seed` and build again");
        var texts = Under("src").Concat(Under("worlds")).Select(f => (Path: f, Text: File.ReadAllText(f))).ToArray();
        foreach (var (path, text) in texts) {
            Assert.True(Differs(text) is not { } wrong, $"{Path.GetFileName(path)}: {Differs(text)}");
        }
        for (var depth = 165; depth <= 201; depth++) {
            foreach (var (what, text) in Nested(depth)) {
                var differs = Differs(text, formats: false);
                Assert.True(differs is null, $"{depth} nested {what}: {differs}");
            }
        }
        var random = new Random(seed);
        var small = texts.Where(t => t.Text.Length < 9000).ToArray();
        for (var k = 0; k < 1500; k++) {
            var (_, text) = small[random.Next(small.Length)];
            var drawn = k % 2 == 0 ? Spaced(text, random) : Broken(text, random);
            Assert.True(Differs(drawn) is not { } wrong, $"seed {seed}, text {k}: {Differs(drawn)}");
        }
    }

    /// <summary>Texts nested <paramref name="depth"/> deep in each way that the grammar nests: some are the deepest that it takes, and the others get a message.</summary>
    static IEnumerable<(string What, string Text)> Nested(int depth) {
        static string Many(int n, string of) => string.Concat(Enumerable.Repeat(of, n));
        static string Returns(string value) => $"module A\nfn f(x: i32) -> i32 {{\n  return {value}\n}}\n";
        yield return ("brackets", Returns(Many(depth, "(") + "x" + Many(depth, ")")));
        yield return ("calls", Returns(Many(depth, "f(x = ") + "x" + Many(depth, ")")));
        yield return ("products of sums in brackets", Returns(Many(depth, "x + x * (") + "x" + Many(depth, ")")));
        yield return ("signs", Returns(Many(depth, "~") + "x"));
        yield return ("choices", Returns(Many(depth, "if x == 0 then x else ") + "x"));
        yield return ("types", $"module A\nfn f(x: {Many(depth, "[")}u8{Many(depth, "]")}) {{\n}}\n");
        yield return ("blocks", $"module A\nfn f(x: i32) {{\n{Many(depth, "if x == 0 {\n")}{Many(depth, "}\n")}}}\n");
        yield return ("`else if`", $"module A\nfn f(x: i32) {{\n  if x == 0 {{\n  }}{Many(depth, " else if x == 0 {\n  }")}\n}}\n");
        yield return ("lines with a mistake", $"module A\nfn f(x: i32) {{\n{Many(depth, "x ) {\n")}{Many(depth, "}\n")}}}\n");
    }

    /// <summary>The same tokens with other spaces and lines between them, for the formatter.</summary>
    static string Spaced(string text, Random random) => Regex.Replace(text, @"(?<=[,({\[]) ?(?=[a-z0-9])| (?=[a-z(])",
        x => random.Next(12) switch { 0 => "  ", 1 when x.Value == "" => "\n", 2 when x.Value == "" => " ", _ => x.Value });

    /// <summary>A text with up to three places cut out or written into, for the messages.</summary>
    static string Broken(string text, Random random) {
        var made = new StringBuilder(text);
        for (var n = random.Next(1, 4); n > 0; n--) {
            var at = random.Next(made.Length);
            if (random.Next(2) == 0) made.Remove(at, Math.Min(random.Next(1, 8), made.Length - at));
            else made.Insert(at, Odd[random.Next(Odd.Length)]);
        }
        return made.ToString();
    }

    /// <summary>The first difference between the two front ends on a text, or null: in the tokens, the tree and what the checker reads beside it, the mistakes with their words and edits, and the formatted text.</summary>
    /// <param name="formats">Whether to compare the formatted text too. The formatters take less nesting than the parsers.</param>
    static string? Differs(string text, bool formats = true) {
        var source = new Source("x.puck", text);
        var (said, told) = (new Diagnostics(), new Diagnostics());
        var (tree, made) = (Parser.Parse(source, said), Front.Parse(source, told));
        static string? First<T>(string what, IReadOnlyList<T> right, IReadOnlyList<T> got) {
            var at = Enumerable.Range(0, Math.Max(right.Count, got.Count)).FirstOrDefault(i => i >= right.Count || i >= got.Count || !EqualityComparer<T>.Default.Equals(right[i], got[i]), -1);
            return at < 0 ? null : $"{what} {at} is {(at < got.Count ? $"{got[at]}" : "missing")}, and in C# {(at < right.Count ? $"{right[at]}" : "missing")}";
        }
        string Around(int place) => text[Math.Max(0, place - 100)..Math.Min(text.Length, place + 100)].ReplaceLineEndings("\\n");
        if (First("token", tree.Tokens, made.Tokens) is { } token) return token;
        if (First("node", tree.Nodes, made.Nodes) is { } node) return node;
        if (First("child", tree.Children, made.Children) is { } child) return child;
        if (First("lost span", tree.Lost, made.Lost) is { } lost) return lost;
        if (First("muddled span", tree.Muddled, made.Muddled) is { } muddled) return $"{muddled}, around `{Around(tree.Muddled.Concat(made.Muddled).First().Start)}`";
        if (First("doubled token", tree.Doubled.Order().ToList(), made.Doubled.Order().ToList()) is { } doubled) return doubled;
        if (First("compound", tree.Compounds.OrderBy(c => c.Key).ToList(), made.Compounds.OrderBy(c => c.Key).ToList()) is { } compound) return compound;
        if (First("meant keyword", tree.Meant.OrderBy(c => c.Key).ToList(), made.Meant.OrderBy(c => c.Key).ToList()) is { } meant) return meant;
        static string Whole(Diagnostic d) => $"{d.Code} {d.Span.Start}..{d.Span.End} `{d.Message.Problem}` note `{d.Message.Note}` help `{d.Message.Help}` name `{d.Message.Name}` {string.Join(" ", d.Fix.Select(e => $"[{e.Span.Start}..{e.Span.End} `{e.Text}` {e.Trust}]"))}";
        var (own, puck) = (said.All.Select(Whole).ToList(), told.All.Select(Whole).ToList());
        if (First("mistake", own, puck) is { } mistake) {
            var place = said.All.Concat(told.All).Select(d => d.Span.Start).DefaultIfEmpty(0).Min();
            return $"{mistake}, around `{Around(place)}`";
        }
        if (said.Any || !formats) return null;
        var (lines, right) = ((Front.Format(source, new Diagnostics()) ?? "nothing").Split('\n'), Formatter.Format(tree).Split('\n'));
        var at = Enumerable.Range(0, Math.Max(lines.Length, right.Length)).FirstOrDefault(i => lines.ElementAtOrDefault(i) != right.ElementAtOrDefault(i), -1);
        return at < 0 ? null : $"line {at + 1} is `{lines.ElementAtOrDefault(at)}`, and in C# `{right.ElementAtOrDefault(at)}`";
    }
}
