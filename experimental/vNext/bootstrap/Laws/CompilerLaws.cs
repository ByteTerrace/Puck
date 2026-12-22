using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// The front end that puckc reads with is what <c>src/compiler</c> says now, and it reads every file of the tree and texts drawn from them,
/// whole and broken, without losing or inventing anything.
/// </summary>
static class CompilerLaws {
    /// <summary>What is put into a text to break it.</summary>
    static readonly string[] Odd = ["(", ")", "{", "}", "[", "]", ",", "if", "else", "fn", "let", " = ", ":", "->", "..", "// a\n", "\n", "\n\n\n", "state", "tick", "export", "+", "not", "'", "\"", "1", "x", ".", "&", "?", "match", "for", "in", "script", "wait", "é"];

    public static void Same() => Same(1, 60);

    public static void Same(int seed) => Same(seed, 3000);

    static void Same(int seed, int drawn) {
        static IEnumerable<string> Under(string folder) => Directory.GetFiles(Path.Combine(Paths.Root, folder), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        // The front end in Puck that is compared here is the seed that puckc was built with: it has to be what src/compiler says now.
        var grown = Front.Grown(Paths.Root);
        Assert.True(grown == Front.Seed, "src/compiler/seed/front.pir is not what this compiler makes of src/compiler: run `puckc seed` and build again");
        Assert.True(Front.Asked(grown) == Front.Answers, "src/compiler/seed/front.cycles is not what the search for cycles answers while the seed's code is made: run `puckc seed` and build again");
        var texts = Under("src").Concat(Under("worlds")).Select(f => (Path: f, Text: File.ReadAllText(f))).ToArray();
        foreach (var (path, text) in texts) {
            Assert.True(Differs(text, written: true) is not { } wrong, $"{Path.GetFileName(path)}: {Differs(text, written: true)}");
        }
        for (var depth = 165; depth <= 201; depth += drawn < 1000 ? 4 : 1) {
            foreach (var (what, text) in Nested(depth)) {
                var differs = Differs(text, formats: false);
                Assert.True(differs is null, $"{depth} nested {what}: {differs}");
            }
        }
        var random = new Random(seed);
        var small = texts.Where(t => t.Text.Length < 9000).ToArray();
        for (var k = 0; k < drawn; k++) {
            var (_, text) = small[random.Next(small.Length)];
            var other = k % 2 == 0 ? Spaced(text, random) : Broken(text, random);
            Assert.True(Differs(other) is not { } wrong, $"seed {seed}, text {k}: {Differs(other)}");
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

    /// <summary>
    /// What is wrong with the front end's reading of a text, or null. With no second front end to hold it against, these are the things that
    /// another way gives: the tree's tokens with their trivia are the text again; a mistake has words, and its span and edits lie in the text;
    /// a text without a mistake has a formatted form, which formatted once more is itself and has the same tokens.
    /// </summary>
    /// <param name="formats">Whether to format too. The formatter takes less nesting than the parser.</param>
    /// <param name="written">Whether the text is a file of the tree, which is its own formatted form.</param>
    static string? Differs(string text, bool formats = true, bool written = false) {
        var source = new Source("x.puck", text);
        var told = new Diagnostics();
        var tree = Front.Parse(source, told);
        if (tree.ToText() != text) return "the tokens of the tree do not give the text back";
        foreach (var d in told.All) {
            if (d.Message.Problem.Length < 8 || d.Message.Problem == d.Code) return $"{d.Code} at {d.Span.Start} has no words: `{d.Message.Problem}`";
            if (d.Span.Start < 0 || d.Span.End > text.Length || d.Span.Start > d.Span.End) return $"{d.Code} lies outside the text at {d.Span.Start}..{d.Span.End}";
            if (d.Fix.Any(e => e.Span.Start < 0 || e.Span.End > text.Length || e.Span.Start > e.Span.End)) return $"an edit of {d.Code} at {d.Span.Start} lies outside the text";
        }
        if (told.Any || !formats) return null;
        if (Front.Format(source, new Diagnostics()) is not { } formatted) return "a text without a mistake has no formatted form";
        if (written && formatted != text) {
            var (lines, right) = (formatted.Split('\n'), text.Split('\n'));
            var at = Enumerable.Range(0, Math.Max(lines.Length, right.Length)).First(i => lines.ElementAtOrDefault(i) != right.ElementAtOrDefault(i));
            return $"line {at + 1} is formatted as `{lines.ElementAtOrDefault(at)}`, and the file has `{right.ElementAtOrDefault(at)}`";
        }
        var again = new Diagnostics();
        var second = Front.Format(new Source("x.puck", formatted), again);
        if (second != formatted) return again.Any ? $"the formatted text has a mistake: {again.All[0].Code} `{again.All[0].Problem}`" : "the formatted text formats to another text";
        return null;
    }
}
