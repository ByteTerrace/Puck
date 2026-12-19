using System.Diagnostics;
using System.Globalization;
using System.Text;
using Puck.Compiler;
using Puck.Formats;
using Puck.Executables;

namespace Puck.Laws;

/// <summary>A world saved as it plays (spec/release.md §4, host.save): what the stub keeps, what it removes, and what a kill costs.</summary>
public static partial class StubLaws {
    /// <summary>The stub's own code over a store, as one process of the game has it: what it saved is its alone.</summary>
    sealed unsafe class Saving(string store) : IDisposable {
        readonly StubCode stub = new(store, 1 << 20);

        public (uint Code, Digest Name) Save(Digest world, ulong tick, Digest from, byte[] snapshot, uint wanted = 1, string chain = "") {
            using var body = new Room(new Checkpoint(world, 0, tick, chain.Length == 0 ? Digest.Zero : Named(chain), Digest.Zero, default, Digest.Zero).Encode());
            using var last = new Room(from.Bytes);
            using var bytes = new Room(snapshot);
            using var word = new Room(8);
            using var name = new Room(32);
            word.Span[0] = (byte)wanted;
            var code = (uint)stub.Host("save", body, last, bytes, snapshot.Length, word, name);
            return (code, new Digest(name.Span));
        }

        public uint Quit(Digest world, Digest from, Digest name) {
            using var id = new Room(world.Bytes);
            using var last = new Room(from.Bytes);
            using var now = new Room(name.Bytes);
            return (uint)stub.Host("checkpoint", id, last, now);
        }

        public void Dispose() => stub.Dispose();
    }

    static string SaveStore(string name, params InstalledCheckpoint[] lines) {
        var store = Path.Combine(Fresh(name), "store");
        Directory.CreateDirectory(Path.Combine(store, "objects"));
        var record = new InstallRecord("test", Named("a stub"), default, default, 0, Digest.Zero, 1, lines.Select((l, i) => new InstalledWorld("family" + i.ToString(CultureInfo.InvariantCulture), new string('1', 32), l.World)).ToArray()) {
            Checkpoints = lines.OrderBy(l => Hex(l.World), StringComparer.Ordinal).ToArray()
        };
        File.WriteAllText(Path.Combine(store, "install"), record.Text);
        return store;
    }

    /// <summary>A quit's checkpoint of a world at a tick and its snapshot, the arena alone, put in a store.</summary>
    static Digest PutQuit(string store, Digest world, ulong tick, byte[] arena) {
        Put(store, arena);
        var c = new Checkpoint(world, 0, tick, Digest.Zero, Digest.Zero, default, Digest.Of(arena)).Encode();
        Put(store, c);
        return Digest.Of(c);
    }

    static SortedSet<string> InStore(string store) => new(Directory.GetFiles(Path.Combine(store, "objects")).Select(f => Path.GetFileName(f)), StringComparer.Ordinal);

    /// <summary>The checkpoints of a line, whole in the store, and their snapshots: the names of all of them.</summary>
    static IEnumerable<string> WholeLine(string store, InstalledCheckpoint line) {
        byte[] Whole(Digest name) {
            var bytes = File.ReadAllBytes(Path.Combine(store, "objects", Hex(name)));
            Assert.Equal(name, Digest.Of(bytes), "an object of a line is whole");
            return bytes;
        }
        foreach (var name in new[] { line.Checkpoint, line.Older, line.Aside }.Where(n => !n.IsZero)) {
            var snapshot = Checkpoint.Decode(Whole(name)).Snapshot;
            Whole(snapshot);
            yield return Hex(name);
            yield return Hex(snapshot);
        }
    }

    /// <summary>
    /// Two worlds at rest with one arena, each saved a hundred times at the same ticks, by one process or by two at once. The saves of one never take what the
    /// other's line names, and at the end the store has what the lines name and the quits' saves, with the one set aside, and nothing else.
    /// </summary>
    [Law("stub/save-hundred", Slow = true)]
    public static void SaveHundred() {
        var worlds = new[] { Named("one world"), Named("another world") };
        var arena = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        foreach (var processes in new[] { 1, 2 }) {
            var store = SaveStore("save-hundred", [.. worlds.Select(w => new InstalledCheckpoint(w, Named("newer")) { Older = Named("older"), Aside = Named("aside") })]);
            var quits = worlds.Select(w => new InstalledCheckpoint(w, PutQuit(store, w, 3, arena)) { Older = PutQuit(store, w, 2, arena), Aside = PutQuit(store, w, 1, [.. arena, 1]) }).ToArray();
            File.WriteAllText(Path.Combine(store, "install"), (RecordOf(store) with { Checkpoints = quits.OrderBy(l => Hex(l.World), StringComparer.Ordinal).ToArray() }).Text);
            var before = InStore(store);
            var stubs = Enumerable.Range(0, processes).Select(_ => new Saving(store)).ToArray();
            try {
                void Played(int w) {
                    var last = quits[w].Checkpoint;
                    for (var i = 1UL; i <= 100; i++) {
                        var (code, name) = stubs[w % processes].Save(worlds[w], 3 + i, last, PlaySnapshot.Encode(worlds[w], 3 + i, arena));
                        Assert.Equal(0u, code, $"save {i} of world {w}");
                        var line = RecordOf(store).Checkpoints.Single(c => c.World == worlds[w]);
                        Assert.Equal(new InstalledCheckpoint(worlds[w], name) { Older = last, Aside = quits[w].Aside }, line, $"the line after save {i}");
                        Assert.Equal(6, WholeLine(store, line).Count(), "what the line names");
                        last = name;
                    }
                }
                if (processes == 1) {
                    Played(0);
                    Played(1);
                } else {
                    Parallel.Invoke(() => Played(0), () => Played(1));
                }
                var named = RecordOf(store).Checkpoints.SelectMany(l => WholeLine(store, l));
                Assert.Equal(string.Join('\n', new SortedSet<string>(before.Concat(named), StringComparer.Ordinal)), string.Join('\n', InStore(store)), $"the store after a hundred saves by {processes}");
                // The quit's own checkpoint continues the last: the one before that leaves the line, and the store.
                var line = RecordOf(store).Checkpoints.Single(c => c.World == worlds[0]);
                Assert.Equal(0u, stubs[0].Quit(worlds[0], line.Checkpoint, PutQuit(store, worlds[0], 104, arena)), "the quit's checkpoint");
                Assert.True(!InStore(store).Contains(Hex(line.Older)) && InStore(store).Contains(Hex(line.Checkpoint)), "the save two before the quit's is gone, and the one before it there");
                WholeLine(store, RecordOf(store).Checkpoints.Single(c => c.World == worlds[1])).Count();
            } finally {
                foreach (var s in stubs) {
                    s.Dispose();
                }
            }
        }
    }

    /// <summary>
    /// A save whose name, or whose snapshot's, the store has already, whole or damaged: it is whole after, and stays when newer ones continue the save, for what was
    /// there before may be named by the one set aside.
    /// </summary>
    [Law("stub/save-found", Slow = true)]
    public static void SaveFound() {
        var world = Named("a world");
        var arena = PlaySnapshot.Encode(world, 9, [1, 2, 3, 4]);
        foreach (var (what, damaged, chain) in new[] { ("whole", "", ""), ("the snapshot damaged", "snapshot", ""), ("the checkpoint damaged", "checkpoint", ""), ("the snapshot damaged, and another chain", "snapshot", "another") }) {
            var store = SaveStore("save-found", new InstalledCheckpoint(world, Named("x")));
            var older = PutQuit(store, world, 8, [0]);
            var newer = PutQuit(store, world, 9, arena);
            var aside = PutQuit(store, world, 5, [5]);
            File.WriteAllText(Path.Combine(store, "install"), (RecordOf(store) with { Checkpoints = new[] { new InstalledCheckpoint(world, newer) { Older = older, Aside = aside } } }).Text);
            if (damaged.Length > 0) {
                File.WriteAllBytes(Path.Combine(store, "objects", Hex(damaged == "snapshot" ? Digest.Of(arena) : newer)), [9, 9]);
            }
            using var stub = new Saving(store);
            var (code, name) = stub.Save(world, 9, older, arena, chain: chain);
            Assert.Equal((0u, chain.Length == 0), (code, name == newer), $"{what}: saved, under the name it had if it is the same");
            var line = RecordOf(store).Checkpoints.Single();
            Assert.Equal(new InstalledCheckpoint(world, name) { Older = older, Aside = chain.Length == 0 ? aside : newer }, line, $"{what}: the line");
            WholeLine(store, line).Count();
            var last = name;
            for (var tick = 10UL; tick < 14; tick++) {
                (code, last) = stub.Save(world, tick, last, PlaySnapshot.Encode(world, tick, [1, 2, 3, 4]));
                Assert.Equal(0u, code, $"{what}: the save at {tick}");
            }
            var left = InStore(store);
            Assert.True(left.Contains(Hex(newer)) && left.Contains(Hex(Digest.Of(arena))), $"{what}: what was there before is there still");
            Assert.Equal(chain.Length == 0, left.Contains(Hex(name)), $"{what}: the checkpoint this process made is gone, and one it found is not");
        }
    }

    /// <summary>
    /// The stub can note three saves for each world the node plays, the one being written and the two its line names: with fewer places a save would stay in the store,
    /// and nothing would say so. The two numbers are in two programs, so nothing but this holds them together.
    /// </summary>
    [Law("stub/save-room")]
    public static void SaveRoom() {
        static int Const(string file, string name) {
            var m = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(Path.Combine(Src, file)), $@"^const {name}: u32 = ([0-9]+)\b", System.Text.RegularExpressions.RegexOptions.Multiline);
            Assert.True(m.Success, $"{file} has the constant {name}");
            return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        }
        var (places, worlds) = (Const("stub/host.puck", "saves_most"), Const("node/scheduler.puck", "worlds_most"));
        Assert.True(places >= 3 * worlds, $"{places} places for the saves of {worlds} worlds, three for each");
        Assert.True(places * 104 <= 4096, $"{places} places of 104 bytes lie in the page the stub has for them");
    }

    /// <summary>A save no longer wanted, of a world without a line, or not continuing the line: nothing of it is in the store, and the record is as it was.</summary>
    [Law("stub/save-dropped", Slow = true)]
    public static void SaveDropped() {
        var world = Named("a world");
        var store = SaveStore("save-dropped", new InstalledCheckpoint(world, Named("x")));
        var newer = PutQuit(store, world, 8, [0]);
        File.WriteAllText(Path.Combine(store, "install"), (RecordOf(store) with { Checkpoints = new[] { new InstalledCheckpoint(world, newer) } }).Text);
        var (record, objects) = (RecordOf(store).Text, string.Join('\n', InStore(store)));
        using var stub = new Saving(store);
        foreach (var (what, code, of, from, wanted) in new[] {
            ("no longer wanted", 5u, world, newer, 0u), ("not continuing the line", 3u, world, Named("another"), 1u), ("begun at genesis beside the line", 3u, world, Digest.Zero, 1u),
            ("of a world without a line", 2u, Named("no world here"), Digest.Zero, 1u),
        }) {
            Assert.Equal(code, stub.Save(of, 9, from, PlaySnapshot.Encode(of, 9, [1, 2]), wanted).Code, what);
            Assert.Equal((record, objects), (RecordOf(store).Text, string.Join('\n', InStore(store))), $"{what}: the store");
        }
    }

    /// <summary>
    /// A run that saves four times, killed or refused by the disk at each step that writes, those that remove a save the line has left among them: both checkpoints the
    /// record names are whole, with their snapshots, and the next launch goes on from them.
    /// </summary>
    [Law("stub/fault-save", Slow = true, Most = 160, Within = 240)]
    public static void FaultSave() => FaultSaveAsync().GetAwaiter().GetResult();

    /// <summary>
    /// A save in play lets go of older ones because the record no longer names them. Where a directory cannot be synced a power cut may bring back the record
    /// before that one, which does: such a store loses none of its saves.
    /// </summary>
    [Law("stub/save-unsynced", Slow = true, Most = 160)]
    public static void SaveUnsynced() => SaveUnsyncedAsync().GetAwaiter().GetResult();

    static async Task SaveUnsyncedAsync() {
        var system = File.ReadAllText(Path.Combine(Src, "stub", Windows ? "win" : "linux", "os.puck"));
        foreach (var (head, answer) in new[] { ("export fn sync_dir(path: ptr) -> bool {", "false"), ("export fn cannot_sync_dir() -> bool {", "true") }) {
            Assert.Equal(2, system.Split(head).Length, $"'{head}' is in the os module once");
            system = system.Replace(head, $"{head}\n  if true {{ return {answer} }}\n ", StringComparison.Ordinal);
        }
        var bytes = File.ReadAllBytes(FaultyProgram("save-unsynced", "Stub", '-', StubFiles(Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux), system: system));
        var a = (Hex: Hex(Digest.Of(bytes)), Bytes: bytes);
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, SavesFour(), worlds: OneWorld);
        var store = PlayedStore("save-unsynced", channel, a);
        var before = InStore(store);
        var first = RecordOf(store).Checkpoints.Single();
        var ran = await Task.Run(() => RunExe(StubFile(store, a.Hex), "run", store));
        Assert.True(ran.Exit == 0 && ran.Output.StartsWith("the store's file system cannot sync a directory (EINVAL), so a power cut may undo its last writes\n", StringComparison.Ordinal), $"the run; exit {ran.Exit}: {ran.Output}");
        var line = RecordOf(store).Checkpoints.Single();
        Assert.True(line.Checkpoint != first.Checkpoint && line.Older != first.Checkpoint, "the line has moved on");
        var left = InStore(store);
        Assert.True(left.IsSupersetOf(before), "what was there is there still");
        Assert.Equal(4, left.Except(before).Count(n => new FileInfo(Path.Combine(store, "objects", n)).Length == Checkpoint.Size), "all four saves of the run are in the store, for a record that comes back to name");
    }

    static async Task FaultSaveAsync() {
        var (_, a, _) = Faulty.Value;
        await using var channel = new HostileChannel();
        channel.Release(1, a.Bytes, SavesFour(), worlds: OneWorld);
        var template = PlayedStore("fault-save-template", channel, a);
        await Sweep("fault-save", template, "a", "khfd", (store, fault) => RunFaulty(fault, store, channel.At), async (store, _) => {
            Assert.Equal(4, WholeLine(store, RecordOf(store).Checkpoints.Single()).Count(), "the line's checkpoints and their snapshots");
            await LaunchAfter(store, channel.At, "release 1");
            Assert.Equal(4, WholeLine(store, RecordOf(store).Checkpoints.Single()).Count(), "the same after the next launch");
        });
    }

    /// <summary>The keeper, saving four times where it kept one checkpoint.</summary>
    static string SavesFour() {
        var once = "if host.store(body + 55, 8, body + 143) == 0 and host.store(body, 175, digest) == 0 { host.checkpoint(world, from, digest) }";
        var keeper = Keeper(1);
        Assert.True(keeper.Contains(once, StringComparison.Ordinal), "the keeper checkpoints once");
        return keeper.Replace(once, """
            let last = stack(32)
            let wanted = stack(8)
            for i in 0..32 { store(u8, last + i, load(u8, from + i)) }
            for k in 1..5 {
              store(u64, body + 55, wrap(tick + u64(k)))
              store(u32, wanted, 1)
              if host.save(body, last, body + 55, 8, wanted, digest) == 0 { for i in 0..32 { store(u8, last + i, load(u8, digest + i)) } }
            }
            """, StringComparison.Ordinal);
    }

    /// <summary>The node as it is but for how often it saves.</summary>
    static readonly Shared<Compiled> QuickNode = new("the node that saves each 300 ms", () => new Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => {
        const string minute = "const save_every: u64 = 60000000000\n";
        if (!s.Path.EndsWith("scheduler.puck", StringComparison.Ordinal)) {
            return s;
        }
        Assert.Equal(2, s.Text.Split(minute).Length, "the scheduler's minute");
        return new Source(s.Path, s.Text.Replace(minute, "const save_every: u64 = 300000000\n", StringComparison.Ordinal));
    })], true), 96);

    /// <summary>
    /// The real stub and node killed a hundred times at a random moment, or quit, with a save each 300 ms. Each next start goes on from a save that is no further
    /// behind the kill than that and the time a save takes, never at genesis, and what a run leaves in the store is its quit's save and at most two of its others.
    /// </summary>
    [Law("stub/save-killed", Slow = true, Most = 160, Keeps = 64, Within = 600)]
    public static void SaveKilled() {
        using var turn = Desktop.Turn();
        var (root, _, _) = NodeStore("save-killed", QuickNode.Value);
        PlayedOnce(root);
        var random = new Random(2026_12_19);
        var resumes = new System.Text.RegularExpressions.Regex("^world slice [0-9a-f]{8}: resumes after tick ([0-9]+) from checkpoint [0-9a-f]{64}$");
        Checkpoint Newest() => Checkpoint.Decode(File.ReadAllBytes(Path.Combine(root, "objects", Hex(RecordOf(root).Checkpoints.Single().Checkpoint))));
        int Saves() => InStore(root).Count(n => new FileInfo(Path.Combine(root, "objects", n)).Length == Checkpoint.Size);
        var behind = new List<double>();
        var (atLeast, left, quits) = (Newest().Tick, Saves(), 0);
        for (var run = 0; run < 100; run++) {
            using var p = Start("run", root);
            var quit = random.Next(8) == 0;
            try {
                var lines = Said(p, l => l.Contains(": accepted ", StringComparison.Ordinal) || l.Contains(" does not start", StringComparison.Ordinal));
                var watch = Stopwatch.StartNew();
                var told = $"run {run}; it said:\n{string.Join('\n', lines)}";
                var from = lines.Select(l => resumes.Match(l)).SingleOrDefault(m => m.Success) is { } at ? ulong.Parse(at.Groups[1].Value, CultureInfo.InvariantCulture) : throw new LawFailure($"it resumes, never at genesis: {told}");
                Assert.True(from >= atLeast, $"it goes on from {from}, not behind {atLeast}: {told}");
                Thread.Sleep(random.Next(1500));
                if (quit) {
                    Quit(p);
                    quits++;
                } else {
                    p.Kill(true);
                    p.WaitForExit(10_000);
                }
                var lived = watch.Elapsed.TotalSeconds;
                var now = Newest().Tick;
                if (!quit) {
                    behind.Add(lived - ((now - from) / 60.0));
                }
                atLeast = now;
            } finally {
                Killed(p);
            }
            WholeLine(root, RecordOf(root).Checkpoints.Single()).Count();
            var saves = Saves();
            Assert.True(saves <= left + 3, $"run {run} left {saves - left} checkpoints in the store");
            left = saves;
        }
        behind.Sort();
        Console.WriteLine($"save-killed: to tick {atLeast}; {behind.Count} killed and {quits} quit; behind the kill: median {behind[behind.Count / 2] * 1000:0} ms, longest {behind[^1] * 1000:0} ms; {left} checkpoints in the store");
        Assert.True(behind[^1] < 1.3, $"the longest a save was behind the kill: {behind[^1]:0.00} s, with one each 0.3 s");
    }
}
