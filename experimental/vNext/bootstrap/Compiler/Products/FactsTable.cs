using System.Globalization;
using System.Text.RegularExpressions;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc facts</c>: the functions as machine code, one row each, those for which a condition holds, ranked by one of their numbers. Without a word it is what they cost in a tick.
/// </summary>
/// <remarks>
/// A word of its own beside <c>uses</c>: that ranks names by who uses them, and this asks what the code of a function is like. A condition is a sentence of the same columns that the table has.
/// </remarks>
static partial class FactsTable {
    /// <param name="Said">What the column holds, for <c>puckc facts --help</c> and for a word that is none.</param>
    /// <param name="Digits">The digits after the point.</param>
    /// <param name="Takes">For a time that stands in the words of <see cref="CallTime"/>, since a loop may have no limit.</param>
    sealed record Column(string Name, int Width, string Said, Func<FunctionFacts, double> Of, int Digits = 0, Func<FunctionFacts, CallTime>? Takes = null) {
        public string Text(FunctionFacts f) => Of(f) == 0 ? "" : Takes is { } takes ? takes(f).Text(Written) : Written(Of(f));
        string Written(double n) => n > 0 && n < 0.5 * Math.Pow(10, -Digits) ? "<" + Math.Pow(10, -Digits).ToString(CultureInfo.InvariantCulture) : n.ToString("N" + Digits, CultureInfo.InvariantCulture);
    }

    /// <summary>The usual time of a call, whose loops turn as often as was counted where something ran it.</summary>
    static CallTime Call(FunctionFacts f) => CallTime.Of((ulong)f.Each(), f.Assumed && f.Runs + f.JobRuns == 0);
    static CallTime Longest(FunctionFacts f) => CallTime.Of(Math.Max(f.Longest, (ulong)f.Each()), f.Assumed);

    static readonly Column[] Columns = [
        new("tick", 11, "nanoseconds in a tick of all worlds together, with what it calls", f => f.Spent / 1e3, 1),
        new("runs", 9, "calls in a tick of all worlds together", f => f.Runs, 1),
        new("job", 11, "microseconds while the compiler reads and formats the library, with what it calls", f => f.JobSpent / 1e6, 1),
        new("jobruns", 11, "calls while it does", f => f.JobRuns),
        new("call", 9, "nanoseconds of a call, as the worlds or the compiler make it where one was counted", f => Call(f).Call, 1, Call),
        new("longest", 10, "nanoseconds of the longest call, but for the node and the compiler, which no tick waits for", f => f.Longest == 0 ? 0 : Longest(f).Call, 1, Longest),
        new("bytes", 6, "bytes of machine code", f => f.Bytes),
        new("instructions", 6, "instructions", f => f.Instructions),
        new("operations", 5, "operations of the intermediate code after the passes, without constants", f => f.Operations),
        new("registers", 4, "registers that hold values", f => f.Registers),
        new("stack", 7, "bytes of stack, with what it calls", f => f.Stack),
        new("spills", 6, "instructions that put a value on the stack for want of a register", f => f.Spills),
        new("reloads", 7, "instructions that take one from there", f => f.Reloads),
        new("calls", 5, "calls that are left", f => f.Calls),
        new("vector", 6, "bytes of the widest vector", f => f.Vector),
        new("branches", 5, "conditional jumps", f => f.Branches),
        new("loops", 5, "loops", f => f.Loops),
        new("checks", 6, "checks that nothing proved: bounds, range, a call that may give none, what stops the program", f => f.Checks.Count),
        new("dear", 5, "instructions of ten cycles and more", f => f.Dear.Count),
        new("images", 6, "images in which it stands as a function; in the others its callers have its body", f => f.Stands),
        new("same", 4, "other functions with the same code after the passes but for its names", f => f.Same.Count),
        new("alike", 5, "other functions with the same code but for its names and numbers", f => f.Alike.Count),
        new("leaf", 4, "1 for a function without a call", f => f.Calls == 0 ? 1 : 0),
        new("exported", 8, "1 for an export", f => f.Exported ? 1 : 0),
        new("assumed", 7, $"1 where a loop has no known number of turns, so that {Cost.Few} are taken", f => f.Assumed ? 1 : 0),
    ];
    /// <summary>The columns that need a price or a count of runs, which <c>--sizes</c> leaves out.</summary>
    static readonly string[] Timed = ["tick", "runs", "job", "jobruns", "call", "longest", "assumed"];
    /// <summary>The columns whose places in the sources are listed below a row when the question names them.</summary>
    static readonly string[] Spotted = ["checks", "dear"];

    static Column? Named(string word) => Columns.FirstOrDefault(c => c.Name == word) ?? (word.Length > 2 && Columns.Where(c => c.Name.StartsWith(word, StringComparison.Ordinal)).ToList() is [var one] ? one : null);

    /// <summary>What is wrong with a question, with the words that it can have.</summary>
    static string Words(string wrong) => $"{wrong} A condition is made of these words with `>`, `<`, `>=`, `<=`, `=` and `!=`, `and`, `or`, `not` and brackets; a word alone means more than 0, and a name such as `Lists` or `Lists.push` narrows to it.\n"
        + string.Join('\n', Columns.Select(c => $"  {c.Name,-13} {c.Said}"));

    public static int Say(IReadOnlyList<IReadOnlyList<string>> programs, bool library, string condition, string? by, bool upper, bool timed, int most, Shelf shelf, Action<string> say, Action<string> refuse, Func<IReadOnlyList<Diagnostic>, int> report) {
        var asked = new Condition(condition);
        if (asked.Wrong is { } wrong || by is not null && Named(by) is null && (wrong = $"`{by}` is no column.") is not null) {
            refuse(Words(wrong));
            return 2;
        }
        if (!timed && asked.Names.Append(by is null ? "bytes" : Named(by)!.Name).FirstOrDefault(Timed.Contains) is { } time) {
            refuse($"`{time}` is a time or a count of runs, and --sizes asks for none.");
            return 2;
        }
        var opened = ReferencePages.Opened(programs, library);
        if (Facts.Of(opened, shelf, upper, timed, out var mistakes) is not { } facts) return report(mistakes);
        var all = facts.All;
        var column = by is not null ? Named(by)! : !timed ? Named("bytes")! : Columns[all.Any(f => f.Runs > 0) || all.All(f => f.JobRuns == 0) ? 0 : 2];
        var found = all.Where(asked.Holds).OrderByDescending(column.Of).ThenByDescending(f => f.Spent).ThenByDescending(f => f.JobSpent).ThenByDescending(f => f.Bytes).ThenBy(f => f.Name, StringComparer.Ordinal).ToList();
        say($"{N(found.Count)} of {N(all.Length)} functions{(condition.Length > 0 ? $" have {condition}" : "")}, for the {(upper ? "upper target (Zen 4)" : "baseline target (Zen 2, the Steam Deck)")}: {N(found.Where(f => f.Joined is null).Sum(f => (long)f.Bytes))} bytes in all.");
        if (facts.Worlds.Length > 0) say($"Times are the price model's. How often a branch holds and a loop turns was counted: {N(facts.Worlds.Length)} {(facts.Worlds.Length == 1 ? "world" : "worlds")} played {Often.Ticks} ticks{(library ? ", and what the node called of the library while it ran them is from the call records" : "")}. A time holds that of what the function calls, so rows do not add up.");
        if (!timed) say("Functions that every caller has the body of are left out: only a run shows how these are called.");
        foreach (var why in facts.Silent) say($"Did not play: {why}");
        if (found.Count == 0) return 0;
        // The numbers of ticks or of the job, whichever the question is about.
        var job = column.Name is "job" or "jobruns" || asked.Names.Any(n => n is "job" or "jobruns");
        string[] shown = [.. (job ? ["job", "jobruns"] : new[] { "tick", "runs" }), "call", "longest", "bytes", "operations", "registers", "stack", "spills", "reloads", "calls", "vector", "branches", "checks", "dear"];
        if (!timed) shown = [.. shown.Except(Timed)];
        var columns = shown.Concat(asked.Names).Append(column.Name).Distinct().Where(n => n is not ("leaf" or "exported")).Select(n => Named(n)!)
            // A column of nothing says nothing, unless the question was about it.
            .Where(c => c == column || asked.Names.Contains(c.Name) || found.Take(most).Any(f => c.Of(f) != 0)).ToList();
        say("");
        // A time that no caller ran is a guess.
        string Said(Column c, FunctionFacts f) => (c.Name == "call" && f.Assumed && f.Runs + f.JobRuns == 0 ? "~" : "") + c.Text(f);
        var widths = columns.ToDictionary(c => c, c => found.Take(most).Max(f => Math.Max(c.Width, Said(c, f).Length)));
        say(string.Join(' ', columns.Select(c => Head(c).PadLeft(widths[c]))) + "  function");
        var spotted = Spotted.Where(s => asked.Names.Contains(s) || column.Name == s).ToList();
        var texts = opened.SelectMany(p => p.Sources).DistinctBy(s => s.Path).ToDictionary(s => s.Path, StringComparer.Ordinal);
        foreach (var f in found.Take(most)) {
            say(string.Join(' ', columns.Select(c => Said(c, f).PadLeft(widths[c]))) + $"  {f.Name}{(f.Calls == 0 ? ", a leaf" : "")}{(f.Stands == 0 ? ", in its callers" : "")}{(f.Joined is { } first ? $", the code of {first}" : "")}  {f.File}{(f.Line > 0 ? $":{f.Line}" : "")}");
            foreach (var (what, twins) in new[] { ("same", f.Same), ("alike", f.Alike) }.Where(t => t.Item2.Count > 0 && (asked.Names.Contains(t.Item1) || column.Name == t.Item1))) say($"{"",13}{what,-8} {string.Join(", ", twins.Take(8))}{(twins.Count > 8 ? $" and {twins.Count - 8} more" : "")}");
            foreach (var spot in (spotted.Contains("checks") ? f.Checks : []).Concat(spotted.Contains("dear") ? f.Dear : []).GroupBy(s => s)) {
                var text = spot.Key.Line > 0 && texts.TryGetValue(spot.Key.File, out var source) ? source.Text.Split('\n')[spot.Key.Line - 1].Trim() : "";
                say($"{"",13}{(spot.Count() > 1 ? $"{spot.Count()} × " : "")}{spot.Key.What,-8} {(spot.Key.Line > 0 ? $"{spot.Key.File}:{spot.Key.Line}  {(text.Length > 90 ? text[..87] + "..." : text)}" : "by the compiler")}");
            }
        }
        return 0;
    }

    static string Head(Column c) => c.Name switch { "instructions" => "instr", "operations" => "ops", "registers" => "regs", "branches" => "jumps", _ => c.Name };
    static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A condition such as <c>leaf and spills > 0</c>. One without a word holds for every function.</summary>
    sealed partial class Condition {
        readonly List<string> words;
        int at;
        readonly Func<FunctionFacts, bool> holds;
        /// <summary>The columns that it names.</summary>
        public List<string> Names { get; } = [];
        /// <summary>What it says that means nothing, or null.</summary>
        public string? Wrong { get; private set; }

        [GeneratedRegex(@"\d+(\.\d+)?|[A-Za-z_][\w.']*|[<>=!]=?|[()]|\S")]
        private static partial Regex Word();

        public Condition(string text) {
            words = [.. Word().Matches(text).Select(m => m.Value)];
            holds = words.Count == 0 ? _ => true : Either();
            if (at < words.Count) Wrong ??= $"`{words[at]}` stands where the condition was at its end.";
        }

        public bool Holds(FunctionFacts f) => holds(f);

        string? Next => at < words.Count ? words[at] : null;
        bool Take(string word) => Next == word && ++at > 0;

        Func<FunctionFacts, bool> Either() {
            var a = Both();
            while (Take("or")) {
                var (left, right) = (a, Both());
                a = f => left(f) || right(f);
            }
            return a;
        }

        Func<FunctionFacts, bool> Both() {
            var a = One();
            while (Take("and")) {
                var (left, right) = (a, One());
                a = f => left(f) && right(f);
            }
            return a;
        }

        Func<FunctionFacts, bool> One() {
            if (Take("not")) {
                var not = One();
                return f => !not(f);
            }
            if (Take("(")) {
                var inner = Either();
                if (!Take(")")) Wrong ??= "A bracket is not closed.";
                return inner;
            }
            if (Next is { } name && char.IsUpper(name[0])) {
                at++;
                return f => f.Name.StartsWith(name, StringComparison.Ordinal) && (f.Name.Length == name.Length || f.Name[name.Length] is '.' or '\'');
            }
            var a = Number();
            if (Next is not (">" or "<" or ">=" or "<=" or "=" or "==" or "!=")) return f => a(f) > 0;
            var how = words[at++];
            var b = Number();
            return how switch { ">" => f => a(f) > b(f), "<" => f => a(f) < b(f), ">=" => f => a(f) >= b(f), "<=" => f => a(f) <= b(f), "!=" => f => a(f) != b(f), _ => f => a(f) == b(f) };
        }

        Func<FunctionFacts, double> Number() {
            if (Next is not { } word) {
                Wrong ??= "The condition ends where a word or a number has to stand.";
                return _ => 0;
            }
            at++;
            if (double.TryParse(word, CultureInfo.InvariantCulture, out var n)) return _ => n;
            if (Named(word) is { } column) {
                Names.Add(column.Name);
                return column.Of;
            }
            Wrong ??= $"`{word}` is no column.";
            return _ => 0;
        }
    }
}
