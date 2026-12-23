using System.Diagnostics;
using System.Globalization;

namespace Puck.Compiler;

/// <summary>
/// Manages the compile-time baseline (<c>spec/times.txt</c>): per-stage durations on std, the node, and each world, cold (empty build cache) and warm (populated build cache), taking the minimum of several runs per process.
/// </summary>
/// <remarks>
/// <c>puckc times</c> compares each line with <c>spec/times.txt</c> and flags stages slower beyond the noise thresholds; <c>--keep</c> updates the baseline. Taking the minimum reduces interference from concurrent load. Each stage reports exclusive time (<see cref="Stages"/>), on whichever thread it ran; <c>total</c> is wall time including unattributed work such as cache reads.
/// </remarks>
public static class Times {
    /// <summary>Baseline stage columns in build order.</summary>
    public static readonly string[] Columns = ["parse", "check", "lower", "optimize", "emit", "link", "total"];
    /// <summary>Relative slowdown threshold; a line is flagged only when exceeding both this share and <see cref="Floor"/>.</summary>
    public const double Share = 0.5;
    /// <summary>Absolute slowdown threshold in milliseconds; suppresses noise on short stages.</summary>
    public const double Floor = 5.0;
    public const int Runs = 7;

    /// <summary>
    /// Incremental edit scenarios timed after a full build: a std function body, a world tick, a std signature used by callers, and in the nine
    /// modules of Night Shift a line of one body and a constant that most of them use. The first column rebuilds in the existing session (like <c>serve</c>); the second rebuilds in a fresh session using the build cache (like <c>puckc build</c>).
    /// </summary>
    public static readonly (string Name, string Program, string File, string Was, string Now)[] Edits = [
        ("edit-body", "std", "src/std/physics/segments.puck", "return a.p * b.q > b.p * a.q", "return a.p * b.q >= b.p * a.q"),
        ("edit-tick", "slice", "worlds/slice/slice.puck", "pos = clamp(pos + vel, (-1, -1), (1, 1))", "pos = clamp(pos + vel, (-1, -1), (1, 0.5))"),
        ("edit-line", "nightshift", "worlds/nightshift/moths.puck", "inertia = 0.4,", "inertia = 0.41,"),
        ("edit-const", "nightshift", "worlds/nightshift/greenhouse.puck", "export const radius = 0.3", "export const radius = 0.31"),
        ("edit-sentence", "node", "src/std/contracts/presentslots.puck", "-> u64 in 0..=greatest(u32) + 7 {", "-> u64 in 0..=greatest(u32) + 8 {"),
    ];

    /// <summary>Returns the baseline column for a timed stage name.</summary>
    public static string Column(string stage) => stage switch {
        "words" or "examples" => "check",
        "hash" => "lower",
        _ => Columns.Contains(stage) ? stage : "link",
    };

    /// <summary>Returns the programs included in the baseline: std alone, the node, then each world with std.</summary>
    public static List<(string Name, IReadOnlyList<string> Paths)> Programs(string home) {
        var all = Compiler.Programs.All(home);
        return [("std", [Path.Combine(home, "src", "std")]), ("node", all[0]),
            .. all.Where(p => Path.GetFileName(Path.GetDirectoryName(p[0])) == "worlds").Select(p => (Path.GetFileName(p[0]), p)).OrderBy(p => p.Item1, StringComparer.Ordinal)];
    }

    /// <summary>Runs one build of <paramref name="sources"/> using the build cache at <paramref name="kept"/> and returns per-column milliseconds.</summary>
    /// <remarks>When <paramref name="session"/> is provided, its build cache must match <paramref name="kept"/>; <paramref name="write"/> controls flushing the cache.</remarks>
    static Dictionary<string, double> Once(IReadOnlyList<Source> sources, string kept, (Session Session, Shelf Shelf)? session = null, bool write = true) {
        var stages = new Stages();
        var (made_in, shelf) = session ?? (null!, new Shelf(kept));
        var start = Stopwatch.GetTimestamp();
        var made = (made_in ?? new Session(shelf)).Compile(sources, true, stages);
        var total = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (!made.Succeeded) throw new InvalidOperationException(string.Join("\n", made.Diagnostics));
        if (write) shelf.Write();
        var row = Columns.ToDictionary(c => c, _ => 0.0, StringComparer.Ordinal);
        foreach (var (name, time) in stages.All) row[Column(name)] += time.TotalMilliseconds;
        row["total"] = total;
        return row;
    }

    /// <summary>Measures every program and edit scenario, returning raw cold and warm run arrays (in ms) for each <c>program stage</c> line.</summary>
    public static List<(string Line, double[] Cold, double[] Warm)> Measure(string home, int runs, Action<string>? said = null) {
        var lines = new List<(string, double[], double[])>();
        var kept = Path.Combine(Path.GetTempPath(), $"puck-times-{Environment.ProcessId}");
        try {
            foreach (var (name, paths) in Programs(home)) {
                var sources = Files.Find(paths).Select(f => Files.Read(home, f)).ToList();
                var (cold, warm) = (new List<Dictionary<string, double>>(), new List<Dictionary<string, double>>());
                for (var r = 0; r <= runs; r++) {
                    if (Directory.Exists(kept)) Directory.Delete(kept, true);
                    var c = Once(sources, kept);
                    var w = Once(sources, kept);
                    if (r == 0) continue;                                    // First pair warms the process, not the build cache.
                    cold.Add(c);
                    warm.Add(w);
                }
                said?.Invoke($"{name}: {cold.Min(c => c["total"]):0.0} ms cold, {warm.Min(w => w["total"]):0.0} ms warm");
                foreach (var column in Columns) lines.Add(($"{name} {column}", [.. cold.Select(c => c[column])], [.. warm.Select(w => w[column])]));
            }
            foreach (var (name, program, file, was, now) in Edits) {
                var paths = Programs(home).First(p => p.Name == program).Paths;
                var before = Files.Find(paths).Select(f => Files.Read(home, f)).ToList();
                var edited = before.Select(x => Path.GetFullPath(Path.Combine(home, x.Path)) == Path.GetFullPath(Path.Combine(home, file)) ? new Source(x.Path, Once(x.Text, was, now)) : x).ToList();
                if (edited.SequenceEqual(before)) throw new InvalidOperationException($"{name}: no source file matches `{file}`");
                var (resident, shelved) = (new List<Dictionary<string, double>>(), new List<Dictionary<string, double>>());
                for (var r = 0; r <= runs; r++) {
                    if (Directory.Exists(kept)) Directory.Delete(kept, true);
                    var shelf = new Shelf(kept);
                    var session = (new Session(shelf), shelf);
                    Once(before, kept, session);
                    var a = Once(edited, kept, session, write: false);
                    var b = Once(edited, kept, write: false);
                    if (r == 0) continue;
                    resident.Add(a);
                    shelved.Add(b);
                }
                said?.Invoke($"{name}: {resident.Min(c => c["total"]):0.0} ms in session, {shelved.Min(w => w["total"]):0.0} ms from build cache");
                foreach (var column in Columns) lines.Add(($"{name} {column}", [.. resident.Select(c => c[column])], [.. shelved.Select(w => w[column])]));
            }
        } finally {
            if (Directory.Exists(kept)) Directory.Delete(kept, true);
        }
        return lines;
    }

    static string Once(string text, string was, string now) {
        var at = text.IndexOf(was, StringComparison.Ordinal);
        if (at < 0 || text.IndexOf(was, at + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"`{was}` must occur exactly once in the source");
        return string.Concat(text.AsSpan(0, at), now, text.AsSpan(at + was.Length));
    }

    public static double Median(IEnumerable<double> values) {
        var all = values.Order().ToArray();
        return all.Length == 0 ? 0 : all.Length % 2 == 1 ? all[all.Length / 2] : (all[all.Length / 2 - 1] + all[all.Length / 2]) / 2;
    }

    static string Ms(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Parses baseline cold and warm milliseconds keyed by <c>program stage</c>.</summary>
    public static Dictionary<string, (double Cold, double Warm)> Lines(IEnumerable<string> board) =>
        board.Where(l => !l.StartsWith('#') && l.Trim().Length > 0).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(p => $"{p[0]} {p[1]}", p => (double.Parse(p[2], CultureInfo.InvariantCulture), double.Parse(p[3], CultureInfo.InvariantCulture)), StringComparer.Ordinal);

    /// <summary>Formats baseline lines after <paramref name="header"/>, preserving the input order.</summary>
    public static IEnumerable<string> Written(IEnumerable<string> header, IEnumerable<(string Line, double Cold, double Warm)> lines) =>
        header.Concat(lines.Select(l => l.Line.Split(' ') is var p ? $"{p[0],-8} {p[1],-9} {Ms(l.Cold),9} {Ms(l.Warm),9}" : ""));

    /// <summary>Returns whether <paramref name="now"/> exceeds <paramref name="kept"/> beyond both noise thresholds.</summary>
    public static bool Slower(double now, double kept) => now > kept * (1 + Share) && now - kept > Floor;

    /// <summary>Measures compile stages, prints each line beside the stored baseline, flags regressions, and optionally writes <c>spec/times.txt</c>. Returns the flagged count (0 when <paramref name="keep"/> is true).</summary>
    public static int Say(string home, bool keep, int runs, Action<string> say) {
        var file = Path.Combine(home, "spec", "times.txt");
        var stored = File.Exists(file) ? Lines(File.ReadAllLines(file)) : [];
        var measured = Measure(home, runs, say);
        var now = measured.Select(m => (m.Line, Cold: m.Cold.Min(), Warm: m.Warm.Min())).ToList();
        // Spread per line: (median - min) / min, for runs long enough to exceed timer noise.
        var spreads = measured.SelectMany(m => new[] { m.Cold, m.Warm }).Where(r => r.Min() >= 5).Select(r => (Median(r) - r.Min()) / r.Min()).Order().ToArray();
        var flagged = 0;
        foreach (var (line, cold, warm) in now) {
            var was = stored.TryGetValue(line, out var w) ? w : ((double, double)?)null;
            var slow = was is { } k && (Slower(cold, k.Item1) || Slower(warm, k.Item2));
            if (slow) flagged++;
            say($"{line,-18} {Ms(cold),9} {Ms(warm),9}{(was is { } x ? $"   baseline {Ms(x.Item1)} {Ms(x.Item2)}" : "   new")}{(slow ? "   SLOWER" : "")}");
        }
        var p50 = spreads.Length == 0 ? 0 : spreads[spreads.Length / 2];
        var p90 = spreads.Length == 0 ? 0 : spreads[(int)(spreads.Length * 0.9)];
        say($"noise: median-over-min spread is {p50:P0} (p50) and {p90:P0} (p90); flagged when >{Share:P0} and >{Floor} ms slower");
        if (keep) {
            string[] header = [
                $"# milliseconds to compile on {Environment.ProcessorCount} threads: minimum of {runs} builds after 1 warmup, cold (empty build cache) then warm (populated build cache)",
                $"# a line is slower when exceeding its baseline by more than {Share:P0} and {Floor} ms in either column; total is wall time",
                "# each edit-... rebuilds one edit (Times.Edits): in the existing session, then from the build cache",
            ];
            File.WriteAllText(file, string.Concat(Written(header, now).Select(l => l + "\n")));
            say($"updated {file}");
        }
        return keep ? 0 : flagged;
    }
}
