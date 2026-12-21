using System.Text;

namespace Puck.Compiler;

/// <summary>
/// <c>puckc explain [CODE]</c>: each language diagnostic (one letter and three digits) in a plain sentence, with a program refused with exactly
/// that code and its accepted twin, from one table. The refused program runs as <c>puckc</c> would, so what is printed under it is the
/// diagnostic itself, with its note, help and edits, and never a second copy of them. The law <c>front/explained</c> runs every entry.
/// </summary>
public static partial class Explain {
    /// <summary>A code's plain sentence, a program refused with exactly that code, and the program it becomes once mended.</summary>
    /// <param name="Says">One or two plain sentences: what the code means, never how one message words it.</param>
    public sealed record Entry(string Code, string Says, string Refused, string Accepted) {
        /// <summary>Whole programs composed and accepted in turn before either program, for codes about the worlds already running.</summary>
        public IReadOnlyList<string> Earlier { get; init; } = [];
    }

    /// <summary>A program's diagnostics from the first stage that said any, and the <c>puckc</c> verb that says them there.</summary>
    /// <param name="Refused">The refusal of a file that <c>puckc</c> could not read as source, which it prints in place of diagnostics.</param>
    public sealed record Heard(string Verb, IReadOnlyList<Diagnostic> Said, Formats.Refusal? Refused = null) {
        /// <summary>Each code said, in order.</summary>
        public IEnumerable<string> Codes => Refused is { } r ? [r.Code] : Said.Select(d => d.Code);

        /// <summary>The lines that <c>puckc</c> prints.</summary>
        public override string ToString() => Refused is { } r ? $"puckc: {r.Message}" : string.Join('\n', Said);
    }

    /// <summary>
    /// Runs <paramref name="text"/> as <c>puckc</c> would and returns what the first stage that says anything says: reading the file, checking
    /// it, trying its examples and <c>every</c> blocks, composing it, then pricing its <c>usual</c> blocks.
    /// </summary>
    /// <param name="earlier">Whole programs composed and accepted in turn first, as running worlds.</param>
    public static Heard Run(string path, string text, IReadOnlyList<string> earlier) {
        Source source;
        try {
            source = new Source(path, text);
        } catch (Formats.Refusal r) {
            return new("check", [], r);
        }
        var session = new Session();
        foreach (var e in earlier) {
            var ran = session.Compile([new Source(path, e)], true);
            if (ran.Said.Count > 0) return new("compose", ran.Said);
            foreach (var w in ran.Worlds) session.Accept(w);
        }
        // As `puckc check`: examples and `every` blocks run once the sources check, beside any remarks.
        var checkedOnce = session.Check([source]);
        if (checkedOnce.All.Count > 0) return new("check", checkedOnce.Said);
        if (new Trials().Try(checkedOnce).Concat(checkedOnce.Remarks).ToList() is { Count: > 0 } wrong) return new("check", wrong);
        var made = session.Compile([source], true);
        if (made.Said.Count > 0) return new("compose", made.Said);
        return new("prices", [.. made.Modules.Values.SelectMany(m => Usuals.Price(made.Modules, m, X64.Zen2.Core, X64.Tier.Low)).Select(b => b.Refusal).OfType<Diagnostic>()]);
    }

    /// <summary>Prints the entry for <paramref name="code"/>, running its refused program, or one line for every code when it is null.</summary>
    /// <returns>0, or 1 for a code with no entry.</returns>
    public static int Say(string? code, Action<string> say) {
        if (code is null) {
            foreach (var e in All) say($"{e.Code}  {e.Says}");
            say("Run `puckc explain CODE` for a refused program, what puckc says of it, and its accepted twin.");
            return 0;
        }
        code = code.ToUpperInvariant();
        if (All.FirstOrDefault(e => e.Code == code) is not { } entry) {
            say(code.Length == 5 && code[..3].All(char.IsAsciiLetterUpper) && code[3..].All(char.IsAsciiDigit)
                ? $"`{code}` is a format refusal (three letters and two digits): the spec names it where it defines that format. `puckc explain` covers language diagnostics, one letter and three digits."
                : $"No diagnostic `{code}`. Run `puckc explain` for every code.");
            return 1;
        }
        var path = $"{entry.Code}.puck";
        var heard = Run(path, entry.Refused, entry.Earlier);
        var text = new StringBuilder($"{entry.Code}: {entry.Says}\n");
        if (entry.Earlier.Count > 0) {
            text.Append($"\nAfter {(entry.Earlier.Count == 1 ? "this program was" : "these programs were")} composed and accepted:\n");
            foreach (var (e, i) in entry.Earlier.Select((e, i) => (e, i))) {
                if (i > 0) text.Append('\n');
                Lines(text, e);
            }
        }
        text.Append("\nRefused:\n");
        Lines(text, entry.Refused);
        text.Append($"\n`puckc {heard.Verb}` says:\n");
        text.Append(heard).Append('\n');
        text.Append("\nAccepted:\n");
        Lines(text, entry.Accepted);
        say(text.ToString().TrimEnd());
        return 0;
    }

    /// <summary>Appends a program a numbered line at a time, eliding any line too long to read.</summary>
    static void Lines(StringBuilder to, string program) {
        foreach (var (line, i) in program.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n').Select((l, i) => (l, i + 1))) {
            to.Append($"{i,5} | {(line.Length > 120 ? $"{line[..80]}… ({line.Length - 80} more characters)" : line)}\n");
        }
    }
}
