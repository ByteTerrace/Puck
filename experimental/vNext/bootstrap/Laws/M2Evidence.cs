using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// M2 evidence (the charter's M2: the same plans and inputs give the same hashes on every machine). With PUCK_M2_DIR set, a
/// replay law writes the (tick, chain, state) lines its node logged, exactly, to &lt;dir&gt;/&lt;run&gt;/&lt;machine&gt;.&lt;law&gt;.lines, and what
/// made them to the .about beside it. &lt;run&gt; is named by the run's plan hashes, so two machines' files of one run must be byte
/// for byte the same, and git stores them as one blob. PUCK_M2_MACHINE names the machine (else its host name).
/// </summary>
internal static class M2 {
    public static void Record(string run, string law, IReadOnlyList<string> lines, params (string Key, string Value)[] about) {
        var dir = Environment.GetEnvironmentVariable("PUCK_M2_DIR");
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
            ("commit", Commit()), ("lines", lines.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("sha256", digest.ToString()),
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
    /// M2 across machines: in each run directory of evidence/m2 every machine's .lines are byte for byte the same, each one
    /// what its .about's sha256 names. A run is named by the plans it ran, so two that differ computed another history from
    /// the same plans and inputs; the law names the first tick where they part. Every run is of the slice's plans as they are
    /// now (stub/play-trace's two), so evidence of plans that have moved on is replaced, not kept. Not run until some run has
    /// two machines: lines from two laws on one machine compare nothing across machines.
    /// </summary>
    [Law("m2/agree")]
    public static void Agree() {
        var root = Path.Combine(Paths.Root, "evidence", "m2");
        var runs = Directory.Exists(root) ? Directory.GetDirectories(root).Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal).ToArray() : [];
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        string[] current = [$"slice-{first.Plan.Hash}", $"slice-{first.Plan.Hash}-switch{Trace.SwitchAt}-{constant.Plan.Hash}"];
        var stale = runs.Except(current).ToArray();
        Assert.True(stale.Length == 0, $"evidence/m2 holds runs of plans that are not the slice's now; replace them: {string.Join(", ", stale)}");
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
