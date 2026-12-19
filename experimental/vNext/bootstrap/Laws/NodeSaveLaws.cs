using System.Globalization;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>The node saving a world as it plays (spec/release.md §4), in the laws' time, so that a minute is as long as its work.</summary>
public static unsafe partial class NodeLaws {
    static InstallRecord OneWorldInstalled => new("test", Digest.Of("the active stub"u8), default, default, 0, Release, 1, new[] { new InstalledWorld("slice", new string('0', 32), Slice.World) });

    /// <summary>Calls <paramref name="then"/> each time the record of the host's store has another line for its world.</summary>
    static void EachSave(NodeHost h, Action<InstalledCheckpoint> then) {
        var path = Path.Combine(h.Store.Path, "install");
        var (last, looked) = (File.Exists(path) ? InstallRecord.Parse(File.ReadAllText(path)).Checkpoints.SingleOrDefault() : null, 0UL);
        h.Between += () => {
            var tick = h.Number("worlds[0]/tick");
            if (tick == looked || !File.Exists(path)) {
                return;
            }
            looked = tick;
            var line = InstallRecord.Parse(File.ReadAllText(path)).Checkpoints.SingleOrDefault();
            if (line != last && line is not null) {
                last = line;
                then(line);
            }
        };
    }

    static Dictionary<Digest, byte[]> ObjectsOf(StoreDirectory store) =>
        Directory.GetFiles(Path.Combine(store.Path, "objects")).ToDictionary(f => Digest.Parse(Path.GetFileName(f), "LAW", "object"), File.ReadAllBytes);

    /// <summary>
    /// A world of devices is saved once a minute of the node's clock, after the ticks of that minute, and the line of the record goes on with it; only the two saves
    /// the line names stay in the store. The quit writes its own. And its recording, played again by a node that saves nothing, gives the very checkpoint: the
    /// saves are nowhere in the simulation.
    /// </summary>
    [Law("node/save-minute", Slow = true)]
    public static void SaveMinute() {
        var first = Slices.First.Worlds.Single();
        Digest quit, tape;
        byte[] recording;
        ulong end;
        using (var h = Host(Slices.First)) {
            File.WriteAllText(Path.Combine(h.Store.Path, "install"), OneWorldInstalled.Text);
            var lines = new List<(InstalledCheckpoint Line, Checkpoint Saved)>();
            var snapshots = new List<Digest>();
            EachSave(h, line => {
                var c = Checkpoint.Decode(h.Store.Get(line.Checkpoint));
                var arena = PlaySnapshot.Arena(c, h.Store.Get(c.Snapshot));
                Assert.Bytes(PlaySnapshot.Encode(c.World, c.Tick, arena), h.Store.Get(c.Snapshot), "the snapshot has its header");
                Assert.Equal(c.State, StateHash.Compute(c.World, c.Tick, first.Plan.SimPlan, arena), "the arena gives the checkpoint's state");
                lines.Add((line, c));
                snapshots.Add(c.Snapshot);
            });
            var moved = 0UL;
            h.Between += () => {
                var tick = h.Number("worlds[0]/tick");
                if (tick > moved && tick % 41 == 1) {
                    moved = tick;
                    var ring = (nint)h.Call(Entry, "events");
                    DeviceRing.Put(ring, 1, 0, 5, (int)(tick * 7919 % 60000) - 30000);
                    DeviceRing.Put(ring, 1, 1, 5, (int)(tick * 104729 % 60000) - 30000);
                }
            };
            QuitAfter(h, Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)) with { Record = true }, 3 * 3600 + 900);
            (quit, end) = KeptCheckpoint(h);
            var told = $"; the log:\n{string.Join('\n', h.Log)}";
            Assert.Equal("3601 7201 10801", string.Join(' ', lines.Select(l => l.Saved.Tick)), $"the ticks of the saves{told}");
            Assert.True(lines.Zip(lines.Skip(1)).All(p => p.Second.Line.Older == p.First.Line.Checkpoint), $"each continues the one before{told}");
            var now = InstallRecord.Parse(File.ReadAllText(Path.Combine(h.Store.Path, "install"))).Checkpoints.Single();
            Assert.Equal(new InstalledCheckpoint(Slice.World, quit) { Older = lines[2].Line.Checkpoint }, now, $"the quit's continues the last{told}");
            Assert.Equal("False False True", string.Join(' ', lines.Select(l => h.Store.Has(l.Line.Checkpoint))), $"the checkpoints still there{told}");
            Assert.Equal("False False True", string.Join(' ', snapshots.Select(h.Store.Has)), $"the snapshots still there{told}");
            Assert.True(!h.Log.Any(l => l.Contains("saved", StringComparison.Ordinal)), $"a save that goes well is not said{told}");
            var words = h.Log.Single(l => l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ');
            tape = Digest.Parse(words[^1], "LAW", "recording");
            recording = h.Store.Get(tape);
            Assert.True(Recording.Decode(recording).Inputs.Any(i => i.Commands.Count > 0), "a stick moved it");
        }
        using (var h = Host(Slices.First)) {
            File.WriteAllText(Path.Combine(h.Store.Path, "install"), OneWorldInstalled.Text);
            h.Store.Put(recording);
            h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, tape)));
            h.Settle();
            Stop(h);
            Assert.Equal((quit, end), KeptCheckpoint(h), "the recording, played without saves, ends in the same checkpoint");
            Assert.Equal(OneWorldInstalled.Text, File.ReadAllText(Path.Combine(h.Store.Path, "install")), "a replay is not saved");
        }
    }

    /// <summary>
    /// The newest save damaged, and the world, at rest, goes on from the one before to the same tick and the same arena: the new save has the very name of the
    /// damaged file. The store mends it, a kill right after finds it whole, and it stays in the store once newer ones continue it, for it was there before this run.
    /// </summary>
    [Law("node/save-same-name", Slow = true)]
    public static void SaveSameName() {
        var first = Slices.First.Worlds.Single();
        // A run from a line, killed as it has saved so many times: its record and store then. A save that leaves the line as it was is seen by what the node
        // says it goes on from.
        (InstallRecord Record, Dictionary<Digest, byte[]> Objects, string Log) Run(InstallRecord record, Dictionary<Digest, byte[]>? objects, int saves) {
            using var h = Host(Slices.First);
            foreach (var (name, bytes) in objects ?? []) {
                File.WriteAllBytes(Path.Combine(h.Store.Path, "objects", name.ToString()), bytes);
            }
            var install = Path.Combine(h.Store.Path, "install");
            File.WriteAllText(install, record.Text);
            (InstallRecord, Dictionary<Digest, byte[]>)? then = null;
            var count = 0;
            var line = record.Checkpoints.SingleOrDefault();
            var last = 0UL;
            h.Between += () => {
                if (h.Number("worlds[0]/saved") is var saved && saved > last) {
                    last = saved;
                    if (++count == saves) {
                        then = (InstallRecord.Parse(File.ReadAllText(install)), ObjectsOf(h.Store));
                        h.Quit();
                    }
                }
            };
            h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero) { Checkpoint = line?.Checkpoint ?? Digest.Zero, Older = line?.Older ?? Digest.Zero }));
            Assert.Equal(0u, h.Finish(), "run returns 0");
            var log = string.Join('\n', h.Log);
            return then is { } t ? (t.Item1, t.Item2, log) : throw new LawFailure($"the world was saved {count} times of {saves}; the log:\n{log}");
        }
        // Each run's first tick is due as it starts, so the run that comes to the same tick is one that began where the damaged save's did.
        var begun = Run(OneWorldInstalled, null, 1);
        var played = Run(begun.Record, begun.Objects, 1);
        var line = played.Record.Checkpoints.Single();
        var newer = Checkpoint.Decode(played.Objects[line.Checkpoint]);
        Assert.Equal((7202UL, 3601UL), (newer.Tick, Checkpoint.Decode(played.Objects[line.Older]).Tick), "the two saves");
        foreach (var (what, damaged) in new[] { ("its snapshot", newer.Snapshot), ("the checkpoint", line.Checkpoint) }) {
            var objects = new Dictionary<Digest, byte[]>(played.Objects) { [damaged] = [1, 2, 3] };
            var again = Run(played.Record, objects, 1);
            Assert.True(again.Log.Contains("resumes after tick 3601 ", StringComparison.Ordinal), $"{what}: it goes on from the older; the log:\n{again.Log}");
            var now = again.Record.Checkpoints.Single();
            Assert.Equal((line.Checkpoint, line.Older), (now.Checkpoint, now.Older), $"{what}: the same save again; the log:\n{again.Log}");
            Assert.Bytes(played.Objects[damaged], again.Objects[damaged], $"{what}: mended");
            var later = Run(again.Record, again.Objects, 3);
            Assert.True(later.Log.Contains($"resumes after tick 7202 from checkpoint {line.Checkpoint}", StringComparison.Ordinal), $"{what}: a kill after it, and it resumes there; the log:\n{later.Log}");
            var whole = Run(played.Record, objects, 4);
            Assert.True(whole.Objects.ContainsKey(line.Checkpoint) && whole.Objects.ContainsKey(newer.Snapshot), $"{what}: what was there before the run is not removed");
            Assert.True(whole.Record.Checkpoints.Single().Checkpoint != line.Checkpoint, $"{what}: though the line has gone on");
        }
    }

    /// <summary>
    /// A quit while a save is still being stored, as on a disk that takes its time: the node keeps its own checkpoint without waiting for it, and the save, no longer
    /// wanted, leaves the record alone and nothing in the store.
    /// </summary>
    [Law("node/save-quit", Slow = true)]
    public static void SaveQuit() {
        using var h = Host(Slices.First);
        var install = Path.Combine(h.Store.Path, "install");
        File.WriteAllText(install, OneWorldInstalled.Text);
        var (kept, saves) = (false, 0);
        h.Saving = () => {
            if (++saves == 2) {
                h.Quit();
                kept = SpinWait.SpinUntil(() => h.Log.Any(l => l.Contains(": checkpoint ", StringComparison.Ordinal)), 20_000);
            }
        };
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), "run returns 0");
        Assert.True(kept, $"the quit's checkpoint is kept while the save is not yet stored; the log:\n{string.Join('\n', h.Log)}");
        var (quit, tick) = KeptCheckpoint(h);
        var line = InstallRecord.Parse(File.ReadAllText(install)).Checkpoints.Single();
        Assert.Equal((quit, 3601UL), (line.Checkpoint, Checkpoint.Decode(h.Store.Get(line.Older)).Tick), "the line: the quit's, after the first save");
        Assert.Equal(2, ObjectsOf(h.Store).Values.Count(b => b.AsSpan().StartsWith("puck.checkpoint.v2"u8)), "the checkpoints in the store");
        Assert.Equal(1, ObjectsOf(h.Store).Values.Count(b => b.AsSpan().StartsWith("puck.save.v1"u8)), "the snapshots made in play");
        Assert.True(tick > 3601, "the world went on from the first save");
    }

    /// <summary>
    /// What a save costs: the tick thread's copy of an arena, the slice's and one of 4 MiB, and what an hour of it writes. A record of the machine, with a bar
    /// only where a tick would be late for it.
    /// </summary>
    [Law("measure/save-copy", Slow = true)]
    public static void SaveCopy() {
        using var code = new MappedModules(MappedModules.Node.Value, "Bytes");
        var slice = (int)Slices.First.Worlds.Single().Plan.ArenaSize;
        foreach (var bytes in new[] { slice, 4 << 20 }) {
            using var from = new Room(bytes);
            using var to = new Room(bytes);
            new Random(1).NextBytes(from.Span);
            var took = new List<double>();
            for (var i = 0; i < 200; i++) {
                var at = System.Diagnostics.Stopwatch.GetTimestamp();
                code.Call("Bytes", "copy_wide", to, from, bytes);
                took.Add(System.Diagnostics.Stopwatch.GetElapsedTime(at).TotalMicroseconds);
            }
            Assert.True(from.Span.SequenceEqual(to.Span), "the copy");
            took.Sort();
            Console.WriteLine($"save-copy: {bytes} bytes: median {took[100]:0} us, p99 {took[198]:0}, longest {took[199]:0}; an hour of saves writes {60L * (bytes + PlaySnapshot.HeaderSize + Checkpoint.Size) / 1048576.0:0.0} MiB and the record 60 times");
            Assert.True(took[100] < 2000, "a copy is well within a tick");
        }
        using var odd = new Room(Enumerable.Range(0, 200).Select(i => (byte)i).ToArray());
        for (var n = 0; n < 100; n++) {
            using var there = new Room(200);
            code.Call("Bytes", "copy_wide", there + 3, odd + 5, n);
            Assert.True(there.Span.Slice(3, n).SequenceEqual(odd.Span.Slice(5, n)) && there.Span[3 + n] == 0, $"{n} bytes, unaligned, and not one more");
        }
    }

    /// <summary>A record that cannot be read loses the saves and not the world: the node says so once, however many minutes it lasts, and saves again once it can.</summary>
    [Law("node/save-refused", Slow = true)]
    public static void SaveRefused() {
        using var h = Host(Slices.First);
        var install = Path.Combine(h.Store.Path, "install");
        var before = ObjectsOf(h.Store).Count;
        var during = 0;
        var saved = new List<ulong>();
        EachSave(h, line => saved.Add(Checkpoint.Decode(h.Store.Get(line.Checkpoint)).Tick));
        h.Between += () => {
            if (during == 0 && h.Number("worlds[0]/tick") >= 3 * 3600 + 900) {
                during = ObjectsOf(h.Store).Values.Count(b => b.AsSpan().StartsWith("puck.checkpoint.v2"u8) || b.AsSpan().StartsWith("puck.save.v1"u8)) + 1;
                File.WriteAllText(install, OneWorldInstalled.Text);
            }
        };
        QuitAfter(h, Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, Digest.Zero)), 5 * 3600 + 900);
        var told = $"; the log:\n{string.Join('\n', h.Log)}";
        Assert.Equal(1, h.Log.Count(l => l.EndsWith("its play could not be saved now; it goes on, and is saved again in a minute", StringComparison.Ordinal)), $"it is said once{told}");
        Assert.Equal(1, during, $"saves that failed leave nothing in the store (one more than them){told}");
        Assert.Equal("14401 18001", string.Join(' ', saved), $"the saves since{told}");
    }
}
