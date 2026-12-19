using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Worlds saved as they play (spec/release.md §4): the real node over the real stub's store, in the laws' time, beside a model of what a disk keeps.</summary>
public static unsafe partial class NodeLaws {
    /// <summary>
    /// The life of a store with two worlds, run after run: each saves once a minute, and goes on until it is asked to end or something befalls it at a step that
    /// changes the disk, drawn at random. A crash loses at most the minute; nothing a record names, or one a power cut may bring back, is ever missing; what was
    /// there before a run stays; and a run that nothing befell leaves two saves of each world and its quit's, and no more.
    /// </summary>
    [Law("node/save-life", Slow = true, Most = 160, Keeps = 48, Within = 180)]   // the stub compiled once more, watched
    public static void SaveLife() => SaveLife(2026_12_19, 48);

    internal static void SaveLife(int seed, int runs) {
        using var life = new StoreLife(seed);
        for (var run = 0; run < runs; run++) {
            life.Run(run);
        }
        life.End(runs);
    }

    sealed class StoreLife(int seed) : IDisposable {
        const ulong Second = 1_000_000_000, Minute = 60 * Second, Late = Second / 10;

        /// <summary>What befalls a run, and how many objects nobody names it may leave behind: a checkpoint with its snapshot for each thing cut short.</summary>
        static readonly (string What, int Left)[] Fates = [
            ("nothing", 0), ("an older record put back", 0), ("killed after rename", 2), ("quit during replacement", 0), ("killed after replacement", 0), ("repair refused", 2),
            ("a slow save across an update", 0), ("a snapshot held", 0),
            ("killed", 2), ("killed in a write", 2), ("a power cut", 2), ("a step refused", 2), ("the disk full for a while", 2),
            ("a quit in a save", 0), ("another copy takes a world", 6), ("the record gone for a while", 4),
        ];

        readonly Random random = new(seed);
        readonly StoreDirectory store = new();
        readonly Digest[] worlds = [.. new[] { "one world", "another world" }.Select(n => Digest.Of(System.Text.Encoding.ASCII.GetBytes(n))).OrderBy(d => d.ToString(), StringComparer.Ordinal)];
        readonly WorldProduct slice = Slices.First.Worlds.Single();
        readonly SortedDictionary<string, int> happened = new(StringComparer.Ordinal);
        /// <summary>The objects that were damaged and not mended since, and the checkpoints that cannot be gone on from for it.</summary>
        readonly HashSet<Digest> bad = [];
        int saves, steps = 60;

        // ---- one run's
        NodeHost h = null!;
        string fate = "", told = "";
        int at, step, left;
        Random times = null!;
        string started = "";
        bool dead, unsynced, refused, taken;
        ulong fullUntil, copying;
        Checkpoint? held;
        readonly InstalledCheckpoint?[] line = new InstalledCheckpoint?[2];
        readonly Digest[] from = new Digest[2];
        readonly ulong[] kept = new ulong[2];
        readonly bool[] lost = new bool[2];
        /// <summary>The records a power cut now could leave, the newest last; and the objects whose names it could take back.</summary>
        List<string> records = [];
        readonly HashSet<Digest> unsettled = [];
        readonly HashSet<Digest> made = [];
        readonly List<string> said = [];
        /// <summary>The threads whose last write is on the disk.</summary>
        readonly HashSet<int> synced = [];
        readonly object gate = new();

        string Install => Path.Combine(store.Path, "install");
        string Root => store.Path.Replace('\\', '/');
        string ObjectAt(Digest name) => Path.Combine(store.Path, "objects", name.ToString());
        bool Whole(Digest name) => store.Has(name) && Digest.Of(store.Get(name)) == name;
        bool IsCheckpoint(Digest name) => new FileInfo(ObjectAt(name)).Length == Checkpoint.Size;
        Digest Snapshot(Digest checkpoint) => Checkpoint.Decode(store.Get(checkpoint)).Snapshot;
        /// <summary>Whether a checkpoint can be gone on from: itself and its snapshot.</summary>
        bool Stands(Digest checkpoint) => Whole(checkpoint) && Whole(Snapshot(checkpoint));
        HashSet<Digest> InStore() => [.. Directory.GetFiles(Path.Combine(store.Path, "objects")).Select(f => Digest.Parse(Path.GetFileName(f), "LAW", "object"))];
        /// <summary>The objects that a record's worlds go on from.</summary>
        IEnumerable<Digest> Named(string record) => InstallRecord.Parse(record).Checkpoints.SelectMany(l => new[] { l.Checkpoint, l.Older }).Where(n => !n.IsZero && (!bad.Contains(n) || Stands(n))).SelectMany(n => new[] { n, Snapshot(n) });

        /// <summary>The line after a run that went on from a checkpoint made another, by the table in spec/release.md §4; null where the line must stay.</summary>
        static InstalledCheckpoint? Next(InstalledCheckpoint? line, Digest world, Digest from, Digest name) =>
            line is null ? (from.IsZero ? new(world, name) : null)
            : from.IsZero ? null
            : from == line.Checkpoint ? new(world, name) { Older = from, Aside = line.Aside }
            : from != line.Older ? null
            : name == line.Checkpoint ? line
            : new(world, name) { Older = from, Aside = line.Checkpoint };

        public void Run(int run) {
            (fate, left) = Fates[run % Fates.Length];
            (step, at, dead, fullUntil) = (0, random.Next(1, steps), false, 0);
            // The player has put back the record of the run before: it is played once more, and each of its saves is in the store already.
            taken = refused = false;
            var twice = fate is "an older record put back" or "quit during replacement" or "repair refused";
            times = new(seed + (7919 * (twice ? run - 1 : run)));
            if (fate == "an older record put back") {
                File.WriteAllText(Install, started);
                Happened();
            }
            unsynced = run > 0 && random.Next(4) == 0 && fate is not ("killed after rename" or "quit during replacement" or "a snapshot held");
            if (fate != "quit during replacement") {
                unsettled.Clear();
            }
            (held, copying) = (null, 0);
            made.Clear();
            said.Clear();
            if (run == 0) {
                File.WriteAllText(Install, new InstallRecord("test", Digest.Of("the active stub"u8), default, default, 0, Release, 1,
                    worlds.Select((w, i) => new InstalledWorld("slice", new string((char)('0' + i), 32), w)).ToArray()).Text);
            }
            if (run == 0) {
                SmallPool();
            }
            var start = started = File.ReadAllText(Install);
            records = [start];
            for (var w = 0; w < 2; w++) {
                line[w] = InstallRecord.Parse(start).Checkpoints.SingleOrDefault(l => l.World == worlds[w]);
                from[w] = Digest.Zero;
                if (line[w] is { } l) {
                    if (fate == "repair refused" && w == 0) {
                        File.Delete(ObjectAt(Snapshot(l.Checkpoint)));
                        bad.Add(l.Checkpoint);
                    } else if (!twice && !l.Older.IsZero && Stands(l.Checkpoint) && random.Next(4) == 0) {
                        Damage(l.Checkpoint);
                    }
                    from[w] = Stands(l.Checkpoint) ? l.Checkpoint : l.Older;
                }
                (kept[w], lost[w]) = (Second, false);
            }
            var began = from.ToArray();
            told = $"seed {seed}, run {run}, {fate}{(unsynced ? ", where no directory can be synced" : "")}";
            using (h = new NodeHost(Product, MappedModules.Node.Value.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products), store: store, disk: Step)) {
                h.Logged = l => Assert.True(!h.OnTickThread || !l.Contains("its play could not be saved", StringComparison.Ordinal), "a save refusal may block on output on the tick thread");
                var before = InStore();
                Play(run);
                told += $", step {at} of {step}; the log:\n{string.Join('\n', h.Log.Concat(said))}\n";
                Judge(before, began);
                if (run == 0) {
                    Replay();
                }
            }
        }

        // One arena fits the save pool, the other does not. Both play and the smaller one must still save.
        void SmallPool() {
            var budget = Product.Plan.Budget;
            var pools = budget.Pools.Select(p => p.Name == "saves" ? p with { Bytes = 8192 } : p).ToArray();
            var node = Product with { Plan = Product.Plan with { Budget = budget with { Pools = pools } } };
            using var n = new NodeHost(node, MappedModules.Node.Value.Products.Concat(Slices.First.Products));
            var install = Path.Combine(n.Store.Path, "install");
            File.Copy(Install, install);
            var big = n.Store.Put((slice.Plan with { ArenaSize = 8192 }).Encode());
            n.Between = () => {
                if (n.Now > Minute + 2 * Second) {
                    n.Quit();
                    Assert.True(n.Number("worlds[1]/tick") > 0 && InstallRecord.Parse(File.ReadAllText(install)).Checkpoints.SingleOrDefault()?.World == worlds[0], "a large arena stops the smaller world from saving");
                } else if (n.Now == Second && n.Number("worlds[1]/tick") > 0) {
                    n.Delay(Minute);
                }
            };
            n.Start(Boot(new BootWorld("slice", slice.Plan.Hash, worlds[0], default), new BootWorld("slice", big, worlds[1], default)) with { NodePlan = node.Plan.Hash });
            Assert.Equal(0u, n.Finish(), "both worlds run");
        }

        /// <summary>Damages a checkpoint, or its snapshot where no other has the same: the quits of two worlds at rest may have one.</summary>
        void Damage(Digest checkpoint) {
            var name = random.Next(2) == 0 || Named(records[^1]).Count(n => n == Snapshot(checkpoint)) > 1 ? checkpoint : Snapshot(checkpoint);
            if (random.Next(2) == 0) {
                File.Delete(ObjectAt(name));
            } else {
                store.Corrupt(name, store.Get(name));
            }
            bad.UnionWith([name, checkpoint]);
        }

        void Play(int run) {
            var end = fate == "a snapshot held" ? 5 * Minute : (ulong)(times.NextDouble() * 1.5 * Minute) + (5 * Minute / 2);
            var change = fate is "another copy takes a world" or "the record gone for a while" ? Second + (ulong)(random.NextDouble() * 1.5 * Minute) : ulong.MaxValue;
            var back = ulong.MaxValue;
            var (away, moved) = (Install + ".away", 0UL);
            var turns = 0;
            void Turn() {
                Assert.True(++turns < 20_000, $"{told}: the run goes on for ever");
                // Every thread waits here, so nothing is being saved.
                if (dead || end == ulong.MaxValue || h.Number("worlds[0]/state") < 2 || h.Number("worlds[1]/state") < 2) {
                    return;
                }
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
                        File.Move(Install, away);
                        back = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                        Happened();
                    } else {
                        // A second copy has saved once from the same parent. Its new head was never refused by this boot.
                        var g = $"worlds[0]/generations[{h.Number("worlds[0]/current")}]";
                        var arena = new ReadOnlySpan<byte>((void*)h.In("worlds", h.Number($"{g}/memory")), (int)h.Number($"{g}/arena"));
                        var sibling = AtTick(0) with { Snapshot = store.Put(arena.ToArray()) };
                        line[0] = new(worlds[0], store.Put(sibling.Encode())) { Older = from[0] };
                        taken = true;
                        var record = InstallRecord.Parse(records[^1]) with { Checkpoints = line.Where(l => l is not null).Select(l => l!).ToArray() };
                        File.WriteAllText(Install, record.Text);
                        records = [record.Text];
                        Happened();
                    }
                }
                if (h.Now >= Math.Min(back, end) && File.Exists(away)) {
                    back = ulong.MaxValue;
                    File.Move(away, Install);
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
            h.Start(Boot([.. worlds.Select((w, i) => new BootWorld("slice", slice.Plan.Hash, w, Digest.Zero) { Checkpoint = line[i]?.Checkpoint ?? Digest.Zero, Older = line[i]?.Older ?? Digest.Zero })]) with { Record = run == 0 });
            Assert.Equal(0u, h.Finish(), $"{told}: run returns 0; the log:\n{string.Join('\n', h.Log)}");
            if (fate == "nothing") {
                steps = Math.Max(steps, step);
            }
        }

        /// <summary>A law that breaks ends the run, which would go on for ever without what it does.</summary>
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

        /// <summary>The disk, asked before each step: what the fate does to it, and what it then holds.</summary>
        Checkpoint AtTick(int w) => new(worlds[w], (uint)h.Number($"worlds[{w}]/epoch"), h.Number($"worlds[{w}]/tick"),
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
                if (what == "unsynced") {
                    return unsynced ? 1u : 0;
                }
                if (dead) {
                    return 1;
                }
                // Die with the checkpoint visible but its name still at risk. Play the very same ticks again, then quit while publishing it.
                var now = ++step == at;
                if (what == "syncdir" && ((fate == "killed after rename" && unsettled.Any(IsCheckpoint)) || (fate == "killed after replacement" && records.Count > 1))) {
                    Happened();
                    dead = true;
                    h.Quit();
                    return 1;
                }
                if (fate == "quit during replacement" && what == "rename" && to == Root + "/install" && h.Number("saver/word") == 2) {
                    Happened();
                    h.Quit();
                }
                // Having mended the missing snapshot, fail the checkpoint write. Or refuse the first deletion of a held snapshot.
                if (!refused && ((fate == "repair refused" && what == "create" && Stands(line[0]!.Checkpoint)) ||
                    (fate == "a snapshot held" && what == "remove" && path.StartsWith(Root + "/objects/", StringComparison.Ordinal) && new FileInfo(path).Length != Checkpoint.Size))) {
                    Happened();
                    refused = true;
                    return 1;
                }
                if (now && ((fate == "killed in a write" && what != "write") || (fate == "a quit in a save" && h.Number("saver/word") != 1))) {
                    (now, at) = (false, at + 1);                            // not a step it can befall: the next
                }
                if (now && fate is "killed" or "killed in a write" or "a power cut" or "a quit in a save" or "the disk full for a while" or "a step refused") {
                    Happened();
                    if (fate is "killed" or "killed in a write" or "a power cut") {
                        dead = true;
                        h.Quit();
                        return fate == "killed in a write" ? 3u : 1;
                    }
                    if (fate == "a step refused") {
                        return 1;
                    }
                    if (fate == "the disk full for a while") {
                        fullUntil = h.Now + Minute + (ulong)(random.NextDouble() * 2 * Minute);
                    }
                }
                if (what is "create" or "write" or "mkdir" && h.Now < fullUntil) {
                    return 1;
                }
                try {
                    EndsWith(() => Does(what, path, to));
                } catch (LawFailure e) {
                    throw new LawFailure($"{told}, step {step} ({what} {path} {to}): {e.Message}");
                }
                if (!now || fate != "a quit in a save") {
                    return what == "syncdir" && unsynced ? 1u : 0;
                }
            }
            // The node ends while the save is not yet stored, as on a disk that takes its time: its own checkpoints do not wait for it.
            h.Quit();
            Assert.True(SpinWait.SpinUntil(() => h.Log.Any(l => l.Contains(": checkpoint ", StringComparison.Ordinal)), 20_000), $"{told}: the quit's checkpoint waits for a save that nobody needs");
            return what == "syncdir" && unsynced ? 1u : 0;
        }

        void Does(string what, string path, string to) {
            var objects = Root + "/objects/";
            Digest Name(string p) => Digest.Parse(p[objects.Length..], "LAW", "object");
            switch (what) {
                case "create" or "write":
                    synced.Remove(Environment.CurrentManagedThreadId);
                    break;
                case "sync":
                    synced.Add(Environment.CurrentManagedThreadId);
                    break;
                case "syncdir" when !unsynced && path + "/" == objects:
                    unsettled.Clear();
                    break;
                case "syncdir" when !unsynced && path == Root:
                    records = [records[^1]];
                    break;
                case "rename" when !synced.Contains(Environment.CurrentManagedThreadId):
                    throw new LawFailure("what is renamed into place is not on the disk yet");
                case "rename" when to == Root + "/install":
                    Kept(File.ReadAllText(path));
                    break;
                case "rename" when to.StartsWith(objects, StringComparison.Ordinal):
                    var name = Name(to);
                    Assert.Equal(name, Digest.Of(File.ReadAllBytes(path)), "what is renamed into place hashes to its name");
                    if (!Whole(name)) {
                        unsettled.Add(name);
                        if (!store.Has(name)) {
                            made.Add(name);
                        }
                    }
                    break;
                case "remove" when path.StartsWith(objects, StringComparison.Ordinal):
                    Assert.True(made.Remove(Name(path)), "this run made what it removes");
                    Assert.True(!made.Where(n => store.Has(n) && IsCheckpoint(n)).Any(n => Snapshot(n) == Name(path)), "a checkpoint goes before its snapshot");
                    Assert.True(!records.SelectMany(r => Named(r).Concat(InstallRecord.Parse(r).Checkpoints.Select(l => l.Aside))).Contains(Name(path)), "no record names what is removed, nor one that a power cut may bring back");
                    break;
            }
        }

        /// <summary>A record takes its place: one world's line goes on, by the rule, to a checkpoint of that world as it stands now.</summary>
        void Kept(string text) {
            var now = InstallRecord.Parse(text);
            InstalledCheckpoint? Of(int w) => now.Checkpoints.SingleOrDefault(l => l.World == worlds[w]);
            var played = !h.OnTickThread;
            var w = Of(0) != line[0] || (Of(1) == line[1] && Of(0)?.Checkpoint != from[0]) ? 0 : 1;
            Assert.True(w != 0 || !taken, "a sibling save by another copy is not a refused checkpoint");
            var name = Of(w)!.Checkpoint;
            if (from[w] == name) {
                return;                                                     // the same rename, tried again
            }
            Assert.Equal(Next(line[w], worlds[w], from[w], name) ?? throw new LawFailure($"the line of world {w} stays, for the run did not go on from it"), Of(w), $"the line of world {w}");
            Assert.Equal(line[1 - w], Of(1 - w), "the other world's line");
            Assert.Equal(InstallRecord.Parse(records[^1]) with { Checkpoints = now.Checkpoints }, now, "the rest of the record");
            var c = Checkpoint.Decode(store.Get(name));
            var snapshot = store.Get(c.Snapshot);
            var arena = PlaySnapshot.Arena(c, snapshot).ToArray();
            Assert.Equal(held ?? AtTick(w), c with { Snapshot = default }, "the checkpoint is of the world at the copy");
            Assert.Equal(c.State, StateHash.Compute(c.World, c.Tick, Plan.Decode(store.Get(c.Plan)).SimPlan, arena), "the arena gives its state");
            Assert.Equal(played, snapshot.Length == arena.Length + PlaySnapshot.HeaderSize, "a save made in play has a name of its own");
            Assert.True(unsynced || !unsettled.Overlaps([name, c.Snapshot]), "what a record names is on the disk before it");
            var idle = Unnamed(made.Where(store.Has), records[^1], text);
            Assert.True(unsynced || idle <= left + (fate == "a snapshot held" ? 1 : 0) + (fate == "a quit in a save" ? 2 : 0), $"{idle} objects that no record names are in the store still");
            var copied = held is null ? h.Now : copying;
            held = null;
            var since = copied - kept[w];
            if (played) {
                Assert.True(since >= Minute, $"world {w} is saved {since} ns after the last");
                saves++;
            }
            Spent(w, since);
            (line[w], from[w], kept[w]) = (Of(w), name, copied);
            records.Add(text);
        }

        /// <summary>What a world would have lost until now: a minute, or more where a save could not be kept.</summary>
        void Spent(int w, ulong since) {
            if (copying != 0 && kept[w] <= copying && since <= (kept[w] == Second ? 2 * Minute : Minute) + Second + Late) { return; }
            if (since > Minute + Late) {
                lost[w] = true;
                Assert.True(MayLose || (w == 0 && fate == "another copy takes a world"), $"world {w} was not saved for {since} ns");
                Assert.True(since <= (fate == "a step refused" ? 2u : 4) * (Minute + Late), $"world {w} was not saved again: {since} ns");
            }
        }

        /// <summary>How many of them no record names. The node stores recordings and its answers to offers too: what is counted has a save's length.</summary>
        int Unnamed(IEnumerable<Digest> objects, params string[] by) {
            var arena = (long)slice.Plan.ArenaSize;
            return objects.Except(by.SelectMany(Named)).Count(n => new FileInfo(ObjectAt(n)).Length is var b && (b == Checkpoint.Size || b == arena || b == arena + PlaySnapshot.HeaderSize));
        }

        void Judge(HashSet<Digest> before, Digest[] began) {
            for (var w = 0; w < 2; w++) {
                var prefix = $"world slice {worlds[w].ToString()[..8]}: ";
                Assert.Equal(began[w].IsZero ? "" : $"resumes after tick {Checkpoint.Decode(store.Get(began[w])).Tick} from checkpoint {began[w]}",
                    string.Join(" | ", h.Log.Where(l => l.StartsWith(prefix + "resumes after tick ", StringComparison.Ordinal)).Select(l => l[prefix.Length..])), $"{told}where world {w} goes on from");
                if (!dead && !MayLose && (w != 0 || fate != "another copy takes a world")) {
                    var last = Checkpoint.Decode(store.Get(from[w]));
                    Assert.Equal((h.Number($"worlds[{w}]/tick"), (long)slice.Plan.ArenaSize), (last.Tick, new FileInfo(ObjectAt(last.Snapshot)).Length), $"{told}world {w} keeps its own quit checkpoint after the last tick");
                }
                Spent(w, h.Now - kept[w]);
                var says = h.Log.Count(l => l == prefix + "its play could not be saved now; it goes on, and is saved again in a minute");
                Assert.True(dead || (w == 0 && fate == "another copy takes a world") || (says <= (MayLose ? 1 : 0) && (says == 1 || !lost[w])), $"{told}world {w} says once, and only then, that its saves fail");
            }
            Assert.True(dead || said.Count(l => l.StartsWith("refused REL35", StringComparison.Ordinal)) <= 1, $"{told}the stub says it once");
            if (dead && fate == "a power cut") {
                foreach (var name in unsynced ? [] : unsettled) {
                    File.Delete(ObjectAt(name));
                }
                File.WriteAllText(Install, records[random.Next(records.Count)]);
            } else {
                Assert.Equal(records[^1], File.ReadAllText(Install), $"{told}the record");
            }
            bad.RemoveWhere(n => Whole(n) && (!IsCheckpoint(n) || Stands(n)));
            var after = InStore();
            foreach (var name in after.Except(before).Except(bad).Concat(records.SelectMany(Named))) {
                Assert.True(Whole(name), $"{told}object {name}, which is new or which a record names, is whole");
            }
            Assert.True(after.IsSupersetOf(before), $"{told}what was in the store is there still");
            var unnamed = Unnamed(after.Except(before), File.ReadAllText(Install));
            Assert.True(unsynced || unnamed <= left, $"{told}{unnamed} objects that nobody names are left in the store");
            foreach (var file in Directory.GetFiles(Path.Combine(store.Path, "tmp"))) {
                Assert.True(dead || fate == "a step refused", $"{told}{file} is left");
                File.Delete(file);
            }
        }

        /// <summary>The first run was recorded. Each world, played again beside the other one that goes on, ends in the same checkpoint and is not saved: no save reaches the simulation.</summary>
        void Replay() {
            var tapes = h.Log.Where(l => l.Contains(": recorded ", StringComparison.Ordinal)).Select(l => Digest.Parse(l.Split(' ')[^1], "LAW", "recording")).ToDictionary(t => Recording.Decode(store.Get(t)).World);
            Assert.True(tapes.Values.All(t => Recording.Decode(store.Get(t)).Inputs.Any(i => i.Commands.Count > 0)), "a stick moved both");
            for (var w = 0; w < 2; w++) {
                Replay(w, tapes[worlds[w]]);
            }
        }

        void Replay(int w, Digest tape) {
            bool Ended(string l) => l.StartsWith($"world slice {worlds[w].ToString()[..8]}: checkpoint ", StringComparison.Ordinal);
            string Ends(NodeHost n) => n.Log.Single(Ended).Split(' ')[4].TrimEnd(',');
            InstalledCheckpoint[] Lines() => [.. InstallRecord.Parse(File.ReadAllText(Install)).Checkpoints.OrderBy(l => l.World == worlds[w] ? 0 : 1)];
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
            again.Start(Boot([.. worlds.Select((id, i) => i == w ? new BootWorld("slice", slice.Plan.Hash, id, tape) : new BootWorld("slice", slice.Plan.Hash, id, Digest.Zero) { Checkpoint = had[1].Checkpoint, Older = had[1].Older })]));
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
