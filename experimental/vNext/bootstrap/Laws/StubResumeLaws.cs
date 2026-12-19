using System.Diagnostics;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The real node over an installed world whose checkpoints are damaged, missing or held (spec/input.md §4, Resume): it resumes or does not start, and never begins again.</summary>
public static partial class StubLaws {
    /// <summary>A node's store played and quit twice, its record's line, and the ticks of its two checkpoints.</summary>
    static (string Root, InstalledCheckpoint Line, Checkpoint Newer, Checkpoint Older) PlayedTwice(string name) {
        var (root, _, _) = NodeStore(name);
        PlayedOnce(root);
        PlayedOnce(root);
        var line = RecordOf(root).Checkpoints.Single();
        Checkpoint Of(Digest d) => Checkpoint.Decode(File.ReadAllBytes(Path.Combine(root, "objects", Hex(d))));
        return (root, line, Of(line.Checkpoint), Of(line.Older));
    }

    /// <summary>
    /// The real node a hundred times: quit, killed at a random moment or as it keeps its checkpoint, its newer checkpoint or snapshot damaged,
    /// both damaged, or the newer held for a moment. The world is never at genesis and never behind the tick the record names, but where the
    /// log said that a checkpoint is refused; a quit takes it on.
    /// </summary>
    [Law("stub/resume-hundred", Slow = true, Most = 112, Keeps = 32, Within = 400)]
    public static void ResumeHundred() {
        using var turn = Desktop.Turn();
        var (root, first, _, _) = PlayedTwice("resume-hundred");
        string Object(Digest d) => Path.Combine(root, "objects", Hex(d));
        Checkpoint Of(Digest d) => Checkpoint.Decode(File.ReadAllBytes(Object(d)));
        var prefix = $"world slice {Hex(first.World)[..8]}: ";
        var random = new Random(2026_12_19);
        var happened = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (var run = 0; run < 100; run++) {
            var line = RecordOf(root).Checkpoints.Single();
            var (newer, older) = (Of(line.Checkpoint), Of(line.Older));
            var saved = new Dictionary<string, byte[]>();
            void Damage(Digest d) {
                saved[Object(d)] = File.ReadAllBytes(Object(d));
                if (random.Next(2) == 0) {
                    File.Delete(Object(d));
                } else {
                    File.WriteAllBytes(Object(d), saved[Object(d)][..^1]);
                }
            }
            var what = random.Next(7) switch { 0 => "killed", 1 => "killed as it quits", 2 => "newer damaged", 3 => "both damaged", 4 when Windows => "held a moment", _ => "quit" };
            FileStream? held = null;
            if (what is "newer damaged" or "both damaged") {
                Damage(random.Next(2) == 0 || newer.Snapshot == older.Snapshot ? line.Checkpoint : newer.Snapshot);
            }
            if (what is "both damaged") {
                Damage(line.Older);
            }
            if (what is "held a moment") {
                held = Hold(Object(random.Next(2) == 0 ? line.Checkpoint : newer.Snapshot), FileShare.None);
                _ = Task.Delay(random.Next(1500)).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
            }
            List<string> lines;
            if (what.StartsWith("killed", StringComparison.Ordinal)) {
                using var p = Start("run", root);
                try {
                    lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal));
                    if (what is "killed as it quits") {
                        RequestQuit(p.Id);
                    }
                    Thread.Sleep(random.Next(what is "killed as it quits" ? 80 : 300));
                } finally {
                    Killed(p);
                }
            } else {
                lines = PlayedOnce(root);
            }
            happened[what] = happened.GetValueOrDefault(what) + 1;
            var now = RecordOf(root).Checkpoints.Single();
            var told = $"run {run}, {what}, from tick {newer.Tick} after {older.Tick}; it said:\n{string.Join('\n', lines)}";
            Assert.True(!lines.Contains(prefix + "accepted 0"), $"never genesis: {told}");
            var (from, tick) = what is "newer damaged" ? (line.Older, older.Tick) : (line.Checkpoint, newer.Tick);
            if (what is "both damaged") {
                Assert.True(lines.Any(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Contains(" does not start", StringComparison.Ordinal)), $"the log says so: {told}");
            } else {
                Assert.True(lines.Any(l => l == $"{prefix}resumes after tick {tick} from checkpoint {from}"), $"it goes on from {tick}: {told}");
            }
            if (what is "both damaged" || (what.StartsWith("killed", StringComparison.Ordinal) && now == line)) {
                Assert.Equal(line, now, $"the record: {told}");
            } else {
                Assert.Equal(from, now.Older, $"the record has what it went on from: {told}");
                Assert.True(Of(now.Checkpoint).Tick > tick, $"the world went on: {told}");
            }
            foreach (var (path, bytes) in saved) {          // the player puts them back, as from a copy
                File.WriteAllBytes(path, bytes);
            }
        }
        var last = Of(RecordOf(root).Checkpoints.Single().Checkpoint).Tick;
        Console.WriteLine($"resume-hundred: from tick {Of(first.Checkpoint).Tick} to {last}; {string.Join(", ", happened.Select(h => $"{h.Key} {h.Value}"))}");
        Assert.True(happened.Count == (Windows ? 6 : 5), "every kind was drawn");
    }

    /// <summary>
    /// A trial of the real stub and node over a world whose two checkpoints are both damaged: it is promoted once the node has run for five seconds
    /// after its verdict, and a trial that ends before that is not. One whose checkpoint another program holds is not either: that world could start.
    /// </summary>
    [Law("stub/trial-lost-saves", Slow = true, Most = 112, Keeps = 32, Within = 120)]
    public static void TrialLostSaves() {
        using var turn = Desktop.Turn();
        var (root, line, _, _) = PlayedTwice("trial-lost-saves");
        var install = Path.Combine(root, "install");
        string Object(Digest d) => Path.Combine(root, "objects", Hex(d));
        var trial = RecordOf(root) with { Trial = Named("the trial"), Attempts = 1 };
        (TimeSpan Verdict, TimeSpan Promoted, string Said) Tried(TimeSpan after) {
            File.WriteAllText(install, trial.Text);
            using var p = Start("run", root, "--trial");
            try {
                var said = string.Join('\n', Said(p, l => l.Contains(" does not start", StringComparison.Ordinal)));
                Assert.True(said.Contains(" does not start", StringComparison.Ordinal), $"the world does not start; it said:\n{said}");
                var watch = Stopwatch.StartNew();
                while (watch.Elapsed < after && RecordOf(root).Active != trial.Trial) {
                    Thread.Sleep(20);
                }
                return (after, watch.Elapsed, said);
            } finally {
                Killed(p);
            }
        }
        var whole = new[] { line.Checkpoint, line.Older }.ToDictionary(Object, d => File.ReadAllBytes(Object(d)));
        foreach (var path in whole.Keys) {
            File.WriteAllBytes(path, [1]);
        }
        Tried(TimeSpan.FromSeconds(2));
        Assert.Equal((trial with { Attempts = 2 }).Text, File.ReadAllText(install), "a trial that ends two seconds after the verdict");
        var (_, took, told) = Tried(TimeSpan.FromSeconds(20));
        var now = RecordOf(root);
        Assert.Equal((trial.Trial, trial.Active, Digest.Zero, 0), (now.Active, now.Previous, now.Trial, now.Attempts), $"the trial is promoted; it said:\n{told}");
        Assert.True(took > TimeSpan.FromSeconds(4), $"it was promoted {took.TotalSeconds:0.0} s after the verdict");
        Assert.Equal(line, now.Checkpoints.Single(), "the world's line");
        foreach (var (path, bytes) in whole) {
            File.WriteAllBytes(path, bytes);
        }
        if (Windows) {
            using var held = Hold(Object(line.Checkpoint), FileShare.None);
            Tried(TimeSpan.FromSeconds(7));
            Assert.Equal((trial with { Attempts = 2 }).Text, File.ReadAllText(install), "a trial whose world's checkpoint is held");
        }
    }

    /// <summary>One run of the stub until a line ends it, then what is done meanwhile, then a quit; everything it said.</summary>
    static List<string> PlayedOnce(string root, Action? once = null) {
        using var p = Start("run", root);
        try {
            var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal) || l.Contains(" does not start", StringComparison.Ordinal));
            once?.Invoke();
            Thread.Sleep(200);
            lines.AddRange(Quit(p));
            return lines;
        } finally {
            Killed(p);
        }
    }

    /// <summary>
    /// The newer checkpoint, or its snapshot, damaged, missing or refused: the log says why, the world goes on from the older one's tick, and the
    /// newer stays in the record, set aside. With the older damaged too the world does not start, and the record is as it was.
    /// </summary>
    [Law("stub/resume-older", Slow = true, Most = 112, Keeps = 32)]
    public static void ResumeOlder() {
        using var turn = Desktop.Turn();
        var (root, line, newer, older) = PlayedTwice("resume-older");
        var install = Path.Combine(root, "install");
        var good = RecordOf(root);
        string Object(Digest d) => Path.Combine(root, "objects", Hex(d));
        var prefix = $"world slice {Hex(line.World)[..8]}: ";
        void Case(string what, string code, Digest name, (Digest Name, byte[]? Bytes)[] damage) {
            var before = good with { Checkpoints = new[] { line with { Checkpoint = name } } };
            File.WriteAllText(install, before.Text);
            var saved = damage.ToDictionary(d => d.Name, d => File.ReadAllBytes(Object(d.Name)));
            foreach (var (d, bytes) in damage) {
                if (bytes is null) {
                    File.Delete(Object(d));
                } else {
                    File.WriteAllBytes(Object(d), bytes);
                }
            }
            var lines = PlayedOnce(root);
            var said = string.Join('\n', lines);
            Assert.True(lines.Any(l => l.StartsWith($"{prefix}checkpoint {name} does not restore: {code} ", StringComparison.Ordinal)), $"{what}: {code}; it said:\n{said}");
            Assert.True(lines.Any(l => l.StartsWith($"{prefix}resumes after tick {older.Tick} from checkpoint {line.Older}", StringComparison.Ordinal)), $"{what}: it resumes after the older; it said:\n{said}");
            var now = RecordOf(root).Checkpoints.Single();
            // At rest it can come to the very save that was damaged, which the store then mends: nothing is set aside.
            Assert.Equal((line.Older, now.Checkpoint == name ? Digest.Zero : name), (now.Older, now.Aside), $"{what}: the line");
            Assert.True(Checkpoint.Decode(File.ReadAllBytes(Object(now.Checkpoint))).Tick > older.Tick, $"{what}: the world went on");
            foreach (var d in damage.Select(d => d.Name).Append(line.Older)) {     // and now the older one too
                if (!saved.ContainsKey(d)) {
                    saved[d] = File.ReadAllBytes(Object(d));
                }
                File.WriteAllBytes(Object(d), [1]);
            }
            File.WriteAllText(install, before.Text);
            lines = PlayedOnce(root);
            said = string.Join('\n', lines);
            Assert.True(lines.Any(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Contains(" does not start", StringComparison.Ordinal) && l.Contains(Hex(line.Older), StringComparison.Ordinal)), $"{what}, and the older damaged: the world does not start, and the log says what to do; it said:\n{said}");
            Assert.True(!lines.Any(l => l.Contains(": accepted ", StringComparison.Ordinal)), $"{what}, and the older damaged: no plan runs; it said:\n{said}");
            Assert.Equal(before.Text, File.ReadAllText(install), $"{what}, and the older damaged: the record");
            foreach (var (d, bytes) in saved) {
                File.WriteAllBytes(Object(d), bytes);
            }
        }
        Digest Stored(byte[] bytes) {
            Put(root, bytes);
            return Digest.Of(bytes);
        }
        var other = File.ReadAllBytes(Object(newer.Snapshot));
        var plan = Slices.First.Worlds.Single().Plan;
        other[plan.Blocks[1].Offset] ^= 1;
        // With no one at the stick both sessions end in the same arena, so the two share a snapshot: this one, as good, has its own.
        var moved = newer with { Snapshot = Stored(other), State = StateHash.Compute(newer.World, newer.Tick, plan.SimPlan, other) };
        Case("the newer missing", "NOD05", line.Checkpoint, [(line.Checkpoint, null)]);
        Case("the newer damaged", "PKM20", line.Checkpoint, [(line.Checkpoint, [1, 2, 3])]);
        Case("its snapshot missing", "NOD05", Stored(moved.Encode()), [(moved.Snapshot, null)]);
        Case("its snapshot damaged", "PKM20", Stored(moved.Encode()), [(moved.Snapshot, other[..^1])]);
        Case("the newer cut short", "NOD16", Stored(newer.Encode()[..^1]), []);
        Case("another world's", "NOD16", Stored((newer with { World = Named("another world") }).Encode()), []);
        Case("another state", "NOD17", Stored((newer with { Snapshot = moved.Snapshot }).Encode()), []);
    }

    /// <summary>
    /// The newer checkpoint, or its snapshot, held by another program as the game starts: the log says it waits, and the world resumes after it
    /// once the program lets go. Held for longer than the patience, the world does not start, the record is as it was, and the next launch resumes after it.
    /// </summary>
    [Law("stub/resume-held", Slow = true, Most = 112, Keeps = 32, Within = 120)]   // two waits of the whole patience, 15 s
    public static void ResumeHeld() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: a Linux program cannot keep another from reading a file");
        }
        using var turn = Desktop.Turn();
        var (root, line, newer, _) = PlayedTwice("resume-held");
        var prefix = $"world slice {Hex(line.World)[..8]}: ";
        var install = Path.Combine(root, "install");
        foreach (var (what, name) in new[] { ("the checkpoint", line.Checkpoint), ("its snapshot", newer.Snapshot) }) {
            var path = Path.Combine(root, "objects", Hex(name));
            var before = File.ReadAllText(install);
            var watch = Stopwatch.StartNew();
            using (Hold(path, FileShare.None)) {
                var lines = PlayedOnce(root);
                var said = string.Join('\n', lines);
                Assert.True(lines.Any(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Contains("NOD20", StringComparison.Ordinal) && l.Contains(" does not start", StringComparison.Ordinal)), $"{what} held throughout: the world does not start; it said:\n{said}");
                Assert.True(watch.Elapsed > TimeSpan.FromSeconds(15), $"{what}: it waited {watch.Elapsed.TotalSeconds:0.0} s");
                Assert.Equal(before, File.ReadAllText(install), $"{what} held throughout: the record");
            }
            var held = Hold(path, FileShare.None);
            _ = Task.Delay(3000).ContinueWith(_ => held.Dispose(), TaskScheduler.Default);
            var after = PlayedOnce(root);
            var told = string.Join('\n', after);
            Assert.True(after.Any(l => l.StartsWith(prefix, StringComparison.Ordinal) && l.Contains("; waiting up to 15 seconds", StringComparison.Ordinal)), $"{what} held for 3 s: it says it waits; it said:\n{told}");
            Assert.True(after.Any(l => l.StartsWith($"{prefix}resumes after tick {newer.Tick} from checkpoint {line.Checkpoint}", StringComparison.Ordinal)), $"{what} held for 3 s: it resumes after it; it said:\n{told}");
            File.WriteAllText(install, before);                         // the next case begins from the same two
        }
    }
}
