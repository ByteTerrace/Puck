using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Check saves and recovery with a real node and stub store in virtual time (spec/release.md §4).
// Two slice worlds are due to save once a minute. Compare transitions with Next and possible crash records
// with MayBe. Check referenced objects, retention of old files and limits on new unreferenced saves.
// WatchedOs simulates failures at disk calls. No real power loss, display or replication.
public static unsafe partial class NodeLaws {
    // Runs Shoal migration/replay checks, then StoreLife's failing disk across all 17 Fates, each in both ways to flush files
    // that this system has: their number is odd, so the second round takes the other way.
    public static void SaveLife() {
        Shoal();
        SaveLife(2026_12_19, OperatingSystem.IsWindows() ? 1 : 2);
    }

    internal static void SaveLife(int seed) => SaveLife(seed, 3);

    // Compare the fish world's state block at both checkpoints with uninterrupted PIR execution.
    // Replay the first run, then resume, grow from 8 to 10 fish slots and migrate back to 8.
    static void Shoal() {
        var sources = MappedModules.Sources("worlds/shoal");
        var source = sources.Single(s => !s.Standard);
        var session = new Session();
        using var store = new StoreDirectory();
        WorldProduct Compose(string text) {
            var c = session.Compile([new Source(source.Path, text), .. sources.Where(s => s.Standard)], true);
            Assert.True(c.Succeeded, $"shoal failed to compose:\n{string.Join('\n', c.Diagnostics)}");
            store.Put(c.Products);
            var w = c.Worlds.Single();
            session.Accept(w);
            return w;
        }
        var first = Compose(source.Text);
        var wide = Compose(source.Text.Replace("[Fish; 8]", "[Fish; 10]", StringComparison.Ordinal));
        var back = Compose(source.Text.Replace("pass sea_floor", """
            migrate {
              for i in 0..8 { fish[i] = old.fish[i] }
              leader = front(school = old.fish[0..8])
            }
            pass sea_floor
            """, StringComparison.Ordinal));
        var of = new Identity(Release, default, first.World, new string('2', 32));
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
        var block = first.Plan.Blocks[1];
        // The block, then a TickEnv for the fish's draws (spec/abi.md §1).
        var room = (int)(block.Size + 7) / 8 * 8;
        var model = new byte[room + 40];
        Arena.Genesis(first.Plan, d => first.Layouts[d]).AsSpan((int)block.Offset, (int)block.Size).CopyTo(model);
        var tick = new Pir.Interpreter(new Session().Compile(sources, false).Modules["Pond"].Pir!, model);
        ulong played = 0;
        foreach (var stop in new ulong[] { 90, 180 }) {
            var saved = InstallRecord.Of(store.Path).Worlds.Single().Newer;
            using var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store);
            var edits = new Queue<WorldProduct>(saved.IsZero ? [] : [wide, back]);
            var running = first;
            host.Between = () => {
                var now = host.Number("worlds[0]/tick");
                if (now >= stop) host.Quit();
                else if (now > played && edits.Count > 0 && Running(host, 0) == running.Plan.Hash) {
                    running = edits.Dequeue();
                    Assert.True(Offer(host, 0, running.Plan.Hash, now + 2), "shoal edit offer rejected");
                }
            };
            host.Start(Boot(new BootWorld(of, first.Plan.Hash, default) { Checkpoint = saved }) with { Record = saved.IsZero });
            Assert.Equal(0u, host.Finish(), "shoal node exit code");
            if (!saved.IsZero) {
                Assert.True(host.Log.Any(l => l.EndsWith($"resumes after tick {played} from checkpoint {saved}", StringComparison.Ordinal)), "shoal did not log expected resume tick and checkpoint");
            }
            var c = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single().Newer));
            Assert.Equal(saved.IsZero ? first.Plan.Hash : back.Plan.Hash, c.Plan, $"shoal active plan mismatch:\n{string.Join('\n', host.Log)}");
            Assert.True(c.Tick >= stop, $"shoal checkpoint tick {c.Tick} precedes stop tick {stop}");
            while (played < c.Tick) {
                TickEnv(model.AsSpan(room), of.World, block.Key, played + 1);
                tick.Call("tick", [[0], [room]]);
                played++;
            }
            var arena = PlaySnapshot.Arena(c, store.Get(c.Snapshot));
            Assert.Equal(c.State, StateHash.Compute(of.World, c.Tick, running.Plan.SimPlan, arena), "shoal checkpoint state hash mismatch");
            Assert.True(arena.Slice((int)block.Offset, (int)block.Size).SequenceEqual(model.AsSpan(0, (int)block.Size)), "shoal state block bytes differ from uninterrupted interpreter");
            var grid = first.Layouts[block.Layout].Locate("depth").Offset;
            Assert.Equal(8 * (int)played, model.Skip(grid).Take(256).Sum(b => (int)b), "expected one depth mark per fish per tick");
            Console.WriteLine($"shoal: tick {played}, state {c.State}");
            if (saved.IsZero) {
                var tape = Digest.Parse(host.Log.Single(l => l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ')[^1], "LAW", "shoal recording");
                using var replay = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store);
                replay.Between = () => { if (replay.Number("worlds[0]/state") == 3) replay.Quit(); };
                replay.Start(Boot(new BootWorld(of, first.Plan.Hash, tape)));
                Assert.Equal(0u, replay.Finish(), "shoal replay node exit code");
                var end = $"checkpoint {InstallRecord.Of(store.Path).Worlds.Single().Newer} after tick {played}";
                Assert.True(replay.Log.Any(l => l.EndsWith(end, StringComparison.Ordinal)), "shoal replay did not reach the same checkpoint");
            }
        }
    }

    // Runs rounds * 17 virtual-time fault-injection sessions.
    internal static void SaveLife(int seed, int rounds) {
        using var life = new StoreLife(seed);
        var runs = rounds * StoreLife.Fates.Length;
        for (var run = 0; run < runs; run++) life.Run(run);
        life.End(runs);
    }

    sealed class StoreLife(int seed) : IDisposable {
        const ulong Second = 1_000_000_000, Minute = 60 * Second, Late = Second / 10;

        // Per-run limits on new unreferenced save objects. An interrupted save can leave a checkpoint and snapshot of each world.
        internal static readonly (string What, int Left)[] Fates = [
            ("nothing", 0), ("an older record put back", 0), ("killed after rename", 4), ("quit during replacement", 0), ("killed after replacement", 4), ("repair refused", 4),
            ("a slow save across an update", 0), ("a snapshot held", 0),
            ("killed", 4), ("killed in a write", 4), ("a power cut", 4), ("a step refused", 4), ("the disk full for a while", 4),
            ("a quit in a save", 0), ("another copy takes a world", 6), ("the record gone for a while", 4),
            ("a change shown and not flushed", 4),
        ];

        readonly Random random = new(seed);
        readonly StoreDirectory store = new();
        static readonly Identity[] Of = [.. new[] { '0', '1' }.Select(d => new Identity(Release, default, "slice", new string(d, 32)))];
        readonly Digest[] worlds = [.. Of.Select(o => o.World)];
        readonly WorldProduct slice = Slices.First.Worlds.Single();
        readonly SortedDictionary<string, int> happened = new(StringComparer.Ordinal);
        // Track damaged objects and affected checkpoints until the end-of-run repair check.
        readonly HashSet<Digest> bad = [];
        int saves, steps = 60;

        NodeHost h = null!;
        string fate = "", told = "";
        int at, step, left;
        Random times = null!;
        InstallRecord started = null!;
        bool dead, fired, taken;
        ulong fullUntil, copying;
        // Each world as it was when the write that stalls began, for all copies of a save are of one instant.
        readonly Checkpoint?[] held = new Checkpoint?[2];
        readonly InstallRecord.World[] line = new InstallRecord.World[2];
        readonly Digest[] from = new Digest[2];
        readonly ulong[] kept = new ulong[2];
        readonly bool[] lost = new bool[2];
        // Last record accepted by the model, and the synced bytes of each copy of the entry of each world: 0 and 1 for the first one,
        // 2 and 3 for the second. 4 is the file with all entries of the last save.
        InstallRecord last = null!;
        readonly byte[]?[] disk = new byte[]?[5];
        // The record with the save before, until the last one is on the disk for sure.
        InstallRecord? before;
        // The disk step that cuts a start short, or 0, and how many were.
        int cut, cuts, lies;
        bool starts, lied;
        // Whether all files of a save wait for the disk together. If not, each is flushed by itself, as on Windows.
        bool joined;
        // Saves that a power cut can still take, and whether their bytes were synced before the rename.
        readonly Dictionary<Digest, bool> unsettled = [];
        readonly HashSet<Digest> made = [];
        readonly List<string> said = [];
        // The file that each thread opened last to write, and the files whose bytes are not on the disk yet.
        readonly Dictionary<int, string> opened = [];
        readonly HashSet<string> dirty = [];
        readonly object gate = new();
        string[] Files => [.. Of.SelectMany(o => new InstallRecord.World(o).Files(Root)).Append(InstallRecord.RoundOf(Root)).Select(f => f.Replace('\\', '/'))];
        byte[]?[] Now => [.. Files.Select(InstallRecord.Bytes)];
        string Root => store.Path.Replace('\\', '/');
        bool Whole(Digest name) => store.Has(name) && Digest.Of(store.Get(name)) == name;
        bool IsCheckpoint(Digest name) => new FileInfo(store.At(name)).Length == Checkpoint.Size;
        Digest Snapshot(Digest checkpoint) => Checkpoint.Decode(store.Get(checkpoint)).Snapshot;
        // True when both the checkpoint and its snapshot exist and match their digests.
        bool Stands(Digest checkpoint) => Whole(checkpoint) && Whole(Snapshot(checkpoint));
        HashSet<Digest> InStore() => [.. new[] { "objects", "saves" }.SelectMany(f => Directory.GetFiles(Directory.CreateDirectory(Path.Combine(store.Path, f)).FullName)).Select(f => Digest.Parse(Path.GetFileName(f), "LAW", "object"))];
        // Newer and older checkpoints and their snapshots, excluding known damage that still prevents resume.
        IEnumerable<Digest> Named(IEnumerable<InstallRecord.World> worlds) => worlds.SelectMany(l => new[] { l.Newer, l.Older }).Where(n => !n.IsZero && (!bad.Contains(n) || Stands(n))).SelectMany(n => new[] { n, Snapshot(n) });
        // Expected transition of an entry per spec/release.md §4; null if the world must stay unchanged.
        static InstallRecord.World? Next(InstallRecord.World line, Digest from, Digest name) =>
            from == line.Newer ? line with { Number = line.Number + 1, Newer = name, Older = from }
            : from != line.Older ? null
            : name == line.Newer ? line with { Number = line.Number + 1 }
            : line with { Number = line.Number + 1, Newer = name, Older = from, Aside = line.Newer };

        // What a power cut may leave of a file. One that is written in place can be damaged then.
        byte[]?[] MayHold(int file) {
            var now = Now[file];
            var same = now is null ? disk[file] is null : disk[file] is { } d && now.AsSpan().SequenceEqual(d);
            return [now, .. same ? [] : new[] { disk[file] }, .. dirty.Contains(Files[file]) ? new byte[]?[] { [] } : []];
        }

        // The entries that count with these files.
        static InstallRecord.World[] Stand(byte[]?[] files) => [.. Of.Select((o, w) => InstallRecord.Round(files[4]).Where(e => e.Of == o).Append(InstallRecord.World.Newest(files[2 * w], files[(2 * w) + 1])).MaxBy(e => e?.Number)
            ?? throw new LawFailure("a power cut now may leave no whole entry"))];

        // The entries that may count after a power cut. All worlds go on from one save then: the last, or the one before until the last is on the disk.
        InstallRecord.World[] MayBe() {
            var now = Stand(Now);
            IEnumerable<byte[]?[]> all = [[]];
            for (var file = 0; file < 5; file++) all = MayHold(file) is var may ? [.. all.SelectMany(a => may.Select(b => a.Append(b).ToArray()))] : [];
            var states = all.Select(Stand).ToArray();
            Assert.True(states.All(s => s.SequenceEqual(now) || s.SequenceEqual(last.Worlds) || (before is not null && s.SequenceEqual(before.Worlds))), "a power cut now may leave the worlds at different saves");
            return [.. states.SelectMany(s => s).Distinct()];
        }

        void PowerCut(bool lies) {
            var left = Enumerable.Range(0, 5).Select(MayHold).Select(m => m[random.Next(m.Length)]).ToArray();
            foreach (var name in unsettled.Keys) File.Delete(store.At(name));
            // A disk that says too early that it has the file can leave it damaged. Then the entries count that the index has.
            if (lies && left[4] is { Length: > 0 } round && new[] { 0, 2 }.All(w => InstallRecord.World.Newest(left[w], left[w + 1]) is not null) && random.Next(2) == 0) {
                left[4] = round[..^1];
                lied = true;
                this.lies++;
            }
            for (var file = 0; file < 5; file++) {
                if (left[file] is { } bytes) File.WriteAllBytes(Files[file], bytes); else File.Delete(Files[file]);
            }
            Settled(InstallRecord.Of(store.Path));
            bad.UnionWith(last.Worlds.SelectMany(w => new[] { w.Newer, w.Older }).Where(n => !n.IsZero && !(Whole(n) && Stands(n))));
        }

        // Accepts record and what the files hold as what is on the disk.
        void Settled(InstallRecord record) {
            (last, before) = (record, null);
            Now.CopyTo(disk, 0);
            dirty.ExceptWith(Files);
        }

        // Writes record into both copies directly, simulating another process or player action.
        void Lay(InstallRecord record) {
            record.Write(store.Path);
            Settled(record);
        }

        public void Run(int run) {
            (fate, left) = Fates[run % Fates.Length];
            (step, at, fullUntil, copying) = (0, random.Next(1, fate == "a quit in a save" ? steps / 2 : steps), 0, 0);
            Array.Clear(held);
            taken = fired = dead = false;
            // Reuse the tick schedule to test duplicates, leftover temp names, or repair of a missing snapshot.
            var twice = fate is "an older record put back" or "quit during replacement" or "repair refused";
            times = new(seed + (7919 * (twice ? run - 1 : run)));
            if (fate == "an older record put back") {
                Lay(started);
                Happened();
            }
            if (fate != "quit during replacement") { unsettled.Clear(); }
            made.Clear();
            said.Clear();
            dirty.IntersectWith(Files);
            if (run == 0) {
                Lay(new() { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = Of.Select(o => new InstallRecord.World(o)).ToArray() });
                SmallPool();
            }
            var old = last;
            last = InstallRecord.Of(store.Path);
            if (old != last) before = old;      // The run before was killed before it could tell.
            told = $"seed {seed}, run {run}, {fate}";
            using var host = h = new NodeHost(Product, MappedModules.Headless.Value.Node.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products), store: store, disk: Step);
            // Windows has no wait for many files, and a store cannot go while this process has joined it.
            joined = run % 2 == 0 && !OperatingSystem.IsWindows();
            if (joined) h.EnterStore();
            Launch();
            started = last;
            for (var w = 0; w < 2; w++) {
                var l = line[w] = last.Worlds[w];
                from[w] = Digest.Zero;
                if (!l.Newer.IsZero) {
                    if (fate == "repair refused" && w == 0) {
                        File.Delete(store.At(Snapshot(l.Newer)));
                        bad.Add(l.Newer);
                    } else if (!twice && last.Worlds.All(o => !o.Older.IsZero && Stands(o.Older)) && Stands(l.Newer) && random.Next(4) == 0) {
                        Damage(l.Newer);
                    }
                    from[w] = Stands(l.Newer) ? l.Newer : l.Older;
                }
                (kept[w], lost[w]) = (Second, false);
            }
            // If one falls back, the other goes back to that instant with it.
            ulong Moment(int w) => from[w].IsZero ? 0 : Checkpoint.Decode(store.Get(from[w])).Moment;
            if (Enumerable.Range(0, 2).Where(w => from[w] != line[w].Newer).Select(w => (ulong?)Moment(w)).Min() is { } to) {
                for (var w = 0; w < 2; w++) {
                    if (from[w] == line[w].Newer && Moment(w) > to) from[w] = line[w].Older;
                }
            }
            var began = from.ToArray();
            h.Logged = l => Assert.True(!h.OnTickThread || !l.Contains("its play could not be saved", StringComparison.Ordinal), "tick thread must not log 'its play could not be saved' (output can block)");
            var stored = InStore();
            Play(run);
            told += $", step {at} of {step}; the log:\n{string.Join('\n', h.Log.Concat(said))}\n";
            Judge(stored, began);
            if (run == 0) { Replay(); }
        }

        // Ends the last save before the start. A kill or a power cut can keep that from its end, and then the next start does it.
        void Launch() {
            for ((starts, cut) = (true, random.Next(2) * random.Next(1, 16)); ; (dead, cut, cuts) = (false, 0, cuts + 1)) {
                step = 0;
                var found = h.EndSave();
                if (!dead) {
                    Assert.True(found == 0 && !File.Exists(Files[4]), "the start could not end the last save");
                    break;
                }
                if (random.Next(2) == 0) PowerCut(false);
            }
            Assert.Equal(lied, said.Any(l => l.StartsWith("REL17 the file round is damaged", StringComparison.Ordinal)), "a start says when it cannot read the file of the last save");
            Assert.Equal(last, InstallRecord.Of(store.Path), "a start that ends the last save changes no world");
            (starts, lied, step) = (false, false, 0);
        }

        // One arena fits the save pool, the other does not. Both play and the smaller one must still save.
        void SmallPool() {
            var budget = Product.Plan.Budget;
            var pools = budget.Pools.Select(p => p.Name == "saves" ? p with { Bytes = 12288 } : p).ToArray();
            var node = Product with { Plan = Product.Plan with { Budget = budget with { Pools = pools } } };
            using var n = new NodeHost(node, MappedModules.Headless.Value.Node.Products.Concat(Slices.First.Products));
            last.Write(n.Store.Path);
            var fast = n.Store.Put((slice.Plan with { Rate = 1008 }).Encode()); // sub-millisecond tick interval (PLN04)
            var big = n.Store.Put((slice.Plan with { ArenaSize = 8192 }).Encode());
            n.Between = () => {
                if (n.Now > Minute + 2 * Second) {
                    n.Between = null;
                    n.Quit();
                    Assert.True(n.Number("worlds[1]/tick") > 0 && n.Number("worlds[0]/tick") > 0, "expected both worlds to advance at least one tick");
                    Assert.True(InstallRecord.Of(n.Store.Path).Worlds is var w && !w[0].Newer.IsZero && w[1].Newer.IsZero, "expected only world 0 to have a newer checkpoint at the small-pool check");
                } else if (n.Now == Second && n.Number("worlds[1]/tick") > 0) {
                    n.Delay(Minute);
                }
            };
            n.Start(Boot(new BootWorld(Of[0], fast, default), new BootWorld(Of[1], big, default)) with { NodePlan = node.Plan.Hash });
            Assert.Equal(0u, n.Finish(), "small-pool node exit code");
        }

        // Damage a checkpoint or, if no other named checkpoint shares it, its snapshot. Two worlds at rest can share one.
        void Damage(Digest checkpoint) {
            var name = random.Next(2) == 0 || Named(last.Worlds).Count(n => n == Snapshot(checkpoint)) > 1 ? checkpoint : Snapshot(checkpoint);
            if (random.Next(2) == 0) {
                File.Delete(store.At(name));
            } else {
                store.Corrupt(name, store.Get(name));
            }
            bad.UnionWith([name, checkpoint]);
        }

        void Play(int run) {
            var end = fate == "a snapshot held" ? 5 * Minute : (ulong)(times.NextDouble() * 1.5 * Minute) + (5 * Minute / 2);
            var change = fate is "another copy takes a world" or "the record gone for a while" ? Second + (ulong)(random.NextDouble() * 1.5 * Minute) : ulong.MaxValue;
            var back = ulong.MaxValue;
            var moved = 0UL;
            var turns = 0;
            void Turn() {
                Assert.True(++turns < 20_000, $"{told}: reached the limit of 20,000 idle iterations");
                if (dead || end == ulong.MaxValue || h.Number("worlds[0]/state") < 2 || h.Number("worlds[1]/state") < 2) return;
                var tick = h.Number("worlds[0]/tick");
                if (run == 0 && tick > moved && tick % 41 == 1) {
                    moved = tick;
                    var ring = (nint)h.Call(Entry, "events");
                    DeviceRing.Put(ring, 1, 0, 5, (int)(tick * 7919 % 60000) - 30000);
                    DeviceRing.Put(ring, 1, 1, 5, (int)(tick * 104729 % 60000) - 30000);
                }
                if (h.Now >= change) {
                    change = ulong.MaxValue;
                    if (fate == "the record gone for a while") {
                        foreach (var file in Files.Where(File.Exists)) File.Move(file, file + ".away");
                        back = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                        Happened();
                    } else {
                        // Simulate a concurrent process saving a sibling checkpoint from the same parent.
                        var g = $"worlds[0]/generations[{h.Number("worlds[0]/current")}]";
                        var arena = new ReadOnlySpan<byte>((void*)h.Number($"{g}/memory/at"), (int)h.Number($"{g}/arena"));
                        var sibling = AtTick(0) with { Snapshot = store.Save(PlaySnapshot.Encode(worlds[0], h.Number("worlds[0]/tick"), arena)) };
                        line[0] = new(Of[0], store.Save(sibling.Encode()), from[0]) { Number = line[0].Number + 1 };
                        taken = true;
                        Lay(last with { Worlds = line.ToArray() });
                        Happened();
                    }
                }
                if (h.Now >= Math.Min(back, end) && File.Exists(Files[0] + ".away")) {
                    back = ulong.MaxValue;
                    foreach (var file in Files.Where(f => File.Exists(f + ".away"))) File.Move(file + ".away", file);
                }
                if (h.Now >= end) {
                    end = ulong.MaxValue;
                    h.Quit();
                    return;
                }
                // Simulate sleep until just before the next minute boundary or scheduled event.
                var elapsed = h.Now - Second;
                var next = Math.Min(Math.Min(end, Math.Min(change, back)), h.Now + Minute - (elapsed % Minute));
                if (next > h.Now + Second && (elapsed == 0 || elapsed % Minute >= 2 * Second)) {
                    h.Delay(next - h.Now - (ulong)(times.NextDouble() * Second) - 1);
                }
            }
            h.Between = () => EndsWith(Turn);
            h.Start(Boot([.. line.Select(l => new BootWorld(l.Of, slice.Plan.Hash, Digest.Zero) { Checkpoint = l.Newer, Older = l.Older })]) with { Record = run == 0 });
            Assert.Equal(0u, h.Finish(), $"{told}: expected exit code 0; log:\n{string.Join('\n', h.Log)}");
            if (fate == "nothing") { steps = Math.Max(steps, step); }
        }

        // Request quit on an exception so the node exits without further test callbacks.
        void EndsWith(Action body) {
            try {
                body();
            } catch {
                dead = true;
                h.Quit();
                throw;
            }
        }

        bool MayLose => fate is "repair refused" or "a step refused" or "the disk full for a while" or "the record gone for a while";

        void Happened() => happened[fate] = happened.GetValueOrDefault(fate) + 1;

        Checkpoint AtTick(int w) => new(Of[w], (uint)h.Number($"worlds[{w}]/epoch"), h.Number($"worlds[{w}]/tick"), h.Number($"worlds[{w}]/tick") + h.Number($"worlds[{w}]/ahead"),
            h.Digest($"worlds[{w}]/chain"), Running(h, w), h.Fingerprint($"worlds[{w}]/hash"), default);

        uint Step(string what, string path, string to) {
            if (what == "moved" && joined) return 0;
            if (fate == "a slow save across an update" && what == "write" && copying == 0 && h.Now >= Second + Minute) {
                (held[0], held[1], copying) = (AtTick(0), AtTick(1), h.Now);
                var edit = Slices.Constant.Worlds.Single().Plan.Hash;
                Assert.True(Offer(h, 0, edit, held[0]!.Tick + 2), "plan switch offer rejected during slow write");
                h.Sleep(Minute + Second);
                Assert.Equal(edit, Running(h, 0), "world did not switch plans while save write waited");
                Happened();
            }
            lock (gate) {
                if (what == "said") {
                    said.Add(path.TrimEnd('\n'));
                    return 1;
                }
                if (dead) { return 1; }
                step++;
                // The files of the index whose names this step puts on the disk.
                var copies = Enumerable.Range(0, 5).Where(c => what == "syncall" || (what == "syncdir" && Files[c][..Files[c].LastIndexOf('/')] == path)).ToArray();
                var changed = false;
                if (!File.Exists(Files[0] + ".away")) {
                    EndsWith(() => changed = Kept(what));
                    EndsWith(() => MayBe());
                }
                if (starts) {
                    if (dead = step == cut) { return 1; }
                    Does(what, path, to, copies);
                    return 0;
                }
                var now = !fired && (fate switch {
                    "killed after rename" => what is "syncdir" or "syncall" && unsettled.Keys.Any(IsCheckpoint),
                    "killed after replacement" => changed,
                    "a change shown and not flushed" => changed && !h.OnTickThread,
                    "quit during replacement" => to == Files[4] && !h.OnTickThread,
                    "repair refused" => what == "create" && Stands(line[0].Newer),
                    "a snapshot held" => what == "remove" && path.StartsWith(Root + "/saves/", StringComparison.Ordinal) && new FileInfo(path).Length != Checkpoint.Size,
                    "killed in a write" => step >= at && what == "write",
                    "a quit in a save" => step >= at && h.Number("saver/word") == 1,
                    "killed" or "a power cut" or "a step refused" or "the disk full for a while" => step == at,
                    _ => false,
                });
                if (now) {
                    fired = true;
                    at = step;
                    Happened();
                    if (fate is "a snapshot held" or "repair refused" or "a step refused" or "a change shown and not flushed") { return 1; }
                    if (fate is "the disk full for a while") {
                        fullUntil = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                    } else if (fate != "a quit in a save") {
                        dead = fate != "quit during replacement";
                        h.Quit();
                        if (dead) { return fate == "killed in a write" ? 3u : 1; }
                    }
                }
                if (what is "create" or "write" or "mkdir" && h.Now < fullUntil) { return 1; }
                try {
                    EndsWith(() => Does(what, path, to, copies));
                } catch (LawFailure e) {
                    throw new LawFailure($"{told}, step {step} ({what} {path} {to}): {e.Message}");
                }
                if (now && fate == "a quit in a save") { h.Quit(); }      // The save can still be withdrawn (saver.word == 1).
                return 0;
            }
        }

        void Does(string what, string path, string to, int[] copies) {
            var objects = Root + "/saves/";
            Digest Name(string p) => Digest.Parse(p[objects.Length..], "LAW", "object");
            switch (what) {
                case "create" or "over" or "write":
                    if (path != "") opened[Environment.CurrentManagedThreadId] = path;
                    if (what != "over") dirty.Add(opened[Environment.CurrentManagedThreadId]);
                    break;
                case "sync":
                    var file = opened[Environment.CurrentManagedThreadId];
                    dirty.Remove(file);
                    if (Array.IndexOf(Files, file) is >= 0 and < 4 and var entry) disk[entry] = Now[entry];
                    if (file.StartsWith(objects, StringComparison.Ordinal) && unsettled.ContainsKey(Name(file))) unsettled[Name(file)] = true;
                    break;
                case "syncdir" when path + "/" == objects:
                    foreach (var held in unsettled.Where(u => u.Value).Select(u => u.Key).ToArray()) unsettled.Remove(held);
                    break;
                case "syncall" or "syncdir" when copies.Length > 0:
                    if (what == "syncall") {
                        dirty.Clear();
                        unsettled.Clear();
                    }
                    foreach (var c in copies.Where(c => !dirty.Contains(Files[c]))) disk[c] = Now[c];
                    if (copies.Contains(4)) before = null;
                    break;
                case "rename" when to == Files[4] && dirty.Contains(path):
                    throw new LawFailure("the file of a save is renamed into place and is not on the disk yet");
                case "rename" when to.StartsWith(objects, StringComparison.Ordinal):
                    var name = Name(to);
                    Assert.Equal(name, Digest.Of(File.ReadAllBytes(path)), "renamed file content does not match target digest");
                    if (!Whole(name)) {
                        unsettled[name] = !dirty.Contains(path);
                        if (!store.Has(name)) made.Add(name);
                    }
                    break;
                case "remove" when path.StartsWith(objects, StringComparison.Ordinal):
                    Assert.True(made.Remove(Name(path)), "removed an object not created by this run");
                    Assert.True(!made.Where(n => store.Has(n) && IsCheckpoint(n)).Any(n => Snapshot(n) == Name(path)), "snapshot removed before its referencing checkpoint");
                    Assert.True(MayBe() is var may && !Named(may).Concat(may.Select(l => l.Aside)).Contains(Name(path)), "removed an object still referenced by a current or power-cut-recoverable entry");
                    break;
            }
        }

        // Checks the entries that count since the last step. Returns whether there are any.
        bool Kept(string what) {
            var was = last;
            var now = Stand(Now);
            for (var w = 0; w < 2; w++) {
                if (now[w].Number > last.Worlds[w].Number) Kept(w, now[w]);
            }
            if (last == was) return false;
            before = was;
            var idle = Unnamed(made.Where(store.Has), [.. was.Worlds, .. last.Worlds]);
            Assert.True(idle <= left + (fate == "a snapshot held" ? 1 : 0) + (fate is "a quit in a save" or "quit during replacement" || what == "syncdir" ? 2 : 0), $"{idle} unreferenced objects remain in store");
            return true;
        }

        void Kept(int w, InstallRecord.World now) {
            var played = !h.OnTickThread;
            Assert.True(w != 0 || !taken, "node overwrote a sibling save made by another process");
            var name = now.Newer;
            Assert.Equal(Next(line[w], from[w], name) ?? throw new LawFailure($"world {w} stays where it was, for the run did not go on from there"), now, $"transition of the entry of world {w}");
            var c = Checkpoint.Decode(store.Get(name));
            var snapshot = store.Get(c.Snapshot);
            var arena = PlaySnapshot.Arena(c, snapshot).ToArray();
            Assert.Equal(held[w] ?? AtTick(w), c with { Snapshot = default }, "checkpoint metadata mismatch against world state at copy");
            Assert.Equal(c.State, StateHash.Compute(c.Of.World, c.Tick, Plan.Decode(store.Get(c.Plan)).SimPlan, arena), "snapshot arena state hash mismatch");
            Assert.True(!unsettled.ContainsKey(name) && !unsettled.ContainsKey(c.Snapshot), "record references a checkpoint or snapshot that is not on the disk yet");
            var copied = held[w] is null ? h.Now : copying;
            held[w] = null;
            var since = copied - kept[w];
            if (played) {
                Assert.True(since >= Minute, $"world {w} saved too soon: {since} ns since last save");
                saves++;
            }
            Spent(w, since);
            (line[w], from[w], kept[w]) = (now, name, copied);
            last = last with { Worlds = line.ToArray() };
        }

        // A save is overdue after 60 s plus 100 ms and any slow-write delay below.
        void Spent(int w, ulong since) {
            // A write for world 0 stalls for 61 s, so both worlds cross the next deadline by 1 s.
            var wait = copying == 0 || kept[w] > copying ? 0 : Second;
            if (since > Minute + Late + wait) {
                lost[w] = true;
                Assert.True(MayLose || (w == 0 && fate == "another copy takes a world"), $"world {w} exceeded the allowed save interval ({since} ns elapsed)");
                Assert.True(since <= (fate == "a step refused" ? 2u : 4) * (Minute + Late), $"world {w} failed to resume saving in time: {since} ns");
            }
        }

        // Count unreferenced files by checkpoint or snapshot size alone.
        int Unnamed(IEnumerable<Digest> objects, IEnumerable<InstallRecord.World> by) {
            var arena = (long)slice.Plan.ArenaSize;
            // A run can come to a checkpoint again that was set aside. That mends it, and it stays aside.
            var aside = by.Select(l => l.Aside).Where(n => !n.IsZero && Stands(n)).SelectMany(n => new[] { n, Snapshot(n) });
            return objects.Except(Named(by)).Except(aside).Count(n => new FileInfo(store.At(n)).Length is var b && (b == Checkpoint.Size || b == arena + PlaySnapshot.HeaderSize));
        }

        void Judge(HashSet<Digest> before, Digest[] began) {
            for (var w = 0; w < 2; w++) {
                var prefix = $"world slice {worlds[w].ToString()[..8]}: ";
                Assert.Equal(began[w].IsZero ? "" : $"resumes after tick {Checkpoint.Decode(store.Get(began[w])).Tick} from checkpoint {began[w]}",
                    string.Join(" | ", h.Log.Where(l => l.StartsWith(prefix + "resumes after tick ", StringComparison.Ordinal)).Select(l => l[prefix.Length..]).TakeLast(1)), $"{told}unexpected resume checkpoint for world {w}");
                if (!dead && !MayLose && (w != 0 || fate != "another copy takes a world")) {
                    var last = Checkpoint.Decode(store.Get(from[w]));
                    Assert.Equal((h.Number($"worlds[{w}]/tick"), (long)slice.Plan.ArenaSize), (last.Tick, new FileInfo(store.At(last.Snapshot)).Length - PlaySnapshot.HeaderSize), $"{told}world {w} quit checkpoint tick or snapshot size mismatch");
                }
                Spent(w, h.Now - kept[w]);
                var says = h.Log.Count(l => l == prefix + "its play could not be saved now; it goes on, and is saved again in a minute");
                Assert.True(dead || (w == 0 && fate == "another copy takes a world") || (says <= (MayLose ? 1 : 0) && (says == 1 || !lost[w])), $"{told}world {w} save warnings: at most one if loss is allowed, zero otherwise, one required if overdue (got {says})");
            }
            Assert.True(dead || said.Count(l => l.StartsWith("refused REL35", StringComparison.Ordinal)) <= 1, $"{told}stub logged REL35 more than once");
            var may = MayBe();
            if (dead && fate == "a power cut") {
                PowerCut(true);
            } else if (!dead) {
                Assert.Equal(last, InstallRecord.Of(store.Path), $"{told}on-disk install record mismatch");
                // Clean completion must leave both copies identical so a single corruption cannot lose state.
                Assert.True(MayLose || (Now is var now && now[4] is null && now[0].AsSpan().SequenceEqual(now[1]) && now[2].AsSpan().SequenceEqual(now[3])), $"{told}the copies of an entry diverged");
            }
            bad.RemoveWhere(n => Whole(n) && (!IsCheckpoint(n) || Stands(n)));
            var after = InStore();
            foreach (var name in after.Except(before).Except(bad).Concat(Named(may))) {
                Assert.True(Whole(name), $"{told}new or referenced object {name} is missing or corrupt");
            }
            Assert.True(after.IsSupersetOf(before), $"{told}pre-existing store objects were deleted");
            var unnamed = Unnamed(after.Except(before), InstallRecord.Of(store.Path).Worlds);
            Assert.True(unnamed <= left, $"{told}{unnamed} unreferenced objects remain (limit {left})");
            foreach (var file in Directory.GetFiles(Path.Combine(store.Path, "tmp"))) {
                Assert.True(dead || fate == "a step refused", $"{told}temporary file left behind: {file}");
                File.Delete(file);
            }
        }

        // Replay each world from the first run alongside its live sibling. Compare checkpoint IDs and install record entries.
        void Replay() {
            var tapes = h.Log.Where(l => l.Contains(": recorded ", StringComparison.Ordinal)).Select(l => Digest.Parse(l.Split(' ')[^1], "LAW", "recording")).ToDictionary(t => Recording.Decode(store.Get(t)).Of.World);
            Assert.True(tapes.Values.Count(t => Recording.Decode(store.Get(t)).Inputs.Any(i => i.Commands.Count > 0)) == 1, "expected stick input commands in the recording of the world where the player is");
            for (var w = 0; w < 2; w++) Replay(w, tapes[worlds[w]]);
        }

        void Replay(int w, Digest tape) {
            bool Ended(string l) => l.StartsWith($"world slice {worlds[w].ToString()[..8]}: checkpoint ", StringComparison.Ordinal);
            string Ends(NodeHost n) => n.Log.Single(Ended).Split(' ')[4].TrimEnd(',');
            InstallRecord.World[] Lines() => [.. InstallRecord.Of(store.Path).Worlds.OrderBy(l => l.Of == Of[w] ? 0 : 1)];
            var had = Lines();
            using var again = new NodeHost(Product, MappedModules.Headless.Value.Node.Products.Concat(Slices.First.Products), store: store);
            var slept = false;
            again.Between = () => {
                if (!slept && again.Number("worlds[0]/tick") > 5) {
                    slept = true;
                    again.Delay(2 * Minute);
                } else if (again.Number($"worlds[{w}]/state") == 3) {           // world dormant, normally at the end of replay
                    again.Quit();
                }
            };
            again.Start(Boot([.. Of.Select((o, i) => i == w ? new BootWorld(o, slice.Plan.Hash, tape) : new BootWorld(o, slice.Plan.Hash, Digest.Zero) { Checkpoint = had[1].Newer, Older = had[1].Older })]));
            Assert.Equal(0u, again.Finish(), "replay node exit code");
            // The replay has not waited while its world was behind, so only the moment of its last tick can differ.
            Checkpoint End(NodeHost of) => Checkpoint.Decode(store.Get(Digest.Parse(Ends(of), "LAW", "checkpoint"))) with { Moment = 0 };
            Assert.Equal(End(h), End(again), "replay checkpoint must match original run");
            Assert.Equal(had[0], Lines()[0], "replay must not modify its install record entry");
            Assert.Equal("", string.Join('\n', again.Log.Where(l => l.Contains("did not continue", StringComparison.Ordinal))), "replay must not log save continuation failures");
            Assert.True(had[1] != Lines()[1], "sibling live world should continue saving during replay");
        }

        public void End(int runs) {
            Console.WriteLine($"node/save-life: {saves} saves in {runs} runs (fault selection bound {steps} steps); {string.Join(", ", happened.Select(h => $"{h.Key} {h.Value}"))}; {cuts} starts cut short, {lies} damaged files of a save");
            Assert.True(runs < 3 * Fates.Length || happened.Count == Fates.Length - 1, $"expected all {Fates.Length - 1} fault fates to trigger (got {happened.Count})");
        }

        public void Dispose() => store.Dispose();
    }
}
