namespace Puck.Compiler;

/// <summary>
/// A case is a program that says in its comments what <c>puckc check</c> says of it (spec/lang.md, "Cases"). <c>// says R001</c>
/// after code expects a diagnostic of that code that begins on that line. On a line of its own it speaks of the first line
/// below that is not itself such a line, or of the end of the file. After a code may come how its edit is trusted
/// (<c>fix</c>, <c>suggestion</c>, <c>placeholder</c> or <c>no edit</c>) and texts in double quotes that its problem, note or
/// help holds; commas separate what one line says. A line <c>// edits mend it</c> asks that the edits of the diagnostics,
/// applied round after round as <c>--fix</c> applies its own, give a program that checks.
/// </summary>
public static class Cases {
    const string Says = "// says ";
    const string Mends = "// edits mend it";
    const int Rounds = 12;

    /// <summary>A diagnostic that a case expects: its code, the line where it begins, how its edit is trusted, and texts it holds.</summary>
    public sealed record Expected(string Code, int Line, string? Trust, IReadOnlyList<string> Texts);

    /// <summary>Whether a source is a case: it says at least one diagnostic.</summary>
    public static bool Speaks(Source s) => s.Text.Contains(Says, StringComparison.Ordinal);

    /// <summary>
    /// Checks one program and returns what is wrong, one entry each: for a case, each difference between what it says and
    /// what the check says; for another program, its diagnostics. Both add the examples and properties that fail, if the
    /// program checks.
    /// </summary>
    public static List<string> Check(IReadOnlyList<Source> sources, Session session) {
        if (sources.Any(s => s.Text.Contains("example", StringComparison.Ordinal) || s.Text.Contains("property", StringComparison.Ordinal))) MachineTrials.Expect();
        var result = session.Check(sources);
        var told = sources.Any(Speaks) ? Differences(sources, result.Said) : [.. result.All.Select(d => d.ToString()!)];
        if (sources.Any(s => s.Text.Contains(Mends, StringComparison.Ordinal))) {
            var (now, last) = (sources, result);
            for (var round = 0; round < Rounds && last.All.Count > 0; round++) {
                IReadOnlyList<Source> next = [.. now.Select(s => Speaks(s) ? s.WithText(Diagnostics.Apply(s, last.All)) : s)];
                if (next.Zip(now).All(p => p.First.Text == p.Second.Text)) break;
                (now, last) = (next, session.Check(next));
            }
            if (last.All.Count > 0) told.Add($"its edits leave {Count(last.All.Count, "diagnostic")}:\n{string.Join('\n', last.All)}");
        }
        if (result.All.Count == 0) told.AddRange(new Trials().Try(result).Select(d => d.ToString()!));
        return told;
    }

    /// <summary>Each difference between what the case sources of a program say and the diagnostics that the check gives.</summary>
    public static List<string> Differences(IReadOnlyList<Source> sources, IReadOnlyList<Diagnostic> said) {
        var told = new List<string>();
        var open = new List<(Source Source, Expected Expected)>();
        foreach (var s in sources.Where(Speaks)) open.AddRange(Read(s, told).Select(e => (s, e)));
        foreach (var d in said.OrderBy(d => d.Source.Path, StringComparer.Ordinal).ThenBy(d => d.Span.Start)) {
            var line = d.Source.Position(d.Span.Start).Line;
            var at = $"{d.Source.Path}:{line}";
            // A headline names the operation, the object and the mismatch on one line, without a final period (spec/words.md).
            if (d.Problem.Contains('\n') || d.Problem.EndsWith('.')) told.Add($"{at}: the headline of {d.Code} is not one line without a final period: {d.Problem}");
            var meant = open.FindIndex(o => o.Source.Path == d.Source.Path && o.Expected.Line == line && o.Expected.Code == d.Code);
            if (meant < 0) {
                told.Add($"{at}: the check says what the case does not say:\n{d}");
                continue;
            }
            var e = open[meant].Expected;
            open.RemoveAt(meant);
            var trust = d.Fix.Count == 0 ? "no edit" : d.Trust.ToString().ToLowerInvariant();
            if (e.Trust is { } wanted && wanted != trust) told.Add($"{at}: the case says that the edit of {d.Code} is trusted as `{wanted}`, and it is `{trust}`:\n{d}");
            var text = $"{d.Problem}\n{d.Message.Note}\n{d.Message.Help}";
            foreach (var part in e.Texts.Where(t => !text.Contains(t, StringComparison.Ordinal))) told.Add($"{at}: the case says that {d.Code} holds \"{part}\", and it does not:\n{d}");
        }
        foreach (var (s, e) in open) told.Add($"{s.Path}:{e.Line}: the case says {e.Code}, and the check says nothing of that code there");
        return told;
    }

    /// <summary>Reads what a source says. A comment that cannot be read is told and says nothing.</summary>
    public static List<Expected> Read(Source source, List<string>? told = null) {
        var lines = source.Text.Split('\n');
        var all = new List<Expected>();
        bool Alone(string line, out string spoken) {
            var at = line.IndexOf(Says, StringComparison.Ordinal);
            spoken = at < 0 ? "" : line[(at + Says.Length)..].TrimEnd('\r');
            return at >= 0 && line[..at].Trim().Length == 0;
        }
        for (var i = 0; i < lines.Length; i++) {
            var at = lines[i].IndexOf(Says, StringComparison.Ordinal);
            if (at < 0) continue;
            var target = i + 1;
            if (Alone(lines[i], out var spoken)) {
                target = i + 2;
                while (target - 1 < lines.Length && Alone(lines[target - 1], out _)) target++;
            }
            foreach (var item in Items(spoken)) {
                if (Expect(item, target) is { } e) {
                    all.Add(e);
                } else {
                    told?.Add($"{source.Path}:{i + 1}: `// says` expects a code, then `fix`, `suggestion`, `placeholder` or `no edit`, then texts in double quotes, and reads `{item}`");
                }
            }
        }
        return all;
    }

    /// <summary>The parts of a <c>says</c> comment between commas that stand outside double quotes.</summary>
    static IEnumerable<string> Items(string spoken) {
        var (start, quoted) = (0, false);
        for (var i = 0; i <= spoken.Length; i++) {
            if (i < spoken.Length && spoken[i] == '"') quoted = !quoted;
            if (i == spoken.Length || spoken[i] == ',' && !quoted) {
                yield return spoken[start..i].Trim();
                start = i + 1;
            }
        }
    }

    static Expected? Expect(string item, int line) {
        var rest = item;
        var code = rest.Split(' ', 2)[0];
        if (code.Length != 4 || !char.IsAsciiLetterUpper(code[0]) || !code[1..].All(char.IsAsciiDigit)) return null;
        rest = rest[code.Length..].TrimStart();
        string? trust = null;
        foreach (var word in new[] { "no edit", "fix", "suggestion", "placeholder" }) {
            if (rest.StartsWith(word, StringComparison.Ordinal) && (rest.Length == word.Length || rest[word.Length] is ' ' or '"')) {
                trust = word;
                rest = rest[word.Length..].TrimStart();
                break;
            }
        }
        var texts = new List<string>();
        while (rest.Length > 0) {
            if (rest[0] != '"' || rest.IndexOf('"', 1) is var end && end < 0) return null;
            texts.Add(rest[1..end]);
            rest = rest[(end + 1)..].TrimStart();
        }
        return new(code, line, trust, texts);
    }

    /// <summary>Checks each `.puck` file under <paramref name="paths"/> as a program of its own, with the standard modules that it imports,
    /// and returns the files with what is wrong in each (<see cref="Check"/>).</summary>
    public static (List<string> Files, List<string>[] Told) Each(IEnumerable<string> paths) {
        var files = Files.Given(paths);
        var told = new List<string>[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i => {
            var found = Files.Find([files[i]]);
            var root = Files.Root(found);
            told[i] = Check([.. found.Select(f => Files.Read(root, f))], new Session());
        });
        return (files, told);
    }

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
