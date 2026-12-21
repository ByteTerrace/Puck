using System.Diagnostics;
using System.Globalization;

namespace Puck.Compiler;

/// <summary>
/// The compile-time board (<c>spec/times.txt</c>): how long the compiler spends in each stage on std, the node and each
/// world, cold (no kept products) and warm (the products a cold build kept), as the least of several builds in one process.
/// </summary>
/// <remarks>
/// <c>puckc times</c> measures, compares each line with the kept board and flags a stage slower beyond the noise the
/// header states; <c>--keep</c> replaces the board. Other work on a shared machine only ever adds time, so the least of the
/// runs is kept: it moves least between boards. A stage's time is its own (<see cref="Stages"/>); <c>total</c> is the
/// wall time of the build, so it also holds what no stage names, such as reading kept products.
/// </remarks>
public static class Times {
    /// <summary>The board's stages, in the order of a build.</summary>
    public static readonly string[] Columns = ["parse", "check", "lower", "optimize", "emit", "link", "price", "total"];
    /// <summary>A line is slower when it passes its kept time by more than this share and <see cref="Floor"/> both.</summary>
    public const double Share = 0.5;
    /// <summary>Milliseconds below which no change counts: timer and scheduler noise on a short stage.</summary>
    public const double Floor = 5.0;
    public const int Runs = 7;

    /// <summary>
    /// Edits timed after a build: one std function's body, one world's tick, and a std sentence its callers rely on. The cold
    /// column rebuilds the edit in the session that built the sources before it (as <c>serve</c> does), the warm column in a new
    /// session with the products that build kept (as <c>puckc build</c> after an edit does).
    /// </summary>
    public static readonly (string Name, string Program, string File, string Was, string Now)[] Edits = [
        ("edit-body", "std", "src/std/segments.puck", "return a.p * b.q > b.p * a.q", "return a.p * b.q >= b.p * a.q"),
        ("edit-tick", "slice", "worlds/slice/slice.puck", "pos = clamp(pos + vel, (-1, -1), (1, 1))", "pos = clamp(pos + vel, (-1, -1), (1, 0.5))"),
        ("edit-sentence", "node", "src/std/presents.puck", "-> u64 in 0..=4294967302 {", "-> u64 in 0..=4294967303 {"),
    ];

    /// <summary>Which column a timed stage belongs to.</summary>
    public static string Column(string stage) => stage switch {
        "words" or "examples" => "check",
        "hash" => "lower",
        _ => Columns.Contains(stage) ? stage : "link",
    };

    /// <summary>The programs on the board: std alone, the node, then each world with std.</summary>
    public static List<(string Name, IReadOnlyList<string> Paths)> Programs(string home) {
        var all = Compiler.Programs.All(home);
        return [("std", [Path.Combine(home, "src", "std")]), ("node", all[0]),
            .. all.Where(p => Path.GetFileName(Path.GetDirectoryName(p[0])) == "worlds").Select(p => (Path.GetFileName(p[0]), p)).OrderBy(p => p.Item1, StringComparer.Ordinal)];
    }

    /// <summary>One build of <paramref name="sources"/> with the shelf at <paramref name="kept"/>: each column's milliseconds.</summary>
    /// <remarks>With <paramref name="session"/>, builds in it; its shelf must be <paramref name="shelf"/>, which <paramref name="write"/> writes.</remarks>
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

    /// <summary>Measures every program: per line (<c>program stage</c>), the cold and warm medians and the runs behind them.</summary>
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
                    if (r == 0) continue;                                    // the first pair warms the process, not the shelf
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
                if (edited.SequenceEqual(before)) throw new InvalidOperationException($"{name}: no source is {file}");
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
                said?.Invoke($"{name}: {resident.Min(c => c["total"]):0.0} ms in the session, {shelved.Min(w => w["total"]):0.0} ms from kept products");
                foreach (var column in Columns) lines.Add(($"{name} {column}", [.. resident.Select(c => c[column])], [.. shelved.Select(w => w[column])]));
            }
        } finally {
            if (Directory.Exists(kept)) Directory.Delete(kept, true);
        }
        return lines;
    }

    static string Once(string text, string was, string now) {
        var at = text.IndexOf(was, StringComparison.Ordinal);
        if (at < 0 || text.IndexOf(was, at + 1, StringComparison.Ordinal) >= 0) throw new InvalidOperationException($"`{was}` is not in the source once");
        return string.Concat(text.AsSpan(0, at), now, text.AsSpan(at + was.Length));
    }

    public static double Median(IEnumerable<double> values) {
        var all = values.Order().ToArray();
        return all.Length == 0 ? 0 : all.Length % 2 == 1 ? all[all.Length / 2] : (all[all.Length / 2 - 1] + all[all.Length / 2]) / 2;
    }

    static string Ms(double v) => v.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Reads a board: each line's cold and warm milliseconds by <c>program stage</c>.</summary>
    public static Dictionary<string, (double Cold, double Warm)> Lines(IEnumerable<string> board) =>
        board.Where(l => !l.StartsWith('#') && l.Trim().Length > 0).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ToDictionary(p => $"{p[0]} {p[1]}", p => (double.Parse(p[2], CultureInfo.InvariantCulture), double.Parse(p[3], CultureInfo.InvariantCulture)), StringComparer.Ordinal);

    /// <summary>Writes a board: the header, then one line per <c>program stage</c> in the order given.</summary>
    public static IEnumerable<string> Written(IEnumerable<string> header, IEnumerable<(string Line, double Cold, double Warm)> lines) =>
        header.Concat(lines.Select(l => l.Line.Split(' ') is var p ? $"{p[0],-8} {p[1],-9} {Ms(l.Cold),9} {Ms(l.Warm),9}" : ""));

    /// <summary>Whether <paramref name="now"/> is slower than <paramref name="kept"/> beyond the noise.</summary>
    public static bool Slower(double now, double kept) => now > kept * (1 + Share) && now - kept > Floor;

    /// <summary>Measures, prints each line beside the kept board and flags slower ones; with <paramref name="keep"/> replaces the board. Gives the count flagged.</summary>
    public static int Say(string home, bool keep, int runs, Action<string> say) {
        var file = Path.Combine(home, "spec", "times.txt");
        var stored = File.Exists(file) ? Lines(File.ReadAllLines(file)) : [];
        var measured = Measure(home, runs, say);
        var now = measured.Select(m => (m.Line, Cold: m.Cold.Min(), Warm: m.Warm.Min())).ToList();
        // Noise: each line's spread over its runs, as a share of its median, for lines long enough to read.
        var spreads = measured.SelectMany(m => new[] { m.Cold, m.Warm }).Where(r => r.Min() >= 5).Select(r => (Median(r) - r.Min()) / r.Min()).Order().ToArray();
        var flagged = 0;
        foreach (var (line, cold, warm) in now) {
            var was = stored.TryGetValue(line, out var w) ? w : ((double, double)?)null;
            var slow = was is { } k && (Slower(cold, k.Item1) || Slower(warm, k.Item2));
            if (slow) flagged++;
            say($"{line,-18} {Ms(cold),9} {Ms(warm),9}{(was is { } x ? $"   kept {Ms(x.Item1)} {Ms(x.Item2)}" : "   new")}{(slow ? "   SLOWER" : "")}");
        }
        var p50 = spreads.Length == 0 ? 0 : spreads[spreads.Length / 2];
        var p90 = spreads.Length == 0 ? 0 : spreads[(int)(spreads.Length * 0.9)];
        say($"noise: a line's median run is {p50:P0} above its least at the median line and {p90:P0} at the 90th; slower means more than {Share:P0} and {Floor} ms");
        if (keep) {
            string[] header = [
                $"# milliseconds to compile on {Environment.ProcessorCount} threads: the least of {runs} builds in one process after one more, cold (no kept products) then warm (the products the cold build kept)",
                $"# a line is slower when it passes its kept time by more than {Share:P0} and {Floor} ms in either column; total is the wall time of the build",
                "# edit-body, edit-tick and edit-sentence rebuild one edit (Times.Edits): in the session that built before it, then from the products that build kept",
            ];
            File.WriteAllText(file, string.Concat(Written(header, now).Select(l => l + "\n")));
            say($"kept {file}");
        }
        return keep ? 0 : flagged;
    }
}
