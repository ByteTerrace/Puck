namespace Puck.Compiler;

/// <summary>A stretch of one source file, in UTF-16 units.</summary>
public readonly record struct Span(int Start, int End) {
    public int Length => End - Start;
    public static Span Between(Span a, Span b) => new(Math.Min(a.Start, b.Start), Math.Max(a.End, b.End));
    public static Span At(int position) => new(position, position);
}

/// <summary>A source file: its path as the module names it (relative, <c>/</c>-separated) and its text.</summary>
public sealed class Source {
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
    public string Text { get; }
    public string Slice(Span s) => Text[s.Start..s.End];

    /// <summary>The line and column of a position, both from 1.</summary>
    public (int Line, int Column) Position(int at) {
        var i = Array.BinarySearch(lines, at);
        var line = i >= 0 ? i : ~i - 1;
        return (line + 1, at - lines[line] + 1);
    }
}

/// <summary>
/// One replacement a fix makes: <paramref name="Text"/> in place of <paramref name="Span"/>. <paramref name="StandIn"/> says it
/// makes the program check by dropping what the author wrote (a zero for an unknown name, a statement removed), so a tool
/// offers it and leaves the choice to them.
/// </summary>
public readonly record struct Edit(Span Span, string Text, bool StandIn = false);

/// <summary>
/// A diagnostic (spec/lang.md): a code (one letter and three digits, or a spec refusal's own code), where, the problem
/// in one sentence, and its fix as data: edits a tool applies, never text to parse.
/// </summary>
public sealed record Diagnostic(string Code, Source Source, Span Span, string Problem, IReadOnlyList<Edit> Fix) {
    public static string? Meaning(string code) => code switch {
        "A001" => "Read before assignment",
        "A002" => "Missing or repeated migration assignment",
        "A003" => "Missing default or enum value",
        "A004" => "Nonconstant expression",
        "A005" => "Loop control outside a loop",
        "A006" => "Unreachable code",
        "A007" => "Missing return value",
        "A008" => "Missing type or initial value",
        "A009" => "Missing interface cost bound",
        "A010" => "Incomplete enum match",
        "A011" => "Unexpected else on an unconditional result",
        "D001" => "Documentation on a private declaration",
        "D002" => "Unknown name in documentation",
        "D003" => "Missing backticks around a name",
        "E001" => "Floating point in simulation",
        "E002" => "Node operation in simulation",
        "E003" => "Unsupported shader type or operation",
        "E004" => "Recursive call",
        "E005" => "Live state in a pass",
        "E006" => "corner outside a vertex shader",
        "E007" => "shown requires state",
        "E008" => "Foreign entry with the c calling convention",
        "E009" => "Platform-specific operation outside a program or OS module",
        "E010" => "Effect exceeds the interface contract",
        "E011" => "A view of local storage escapes its function",
        "E012" => "Raw operation outside a raw module",
        "E013" => "discard outside a fragment shader",
        "F001" => "Duplicate field or member name",
        "F002" => "Retired name reused",
        "F003" => "Name exceeds 64 characters",
        "F004" => "Unreachable migration",
        "F005" => "Ambiguous migration",
        "L001" => "Unknown character",
        "L002" => "Invalid numeric suffix",
        "L003" => "Unterminated string",
        "L004" => "Invalid escape",
        "L005" => "Direction mark in source",
        "L006" => "Short or tabbed margin",
        "L007" => "Invalid UTF-8",
        "N001" => "Unknown name",
        "N002" => "Duplicate or reserved name",
        "N003" => "Duplicate block or stage",
        "N004" => "Unknown module",
        "N005" => "Unknown convention or stage binding",
        "N006" => "Circular constant or struct definition",
        "N007" => "old outside migration",
        "N008" => "Wrong kind of name",
        "N009" => "State or input out of scope",
        "N010" => "Unknown member or export",
        "N011" => "Write to a read-only value",
        "N012" => "Incomplete pass",
        "N013" => "Import cycle",
        "N014" => "Interface functions missing, added or out of order",
        "N015" => "Unknown interface in implements",
        "R001" => "Result may overflow",
        "R002" => "Divisor may be zero",
        "R003" => "Signed minimum divided by -1",
        "R004" => "Shift count outside word width",
        "R005" => "Index may be out of bounds",
        "R006" => "Reversed clamp limits",
        "R007" => "Rounded value may overflow",
        "R008" => "Invalid size or count",
        "R009" => "Missing or insufficient loop bound",
        "R010" => "Cost exceeds interface bound",
        "R011" => "Access may exceed view length",
        "R012" => "Slice may end before it starts",
        "R013" => "Call would split a u64x4",
        "R014" => "Square root argument may be negative",
        "R015" => "Empty range or value may be outside the declared range",
        "S001" => "Missing token",
        "S002" => "Unexpected token",
        "S003" => "Reserved word used as a name",
        "S004" => "Expected a declaration",
        "S005" => "Missing while bound or unbounded",
        "S006" => "Nesting exceeds 200 levels",
        "S007" => "Use and for conjunction",
        "S008" => "Chained comparison",
        "S009" => "Source exceeds 1048576 UTF-16 units",
        "S010" => "Operator order requires parentheses",
        "T001" => "Type mismatch",
        "T002" => "Literal out of range",
        "T003" => "Fractional integer literal",
        "T004" => "Incorrect vector or binding length",
        "T005" => "Mixed fixed widths",
        "T006" => "Invalid operand type",
        "T007" => "Incomparable values",
        "T008" => "Address in state",
        "T009" => "Invalid device input",
        "T010" => "Empty struct or enum",
        "T011" => "Array or table used as a value",
        "T012" => "Invalid foreign call type",
        "T014" => "Unsupported type",
        "T015" => "Invalid constant type",
        "T016" => "Invalid table length or brackets",
        "T017" => "Invalid exported signature type",
        "T018" => "Wrong argument count",
        "T019" => "Redundant conversion",
        "T020" => "Value cannot be indexed or sliced",
        "T021" => "Incorrect struct members",
        "T022" => "Unused or missing value",
        "T024" => "Atomic requires u32 or u64",
        "T025" => "Signature differs from interface",
        "T026" => "Invalid reference or memory layout",
        "T027" => "Enum requires an integer base",
        "T028" => "Duplicate enum value",
        "T029" => "Private type in export",
        "T030" => "match requires an enum",
        "T031" => "Invalid byte or address conversion",
        "T032" => "Unhandled optional result",
        "T033" => "Missing, misplaced or unexpected argument name",
        "T034" => "Unsupported u64x4 operation",
        "T035" => "Only whole and fixed numbers take a range",
        "W001" => "Missing tick rate",
        "W002" => "Rate must divide 50400",
        "W003" => "Unknown seat or port",
        "W004" => "Unknown input",
        "W005" => "Unbound input",
        "W006" => "Missing budget",
        "W007" => "Malformed budget",
        "W008" => "OS import in a plan",
        "W009" => "Missing node platform",
        "W010" => "Invalid node entry or instance",
        "W011" => "Invalid node limit",
        "W012" => "Missing or ambiguous interface implementation",
        "W013" => "Raw module in world or missing from takes",
        "X001" => "Misplaced or malformed example",
        "X002" => "Operation unavailable in an example",
        _ => null,
    };

    /// <summary>Whether its fix loses something the author wrote.</summary>
    public bool StandIn => Fix.Any(e => e.StandIn);

    public override string ToString() {
        var (line, column) = Source.Position(Span.Start);
        var text = $"{Source.Path}:{line}:{column}: error {Code}: {Problem}";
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
            Add(code, source, span, problem, fix);
        } else {
            Rewritten[(source, span, code)] = fix;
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

    /// <summary>
    /// Applies the fixes of <paramref name="source"/>'s diagnostics to its text, in order of place; a fix that overlaps
    /// one already taken waits for the next round. Without <paramref name="standIns"/> a fix that would lose the author's
    /// code is left for the author.
    /// </summary>
    public static string Apply(Source source, IEnumerable<Diagnostic> diagnostics, bool standIns = true) {
        var taken = new List<Edit>();
        foreach (var d in diagnostics.Where(d => d.Source == source && d.Fix.Count > 0 && (standIns || !d.StandIn)).OrderBy(d => d.Span.Start)) {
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
