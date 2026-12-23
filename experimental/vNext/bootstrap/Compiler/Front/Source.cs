namespace Puck.Compiler;

/// <summary>A half-open range of one source file, measured in UTF-16 code units.</summary>
public readonly record struct Span(int Start, int End) {
    public int Length => End - Start;
    public static Span Between(Span a, Span b) => new(Math.Min(a.Start, b.Start), Math.Max(a.End, b.End));
    public static Span At(int position) => new(position, position);
}

/// <summary>A source file identified by its relative, <c>/</c>-separated path, standard-library flag, and text.</summary>
public sealed class Source : IEquatable<Source> {
    /// <summary>Maximum source length in UTF-16 code units.</summary>
    public const int MostCharacters = 1 << 20;

    readonly int[] lines;

    internal static void CheckLength(string path, int length) {
        if (length > MostCharacters) {
            throw new Formats.Refusal("S009", $"Source file `{path}` exceeds the {MostCharacters} UTF-16 code unit limit");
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
    /// <summary>The file on disk from which the text was read, or null.</summary>
    public string? File { get; init; }
    /// <summary>The path for a person or an editor to open from the working directory. <see cref="Path"/> starts at the folder that all files of the program share.</summary>
    public string Shown => File is null ? Path : ToOpen(File);
    /// <summary>The path from the working directory to a file, or the whole path if that is shorter.</summary>
    internal static string ToOpen(string file) {
        var (here, whole) = (System.IO.Path.GetRelativePath(Environment.CurrentDirectory, file), System.IO.Path.GetFullPath(file));
        return (here.Length <= whole.Length ? here : whole).Replace('\\', '/');
    }
    /// <summary>Gets whether this file is a standard-library module under <c>src/std</c>.</summary>
    public bool Standard { get; init; }
    internal Source WithText(string text) => text == Text ? this : new Source(Path, text) { Standard = Standard, File = File };
    public string Text { get; }
    public string Slice(Span s) => Text[s.Start..s.End];

    public bool Equals(Source? other) => ReferenceEquals(this, other) || other is not null && Path == other.Path && Standard == other.Standard && Text == other.Text;
    public override bool Equals(object? other) => Equals(other as Source);
    public override int GetHashCode() => HashCode.Combine(Path, Text.Length);
    public static bool operator ==(Source? a, Source? b) => a is null ? b is null : a.Equals(b);
    public static bool operator !=(Source? a, Source? b) => !(a == b);

    /// <summary>Returns the UTF-16 offset where 1-based <paramref name="line"/> begins.</summary>
    public int StartOf(int line) => lines[line - 1];
    /// <summary>Returns the text of 1-based <paramref name="line"/> without its line ending.</summary>
    public string Line(int line) => Text[lines[line - 1]..(line < lines.Length ? lines[line] - 1 : Text.Length)].TrimEnd('\r');

    /// <summary>Returns the 1-based line and column of UTF-16 offset <paramref name="at"/>.</summary>
    public (int Line, int Column) Position(int at) {
        var i = Array.BinarySearch(lines, at);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, at - lines[line] + 1);
    }
}

/// <summary>Specifies how strongly a diagnostic vouches for an edit.</summary>
public enum Trust {
    /// <summary>A tentative edit shown only in JSON, never applied by <c>--fix</c>.</summary>
    Placeholder,
    /// <summary>Likely intent. The edit may change behavior.</summary>
    Suggestion,
    /// <summary>Meaning-preserving edit eligible for <c>--fix</c>.</summary>
    Fix,
}

/// <summary>Replaces <paramref name="Span"/> with <paramref name="Text"/> at the given confidence level.</summary>
public readonly record struct Edit(Span Span, string Text, Trust Trust = Trust.Suggestion);

/// <summary>Structured text for a diagnostic. A string implicitly converts to a <see cref="Message"/> with only <paramref name="Problem"/>.</summary>
/// <param name="Problem">Single-line summary of the error at the primary span, without a final period.</param>
public sealed record Message(string Problem) {
    /// <summary>Evidence, governing rule, or consequence behind the problem.</summary>
    public string? Note { get; init; }
    /// <summary>Recommended action or choice for the author.</summary>
    public string? Help { get; init; }
    /// <summary>Missing or duplicate identifier used to group related diagnostics into one report.</summary>
    public string? Name { get; init; }
    /// <summary>The type in which a member called <see cref="Name"/> was looked for.</summary>
    public string? Owner { get; init; }
    /// <summary>Additional labeled spans in the same source file, such as <c>declared here</c>.</summary>
    public IReadOnlyList<(Span Span, string Label)> Places { get; init; } = [];
    /// <summary>In a generic function, names the type parameter and failing types; when <c>All</c> is true, the message uses the first type.</summary>
    public (string Parameter, IReadOnlyList<string> Types, bool All)? For { get; init; }

    /// <summary>Gets an unverified note, help, and edit set that the session displays only if the edited source passes checking.</summary>
    internal (string Note, string Help, IReadOnlyList<Edit> Edits)? Untried { get; init; }

    public static implicit operator Message(string problem) => new(problem);
}

/// <summary>Represents a diagnostic in a source file with its code, span, message, and optional edits.</summary>
public sealed record Diagnostic(string Code, Source Source, Span Span, Message Message, IReadOnlyList<Edit> Fix) {
    public string Problem => Message.Problem;

    /// <summary>Gets the lowest <see cref="Compiler.Trust"/> level among <see cref="Fix"/>, or <see cref="Trust.Placeholder"/> if empty.</summary>
    public Trust Trust => Fix.Count == 0 ? Trust.Placeholder : Fix.Min(e => e.Trust);

    /// <summary>Gets other occurrences grouped under this diagnostic, each with its own edits.</summary>
    public IReadOnlyList<Diagnostic> Also { get; init; } = [];
    /// <summary>Gets whether this diagnostic is informational and does not fail a check.</summary>
    public bool Remark { get; init; }
    const int Listed = 8;

    /// <summary>Groups diagnostics by <see cref="Message.Name"/>, keeping <c>N002</c> separate.</summary>
    public static IEnumerable<Diagnostic> Once(IEnumerable<Diagnostic> all) => all.GroupBy(d => d.Message.Name is { } name ? (d.Code == "N002", name) : (object)d, (_, same) => (Of: same.First(), Others: same.Skip(1).ToList()))
        .Select(g => g.Others.Count == 0 ? g.Of : g.Of with { Also = g.Others });

    /// <summary>Formats terminal output starting with <c>path:line:column: error CODE: problem</c> or its <c>info</c> equivalent.</summary>
    public override string ToString() {
        var (line, column) = Source.Position(Span.Start);
        var text = new System.Text.StringBuilder($"{Source.Shown}:{line}:{column}: {(Remark ? "info" : "error")} {Code}: {Problem}");
        Excerpt.Show(text, Source, Span);
        foreach (var (span, label) in Message.Places) {
            var (l, c) = Source.Position(span.Start);
            text.Append($"\n  {l}:{c}: {label}");
            Excerpt.Show(text, Source, span);
        }
        if (Message.For is { } of) {
            text.Append(of.All ? $"\n  note: Every type allowed for `{of.Parameter}` has this problem; shown for `{of.Types[0]}`." : $"\n  note: Occurs when `{of.Parameter}` is {string.Join(", ", of.Types.Select(t => $"`{t}`"))}.");
        }
        if (Message.Note is { } note) {
            text.Append($"\n  note: {note}");
        }
        if (Also.Count > 0) {
            text.Append("\n  note: Also at ").AppendJoin(", ", Also.Take(Listed).Select(d => d.Source.Position(d.Span.Start) is var (l, c) && d.Source == Source ? $"{l}:{c}" : $"{d.Source.Shown}:{l}:{c}")).Append(Also.Count > Listed ? $" and {Also.Count - Listed} more" : "");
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

/// <summary>Formats numbered source excerpts and edit previews for diagnostics.</summary>
static class Excerpt {
    const int MostLines = 6, Columns = 120;

    /// <summary>Appends the first line of <paramref name="span"/> with caret markers underneath.</summary>
    public static void Show(System.Text.StringBuilder to, Source source, Span span) {
        var (line, column) = source.Position(span.Start);
        var text = source.Line(line);
        var length = Math.Max(1, Math.Min(span.Length, text.Length - column + 1));
        var from = Start(text, column - 1, length);
        to.Append($"\n{line,5} | {Cut(text, from)}\n      | {new string(' ', column - 1 - from + (from > 0 ? 1 : 0))}{new string('^', Math.Min(length, Columns))}");
    }

    /// <summary>Previews up to six nonblank lines after editing, or lists edits spanning more than six source lines.</summary>
    public static void Show(System.Text.StringBuilder to, Source source, IReadOnlyList<Edit> edits) {
        var (first, last) = (source.Position(edits.Min(e => e.Span.Start)).Line, source.Position(edits.Max(e => e.Span.End)).Line);
        if (last - first >= MostLines || edits is [{ Text.Length: 0 }] && source.Line(first).Trim() == source.Slice(edits[0].Span).Trim()) {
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

    /// <summary>Returns the start offset within a long line so <paramref name="column"/> stays visible.</summary>
    static int Start(string line, int column, int length) => line.Length <= Columns || column + length <= Columns ? 0 : Math.Max(0, Math.Min(column - Columns / 3, line.Length - Columns));
    static string Cut(string line, int from) => ((from > 0 ? "…" : "") + (line.Length - from > Columns ? line.Substring(from, Columns) + "…" : line[from..])).Replace('\t', ' ').TrimEnd();
}

/// <summary>Deduplicates by code, source and start offset. Caps reports at <see cref="Most"/> because each can quote source text.</summary>
public sealed class Diagnostics {
    public const int Most = 200;
    readonly List<Diagnostic> all = [];
    readonly HashSet<(string, Source, int)> seen = [];

    public IReadOnlyList<Diagnostic> All => all;
    public bool Any => all.Count > 0;
    public bool Full => all.Count == Most;

    internal void Fix(string code, Source source, Span span, Message message, params Edit[] fix) =>
        Add(code, source, span, message, [.. fix.Select(e => e with { Trust = Trust.Fix })]);

    internal void Remark(string code, Source source, Span span, Message message, params Edit[] fix) =>
        AddRange([new Diagnostic(code, source, span, message, fix) { Remark = true }]);

    /// <summary>All but the ones with <paramref name="code"/>.</summary>
    internal Diagnostics Without(string code) {
        var others = new Diagnostics();
        others.AddRange([.. all.Where(d => d.Code != code)]);
        return others;
    }

    /// <summary>Rewrites the messages reported since <paramref name="from"/>.</summary>
    internal void Amend(int from, Func<Message, Message> with) {
        for (var i = from; i < all.Count; i++) {
            all[i] = all[i] with { Message = with(all[i].Message) };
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

    /// <summary>Removes a previously recorded diagnostic when superseded by a better one.</summary>
    public void Retract(string code, Source source, Span span) {
        if (all.RemoveAll(d => d.Code == code && d.Source == source && d.Span == span) > 0) {
            seen.Remove((code, source, span.Start));
        }
    }

    /// <summary>Selects whole edit sets by diagnostic start, skips conflicts with earlier sets and applies edits from right to left.</summary>
    /// <remarks>Overlapping edits are skipped for a later pass. When <paramref name="standIns"/> is false, only <see cref="Trust.Fix"/> edits apply.</remarks>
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

/// <summary>Suggests a known equivalent first, then a close spelling by restricted Damerau-Levenshtein distance (adjacent swaps cost one).</summary>
public static class Nearest {
    /// <summary>Maps familiar type names to preferred suggestions when the candidate exists.</summary>
    static readonly Dictionary<string, string> Habits = new(StringComparer.Ordinal) {
        ["int"] = "i32", ["uint"] = "u32", ["byte"] = "u8", ["float"] = "fixed64", ["fixed"] = "fixed64", ["f32"] = "float32",
        ["vec2"] = "fixed64x2", ["vec3"] = "fixed64x3", ["vec4"] = "fixed64x4", ["f32x2"] = "float32x2", ["f32x3"] = "float32x3", ["f32x4"] = "float32x4",
    };

    public static string? To(string name, IEnumerable<string> candidates) => Habits.TryGetValue(name, out var ours) && candidates.Contains(ours) ? ours
        : candidates.Select(c => (Name: c, Distance: Distance(name, c)))
            // `b` is one edit from `a` and shares nothing with it.
            .Where(c => c.Distance <= Math.Max(1, Math.Max(name.Length, c.Name.Length) / 3) && c.Distance < Math.Max(name.Length, c.Name.Length))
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
