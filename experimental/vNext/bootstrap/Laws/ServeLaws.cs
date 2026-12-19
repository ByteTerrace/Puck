using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class ServeLaws {
    [Law("serve/bad-first-save")]
    public static void BadFirstSave() {
        var dir = Directory.CreateTempSubdirectory("puckc-draft-");
        try {
            var file = Path.Combine(dir.FullName, "draft.puck");
            File.WriteAllText(file, new string(' ', Source.MostCharacters + 1));
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var lines = new List<string>();
            new Serve([file], Path.Combine(dir.FullName, "out"), line => {
                lines.Add(line);
                if (line.StartsWith("watching", StringComparison.Ordinal)) {
                    File.WriteAllText(file, FrontLaws.Fixture("slice"));
                }
                if (line.Contains("world slice plan", StringComparison.Ordinal)) {
                    stop.Cancel();
                }
            }).Run(stop.Token);
            Assert.True(lines.Any(l => l.Contains("S009", StringComparison.Ordinal))
                && lines.Any(l => l.Contains("world slice plan", StringComparison.Ordinal)), string.Join("\n", lines));
        } finally {
            dir.Delete(true);
        }
    }

    /// <summary>The first build after a restart is an edit to the plan on disk, just as a later save is.</summary>
    [Law("serve/restart")]
    public static void Restart() {
        var dir = Directory.CreateTempSubdirectory("puckc-restart-");
        try {
            var file = Path.Combine(dir.FullName, "slice.puck");
            var output = Path.Combine(dir.FullName, "out");
            File.WriteAllText(file, FrontLaws.Fixture("slice"));
            Assert.Equal(0, Compiler.Program.Main(["compose", file, "--out", output]), "initial compose");
            var first = Files.Load(output, "slice")!.Plan;
            string RestartWith(string fixture) {
                File.WriteAllText(file, FrontLaws.Fixture(fixture));
                var log = new List<string>();
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                new Serve([file], output, line => {
                    log.Add(line);
                    if (line.StartsWith("watching", StringComparison.Ordinal)) {
                        stop.Cancel();
                    }
                }).Run(stop.Token);
                return string.Join("\n", log);
            }
            var refusal = RestartWith("slice-intpos");
            Assert.True(refusal.Contains("error LAY08", StringComparison.Ordinal), refusal);
            Assert.Equal(first.Hash, Files.Load(output, "slice")!.Plan.Hash, "a refusal keeps the head");
            var success = RestartWith("slice-spin");
            var after = Files.Load(output, "slice")!.Plan;
            Assert.Equal(1, after.Migrations.Count, success);
            Assert.Equal(first.ArenaDigest, after.Migrations[0].From, "the migration reads the previous arena");
        } finally {
            dir.Delete(true);
        }
    }

    [GeneratedRegex(@"^slice\.puck: rebuilt shape in [0-9.]+ ms, [0-9.]+ ms from the save \(wake [0-9.]+, read [0-9.]+, parse [0-9.]+, check [0-9.]+, lower [0-9.]+, inline [0-9.]+, x86-64 [0-9.]+, spir-v [0-9.]+, image [0-9.]+, compose [0-9.]+, write [0-9.]+\)$")]
    private static partial Regex Rebuilt();

    /// <summary>A save lands while the compiler reads: the read must not hold the file against its editor.</summary>
    [Law("serve/shares")]
    public static void Shares() {
        var file = Path.GetTempFileName();
        try {
            File.WriteAllText(file, FrontLaws.Fixture("slice"));
            using var stop = new CancellationTokenSource();
            var reader = new Thread(() => {
                while (!stop.IsCancellationRequested) {
                    try {
                        Files.Read(Path.GetDirectoryName(file)!, file);
                    } catch (IOException) {
                        // the editor holds it for this moment; serve looks again
                    }
                }
            });
            reader.Start();
            try {
                for (var i = 0; i < 500; i++) {
                    File.WriteAllText(file, FrontLaws.Fixture("slice"));
                }
            } finally {
                stop.Cancel();
                reader.Join();
            }
        } finally {
            File.Delete(file);
        }
    }

    /// <summary>An editor can truncate first and write later. An empty input set must not count as an
    /// intervening successful rebuild. The watcher must remain able to see the finished save.</summary>
    [Law("serve/truncate-then-write")]
    public static void TruncateThenWrite() {
        var dir = Directory.CreateTempSubdirectory("puckc-save-");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var log = new BlockingCollection<string>();
        var file = Path.Combine(dir.FullName, "slice.puck");
        var output = Path.Combine(dir.FullName, "out");
        File.WriteAllText(file, FrontLaws.Fixture("slice"));
        var worker = new Thread(() => new Serve([file], output, log.Add).Run(stop.Token));
        worker.Start();
        try {
            while (!log.Take(stop.Token).StartsWith("watching", StringComparison.Ordinal)) { }
            using (var stream = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.Read)) {
                Assert.True(!log.TryTake(out var partial, 150), $"a truncated save was reported: {partial}");
                stream.Write(System.Text.Encoding.UTF8.GetBytes(FrontLaws.Fixture("slice-constant")));
            }
            var saved = log.Take(stop.Token);
            Assert.True(Rebuilt().IsMatch(saved), saved);
        } finally {
            stop.Cancel();
            worker.Join();
            dir.Delete(true);
        }
    }

    /// <summary>
    /// puckc serve over a real file: ten saves of the constant, each rebuilt with every stage's time in the log; an edit
    /// that is refused leaves the plan that runs; and the products on disk are the last plan's, each under its own hash.
    /// </summary>
    [Law("serve/edits")]
    public static void Edits() {
        var dir = Directory.CreateTempSubdirectory("puckc-serve-").FullName;
        var log = new BlockingCollection<string>();
        var lines = new List<string>();
        string Next(Func<string, bool> wanted, string what) {
            while (log.TryTake(out var line, 20_000)) {
                lines.Add(line);
                if (wanted(line)) {
                    return line;
                }
            }
            throw new LawFailure($"no log line for {what} within 20 s:\n{string.Join("\n", lines)}");
        }
        using var stop = new CancellationTokenSource();
        try {
            var (file, output) = (Path.Combine(dir, "slice.puck"), Path.Combine(dir, "out"));
            var text = FrontLaws.Fixture("slice");
            File.WriteAllText(file, text);
            var serve = new Thread(() => new Serve([file], output, log.Add).Run(stop.Token));
            serve.Start();
            Next(l => l.StartsWith("watching", StringComparison.Ordinal), "the start");
            var plans = new HashSet<string>();
            for (var i = 1; i <= 10; i++) {
                File.WriteAllText(file, text.Replace("0.004", $"0.{4 + i:000}", StringComparison.Ordinal));
                Next(Rebuilt().IsMatch, $"save {i}, with each stage's time");
                plans.Add(Next(l => l.StartsWith("  world slice plan", StringComparison.Ordinal), $"save {i}'s plan"));
            }
            Assert.Equal(10, plans.Count, "ten constants, ten plans");
            var last = plans.Last().Split(' ')[^1];
            File.WriteAllText(file, FrontLaws.Fixture("slice-intpos"));
            Next(l => l.Contains("error LAY08", StringComparison.Ordinal), "the refused edit");
            Next(l => l.EndsWith("the running version is unchanged", StringComparison.Ordinal), "what still runs");
            Assert.Equal(last, File.ReadAllText(Path.Combine(output, "w", "slice")).Trim(), "the world's plan on disk is the last accepted one");
            File.WriteAllText(file, FrontLaws.Fixture("slice-spin"));
            Next(Rebuilt().IsMatch, "the added field after it");
            Next(l => l.StartsWith("  world slice plan", StringComparison.Ordinal), "its plan");
            stop.Cancel();
            Assert.True(serve.Join(10_000), "serve ends when it is told to");
            foreach (var o in Directory.GetFiles(Path.Combine(output, "o"))) {
                Assert.Equal(Path.GetFileName(o), Digest.Of(File.ReadAllBytes(o)).ToString(), "a product is named by its hash");
            }
            var plan = Files.Load(output, "slice")!.Plan;
            Assert.Equal(1, plan.Migrations.Count, "the plan on disk migrates from the last constant's arena");
        } finally {
            stop.Cancel();
            Thread.Sleep(50);
            Directory.Delete(dir, true);
        }
    }
}
