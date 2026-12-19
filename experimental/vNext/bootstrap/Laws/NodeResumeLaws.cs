using System.Globalization;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Quit and resume (spec/input.md §4, spec/abi.md §5 entries 28 and 29): a node that ends keeps each world it ticked as a
/// checkpoint after the tick in hand, and a node booted with that checkpoint goes on from the next tick.
/// </summary>
public static unsafe partial class NodeLaws {
    /// <summary>The checkpoint a node kept when it ended, from its log line: its name and tick.</summary>
    static (Digest Name, ulong Tick) KeptCheckpoint(NodeHost h) {
        var line = h.Log.Single(l => l.Contains(": checkpoint ", StringComparison.Ordinal) && l.Contains(" after tick ", StringComparison.Ordinal));
        var words = line[(line.IndexOf(": checkpoint ", StringComparison.Ordinal) + 13)..].Split(' ');
        return (Digest.Parse(words[0], "LAW", "checkpoint"), ulong.Parse(words[3].TrimEnd(','), CultureInfo.InvariantCulture));
    }

    /// <summary>Starts a world and asks the node to end, as the OS asks the stub, once the world is past a tick.</summary>
    static void QuitAfter(NodeHost h, Boot boot, ulong tick) {
        var asked = false;
        h.Between += () => {
            if (!asked && h.Number("worlds[0]/state") >= 2 && h.Number("worlds[0]/tick") >= tick) {
                asked = true;
                h.Quit();
            }
        };
        h.Start(boot);
        Assert.Equal(0u, h.Finish(), $"run returns 0 after the quit; its log:\n{string.Join('\n', h.Log)}");
        Assert.True(asked, $"the world passed tick {tick}; its log:\n{string.Join('\n', h.Log)}");
    }

    /// <summary>Several ticks can be due on a late wake. A quit during publication of one must not seal the rest.</summary>
    [Law("node/quit-during-catch-up", Most = 96, Keeps = 32)] // first composition of the node, slice and mapped stub
    public static void QuitDuringCatchUp() {
        using var h = Host(Slices.First);
        var recording = h.Store.Put(Record(Slice.World, 20).Encode());
        var delayed = false;
        h.Between = () => {
            if (!delayed && h.Number("worlds[0]/tick") == 1) {
                delayed = true;
                h.Delay(100_000_000); // six ticks due on the next turn
            }
        };
        h.Logged = line => {
            if (line.Contains(": tick 2 chain ", StringComparison.Ordinal)) {
                h.Quit();
            }
        };
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, recording)));
        Assert.Equal(0u, h.Finish(), "run returns after quit");
        Assert.True(delayed, "the next wake was late");
        Assert.Equal(2UL, KeptCheckpoint(h).Tick, $"quit during tick 2 must checkpoint tick 2; its log:\n{string.Join('\n', h.Log)}");
    }

    /// <summary>
    /// The golden trace's recording and its switch at 301, cut by a quit at 250 and at 350: the node checkpoints the tick in
    /// hand (its plan, chain and state the model's there, its snapshot giving the state hash), and a node booted with the
    /// checkpoint resumes after it: every tick from the next on is the uninterrupted run's, with the switch still ahead of
    /// the first cut and behind the second.
    /// </summary>
    [Law("node/resume")]
    public static void Resume() {
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        var recording = Record(Slice.World, Trace.Ticks);
        var model = Model(Slice.World, recording, new Leg(0, first, "0.004"), new Leg(Trace.SwitchAt, constant, "0.006"));
        BootWorld Played(NodeHost h) => new("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode())) { Switches = new[] { new BootSwitch(Trace.SwitchAt, constant.Plan.Hash) } };
        foreach (var cut in new ulong[] { 250, 350 }) {
            Digest name;
            ulong tick;
            byte[] kept, snapshot;
            using (var h = Host(Slices.First, Slices.Constant)) {
                var seen = Follow(h);
                QuitAfter(h, Boot(Played(h)), cut);
                (name, tick) = KeptCheckpoint(h);
                Assert.Equal(seen[^1].Tick, tick, $"cut at {cut}: the checkpoint is of the tick in hand");
                kept = h.Store.Get(name);
                var c = Checkpoint.Decode(kept);
                Assert.Equal((Slice.World, 0u, tick), (c.World, c.Epoch, c.Tick), $"cut at {cut}: the checkpoint's world, epoch and tick");
                Assert.Equal((model[(int)tick].Plan, model[(int)tick].Chain, model[(int)tick].State), (c.Plan, c.Chain, c.State), $"cut at {cut}: its plan, chain and state hash are the model's at tick {tick}");
                snapshot = h.Store.Get(c.Snapshot);
                var plan = tick >= Trace.SwitchAt ? constant.Plan : first.Plan;
                Assert.Equal(c.State, StateHash.Compute(Slice.World, tick, plan.SimPlan, snapshot), $"cut at {cut}: the snapshot gives the state hash");
                Assert.True(!h.Log.Any(l => l.Contains("could not keep", StringComparison.Ordinal)), "a replay's world asks the install record for nothing");
            }
            using (var h = Host(Slices.First, Slices.Constant)) {
                h.Store.Put(kept);
                h.Store.Put(snapshot);
                var seen = Follow(h);
                h.Start(Boot(Played(h) with { Checkpoint = name }));
                h.Settle();
                Assert.True(h.Log.Contains($"world slice {Slice.World.ToString()[..8]}: resumes after tick {tick} from checkpoint {name}"), $"cut at {cut}: the node says it resumes; its log:\n{string.Join('\n', h.Log)}");
                Assert.Equal((tick, model[(int)tick].Chain, model[(int)tick].State), (seen[0].Tick, seen[0].Chain, seen[0].State), $"cut at {cut}: it begins at the checkpoint");
                Same(model.Skip((int)tick + 1).ToList(), seen.Skip(1).ToList(), h);
                Stop(h);
            }
        }
    }

    /// <summary>A checkpoint as version 1 had it, whole: its state was a SHA-256, and nothing reads it now (spec/input.md §4).</summary>
    internal static byte[] Before(Checkpoint c) => new ByteWriter().Bytes(Hash.Tag("puck.checkpoint.v1")).D(c.World).U32(c.Epoch).U64(c.Tick).D(c.Chain).D(c.Plan).D(Digest.Of("a state of 32 bytes"u8)).D(c.Snapshot).ToArray();

    /// <summary>
    /// A checkpoint that does not restore is said, and the world resumes after the one before it; with none before it, it does not start: one of another world
    /// or of version 1 (NOD16), a snapshot whose bytes do not hash to its name (PKM20), one whose state hash is not the checkpoint's (NOD17),
    /// and one with a byte where no field is, its state hash agreeing (LAY10).
    /// </summary>
    [Law("node/resume-refusals")]
    public static void ResumeRefusals() {
        var first = Slices.First.Worlds.Single();
        var recording = Record(Slice.World, 40);
        byte[] kept, snapshot;
        using (var h = Host(Slices.First)) {
            QuitAfter(h, Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))), 20);
            kept = h.Store.Get(KeptCheckpoint(h).Name);
            snapshot = h.Store.Get(Checkpoint.Decode(kept).Snapshot);
        }
        var c = Checkpoint.Decode(kept);
        var stray = snapshot.ToArray();
        stray[^1] = 1;
        var cases = new (string Code, Digest World, Func<StoreDirectory, Digest> Make)[] {
            ("NOD16", Digest.Of("another world"u8), s => s.Put(kept)),
            ("NOD16", Slice.World, s => s.Put(Before(c))),
            ("PKM20", Slice.World, s => { s.Corrupt(c.Snapshot, snapshot); return s.Put(kept); }),
            ("NOD17", Slice.World, s => { s.Put(snapshot); return s.Put((c with { State = Xxh3.Of("another state"u8) }).Encode()); }),
            ("LAY10", Slice.World, s => s.Put((c with { Snapshot = s.Put(stray), State = StateHash.Compute(Slice.World, c.Tick, first.Plan.SimPlan, stray) }).Encode())),
        };
        foreach (var (code, world, make) in cases) {
            var id = world.ToString()[..8];
            using (var h = Host(Slices.First)) {
                var name = make(h.Store);
                h.Start(Boot(new BootWorld("slice", first.Plan.Hash, world, Digest.Zero) { Checkpoint = name }));
                h.Settle();
                var said = $"{code}; the log:\n{string.Join('\n', h.Log)}";
                Assert.True(h.Log.Any(l => l.StartsWith($"world slice {id}: checkpoint {name} does not restore: {code} ", StringComparison.Ordinal) && l.EndsWith("; it has no other, so it does not start", StringComparison.Ordinal)), $"the refusal is said: {said}");
                Assert.True(h.Number("worlds[0]/state") == 0 && !h.Log.Any(l => l.Contains(": accepted ", StringComparison.Ordinal)), $"the world does not start: {said}");
                Stop(h);
                Assert.True(!h.Log.Any(l => l.Contains(" after tick ", StringComparison.Ordinal)), $"and nothing of it is kept: {said}");
            }
            if (world == Slice.World) {
                using var h = Host(Slices.First);
                var name = make(h.Store);
                var before = StateHash.Compute(Slice.World, c.Tick, first.Plan.SimPlan, snapshot);
                var older = h.Store.Put((c with { Epoch = 1, Snapshot = h.Store.Put([.. snapshot]), State = before }).Encode());
                if (code == "PKM20") {
                    continue;       // both name the one damaged snapshot here; stub/resume-older has two
                }
                QuitAfter(h, Boot(new BootWorld("slice", first.Plan.Hash, world, Digest.Zero) { Checkpoint = name, Older = older }), c.Tick + 3);
                var said = $"{code}; the log:\n{string.Join('\n', h.Log)}";
                Assert.True(h.Log.Any(l => l.StartsWith($"world slice {id}: checkpoint {name} does not restore: {code} ", StringComparison.Ordinal) && l.EndsWith("; it goes on from the one before, and what was played after that is lost", StringComparison.Ordinal)), $"the refusal is said: {said}");
                Assert.True(h.Log.Contains($"world slice {id}: resumes after tick {c.Tick} from checkpoint {older}") && h.Log.Contains($"world slice {id}: accepted {c.Tick}"), $"the world goes on from the older: {said}");
            }
        }
    }

    /// <summary>
    /// A world of devices (spec/release.md §4): the checkpoint a node keeps goes into the install record's line for that
    /// world, and a node booted with it resumes the world after its tick; when the release now names another plan for the
    /// family the world goes on to it from there, as from a channel's offer.
    /// </summary>
    [Law("node/resume-installed")]
    public static void ResumeInstalled() {
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        var id = Slice.World.ToString()[..8];
        var record = new InstallRecord("test", Digest.Of("the active stub"u8), default, default, 0, Release, 1, new[] { new InstalledWorld("slice", new string('0', 32), Slice.World) });
        Digest name;
        ulong tick;
        byte[] kept, snapshot;
        using (var h = Host(Slices.First)) {
            File.WriteAllText(Path.Combine(h.Store.Path, "install"), record.Text);
            QuitAfter(h, Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)), 30);
            (name, tick) = KeptCheckpoint(h);
            var text = File.ReadAllText(Path.Combine(h.Store.Path, "install"));
            Assert.Equal((record with { Checkpoints = new[] { new InstalledCheckpoint(Slice.World, name) } }).Text, text, "the install record keeps the world's checkpoint, and nothing else changes");
            kept = h.Store.Get(name);
            snapshot = h.Store.Get(Checkpoint.Decode(kept).Snapshot);
        }
        using (var h = Host(Slices.First, Slices.Constant)) {
            h.Store.Put(kept);
            h.Store.Put(snapshot);
            QuitAfter(h, Boot(new BootWorld("slice", constant.Plan.Hash, Slice.World, Digest.Zero) { Checkpoint = name }), tick + 20);
            Assert.True(h.Log.Contains($"world slice {id}: resumes after tick {tick} from checkpoint {name}"), $"it resumes; the log:\n{string.Join('\n', h.Log)}");
            Assert.True(h.Log.Contains($"world slice {id}: accepted {tick}"), $"its checkpoint's plan runs from its tick; the log:\n{string.Join('\n', h.Log)}");
            var switched = h.Log.Where(l => l.StartsWith($"world slice {id}: accepted ", StringComparison.Ordinal)).Select(l => ulong.Parse(l[(l.LastIndexOf(' ') + 1)..], CultureInfo.InvariantCulture)).ToList();
            Assert.True(switched.Count == 2 && switched[1] > tick, $"the release's plan follows it; the log:\n{string.Join('\n', h.Log)}");
            Assert.Equal(constant.Plan.Hash, Running(h, 0), "the world runs the release's plan");
        }
    }
}
