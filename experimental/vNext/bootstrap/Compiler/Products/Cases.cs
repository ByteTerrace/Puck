namespace Puck.Compiler;

/// <summary>
/// A case is a program that says in its comments what <c>puckc check</c> says of it (cases/README.md). <c>// says R001</c>
/// after code expects a diagnostic of that code that begins on that line. On a line of its own it speaks of the first line
/// below that is not itself such a line, or of the end of the file. After a code may come how its edit is trusted
/// (<c>fix</c>, <c>suggestion</c>, <c>placeholder</c> or <c>no edit</c>) and texts in double quotes that its problem, note or
/// help holds; commas separate what one line says. A line <c>// edits mend it</c> asks that the edits of the diagnostics,
/// applied round after round as <c>--fix</c> applies its own, give a program that checks.
/// </summary>
public static class Cases {
    const string Says = "// says ";
    /// <summary>A <c>says</c> comment: one whose first word after <c>says</c> is a code, so that prose such as "// says that" is none.</summary>
    static readonly System.Text.RegularExpressions.Regex Spoken = new(@"// says (?=[A-Z][0-9]{3}\b)", System.Text.RegularExpressions.RegexOptions.Compiled);
    const string Mends = "// edits mend it";
    const int Rounds = 12;

    /// <summary>A diagnostic that a case expects: its code, the line where it begins, how its edit is trusted, and texts it holds.</summary>
    public sealed record Expected(string Code, int Line, string? Trust, IReadOnlyList<string> Texts);

    /// <summary>
    /// The program that ran before that of <paramref name="file"/>, <c>NAME.before.puck</c> beside <c>NAME.puck</c>, or null: its worlds have the state that a
    /// <c>migrate</c> of the other reads.
    /// </summary>
    internal static string? Before(string? file) => file is not null && Path.ChangeExtension(file, ".before.puck") is var other && File.Exists(other) ? other : null;

    /// <summary>The sources of the program before that of <paramref name="file"/> (<see cref="Before"/>), or null.</summary>
    internal static Source[]? SourcesBefore(string? file) {
        if (Before(file) is not { } before) return null;
        var found = Files.Find([before]);
        var root = Files.Root(found);
        return [.. found.Select(f => Files.Read(root, f))];
    }

    /// <summary>Has the worlds of the program before that of <paramref name="file"/> run in <paramref name="session"/>, and returns that program, or null if there is none.</summary>
    internal static Compiled? Run(string? file, Session session) {
        if (SourcesBefore(file) is not { } sources) return null;
        var ran = new Session().Compile(sources, true);
        if (!ran.Succeeded) throw new IOException($"The program before does not compile: {ran.Diagnostics.First()}");
        foreach (var world in ran.Worlds) session.Accept(world);
        return ran;
    }

    /// <summary>Whether a source is a case: it says at least one diagnostic.</summary>
    public static bool Speaks(Source s) => Spoken.IsMatch(s.Text);

    /// <summary>Where the <c>says</c> comment of a line begins, or -1.</summary>
    static int SaysAt(string line) => Spoken.Match(line) is { Success: true } m ? m.Index : -1;

    /// <summary>
    /// Checks one program and returns what is wrong, one entry each: for a case, each difference between what it says and
    /// what the check says; for another program, its diagnostics. Both add the examples and properties that fail, if the
    /// program checks.
    /// </summary>
    public static List<string> Check(IReadOnlyList<Source> sources, Session session) {
        if (sources.Any(s => s.Text.Contains("example", StringComparison.Ordinal) || s.Text.Contains("property", StringComparison.Ordinal))) MachineTrials.Expect();
        Compiled result;
        try {
            result = session.Check(sources);
        } catch (Exception e) {
            return [$"the check throws, where it should say what is wrong: {e.GetType().Name}: {e.Message}\n{e.StackTrace?.Split('\n')[0].Trim()}"];
        }
        var told = sources.Any(Speaks) ? Differences(sources, result.Said) : [.. result.All.Select(d => d.ToString()!)];
        Mend(sources, result.All, next => (session.Check(next).All, null), told);
        if (result.All.Count == 0) told.AddRange(new Trials().Try(result).Select(d => d.ToString()!));
        if (result.All.Count == 0) told.AddRange(Unmade(result));
        return told;
    }

    /// <summary>Uses the same checker for every round. An unfinished check with no messages cannot certify a repair.</summary>
    internal static void Mend(IReadOnlyList<Source> now, IReadOnlyList<Diagnostic> last,
        Func<IReadOnlyList<Source>, (IReadOnlyList<Diagnostic> All, string? Stopped)> check, List<string> told) {
        if (!now.Any(s => s.Text.Contains(Mends, StringComparison.Ordinal))) return;
        string? stopped = null;
        for (var round = 0; round < Rounds && last.Count > 0; round++) {
            IReadOnlyList<Source> next = [.. now.Select(s => Speaks(s) ? s.WithText(Diagnostics.Apply(s, last)) : s)];
            if (next.Zip(now).All(p => p.First.Text == p.Second.Text)) break;
            try {
                (last, stopped) = check(next);
                now = next;
            } catch (Exception e) {
                told.Add($"the check of what its edits made throws: {e.GetType().Name}: {e.Message}");
                return;
            }
        }
        if (last.Count > 0) told.Add($"its edits leave {Count(last.Count, "diagnostic")}:\n{string.Join('\n', last)}");
        else if (stopped is not null) told.Add($"the checker stops after the edits: {stopped}");
    }

    /// <summary>
    /// Waits for the code of every module, which is made beside the check, and tells where making it was refused or failed. A check
    /// that ended before would call a program good that cannot be built: tests ask only for the code that they run.
    /// </summary>
    public static List<string> Unmade(Compiled result) {
        var told = new List<string>();
        foreach (var m in result.Modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal)) {
            try {
                _ = m.Made;
            } catch (Formats.Refusal r) {
                told.Add($"{m.Name}: error {r.Code}: {r.Message}");
            } catch (Exception e) when (e is not OutOfMemoryException) {
                told.Add($"{m.Name}: the compiler failed while it made the module's code, which is a fault of puckc and not of the program: {e.GetType().Name}: {e.Message}\n{e.StackTrace?.Split('\n')[0].Trim()}");
            }
        }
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
            var at = SaysAt(line);
            spoken = at < 0 ? "" : line[(at + Says.Length)..].TrimEnd('\r');
            return at >= 0 && line[..at].Trim().Length == 0;
        }
        for (var i = 0; i < lines.Length; i++) {
            if (SaysAt(lines[i]) < 0) continue;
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

    /// <summary>
    /// Returns the text of <paramref name="source"/> with what the check says of it written in: every <c>says</c> comment taken out, and
    /// above each line with diagnostics one that says their codes and how their edits are trusted. The texts in quotes that a comment
    /// said of a code on a line stay with that code on that line.
    /// </summary>
    public static string Say(Source source, IEnumerable<Diagnostic> said) {
        var kept = Read(source).ToLookup(e => (e.Line, e.Code));
        // The lines that stay, each with its number in the source: whole-line comments go, and comments after code.
        var lines = new List<(int Number, string Text)>();
        foreach (var (line, number) in source.Text.Split('\n').Select((l, i) => (l, i + 1))) {
            var says = SaysAt(line);
            if (says < 0) lines.Add((number, line));
            else if (line[..says].Trim().Length > 0) lines.Add((number, line[..says].TrimEnd()));
        }
        var written = lines.Select(l => l.Text).ToList();
        foreach (var group in said.Where(d => d.Source.Path == source.Path).GroupBy(d => d.Source.Position(d.Span.Start).Line).OrderByDescending(g => g.Key)) {
            var items = group.OrderBy(d => d.Span.Start).Select(d => {
                var trust = d.Fix.Count == 0 ? "no edit" : d.Trust.ToString().ToLowerInvariant();
                return $"{d.Code} {trust}{string.Concat(kept[(group.Key, d.Code)].SelectMany(e => e.Texts).Distinct().Select(t => $" \"{t}\""))}";
            });
            // Above the line where they begin, or at the end for what begins past the last line.
            var below = lines.FindIndex(l => l.Number >= group.Key);
            var at = below < 0 ? written.Count : below;
            var indent = at < written.Count ? written[at][..(written[at].Length - written[at].TrimStart().Length)] : "";
            written.Insert(at, $"{indent}{Says}{string.Join(", ", items)}");
        }
        return string.Join('\n', written);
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
        var given = paths.ToList();
        var files = Files.Given(given);
        // A page (`.md`) is checked as its code blocks are (<see cref="Page"/>).
        files.AddRange(given.SelectMany(p => Directory.Exists(p) ? Directory.EnumerateFiles(p, "*.md", SearchOption.AllDirectories) : p.EndsWith(".md", StringComparison.Ordinal) ? [p] : []).Select(Path.GetFullPath).Distinct().Order(StringComparer.Ordinal));
        var told = new List<string>[files.Count];
        Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i => {
            if (files[i].EndsWith(".md", StringComparison.Ordinal)) {
                told[i] = Page(Path.GetFileName(files[i]), File.ReadAllText(files[i]).ReplaceLineEndings("\n"));
                return;
            }
            var found = Files.Find([files[i]]);
            var root = Files.Root(found);
            var session = new Session();
            try {
                Run(files[i], session);
            } catch (IOException e) {
                told[i] = [e.Message];
                return;
            }
            told[i] = Check([.. found.Select(f => Files.Read(root, f))], session);
        });
        return (files, told);
    }

    /// <summary>
    /// Checks the code blocks of a page (<c>```puck</c>) and returns what is wrong in them. A block that begins with <c>module</c>, after
    /// comments, is a whole program and is checked as a case is, with the standard modules it imports. Another block is a
    /// part of one: each of its paragraphs has to read as module items, as the members of a <c>state</c>, as the statements of a
    /// function or the members of a <c>world</c>, where a lone <c>...</c> stands for code left out. What is told stands at the lines of the page.
    /// </summary>
    public static List<string> Page(string path, string text) {
        var told = new List<string>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++) {
            if (lines[i].TrimEnd() != "```puck") continue;
            var start = i + 1;
            var end = start;
            while (end < lines.Length && !lines[end].StartsWith("```", StringComparison.Ordinal)) end++;
            var block = lines[start..end];
            i = end;
            // Blank lines stand before the code, so that a message gives the line of the page.
            string Placed(int at, string[] code) => new string('\n', at) + string.Join('\n', code) + "\n";
            if (block.FirstOrDefault(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith("//", StringComparison.Ordinal)) is { } first && (first.StartsWith("module ", StringComparison.Ordinal) || first.StartsWith("raw module ", StringComparison.Ordinal))) {
                told.AddRange(Check(Files.Complete(new Source(path, Placed(start, block))), new Session()));
                continue;
            }
            for (var p = 0; p < block.Length;) {
                while (p < block.Length && block[p].Trim().Length == 0) p++;
                var q = p;
                while (q < block.Length && block[q].Trim().Length > 0) q++;
                if (q == p) break;
                var part = string.Join('\n', block[p..q].Select(l => l.Trim() == "..." ? "" : l.Replace("{ ... }", "{ }", StringComparison.Ordinal)));
                var at = start + p;
                // Each reading opens on the line above the paragraph, which is blank or the fence, and closes below it.
                Diagnostics? said = null;
                foreach (var (open, close) in new[] { ("", ""), (" state {", "}"), (" fn page() {", "}"), (" world page {", "}") }) {
                    var d = new Diagnostics();
                    Front.Parse(new Source(path, $"{new string('\n', at - 1)}module Page{open}\n{part}\n{close}\n"), d);
                    if (!d.Any) {
                        said = null;
                        break;
                    }
                    said ??= d;
                }
                if (said is not null) told.Add($"{path}:{at + 1}: this part of a program reads as none of module items, the members of a `state` or a `world`, and the statements of a function:\n{string.Join('\n', said.All)}");
                p = q;
            }
        }
        return told;
    }

    /// <summary>Writes into each `.puck` file under <paramref name="paths"/> what the check says of it as a program of its own (<see cref="Say"/>),
    /// and returns the files that changed.</summary>
    public static List<string> SayEach(IEnumerable<string> paths) {
        var changed = new List<string>();
        foreach (var file in Files.Given(paths)) {
            var found = Files.Find([file]);
            var root = Files.Root(found);
            var sources = found.Select(f => Files.Read(root, f)).ToList();
            var mine = sources[found.FindIndex(f => Path.GetFullPath(f) == file)];
            var session = new Session();
            Run(mine.File, session);
            var text = Say(mine, session.Check(sources).Said);
            if (text == mine.Text) continue;
            File.WriteAllText(file, text);
            changed.Add(file);
        }
        return changed;
    }

    static string Count(int n, string what) => $"{n} {what}{(n == 1 ? "" : "s")}";
}
