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

    /// <summary>The line and column of a position, both from 1.</summary>
    public (int Line, int Column) Position(int at) {
        var i = Array.BinarySearch(lines, at);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, at - lines[line] + 1);
    }
}

/// <summary>
/// A proposal unless the producer knows the edit preserves meaning. Keeping the
/// author's text inside a new expression does not suffice (consider sat(x)).
/// </summary>
public readonly record struct Edit(Span Span, string Text, bool StandIn = true);

/// <summary>
/// A diagnostic (spec/lang.md): a code (one letter and three digits, or a spec refusal's own code), where, the problem
/// in one sentence, and its fix as data: edits a tool applies, never text to parse.
/// </summary>
public sealed record Diagnostic(string Code, Source Source, Span Span, string Problem, IReadOnlyList<Edit> Fix) {
    /// <summary>Whether any part of this fix needs the author's decision.</summary>
    public bool StandIn => Fix.Any(e => e.StandIn);

    /// <summary>The same mistake's other places, each with its own fix: a name that is not there is one mistake, however often it is said.</summary>
    public IReadOnlyList<Diagnostic> Also { get; init; } = [];
    /// <summary>Whether nothing is wrong: what it names may go, and stops nothing.</summary>
    public bool Remark { get; init; }
    const int Listed = 8;
    /// <summary>The name that is not there, where that is what it says, or the item's name that others take.</summary>
    string? Missing => Code == "N002" && !Problem.Contains(" names a local value ", StringComparison.Ordinal) && !Problem.Contains(" names a parameter", StringComparison.Ordinal) ? Problem : Code is "N001" or "N004" or "N010" or "D002" or "T021" or "T033" or "W004" && string.Concat(Source.Slice(Span).TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.')).Split('.')[^1] is var name
        && (Code is "T033" or "W004" ? Problem.Contains($" has no '{name}'", StringComparison.Ordinal) || Problem.Contains($" has no input '{name}'", StringComparison.Ordinal) : Problem.Contains($"'{name}'", StringComparison.Ordinal) || Problem.Contains($".{name}'", StringComparison.Ordinal)) ? name : null;

    /// <summary>What is wrong once for each mistake. A name that one place misses and another misses too is missed once.</summary>
    public static IEnumerable<Diagnostic> Once(IEnumerable<Diagnostic> all) => all.GroupBy(d => d.Missing ?? (object)d, (_, same) => (Of: same.First(), Others: same.Skip(1).ToList()))
        .Select(g => g.Others.Count == 0 ? g.Of : g.Of with { Also = g.Others });

    public override string ToString() {
        var (line, column) = Source.Position(Span.Start);
        var text = $"{Source.Path}:{line}:{column}: {(Remark ? "remark" : "error")} {Code}: {Problem}";
        if (Also.Count > 0) {
            text += "; also at " + string.Join(", ", Also.Take(Listed).Select(d => d.Source.Position(d.Span.Start) is var (l, c) && d.Source == Source ? $"{l}:{c}" : $"{d.Source.Path}:{l}:{c}")) + (Also.Count > Listed ? $" and {Also.Count - Listed} more" : "");
        }
        return Fix.Count == 0 ? text : text + $"\n  {(StandIn ? "stand-in" : "fix")}: " + string.Join("; ", Fix.Select(Describe));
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
    public bool Full => all.Count == Most;

    /// <summary>Where the old forms of the language go that <c>puckc convert</c> writes anew; null for every other compile, which refuses them.</summary>
    internal Dictionary<(Source Source, Span Of, string Code), Edit[]>? Rewritten { get; init; }

    /// <summary>An old form, whose fix is the new one: refused, or written anew. Either way the code means what it did.</summary>
    internal void Rewrite(string code, Source source, Span span, string problem, params Edit[] fix) {
        if (Rewritten is null) {
            Add(code, source, span, problem, [.. fix.Select(e => e with { StandIn = false })]);
        } else {
            Rewritten[(source, span, code)] = fix;
        }
    }

    /// <summary>What is wrong nowhere and is better written in another way that means the same.</summary>
    internal void Remark(string code, Source source, Span span, string problem, params Edit[] fix) {
        Rewrite(code, source, span, problem, fix);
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

    public void Add(string code, Source source, Span span, string problem, params Edit[] fix) {
        if (all.Count < Most && seen.Add((code, source, span.Start))) {
            all.Add(new Diagnostic(code, source, span, problem, fix));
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
        foreach (var d in diagnostics.SelectMany(d => d.Also.Prepend(d)).Where(d => d.Source == source && d.Fix.Count > 0 && (standIns || !d.StandIn)).OrderBy(d => d.Span.Start)) {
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
            .OrderBy(c => c.Distance).ThenBy(c => c.Name, StringComparer.Ordinal).Select(c => c.Name).FirstOrDefault();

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
