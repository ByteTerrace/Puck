using System.Text;

namespace Puck.Compiler;

/// <summary>
/// Implements <c>puckc explain [CODE]</c>: prints a plain summary of each language diagnostic (one letter and three digits), runs a rejected program to show its live diagnostic output, and displays a fixed example.
/// </summary>
/// <remarks>The <c>front/explained</c> test verifies every entry.</remarks>
public static partial class Explain {
    /// <summary>A diagnostic code summary, a program rejected with that exact code, and a fixed example.</summary>
    /// <param name="Says">One or two plain sentences stating what the code means, independent of any single message's wording.</param>
    public sealed record Entry(string Code, string Says, string Refused, string Accepted, string? Case = null) {
        public string Key => Case is null ? Code : $"{Code}.{Case}";
        /// <summary>Programs composed and accepted in order before running either example, for diagnostics involving running worlds.</summary>
        public IReadOnlyList<string> Earlier { get; init; } = [];
    }

    /// <summary>Diagnostics from the first stage that reported any, and the <c>puckc</c> verb that runs that stage.</summary>
    /// <param name="Refused">Refusal raised when <c>puckc</c> cannot read the file as source, printed in place of diagnostics.</param>
    public sealed record Heard(string Verb, IReadOnlyList<Diagnostic> Said, Formats.Refusal? Refused = null) {
        /// <summary>Gets each reported diagnostic code, in order.</summary>
        public IEnumerable<string> Codes => Refused is { } r ? [r.Code] : Said.Select(d => d.Code);

        /// <summary>Returns the lines printed by <c>puckc</c>.</summary>
        public override string ToString() => Refused is { } r ? $"puckc: {r.Message}" : string.Join('\n', Said);
    }

    /// <summary>
    /// Runs <paramref name="text"/> through source reading, checking, examples and <c>property</c> tests, composition, and <c>workload</c> timing estimation, returning diagnostics from the first stage that reports any.
    /// </summary>
    /// <param name="earlier">Programs composed and accepted in order beforehand as running worlds.</param>
    public static Heard Run(string path, string text, IReadOnlyList<string> earlier) {
        Source source;
        try {
            source = new Source(path, text);
        } catch (Formats.Refusal r) {
            return new("check", [], r);
        }
        var session = new Session();
        foreach (var e in earlier) {
            var ran = session.Compile(Files.Complete(new Source(path, e)), true);
            if (ran.Said.Count > 0) return new("compose", ran.Said);
            foreach (var w in ran.Worlds) session.Accept(w);
        }
        var sources = Files.Complete(source);
        var checkedOnce = session.Check(sources);
        if (checkedOnce.All.Count > 0) return new("check", checkedOnce.Said);
        if (new Trials().Try(checkedOnce).Concat(checkedOnce.Remarks).ToList() is { Count: > 0 } wrong) return new("check", wrong);
        var made = session.Compile(sources, true);
        if (made.Said.Count > 0) return new("compose", made.Said);
        return new("prices", [.. made.Modules.Values.SelectMany(m => Usuals.Price(made.Modules, m, X64.Zen2.Core, X64.Tier.Low)).Select(b => b.Refusal).OfType<Diagnostic>()]);
    }

    /// <summary>Prints the explanation for <paramref name="code"/> (running its rejected program), or lists every code when null.</summary>
    /// <returns>0 on success, or 1 if the code has no entry.</returns>
    public static int Say(string? code, Action<string> say) {
        if (code is null) {
            foreach (var e in All) say($"{e.Key}  {e.Says}");
            say("Run `puckc explain CODE` to see a rejected program, its diagnostic output, and a fixed example.");
            return 0;
        }
        var cases = All.Where(e => e.Code.Equals(code, StringComparison.OrdinalIgnoreCase)).ToList();
        if (cases.Count > 1) {
            foreach (var e in cases) say($"{e.Key}  {e.Says}  {e.Refused}  →  {e.Accepted}");
            say($"Run `puckc explain {cases[0].Key}` or choose another case above for the full diagnostic.");
            return 0;
        }
        if (All.FirstOrDefault(e => e.Key.Equals(code, StringComparison.OrdinalIgnoreCase)) is not { } entry) {
            code = code.ToUpperInvariant();
            say(code.Length == 5 && code[..3].All(char.IsAsciiLetterUpper) && code[3..].All(char.IsAsciiDigit)
                ? $"`{code}` is a format refusal (three letters and two digits), documented in the corresponding format spec. `puckc explain` covers language diagnostics (one letter and three digits)."
                : $"Unknown diagnostic code `{code}`. Run `puckc explain` to list all codes.");
            return 1;
        }
        var path = $"{entry.Code}.puck";
        var heard = Run(path, entry.Refused, entry.Earlier);
        var text = new StringBuilder($"{entry.Key}: {entry.Says}\n");
        if (entry.Earlier.Count > 0) {
            text.Append($"\nAfter {(entry.Earlier.Count == 1 ? "this program was" : "these programs were")} composed and accepted:\n");
            foreach (var (e, i) in entry.Earlier.Select((e, i) => (e, i))) {
                if (i > 0) text.Append('\n');
                Lines(text, e);
            }
        }
        text.Append("\nRefused:\n");
        Lines(text, entry.Refused);
        text.Append($"\n`puckc {heard.Verb}` reports:\n");
        text.Append(heard).Append('\n');
        text.Append("\nAccepted:\n");
        Lines(text, entry.Accepted);
        say(text.ToString().TrimEnd());
        return 0;
    }

    /// <summary>Appends numbered lines from <paramref name="program"/>, truncating lines longer than 120 characters.</summary>
    static void Lines(StringBuilder to, string program) {
        foreach (var (line, i) in program.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select((l, i) => (l, i + 1))) {
            to.Append($"{i,5} | {(line.Length > 120 ? $"{line[..80]}… ({line.Length - 80} more characters)" : line)}\n");
        }
    }
}
