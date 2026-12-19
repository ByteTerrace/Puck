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
            return Git("status --porcelain -- .").Length == 0 ? head : head + " with local changes";
        } catch (System.ComponentModel.Win32Exception) {
            return "unknown (no git)";
        }
    }
}
