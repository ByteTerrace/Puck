namespace Puck.Compiler;

/// <summary>A stretch of one source file, in UTF-16 units.</summary>
public readonly record struct Span(int Start, int End) {
    public int Length => End - Start;
    public static Span Between(Span a, Span b) => new(Math.Min(a.Start, b.Start), Math.Max(a.End, b.End));
    public static Span At(int position) => new(position, position);
}

/// <summary>A source file: its path as the module names it (relative, <c>/</c>-separated) and its text. Two that say the same are the same one.</summary>
public sealed class Source : IEquatable<Source> {
    /// <summary>The longest source, in characters: every stage's memory follows from it.</summary>
    public const int MostCharacters = 1 << 20;

    readonly int[] lines;

    internal static void CheckLength(string path, int length) {
        if (length > MostCharacters) {
            throw new Formats.Refusal("S009", $"'{path}' exceeds the limit of {MostCharacters} characters per source; split it into modules of their own files");
        }
    }

    public Source(string path, string text) {
        CheckLength(path, text.Length);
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
    /// <summary>Whether it is one of the language's own modules (src/std).</summary>
    public bool Standard { get; init; }
    public string Text { get; }
    public string Slice(Span s) => Text[s.Start..s.End];

    public bool Equals(Source? other) => ReferenceEquals(this, other) || other is not null && Path == other.Path && Standard == other.Standard && Text == other.Text;
    public override bool Equals(object? other) => Equals(other as Source);
    public override int GetHashCode() => HashCode.Combine(Path, Text.Length);
    public static bool operator ==(Source? a, Source? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(Source? a, Source? b) => !(a == b);

    /// <summary>The position at which a line, counted from 1, starts.</summary>
    public int StartOf(int line) => lines[line - 1];
    /// <summary>The text of a line, counted from 1, without its end.</summary>
    public string Line(int line) => Text[lines[line - 1]..(line < lines.Length ? lines[line] - 1 : Text.Length)].TrimEnd('\r');

    /// <summary>The line and column of a position, both from 1.</summary>
    public (int Line, int Column) Position(int at) {
        var i = Array.BinarySearch(lines, at);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, at - lines[line] + 1);
    }
}

/// <summary>How far the author of a message vouches for an edit.</summary>
public enum Trust {
    /// <summary>The edit only makes the program check, for example by writing 0 for a value that only the author knows. It is never shown to a person.</summary>
    Placeholder,
    /// <summary>The edit is probably what was meant, and changes what the program does.</summary>
    Suggestion,
    /// <summary>The edit keeps the meaning of the program, so <c>--fix</c> applies it.</summary>
    Fix,
}

/// <summary>Replaces a span with a text.</summary>
public readonly record struct Edit(Span Span, string Text, Trust Trust = Trust.Suggestion);

/// <summary>What a diagnostic says. A string converts to a message that has only a problem.</summary>
/// <param name="Problem">What is wrong at the span, in one line without a final period.</param>
public sealed record Message(string Problem) {
    /// <summary>The fact or the rule behind the problem, if the first line does not say it.</summary>
    public string? Note { get; init; }
    /// <summary>What the author can do.</summary>
    public string? Help { get; init; }
    /// <summary>The name that cannot be found or is taken. Diagnostics with the same name are one mistake and are reported once.</summary>
    public string? Name { get; init; }
    /// <summary>The type in which a member called <see cref="Name"/> was looked for.</summary>
    public string? Owner { get; init; }
    /// <summary>Other places in the same source that explain the problem, each with its label, such as "declared here".</summary>
    public IReadOnlyList<(Span Span, string Label)> Places { get; init; } = [];
    /// <summary>In a generic function: the type parameter and the types that have the problem. For <c>All</c> of them the message is worded for the first.</summary>
    public (string Parameter, IReadOnlyList<string> Types, bool All)? For { get; init; }

    public static implicit operator Message(string problem) => new(problem);
}

/// <summary>
/// One mistake in a source (spec/lang.md): its code, its span, what it says, and the edits that a tool can apply.
/// </summary>
public sealed record Diagnostic(string Code, Source Source, Span Span, Message Message, IReadOnlyList<Edit> Fix) {
    public string Problem => Message.Problem;

    /// <summary>The least that any of the edits is trusted.</summary>
    public Trust Trust => Fix.Count == 0 ? Trust.Placeholder : Fix.Min(e => e.Trust);

    /// <summary>The same mistake's other places, each with its own edits.</summary>
    public IReadOnlyList<Diagnostic> Also { get; init; } = [];
    /// <summary>Whether the diagnostic is information, which does not fail a check.</summary>
    public bool Remark { get; init; }
    const int Listed = 8;

    /// <summary>Reports each mistake once: diagnostics about the same name are joined to the first of them.</summary>
    public static IEnumerable<Diagnostic> Once(IEnumerable<Diagnostic> all) => all.GroupBy(d => d.Message.Name is { } name ? (d.Code == "N002", name) : (object)d, (_, same) => (Of: same.First(), Others: same.Skip(1).ToList()))
        .Select(g => g.Others.Count == 0 ? g.Of : g.Of with { Also = g.Others });

    /// <summary>The diagnostic as a terminal shows it. The first line has the form that editors recognize, <c>path:line:column: error CODE: problem</c>.</summary>
    public override string ToString() {
        var (line, column) = Source.Position(Span.Start);
        var text = new System.Text.StringBuilder($"{Source.Path}:{line}:{column}: {(Remark ? "info" : "error")} {Code}: {Problem}");
        Excerpt.Show(text, Source, Span);
        foreach (var (span, label) in Message.Places) {
            var (l, c) = Source.Position(span.Start);
            text.Append($"\n  {l}:{c}: {label}");
            Excerpt.Show(text, Source, span);
        }
        if (Message.For is { } of) {
            text.Append(of.All ? $"\n  note: Every type that `{of.Parameter}` can be has this problem. It is shown for `{of.Types[0]}`." : $"\n  note: This happens where `{of.Parameter}` is {string.Join(", ", of.Types.Select(t => $"`{t}`"))}.");
        }
        if (Message.Note is { } note) {
            text.Append($"\n  note: {note}");
        }
        if (Also.Count > 0) {
            text.Append("\n  note: Also at ").AppendJoin(", ", Also.Take(Listed).Select(d => d.Source.Position(d.Span.Start) is var (l, c) && d.Source == Source ? $"{l}:{c}" : $"{d.Source.Path}:{l}:{c}")).Append(Also.Count > Listed ? $" and {Also.Count - Listed} more" : "");
        }
        if (Message.Help is { } help) {
            text.Append($"\n  help: {help}");
        }
        if (Trust != Trust.Placeholder) {
            text.Append($"\n  {(Trust == Trust.Fix ? "fix" : "suggestion")}:");
            Excerpt.Show(text, Source, Fix);
        }
        return $"{text}";
    }
}

/// <summary>Lines of a source as a message shows them, with their numbers.</summary>
static class Excerpt {
    const int MostLines = 6, Columns = 120;

    /// <summary>Appends the first line of a span and marks the span under it.</summary>
    public static void Show(System.Text.StringBuilder to, Source source, Span span) {
        var (line, column) = source.Position(span.Start);
        var text = source.Line(line);
        var length = Math.Max(1, Math.Min(span.Length, text.Length - column + 1));
        var from = Start(text, column - 1, length);
        to.Append($"\n{line,5} | {Cut(text, from)}\n      | {new string(' ', column - 1 - from + (from > 0 ? 1 : 0))}{new string('^', Math.Min(length, Columns))}");
    }

    /// <summary>Appends the lines that the edits change, as they are afterwards.</summary>
    public static void Show(System.Text.StringBuilder to, Source source, IReadOnlyList<Edit> edits) {
        var (first, last) = (source.Position(edits.Min(e => e.Span.Start)).Line, source.Position(edits.Max(e => e.Span.End)).Line);
        if (last - first >= MostLines) {
            foreach (var e in edits) {
                var (l, c) = source.Position(e.Span.Start);
                to.Append(e.Text.Length == 0 ? $"\n    remove `{source.Slice(e.Span).Split('\n')[0]}` at {l}:{c}" : $"\n    write `{e.Text.Trim()}` at {l}:{c}");
            }
            return;
        }
        var (start, end) = (source.StartOf(first), source.StartOf(last) + source.Line(last).Length);
        var text = source.Text[start..end];
        foreach (var e in edits.OrderByDescending(e => e.Span.Start).ThenByDescending(e => e.Span.End)) {
            text = text[..(e.Span.Start - start)] + e.Text + text[(e.Span.End - start)..];
        }
        var changed = edits.Min(e => e.Span.Start) - start;
        foreach (var (line, i) in text.ReplaceLineEndings("\n").Split('\n').Select((l, i) => (l, i)).Where(l => l.l.Trim().Length > 0).Take(MostLines)) {
            to.Append($"\n{first + i,5} | {Cut(line, i == 0 ? Start(line, Math.Min(changed, line.Length), 1) : 0)}");
        }
    }

    /// <summary>Where the part of a long line begins that shows the column.</summary>
    static int Start(string line, int column, int length) => line.Length <= Columns || column + length <= Columns ? 0 : Math.Max(0, Math.Min(column - Columns / 3, line.Length - Columns));
    static string Cut(string line, int from) => ((from > 0 ? "…" : "") + (line.Length - from > Columns ? line.Substring(from, Columns) + "…" : line[from..])).Replace('\t', ' ').TrimEnd();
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
    public bool Full => all.Count == Most;

    /// <summary>Where the old forms of the language go that <c>puckc convert</c> writes anew; null for every other compile, which refuses them.</summary>
    internal Dictionary<(Source Source, Span Of, string Code), Edit[]>? Rewritten { get; init; }

    /// <summary>An old form, whose fix is the new one: refused, or written anew. Either way the code means what it did.</summary>
    internal void Rewrite(string code, Source source, Span span, Message message, params Edit[] fix) {
        if (Rewritten is null) {
            Add(code, source, span, message, [.. fix.Select(e => e with { Trust = Trust.Fix })]);
        } else {
            Rewritten[(source, span, code)] = fix;
        }
    }

    /// <summary>What is wrong nowhere and is better written in another way that means the same.</summary>
    internal void Remark(string code, Source source, Span span, Message message, params Edit[] fix) {
        Rewrite(code, source, span, message, fix);
        if (Rewritten is null && all.Count > 0 && all[^1] is { } last && last.Code == code && last.Span == span) {
            all[^1] = last with { Remark = true };
        }
    }

    internal void AddRange(IReadOnlyList<Diagnostic> found) {
        foreach (var d in found) {
            if (Full) {
                break;
            }
            if (seen.Add((d.Code, d.Source, d.Span.Start))) {
                all.Add(d);
            }
        }
    }

    public void Add(string code, Source source, Span span, Message message, params Edit[] fix) {
        if (all.Count < Most && seen.Add((code, source, span.Start))) {
            all.Add(new Diagnostic(code, source, span, message, fix));
        }
    }

    /// <summary>Takes back what another says better.</summary>
    public void Retract(string code, Source source, Span span) {
        if (all.RemoveAll(d => d.Code == code && d.Source == source && d.Span == span) > 0) {
            seen.Remove((code, source, span.Start));
        }
    }

    /// <summary>
    /// Applies the fixes of <paramref name="source"/>'s diagnostics to its text, in order of place; a fix that overlaps
    /// one already taken waits for the next round. Without <paramref name="standIns"/> only
    /// meaning-preserving edits apply.
    /// </summary>
    public static string Apply(Source source, IEnumerable<Diagnostic> diagnostics, bool standIns = true) {
        var taken = new List<Edit>();
        foreach (var d in diagnostics.SelectMany(d => d.Also.Prepend(d)).Where(d => d.Source == source && d.Fix.Count > 0 && (standIns || d.Trust == Trust.Fix)).OrderBy(d => d.Span.Start)) {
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

/// <summary>"Did you mean" by edit distance, two letters swapped counting as one slip (Damerau 1964).</summary>
public static class Nearest {
    /// <summary>What other languages, and this one once, call what has one name here. No slip of a letter leads from one to the other.</summary>
    static readonly Dictionary<string, string> Habits = new(StringComparer.Ordinal) {
        ["int"] = "i32", ["uint"] = "u32", ["byte"] = "u8", ["float"] = "fixed64", ["fixed"] = "fixed64", ["f32"] = "float32", ["wide"] = "fixed64", ["narrow"] = "fixed32",
        ["vec2"] = "fixed64x2", ["vec3"] = "fixed64x3", ["vec4"] = "fixed64x4", ["f32x2"] = "float32x2", ["f32x3"] = "float32x3", ["f32x4"] = "float32x4",
    };

    public static string? To(string name, IEnumerable<string> candidates) => Habits.TryGetValue(name, out var ours) && candidates.Contains(ours) ? ours
        : candidates.Select(c => (Name: c, Distance: Distance(name, c)))
            .Where(c => c.Distance <= Math.Max(1, Math.Max(name.Length, c.Name.Length) / 3))
            .OrderBy(c => c.Distance).ThenByDescending(c => c.Name.Zip(name).TakeWhile(p => p.First == p.Second).Count()).ThenBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name).FirstOrDefault();

    static int Distance(string a, string b) {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) {
            for (var j = 0; j <= b.Length; j++) {
                d[i, j] = i == 0 || j == 0 ? i + j : Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) {
                    d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
                }
            }
        }
        return d[a.Length, b.Length];
    }
}
