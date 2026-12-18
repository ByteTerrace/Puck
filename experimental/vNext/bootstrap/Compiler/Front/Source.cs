namespace Puck.Compiler;

/// <summary>A stretch of one source file, in UTF-16 units.</summary>
public readonly record struct Span(int Start, int End) {
    public int Length => End - Start;
    public static Span Between(Span a, Span b) => new(Math.Min(a.Start, b.Start), Math.Max(a.End, b.End));
    public static Span At(int position) => new(position, position);
}

/// <summary>A source file: its path as the module names it (relative, <c>/</c>-separated) and its text.</summary>
public sealed class Source {
    /// <summary>The longest source, in characters (design/claude/core.md §10): every stage's memory follows from it.</summary>
    public const int MostCharacters = 1 << 20;

    readonly int[] lines;

    /// <summary>A source over <see cref="MostCharacters"/> is refused here, before anything is made from it.</summary>
    public Source(string path, string text) {
        if (text.Length > MostCharacters) {
            throw new Formats.Refusal("S009", $"'{path}' is {text.Length} characters, and a source is at most {MostCharacters}; split it into modules of their own files");
        }
        Path = path;
        Text = text;
        var starts = new List<int> { 0 };
        for (var i = 0; i < text.Length; i++) {
            if (text[i] == '\n') {
                starts.Add(i + 1);
            }
        }
        lines = [.. starts];
    }

    public string Path { get; }
    public string Text { get; }
    public string Slice(Span s) => Text[s.Start..s.End];

    /// <summary>The line and column of a position, both from 1.</summary>
    public (int Line, int Column) Position(int at) {
        var i = Array.BinarySearch(lines, at);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, at - lines[line] + 1);
    }
}

/// <summary>One replacement a fix makes: <paramref name="Text"/> in place of <paramref name="Span"/>.</summary>
public readonly record struct Edit(Span Span, string Text);

/// <summary>
/// A diagnostic (spec/lang.md): a code (one letter and three digits, or a spec refusal's own code), where, the problem
/// in one sentence, and its fix as data: edits a tool applies, never text to parse.
/// </summary>
public sealed record Diagnostic(string Code, Source Source, Span Span, string Problem, IReadOnlyList<Edit> Fix) {
    public override string ToString() {
        var (line, column) = Source.Position(Span.Start);
        var text = $"{Source.Path}:{line}:{column}: error {Code}: {Problem}";
        return Fix.Count == 0 ? text : text + "\n  fix: " + string.Join("; ", Fix.Select(Describe));
    }

    string Describe(Edit e) {
        var (l1, c1) = Source.Position(e.Span.Start);
        var (l2, c2) = Source.Position(e.Span.End);
        var text = e.Text.ReplaceLineEndings("\\n");
        return e.Span.Length == 0 ? $"insert '{text}' at {l1}:{c1}"
            : e.Text.Length == 0 ? $"remove {l1}:{c1}-{l2}:{c2}"
            : $"replace {l1}:{c1}-{l2}:{c2} with '{text}'";
    }
}

/// <summary>
/// Collects diagnostics, at most one per code and place, and at most <see cref="Most"/>: each may quote the code it
/// replaces, and a reader mends the first ones first.
/// </summary>
public sealed class Diagnostics {
    public const int Most = 200;
    readonly List<Diagnostic> all = [];
    readonly HashSet<(string, Source, int)> seen = [];

    public IReadOnlyList<Diagnostic> All => all;
    public bool Any => all.Count > 0;

    public void Add(string code, Source source, Span span, string problem, params Edit[] fix) {
        if (all.Count < Most && seen.Add((code, source, span.Start))) {
            all.Add(new Diagnostic(code, source, span, problem, fix));
        }
    }

    /// <summary>
    /// Applies the fixes of <paramref name="source"/>'s diagnostics to its text, in order of place; a fix that overlaps
    /// one already taken waits for the next round.
    /// </summary>
    public static string Apply(Source source, IEnumerable<Diagnostic> diagnostics) {
        var taken = new List<Edit>();
        foreach (var d in diagnostics.Where(d => d.Source == source && d.Fix.Count > 0).OrderBy(d => d.Span.Start)) {
            if (d.Fix.All(e => taken.All(t => e.Span.End <= t.Span.Start && e.Span != t.Span || e.Span.Start >= t.Span.End && e.Span != t.Span))) {
                taken.AddRange(d.Fix);
            }
        }
        var text = source.Text;
        foreach (var e in taken.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.End)) {
            text = text[..e.Span.Start] + e.Text + text[e.Span.End..];
        }
        return text;
    }
}

/// <summary>"Did you mean" by edit distance (Levenshtein 1966), as the old front end did it.</summary>
public static class Nearest {
    public static string? To(string name, IEnumerable<string> candidates) =>
        candidates.Select(c => (Name: c, Distance: Distance(name, c)))
            .Where(c => c.Distance <= Math.Max(1, Math.Max(name.Length, c.Name.Length) / 3))
            .OrderBy(c => c.Distance).ThenBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name).FirstOrDefault();

    static int Distance(string a, string b) {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++) {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++) {
                var above = row[j];
                row[j] = Math.Min(Math.Min(above + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }
}
