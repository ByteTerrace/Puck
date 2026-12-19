using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Worlds saved as they play (spec/release.md §4): the real node over the real stub's store, in the laws' time, beside a model of what a disk keeps.
public static unsafe partial class NodeLaws {
    // The life of a store with two worlds, run after run: each saves once a minute, and goes on until it is asked to end or something befalls it at a step that
    // changes the disk, drawn at random. A crash loses at most the minute; nothing a record names, or one a power cut may bring back, is ever missing; what was
    // there before a run stays; and a run that nothing befell leaves two saves of each world and its quit's, and no more.
    public static void SaveLife() {
        Shoal();
        SaveLife(2026_12_19, 3);
    }

    // Eight fish through a restart, growth to ten slots and an authored shrink. Neither edit changes
    // the play, so an uninterrupted interpreter must get the same bytes as the native node.
    static void Shoal() {
        var source = MappedModules.Sources("worlds/shoal").Single();
        var session = new Session();
        using var store = new StoreDirectory();
        WorldProduct Compose(string text) {
            var c = session.Compile([new Source(source.Path, text)], true);
            Assert.True(c.Succeeded, $"shoal composes: {string.Join('\n', c.Diagnostics)}");
            store.Put(c.Products);
            var w = c.Worlds.Single();
            session.Accept(w);
            return w;
        }
        var first = Compose(source.Text);
        var added = source.Text
            .Replace("state {", "struct Tide { ebb: stream }\nstate {", StringComparison.Ordinal)
            .Replace("}\nfn front", "  tide: Tide\n}\nfn front", StringComparison.Ordinal);
        var wide = Compose(added.Replace("[Fish; 8]", "[Fish; 10]", StringComparison.Ordinal));
        var back = Compose(added.Replace("pass draw", """
            migrate {
              for i in 0..8 { fish[i] = old.fish[i] }
              leader = front(school = old.fish[0..8])
            }
            pass draw
            """, StringComparison.Ordinal));
        var of = new Identity(Release, default, first.World, new string('2', 32));
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
        var block = first.Plan.Blocks[1];
        var model = Arena.Genesis(first.Plan, d => first.Layouts[d], of.World).AsSpan((int)block.Offset, (int)block.Size).ToArray();
        var tick = new Pir.Interpreter(new Session().Compile([source], false).Modules["Pond"].Pir!, model);
        ulong played = 0;
        foreach (var stop in new ulong[] { 90, 180 }) {
            var saved = InstallRecord.Of(store.Path).Worlds.Single().Newer;
            using var host = new NodeHost(Product, MappedModules.Node.Value.Products, store: store);
            var edits = new Queue<WorldProduct>(saved.IsZero ? [] : [wide, back]);
            var running = first;
            host.Between = () => {
                var now = host.Number("worlds[0]/tick");
                if (now >= stop) host.Quit();
                else if (now > played && edits.Count > 0 && Running(host, 0) == running.Plan.Hash) {
                    running = edits.Dequeue();
                    Assert.True(Offer(host, 0, running.Plan.Hash, now + 2), "shoal accepts an edit");
                }
            };
            host.Start(Boot(new BootWorld(of, first.Plan.Hash, default) { Checkpoint = saved }) with { Record = saved.IsZero });
            Assert.Equal(0u, host.Finish(), "shoal quits cleanly");
            if (!saved.IsZero) {
                Assert.True(host.Log.Any(l => l.EndsWith($"resumes after tick {played} from checkpoint {saved}", StringComparison.Ordinal)), "shoal resumed its saved tick");
            }
            var c = Checkpoint.Decode(store.Get(InstallRecord.Of(store.Path).Worlds.Single().Newer));
            Assert.Equal(saved.IsZero ? first.Plan.Hash : back.Plan.Hash, c.Plan, $"shoal runs the edits: {string.Join('\n', host.Log)}");
            Assert.True(c.Tick >= stop, "shoal saved after play");
            while (played < c.Tick) {
                tick.Call("tick", [[0], [0]]);
                played++;
            }
            var arena = PlaySnapshot.Arena(c, store.Get(c.Snapshot));
            Assert.Equal(c.State, StateHash.Compute(of.World, c.Tick, running.Plan.SimPlan, arena), "shoal checkpoint hash");
            Assert.True(arena.Slice((int)block.Offset, model.Length).SequenceEqual(model), "shoal resumed with every fish and mark");
            if (!saved.IsZero) {
                var grown = running.Plan.Blocks[1];
                var at = running.Layouts[grown.Layout].Locate("tide/ebb").Offset;
                var g = Pcg32.SeedField(of.World, grown.Key, "tide/ebb");
                var bytes = arena.Slice((int)grown.Offset + at, 16);
                Assert.Equal(g.State, BitConverter.ToUInt64(bytes), "the edit seeds the added stream");
                Assert.Equal(g.Inc, BitConverter.ToUInt64(bytes[8..]), "the edit keeps its increment");
            }
            var grid = first.Layouts[block.Layout].Locate("depth").Offset;
            Assert.Equal(8 * (int)played, model.Skip(grid).Take(256).Sum(b => (int)b), "each fish marked one cell per tick");
            Console.WriteLine($"shoal: tick {played}, {running.Plan.Budget.TickOps} operations, state {c.State}");
            if (saved.IsZero) {
                var tape = Digest.Parse(host.Log.Single(l => l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ')[^1], "LAW", "shoal recording");
                using var replay = new NodeHost(Product, MappedModules.Node.Value.Products, store: store);
                replay.Between = () => { if (replay.Number("worlds[0]/state") == 3) replay.Quit(); };
                replay.Start(Boot(new BootWorld(of, first.Plan.Hash, tape)));
                Assert.Equal(0u, replay.Finish(), "shoal replay quits cleanly");
                var end = $"checkpoint {InstallRecord.Of(store.Path).Worlds.Single().Newer} after tick {played}";
                Assert.True(replay.Log.Any(l => l.EndsWith(end, StringComparison.Ordinal)), "shoal replay reaches the same checkpoint");
            }
        }
    }

    // rounds: how often everything befalls a run.
    internal static void SaveLife(int seed, int rounds) {
        using var life = new StoreLife(seed);
        var runs = rounds * StoreLife.Fates.Length;
        for (var run = 0; run < runs; run++) life.Run(run);
        life.End(runs);
    }

    sealed class StoreLife(int seed) : IDisposable {
        const ulong Second = 1_000_000_000, Minute = 60 * Second, Late = Second / 10;

        // What befalls a run, and how many objects nobody names it may leave behind: a checkpoint with its snapshot for each thing cut short.
        internal static readonly (string What, int Left)[] Fates = [
            ("nothing", 0), ("an older record put back", 0), ("killed after rename", 2), ("quit during replacement", 0), ("killed after replacement", 0), ("repair refused", 2),
            ("a slow save across an update", 0), ("a snapshot held", 0),
            ("killed", 2), ("killed in a write", 2), ("a power cut", 2), ("a step refused", 2), ("the disk full for a while", 2),
            ("a quit in a save", 0), ("another copy takes a world", 6), ("the record gone for a while", 4),
            ("a change shown and not flushed", 2), ("a change neither flushed nor spoiled", 2),
        ];

        readonly Random random = new(seed);
        readonly StoreDirectory store = new();
        static readonly Identity[] Of = [.. new[] { '0', '1' }.Select(d => new Identity(Release, default, "slice", new string(d, 32)))];
        readonly Digest[] worlds = [.. Of.Select(o => o.World)];
        readonly WorldProduct slice = Slices.First.Worlds.Single();
        readonly SortedDictionary<string, int> happened = new(StringComparer.Ordinal);
        // The objects that were damaged and not mended since, and the checkpoints that cannot be gone on from for it.
        readonly HashSet<Digest> bad = [];
        int saves, steps = 60;

        // ---- one run's
        NodeHost h = null!;
        string fate = "", told = "";
        int at, step, left;
        Random times = null!;
        InstallRecord started = null!;
        // copies: whether the full disk has no room to write over what is there either, as one that never writes in place.
        bool dead, fired, taken, copies;
        ulong fullUntil, copying;
        Checkpoint? held;
        readonly InstallRecord.World[] line = new InstallRecord.World[2];
        readonly Digest[] from = new Digest[2];
        readonly ulong[] kept = new ulong[2];
        readonly bool[] lost = new bool[2];
        // The record as the last change made it, and each copy's bytes as the disk has them for good: what was written since, a power cut may take back or tear.
        InstallRecord last = null!;
        readonly byte[]?[] disk = new byte[]?[2];
        // What each copy held when its flush failed, which the disk may have none the less; and the step that fails next, where the stub then spoils the copy.
        readonly List<byte[]?>[] unflushed = [[], []];
        string spoiling = "";
        // The file each thread opened last; and the objects whose names a power cut could take back.
        readonly Dictionary<int, string> opened = [];
        readonly HashSet<Digest> unsettled = [];
        readonly HashSet<Digest> made = [];
        readonly List<string> said = [];
        // The threads whose last write is on the disk.
        readonly HashSet<int> synced = [];
        readonly object gate = new();
        string[] Files => InstallRecord.Files(store.Path);
        byte[]?[] Now => [.. Files.Select(InstallRecord.Bytes)];
        string Root => store.Path.Replace('\\', '/');
        bool Whole(Digest name) => store.Has(name) && Digest.Of(store.Get(name)) == name;
        bool IsCheckpoint(Digest name) => new FileInfo(store.At(name)).Length == Checkpoint.Size;
        Digest Snapshot(Digest checkpoint) => Checkpoint.Decode(store.Get(checkpoint)).Snapshot;
        // Whether a checkpoint can be gone on from: itself and its snapshot.
        bool Stands(Digest checkpoint) => Whole(checkpoint) && Whole(Snapshot(checkpoint));
        HashSet<Digest> InStore() => [.. new[] { "objects", "saves" }.SelectMany(f => Directory.GetFiles(Directory.CreateDirectory(Path.Combine(store.Path, f)).FullName)).Select(f => Digest.Parse(Path.GetFileName(f), "LAW", "object"))];
        // The objects that a record's worlds go on from.
        IEnumerable<Digest> Named(InstallRecord record) => record.Worlds.SelectMany(l => new[] { l.Newer, l.Older }).Where(n => !n.IsZero && (!bad.Contains(n) || Stands(n))).SelectMany(n => new[] { n, Snapshot(n) });
        // Where a world goes on after a run that went on from a checkpoint made another, by the table in spec/release.md §4; null where that must stay.
        static InstallRecord.World? Next(InstallRecord.World line, Digest from, Digest name) =>
            from == line.Newer ? line with { Newer = name, Older = from }
            : from.IsZero || from != line.Older ? null
            : name == line.Newer ? line
            : line with { Newer = name, Older = from, Aside = line.Newer };

        // What each copy may hold after a power cut now, and the records a reader could then find. One of the two is always whole and on the disk.
        byte[]?[] MayHold(int copy) => Now[copy] is var now && (now is null ? disk[copy] is null : disk[copy] is { } d && now.AsSpan().SequenceEqual(d)) && unflushed[copy].Count == 0 ? [now] : [disk[copy], now, [], .. unflushed[copy]];
        InstallRecord[] MayBe() => [.. MayHold(0).SelectMany(a => MayHold(1).Select(b => InstallRecord.Newest(a, b) ?? throw new LawFailure("a power cut now may leave no whole record")))];

        // Lays a record into both copies, as a player or another copy of the game does.
        void Lay(InstallRecord record) {
            record.Write(store.Path);
            last = record;
            Now.CopyTo(disk, 0);
        }

        public void Run(int run) {
            (fate, left) = Fates[run % Fates.Length];
            (step, at, fullUntil, held, copying) = (0, random.Next(1, fate == "a quit in a save" ? steps / 2 : steps), 0, null, 0);
            taken = fired = dead = false;
            // Repeat the same ticks for a duplicate, a name left by a kill, or the repair of a missing snapshot.
            var twice = fate is "an older record put back" or "quit during replacement" or "repair refused";
            times = new(seed + (7919 * (twice ? run - 1 : run)));
            if (fate == "an older record put back") {
                Lay(started);
                Happened();
            }
            if (fate != "quit during replacement") { unsettled.Clear(); }
            made.Clear();
            said.Clear();
            if (run == 0) {
                Lay(new() { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = Of.Select(o => new InstallRecord.World(o)).ToArray() });
                SmallPool();
            }
            opened.Clear();
            last = started = InstallRecord.Of(store.Path);
            for (var w = 0; w < 2; w++) {
                var l = line[w] = last.Worlds[w];
                from[w] = Digest.Zero;
                if (!l.Newer.IsZero) {
                    if (fate == "repair refused" && w == 0) {
                        File.Delete(store.At(Snapshot(l.Newer)));
                        bad.Add(l.Newer);
                    } else if (!twice && !l.Older.IsZero && Stands(l.Newer) && random.Next(4) == 0) {
                        Damage(l.Newer);
                    }
                    from[w] = Stands(l.Newer) ? l.Newer : l.Older;
                }
                (kept[w], lost[w]) = (Second, false);
            }
            var began = from.ToArray();
            told = $"seed {seed}, run {run}, {fate}";
            using (h = new NodeHost(Product, MappedModules.Node.Value.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products), store: store, disk: Step)) {
                h.Logged = l => Assert.True(!h.OnTickThread || !l.Contains("its play could not be saved", StringComparison.Ordinal), "a save refusal may block on output on the tick thread");
                var before = InStore();
                Play(run);
                told += $", step {at} of {step}; the log:\n{string.Join('\n', h.Log.Concat(said))}\n";
                Judge(before, began);
                if (run == 0) { Replay(); }
            }
        }

        // One arena fits the save pool, the other does not. Both play and the smaller one must still save.
        void SmallPool() {
            var budget = Product.Plan.Budget;
            var pools = budget.Pools.Select(p => p.Name == "saves" ? p with { Bytes = 8192 } : p).ToArray();
            var node = Product with { Plan = Product.Plan with { Budget = budget with { Pools = pools } } };
            using var n = new NodeHost(node, MappedModules.Node.Value.Products.Concat(Slices.First.Products));
            last.Write(n.Store.Path);
            var fast = n.Store.Put((slice.Plan with { Rate = 1008 }).Encode()); // less than 1 ms between ticks (PLN04)
            var big = n.Store.Put((slice.Plan with { ArenaSize = 8192 }).Encode());
            n.Between = () => {
                if (n.Now > Minute + 2 * Second) {
                    n.Between = null;
                    n.Quit();
                    Assert.True(n.Number("worlds[1]/tick") > 0 && n.Number("worlds[0]/tick") > 0, "both worlds ticked");
                    Assert.True(InstallRecord.Of(n.Store.Path).Worlds is var w && !w[0].Newer.IsZero && w[1].Newer.IsZero, "the smaller world saves in a minute even with sub-millisecond ticks");
                } else if (n.Now == Second && n.Number("worlds[1]/tick") > 0) {
                    n.Delay(Minute);
                }
            };
            n.Start(Boot(new BootWorld(Of[0], fast, default), new BootWorld(Of[1], big, default)) with { NodePlan = node.Plan.Hash });
            Assert.Equal(0u, n.Finish(), "both worlds run");
        }

        // Damages a checkpoint, or its snapshot where no other has the same: the quits of two worlds at rest may have one.
        void Damage(Digest checkpoint) {
            var name = random.Next(2) == 0 || Named(last).Count(n => n == Snapshot(checkpoint)) > 1 ? checkpoint : Snapshot(checkpoint);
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
                Assert.True(++turns < 20_000, $"{told}: the run goes on for ever");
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
                        foreach (var file in Files) File.Move(file, file + ".away");
                        back = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                        Happened();
                    } else {
                        // A second copy has saved once from the same parent. Its new head was never refused by this boot.
                        var g = $"worlds[0]/generations[{h.Number("worlds[0]/current")}]";
                        var arena = new ReadOnlySpan<byte>((void*)h.In("worlds", h.Number($"{g}/memory")), (int)h.Number($"{g}/arena"));
                        var sibling = AtTick(0) with { Snapshot = store.Save(arena.ToArray()) };
                        line[0] = new(Of[0], store.Save(sibling.Encode()), from[0]);
                        taken = true;
                        Lay(last with { Number = last.Number + 1, Worlds = line.ToArray() });
                        Happened();
                    }
                }
                if (h.Now >= Math.Min(back, end) && File.Exists(Files[0] + ".away")) {
                    back = ulong.MaxValue;
                    foreach (var file in Files) File.Move(file + ".away", file);
                }
                if (h.Now >= end) {
                    end = ulong.MaxValue;
                    h.Quit();
                    return;
                }
                // Where nothing is due for long, time passes as it does for a machine that slept: the node goes on from now.
                var elapsed = h.Now - Second;
                var next = Math.Min(Math.Min(end, Math.Min(change, back)), h.Now + Minute - (elapsed % Minute));
                if (next > h.Now + Second && (elapsed == 0 || elapsed % Minute >= 2 * Second)) {
                    h.Delay(next - h.Now - (ulong)(times.NextDouble() * Second) - 1);
                }
            }
            h.Between = () => EndsWith(Turn);
            h.Start(Boot([.. line.Select(l => new BootWorld(l.Of, slice.Plan.Hash, Digest.Zero) { Checkpoint = l.Newer, Older = l.Older })]) with { Record = run == 0 });
            Assert.Equal(0u, h.Finish(), $"{told}: run returns 0; the log:\n{string.Join('\n', h.Log)}");
            if (fate == "nothing") { steps = Math.Max(steps, step); }
        }

        // A law that breaks ends the run, which would go on for ever without what it does.
        void EndsWith(Action body) {
            try {
                body();
            } catch {
                dead = true;
                h.Quit();
                throw;
            }
        }

        bool MayLose => fate is "repair refused" or "a step refused" or "the disk full for a while" or "the record gone for a while" or "a change neither flushed nor spoiled";

        void Happened() => happened[fate] = happened.GetValueOrDefault(fate) + 1;

        Checkpoint AtTick(int w) => new(Of[w], (uint)h.Number($"worlds[{w}]/epoch"), h.Number($"worlds[{w}]/tick"),
            h.Digest($"worlds[{w}]/chain"), Running(h, w), h.Fingerprint($"worlds[{w}]/hash"), default);

        uint Step(string what, string path, string to) {
            if (fate == "a slow save across an update" && what == "write" && copying == 0 && h.Now >= Second + Minute) {
                (held, copying) = (AtTick(0), h.Now);
                var edit = Slices.Constant.Worlds.Single().Plan.Hash;
                Assert.True(Offer(h, 0, edit, held.Tick + 2), "a switch during the write");
                h.Sleep(Minute + Second);
                Assert.Equal(edit, Running(h, 0), "the world switched while the disk waited");
                Happened();
            }
            lock (gate) {
                if (what == "said") {
                    said.Add(path.TrimEnd('\n'));
                    return 1;
                }
                if (dead) { return 1; }
                step++;
                var thread = Environment.CurrentManagedThreadId;
                if (what is "create" or "over") opened[thread] = path;
                // The copy of the record that this step is of, or neither; and whether the step makes its change last, the folder's flush being the last of them.
                var copy = what is "write" or "sync" || (what == "syncdir" && path == Root) ? Array.IndexOf([.. Files.Select(f => f.Replace('\\', '/'))], opened.GetValueOrDefault(thread)) : -1;
                var changed = what == "sync" && copy >= 0 && InstallRecord.Read(Now[copy])?.Number > last.Number;
                if (copy >= 0) { MayBe(); }
                if (copy >= 0 && what == spoiling) {
                    spoiling = "";
                    return 1;
                }
                var now = !fired && (fate switch {
                    "killed after rename" => what == "syncdir" && unsettled.Any(IsCheckpoint),
                    "killed after replacement" => changed,
                    "a change shown and not flushed" or "a change neither flushed nor spoiled" => changed && !h.OnTickThread,
                    "quit during replacement" => what == "write" && copy >= 0 && !h.OnTickThread,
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
                    if (fate is "a change shown and not flushed" or "a change neither flushed nor spoiled") {
                        unflushed[copy].Add(Now[copy]);
                        (var shown, spoiling) = fate == "a change shown and not flushed" ? (true, "write") : (false, "sync");
                        if (shown) { EndsWith(() => Kept(InstallRecord.Read(Now[copy])!)); }
                        return 1;
                    }
                    if (fate is "a snapshot held" or "repair refused" or "a step refused") { return 1; }
                    if (fate is "the disk full for a while") {
                        fullUntil = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                        copies = random.Next(2) == 0;
                    } else if (fate != "a quit in a save") {
                        dead = fate != "quit during replacement";
                        h.Quit();
                        if (dead) { return fate == "killed in a write" ? 3u : 1; }
                    }
                }
                if (what is "create" or "write" or "mkdir" && (copy < 0 || copies) && h.Now < fullUntil) { return 1; }
                try {
                    EndsWith(() => Does(what, path, to, copy));
                } catch (LawFailure e) {
                    throw new LawFailure($"{told}, step {step} ({what} {path} {to}): {e.Message}");
                }
                if (!now || fate != "a quit in a save") return 0;
            }
            // The node ends while the save is not yet stored, as on a disk that takes its time: its own checkpoints do not wait for it.
            h.Quit();
            Assert.True(SpinWait.SpinUntil(() => h.Log.Any(l => l.Contains(": checkpoint ", StringComparison.Ordinal)), 20_000), $"{told}: the quit's checkpoint waits for a save that nobody needs");
            return 0;
        }

        void Does(string what, string path, string to, int copy) {
            var objects = Root + "/saves/";
            Digest Name(string p) => Digest.Parse(p[objects.Length..], "LAW", "object");
            switch (what) {
                case "create" or "over" or "write": synced.Remove(Environment.CurrentManagedThreadId); break;
                case "sync":
                    synced.Add(Environment.CurrentManagedThreadId);
                    if (copy >= 0) {
                        disk[copy] = Now[copy];
                        unflushed[copy].Clear();
                    }
                break;
                case "syncdir" when path + "/" == objects: unsettled.Clear(); break;
                case "syncdir" when copy >= 0 && InstallRecord.Read(disk[copy]) is { } next && next.Number > last.Number: Kept(next); break;
                case "rename" when !synced.Contains(Environment.CurrentManagedThreadId):
                    throw new LawFailure("what is renamed into place is not on the disk yet");
                case "rename" when to.StartsWith(objects, StringComparison.Ordinal):
                    var name = Name(to);
                    Assert.Equal(name, Digest.Of(File.ReadAllBytes(path)), "what is renamed into place hashes to its name");
                    if (!Whole(name)) {
                        unsettled.Add(name);
                        if (!store.Has(name)) made.Add(name);
                    }
                    break;
                case "remove" when path.StartsWith(objects, StringComparison.Ordinal):
                    Assert.True(made.Remove(Name(path)), "this run made what it removes");
                    Assert.True(!made.Where(n => store.Has(n) && IsCheckpoint(n)).Any(n => Snapshot(n) == Name(path)), "a checkpoint goes before its snapshot");
                    Assert.True(!MayBe().SelectMany(r => Named(r).Concat(r.Worlds.Select(l => l.Aside))).Contains(Name(path)), "no record names what is removed, nor one that a power cut may bring back");
                    break;
            }
        }

        // A record is on the disk: one world goes on, by the rule, from a checkpoint of that world as it stands now.
        void Kept(InstallRecord now) {
            var played = !h.OnTickThread;
            var w = now.Worlds[0] != line[0] || (now.Worlds[1] == line[1] && now.Worlds[0].Newer != from[0]) ? 0 : 1;
            Assert.True(w != 0 || !taken, "a sibling save by another copy is not a refused checkpoint");
            var name = now.Worlds[w].Newer;
            Assert.Equal(Next(line[w], from[w], name) ?? throw new LawFailure($"world {w} stays where it was, for the run did not go on from there"), now.Worlds[w], $"where world {w} goes on");
            Assert.Equal(line[1 - w], now.Worlds[1 - w], "where the other world does");
            Assert.Equal(last with { Number = last.Number + 1, Worlds = now.Worlds }, now, "the rest of the record");
            var c = Checkpoint.Decode(store.Get(name));
            var snapshot = store.Get(c.Snapshot);
            var arena = PlaySnapshot.Arena(c, snapshot).ToArray();
            Assert.Equal(held ?? AtTick(w), c with { Snapshot = default }, "the checkpoint is of the world at the copy");
            Assert.Equal(c.State, StateHash.Compute(c.Of.World, c.Tick, Plan.Decode(store.Get(c.Plan)).SimPlan, arena), "the arena gives its state");
            Assert.Equal(played, snapshot.Length == arena.Length + PlaySnapshot.HeaderSize, "a save made in play has a name of its own");
            Assert.True(!unsettled.Overlaps([name, c.Snapshot]), "what a record names is on the disk before it");
            var idle = Unnamed(made.Where(store.Has), last, now);
            Assert.True(idle <= left + (fate == "a snapshot held" ? 1 : 0) + (fate == "a quit in a save" ? 2 : 0), $"{idle} objects that no record names are in the store still");
            var copied = held is null ? h.Now : copying;
            held = null;
            var since = copied - kept[w];
            if (played) {
                Assert.True(since >= Minute, $"world {w} is saved {since} ns after the last");
                saves++;
            }
            Spent(w, since);
            (line[w], from[w], kept[w]) = (now.Worlds[w], name, copied);
            last = now;
        }

        // What a world would have lost until now: a minute, or more where a save could not be kept.
        void Spent(int w, ulong since) {
            // The first copy takes 61 seconds, delaying the other world and overlapping the next deadline by one second.
            var wait = copying == 0 || kept[w] > copying ? 0 : kept[w] == Second && w == 1 ? Minute + Second : Second;
            if (since > Minute + Late + wait) {
                lost[w] = true;
                Assert.True(MayLose || (w == 0 && fate == "another copy takes a world"), $"world {w} was not saved for {since} ns");
                Assert.True(since <= (fate == "a step refused" ? 2u : 4) * (Minute + Late), $"world {w} was not saved again: {since} ns");
            }
        }

        // How many of them no record names. The node stores recordings and its answers to offers too: what is counted has a save's length.
        int Unnamed(IEnumerable<Digest> objects, params InstallRecord[] by) {
            var arena = (long)slice.Plan.ArenaSize;
            return objects.Except(by.SelectMany(Named)).Count(n => new FileInfo(store.At(n)).Length is var b && (b == Checkpoint.Size || b == arena || b == arena + PlaySnapshot.HeaderSize));
        }

        void Judge(HashSet<Digest> before, Digest[] began) {
            for (var w = 0; w < 2; w++) {
                var prefix = $"world slice {worlds[w].ToString()[..8]}: ";
                Assert.Equal(began[w].IsZero ? "" : $"resumes after tick {Checkpoint.Decode(store.Get(began[w])).Tick} from checkpoint {began[w]}",
                    string.Join(" | ", h.Log.Where(l => l.StartsWith(prefix + "resumes after tick ", StringComparison.Ordinal)).Select(l => l[prefix.Length..])), $"{told}where world {w} goes on from");
                if (!dead && !MayLose && (w != 0 || fate != "another copy takes a world")) {
                    var last = Checkpoint.Decode(store.Get(from[w]));
                    Assert.Equal((h.Number($"worlds[{w}]/tick"), (long)slice.Plan.ArenaSize), (last.Tick, new FileInfo(store.At(last.Snapshot)).Length), $"{told}world {w} keeps its own quit checkpoint after the last tick");
                }
                Spent(w, h.Now - kept[w]);
                var says = h.Log.Count(l => l == prefix + "its play could not be saved now; it goes on, and is saved again in a minute");
                Assert.True(dead || (w == 0 && fate == "another copy takes a world") || (says <= (MayLose ? 1 : 0) && (says == 1 || !lost[w])), $"{told}world {w} says once, and only then, that its saves fail");
            }
            Assert.True(dead || said.Count(l => l.StartsWith("refused REL35", StringComparison.Ordinal)) <= 1, $"{told}the stub says it once");
            var may = MayBe();
            if (dead && fate == "a power cut") {
                foreach (var name in unsettled) File.Delete(store.At(name));
                for (var copy = 0; copy < 2; copy++) {
                    var (was, now, at) = (disk[copy]!, Now[copy]!, random.Next(InstallRecord.Size));
                    File.WriteAllBytes(Files[copy], disk[copy] = random.Next(3) switch { 0 => was, 1 => now, _ => [.. now[..at], .. was[at..]] });
                }
            } else if (!dead) {
                Assert.Equal(last, InstallRecord.Of(store.Path), $"{told}the record");
                // Nothing refused the last change, so there are two of it: one alone would be lost with the next damage.
                Assert.True(MayLose || (Now[0] is { } one && one.AsSpan().SequenceEqual(Now[1])), $"{told}both copies are the same");
            }
            bad.RemoveWhere(n => Whole(n) && (!IsCheckpoint(n) || Stands(n)));
            var after = InStore();
            foreach (var name in after.Except(before).Except(bad).Concat(may.SelectMany(Named))) {
                Assert.True(Whole(name), $"{told}object {name}, which is new or which a record names, is whole");
            }
            Assert.True(after.IsSupersetOf(before), $"{told}what was in the store is there still");
            var unnamed = Unnamed(after.Except(before), InstallRecord.Of(store.Path));
            Assert.True(unnamed <= left, $"{told}{unnamed} objects that nobody names are left in the store");
            foreach (var file in Directory.GetFiles(Path.Combine(store.Path, "tmp"))) {
                Assert.True(dead || fate == "a step refused", $"{told}{file} is left");
                File.Delete(file);
            }
        }

        // The first run was recorded. Each world, played again beside the other one that goes on, ends in the same checkpoint and is not saved: no save reaches the simulation.
        void Replay() {
            var tapes = h.Log.Where(l => l.Contains(": recorded ", StringComparison.Ordinal)).Select(l => Digest.Parse(l.Split(' ')[^1], "LAW", "recording")).ToDictionary(t => Recording.Decode(store.Get(t)).Of.World);
            Assert.True(tapes.Values.All(t => Recording.Decode(store.Get(t)).Inputs.Any(i => i.Commands.Count > 0)), "a stick moved both");
            for (var w = 0; w < 2; w++) Replay(w, tapes[worlds[w]]);
        }

        void Replay(int w, Digest tape) {
            bool Ended(string l) => l.StartsWith($"world slice {worlds[w].ToString()[..8]}: checkpoint ", StringComparison.Ordinal);
            string Ends(NodeHost n) => n.Log.Single(Ended).Split(' ')[4].TrimEnd(',');
            InstallRecord.World[] Lines() => [.. InstallRecord.Of(store.Path).Worlds.OrderBy(l => l.Of == Of[w] ? 0 : 1)];
            var had = Lines();
            using var again = new NodeHost(Product, MappedModules.Node.Value.Products.Concat(Slices.First.Products), store: store);
            var slept = false;
            again.Between = () => {
                if (!slept && again.Number("worlds[0]/tick") > 5) {
                    slept = true;
                    again.Delay(2 * Minute);
                } else if (again.Number($"worlds[{w}]/state") == 3) {           // played to its end
                    again.Quit();
                }
            };
            again.Start(Boot([.. Of.Select((o, i) => i == w ? new BootWorld(o, slice.Plan.Hash, tape) : new BootWorld(o, slice.Plan.Hash, Digest.Zero) { Checkpoint = had[1].Newer, Older = had[1].Older })]));
            Assert.Equal(0u, again.Finish(), "run returns 0");
            Assert.Equal(Ends(h), Ends(again), "the recording, played without saves");
            Assert.Equal(had[0], Lines()[0], "a replay is not saved");
            Assert.Equal("", string.Join('\n', again.Log.Where(l => l.Contains("did not continue", StringComparison.Ordinal))), "nor does it try");
            Assert.True(had[1] != Lines()[1], "the world beside it is");
        }

        public void End(int runs) {
            Console.WriteLine($"save-life: {saves} saves in {runs} runs of at most {steps} steps; {string.Join(", ", happened.Select(h => $"{h.Key} {h.Value}"))}");
            Assert.True(runs < 3 * Fates.Length || happened.Count == Fates.Length - 1, "everything befell a run");
        }

        public void Dispose() => store.Dispose();
    }
}
