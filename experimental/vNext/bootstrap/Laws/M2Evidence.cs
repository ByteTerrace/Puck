using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// M2 evidence (the charter's M2: the same plans and inputs give the same hashes on every machine). With PUCK_M2_DIR set, a
/// replay law whose ticks are the model's writes the (tick, chain, state) lines its node logged, exactly, to &lt;dir&gt;/&lt;run&gt;/&lt;machine&gt;.&lt;law&gt;.lines, and what
/// made them to the .about beside it. &lt;run&gt; is named by the run's plan hashes, so two machines' files of one run must be byte
/// for byte the same, and git stores them as one blob. PUCK_M2_MACHINE names the machine (else its host name).
/// </summary>
internal static class M2 {
    /// <summary>
    /// A replay's tick lines against the model's, every one in order and none missing, and only once they hold the evidence of it. No lines,
    /// or a switch the node did not take, is a failure: <paramref name="said"/> is what the program gave beside them.
    /// </summary>
    public static void Held(string run, string law, IReadOnlyList<string> model, IReadOnlyList<string> lines, string said, params (string Key, string Value)[] about) =>
        Held(Environment.GetEnvironmentVariable("PUCK_M2_DIR"), run, law, model, lines, said, about);

    /// <summary>
    /// The same of a long replay, whose file holds each <paramref name="every"/>th line alone, with the SHA-256 of every line up to it: two
    /// files that are equal are of replays equal in every tick, and two that differ part within that many ticks.
    /// </summary>
    public static void Held(string run, string law, IReadOnlyList<string> model, IReadOnlyList<string> lines, string said, int every, params (string Key, string Value)[] about) {
        Held(null, run, law, model, lines, said);
        Record(Environment.GetEnvironmentVariable("PUCK_M2_DIR"), run, law, Thinned(lines, every), [("ticks", $"{lines.Count}, a line for each {every}"), .. about]);
    }

    internal static List<string> Thinned(IReadOnlyList<string> lines, int every) {
        using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        var kept = new List<string>();
        for (var i = 0; i < lines.Count; i++) {
            hash.AppendData(Encoding.ASCII.GetBytes(lines[i] + "\n"));
            if ((i + 1) % every == 0 || i + 1 == lines.Count) {
                kept.Add($"{lines[i]} through {Convert.ToHexStringLower(hash.GetCurrentHash())}");
            }
        }
        return kept;
    }

    internal static void Held(string? dir, string run, string law, IReadOnlyList<string> model, IReadOnlyList<string> lines, string said, params (string Key, string Value)[] about) {
        if (lines.Count == 0) {
            throw new LawFailure($"the node gave no tick lines; it said: {said}");
        }
        for (var i = 0; i < Math.Min(model.Count, lines.Count); i++) {
            Assert.True(lines[i] == model[i], $"tick line {i + 1} is the model's: got '{lines[i]}', the model has '{model[i]}'");
        }
        Assert.True(lines.Count == model.Count, $"every tick of the replay, none missing: {lines.Count} lines of {model.Count}; it said: {said}");
        Record(dir, run, law, lines, about);
    }

    static void Record(string? dir, string run, string law, IReadOnlyList<string> lines, (string Key, string Value)[] about) {
        if (string.IsNullOrEmpty(dir)) {
            return;
        }
        var machine = Environment.GetEnvironmentVariable("PUCK_M2_MACHINE") is { Length: > 0 } m ? m : Environment.MachineName;
        var at = Directory.CreateDirectory(Path.Combine(dir, run)).FullName;
        var text = string.Concat(lines.Select(l => l + "\n"));
        var name = $"{machine}.{law.Replace('/', '-')}";
        File.WriteAllText(Path.Combine(at, name + ".lines"), text, new UTF8Encoding(false));
        var digest = Digest.Of(Encoding.UTF8.GetBytes(text));
        (string, string)[] facts = [
            ("machine", machine), ("law", law), ("os", RuntimeInformation.OSDescription), ("processor", Processor()),
            ("commit", Commit()), ("compiler", Puck.Compiler.CompilerIdentity.Own.ToString()), ("lines", lines.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("sha256", digest.ToString()),
            .. about,
        ];
        File.WriteAllText(Path.Combine(at, name + ".about"), string.Concat(facts.Select(f => $"{f.Item1}: {f.Item2}\n")), new UTF8Encoding(false));
        Console.WriteLine($"m2: {run}/{name}.lines, {lines.Count} lines, sha256 {digest}");
    }

    static string Processor() {
        if (OperatingSystem.IsWindows()) {
            return Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "unknown";
        }
        var info = "/proc/cpuinfo";
        var line = File.Exists(info) ? File.ReadLines(info).FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal)) : null;
        return line is null ? "unknown" : line[(line.IndexOf(':') + 1)..].Trim();
    }

    static string Commit() {
        try {
            string Git(string args) {
                using var p = Process.Start(new ProcessStartInfo("git", args) { WorkingDirectory = Paths.Root, RedirectStandardOutput = true, UseShellExecute = false })!;
                var output = p.StandardOutput.ReadToEnd().Trim();
                p.WaitForExit();
                return output;
            }
            var head = Git("rev-parse HEAD");
            // The evidence being written is no change to what made it.
            return Git("status --porcelain -- . :!evidence").Length == 0 ? head : head + " with local changes";
        } catch (System.ComponentModel.Win32Exception) {
            return "unknown (no git)";
        }
    }
}

/// <summary>The machines' M2 evidence compared with each other (experimental/vNext/evidence/m2, written by M2.Record).</summary>
public static class M2Laws {
    /// <summary>
    /// The evidence of one commit is one compiler's (spec/plan.md §1, compiler_id), whatever machine recorded it: no table holds an
    /// identity that every edit of the compiler moves, so the machines' records are held to each other. A tree with local changes is no commit.
    /// </summary>
    internal static void OneCompiler(string root) {
        var said = new Dictionary<string, (string File, string Compiler)>(StringComparer.Ordinal);
        foreach (var file in Directory.Exists(root) ? Directory.GetFiles(root, "*.about", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : Enumerable.Empty<string>()) {
            var about = File.ReadAllLines(file).Select(l => l.Split(": ", 2)).Where(p => p.Length == 2).ToLookup(p => p[0], p => p[1], StringComparer.Ordinal);
            var name = Path.GetRelativePath(root, file).Replace('\\', '/');
            Assert.True(about["commit"].Count() == 1 && about["compiler"].Count() == 1, $"{name} says its commit and its compiler");
            var (commit, compiler) = (about["commit"].Single(), about["compiler"].Single());
            if (commit.Contains(' ', StringComparison.Ordinal)) {
                continue;
            }
            if (!said.TryAdd(commit, (name, compiler)) && said[commit] is var first && first.Compiler != compiler) {
                throw new LawFailure($"{first.File} and {name} are of one commit, {commit}, and two compilers, {first.Compiler} and {compiler}; build both with the SDK global.json names, and find what else differs (CompilerIdentity.Code)");
            }
        }
    }

    [Law("m2/one-compiler")]
    public static void OneCompilerHolds() {
        var root = Scratch.Fresh("m2-compiler");
        M2.Held(root, "run", "m2/planted", ["tick 1"], ["tick 1"], "nothing");
        var written = Directory.GetFiles(root, "*.about", SearchOption.AllDirectories).Single();
        Assert.True(File.ReadAllLines(written).Contains($"compiler: {Puck.Compiler.CompilerIdentity.Own}"), "evidence names the compiler that made the plans");
        File.Delete(written);
        void About(string machine, string commit, string compiler) => File.WriteAllText(Path.Combine(root, "run", machine + ".planted.about"), $"machine: {machine}\ncommit: {commit}\ncompiler: {compiler}\nswitch: 2 a\nswitch: 3 b\n");
        bool Refused() {
            try {
                OneCompiler(root);
                return false;
            } catch (LawFailure e) when (e.Message.Contains("two compilers", StringComparison.Ordinal)) {
                return true;
            }
        }
        About("one", "c1", "a");
        About("two", "c1", "a");
        About("three", "c2", "b");
        About("four", "c1 with local changes", "c");
        Assert.True(!Refused(), "one compiler for each commit, and a tree with local changes is compared with none");
        About("two", "c1", "b");
        Assert.True(Refused(), "two compilers at one commit");
    }

    /// <summary>
    /// Evidence is of ticks that were the model's: a replay with a wrong line, a missing one, no lines at all, or the unswitched world's
    /// after a switch fails, never "not run", and leaves no file. One that holds leaves its two.
    /// </summary>
    [Law("m2/held-then-recorded")]
    public static void HeldThenRecorded() {
        var dir = Scratch.Fresh("m2-held");
        string[] model = [.. Enumerable.Range(1, 8).Select(t => $"tick {t} of the model")];
        string[] unswitched = [.. model[..4], .. Enumerable.Range(5, 4).Select(t => $"tick {t} of the plan before")];
        foreach (var (what, lines) in new (string, string[])[] { ("no lines", []), ("the last line missing", model[..^1]), ("a line missing inside", [.. model[..3], .. model[4..]]), ("a line too many", [.. model, "tick 9"]), ("a switch not taken", unswitched) }) {
            try {
                M2.Held(dir, "run", "m2/planted", model, lines, "nothing");
            } catch (LawFailure e) {
                Assert.True(!e.NotRun, $"{what} is a failure, and it said: {e.Message}");
                Assert.True(!Directory.EnumerateFileSystemEntries(dir).Any(), $"{what} leaves no evidence");
                continue;
            }
            throw new LawFailure($"{what} held");
        }
        M2.Held(dir, "run", "m2/planted", model, model, "nothing");
        Assert.Equal(2, Directory.GetFiles(Path.Combine(dir, "run")).Length, "a replay that holds leaves its lines and what made them");
        // A long replay's file holds one line in so many, and still says of every line whether it was the same.
        var (thin, other) = (M2.Thinned(model, 3), M2.Thinned([.. model[..4], "tick 5 of another", .. model[5..]], 3));
        Assert.Equal("tick 3 of the model, tick 6 of the model, tick 8 of the model", string.Join(", ", thin.Select(l => l[..l.IndexOf(" through", StringComparison.Ordinal)])), "every third line, and the last");
        Assert.True(thin[0] == other[0] && thin[1] != other[1] && thin[2] != other[2], "a line that differs shows in the next one kept, and in all after it");
    }

    /// <summary>
    /// M2 across machines: in each run directory of evidence/m2 every machine's .lines are byte for byte the same, each one
    /// what its .about's sha256 names. A run is named by the plans it ran, so two that differ computed another history from
    /// the same plans and inputs; the law names the first tick where they part. Every run is of the slice's plans as they are
    /// now (stub/play-trace's two and m2/replay's), so evidence of plans that have moved on is replaced, not kept. Not run until some run has
    /// two machines: lines from two laws on one machine compare nothing across machines.
    /// </summary>
    [Law("m2/agree")]
    public static void Agree() {
        var root = Path.Combine(Paths.Root, "evidence", "m2");
        var runs = Directory.Exists(root) ? Directory.GetDirectories(root).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToArray() : [];
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        string[] current = [M2Replay.Run, $"slice-{first.Plan.Hash}", $"slice-{first.Plan.Hash}-switch{Trace.SwitchAt}-{constant.Plan.Hash}"];
        var stale = runs.Except(current).ToArray();
        Assert.True(stale.Length == 0, $"evidence/m2 holds runs of plans that are not the slice's now; replace them: {string.Join(", ", stale)}");
        OneCompiler(root);
        var compared = 0;
        foreach (var run in runs) {
            var files = Directory.GetFiles(Path.Combine(root, run), "*.lines").Order(StringComparer.Ordinal).ToArray();
            var texts = files.Select(f => (Name: Path.GetFileNameWithoutExtension(f), Text: File.ReadAllText(f))).ToArray();
            foreach (var (name, text) in texts) {
                var about = Path.Combine(root, run, name + ".about");
                Assert.True(File.Exists(about), $"{run}/{name}.lines has its .about");
                var sha = File.ReadAllLines(about).Single(l => l.StartsWith("sha256: ", StringComparison.Ordinal))[8..];
                Assert.Equal(sha, Digest.Of(Encoding.UTF8.GetBytes(text)).ToString(), $"{run}/{name}.lines is what its .about names");
            }
            for (var k = 1; k < texts.Length; k++) {
                if (texts[k].Text == texts[0].Text) {
                    continue;
                }
                var a = texts[0].Text.Split('\n');
                var b = texts[k].Text.Split('\n');
                var at = Enumerable.Range(0, Math.Min(a.Length, b.Length)).FirstOrDefault(i => a[i] != b[i], Math.Min(a.Length, b.Length));
                throw new LawFailure($"{run}: {texts[0].Name} and {texts[k].Name} part at line {at + 1}: '{(at < a.Length ? a[at] : "(end)")}' against '{(at < b.Length ? b[at] : "(end)")}'");
            }
            // A file is named <machine>.<law>: two laws on one machine agreeing is no comparison between machines.
            var machines = texts.Select(t => t.Name[..t.Name.IndexOf('.')]).Distinct(StringComparer.Ordinal).Count();
            Console.WriteLine($"m2: {run}: {texts.Length} agree, from {machines} machine(s) ({string.Join(", ", texts.Select(t => t.Name))})");
            if (machines >= 2) {
                compared++;
            }
        }
        if (compared == 0) {
            throw new LawFailure($"not run: no run in evidence/m2 has two machines yet ({(runs.Length == 0 ? "none" : string.Join(", ", runs))})");
        }
    }
}
