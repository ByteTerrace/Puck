using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The node (src/node) running worlds: its plan composed from source, its code and the worlds' mapped by the stub, its
/// threads, pages and time from <see cref="NodeHost"/>.
/// </summary>
public static unsafe class NodeLaws {
    static WorldProduct Product => MappedModules.Node.Value is { } c && c.Succeeded
        ? c.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"))
        : throw new LawFailure($"the node composes:\n{string.Join("\n", MappedModules.Node.Value.Diagnostics)}");

    static ModuleProduct Entry => MappedModules.Node.Value.Modules["Scheduler"];
    static readonly Digest Release = Digest.Of("a release"u8);

    static NodeHost Host(params Compiled[] worlds) => new(Product, MappedModules.Node.Value.Products.Concat(worlds.SelectMany(w => w.Products)));

    static Boot Boot(params BootWorld[] worlds) {
        var ordinal = (uint)Entry.Interface.Exports.ToList().FindIndex(e => e.Name == "run");
        return new Boot(BootReason.Fresh, ordinal, 1, Release, Product.Plan.Hash, worlds);
    }

    /// <summary>Offers a world a plan, as the channel's poller does.</summary>
    static bool Offer(NodeHost h, int world, Digest plan, ulong at) {
        using var names = new Room([.. plan.Bytes, .. Release.Bytes]);
        return h.Call(Entry, "offer", h.Table, h.Block, world, names, names + 32, (long)at) != 0;
    }

    static void Stop(NodeHost h) {
        h.Call(Entry, "stop", h.Table, h.Block);
        Assert.Equal(0u, h.Finish(), $"run returns 0; its log:\n{string.Join('\n', h.Log)}");
    }

    /// <summary>The seats' recorded commands for ticks 1 to <paramref name="ticks"/>: the golden trace's stick, again and again.</summary>
    static Recording Record(Digest world, int ticks) => new(world, Enumerable.Range(1, ticks).Select(t => Trace.Input(((t - 1) % Trace.Ticks) + 1) with { Tick = (ulong)t, Switch = null }).ToArray());

    static byte[] Image(Compiled slice) => slice.Modules["shape"].Bytes.Single(b => b.Key == slice.Modules["shape"].Image).Value;

    // ---- watching a world

    /// <summary>One tick of a world as the node leaves it.</summary>
    sealed record Seen(ulong Tick, Digest Plan, byte[] Input, Digest Chain, Digest State);

    static Digest Running(NodeHost h, int world) => h.Digest($"worlds[{world}]/generations[{h.Number($"worlds[{world}]/current")}]/plan");

    /// <summary>
    /// Every tick of a world from now on, read while the node waits; tick 0 from the pairs it keeps. Then
    /// <paramref name="then"/> is told the tick, to act as the channel or a device does.
    /// </summary>
    static List<Seen> Follow(NodeHost h, int world = 0, Action<ulong>? then = null) {
        var seen = new List<Seen>();
        h.Between += () => {
            if (h.Number($"worlds[{world}]/state") < 2) {
                return;
            }
            if (seen.Count == 0) {
                seen.Add(new Seen(h.Number($"worlds[{world}]/marks[0]/tick"), Running(h, world), [], h.Digest($"worlds[{world}]/marks[0]/chain"), h.Digest($"worlds[{world}]/marks[0]/state")));
            }
            var tick = h.Number($"worlds[{world}]/tick");
            if (seen[^1].Tick != tick) {
                seen.Add(new Seen(tick, Running(h, world), h.Sealed(world, tick), h.Digest($"worlds[{world}]/chain"), h.Digest($"worlds[{world}]/hash")));
                then?.Invoke(tick);
            }
        };
        return seen;
    }

    static void Same(IReadOnlyList<Seen> want, IReadOnlyList<Seen> got, NodeHost h) {
        foreach (var (a, b) in want.Zip(got)) {
            Assert.Equal(a.Tick, b.Tick, $"every tick, in order; the node's log:\n{string.Join('\n', h.Log)}");
            Assert.Bytes(a.Input, b.Input, $"tick {a.Tick}: the sealed input");
            Assert.Equal((a.Plan, a.State, a.Chain), (b.Plan, b.State, b.Chain), $"tick {a.Tick}: its plan, state hash and chain");
        }
        Assert.Equal(want.Count, got.Count, $"ticks seen; the node's log:\n{string.Join('\n', h.Log)}");
    }

    // ---- what a world should do, from the C# formats

    /// <summary>A plan the world runs from a tick on, with its shape's constant; or one whose switch at that tick its data refuses.</summary>
    sealed record Leg(ulong From, WorldProduct World, string Accel, bool IsRefused = false);

    /// <summary>spec/plan.md §4 and §6 and spec/input.md §3 over the slice, with the reference evaluator for its tick.</summary>
    static List<Seen> Model(Digest world, Recording recording, params Leg[] legs) {
        var layouts = legs.SelectMany(l => l.World.Layouts).DistinctBy(l => l.Key).ToDictionary(l => l.Key, l => l.Value);
        var leg = legs[0];
        var arena = Arena.Genesis(leg.World.Plan, d => layouts[d], world);
        var chain = Chain.Genesis(world, leg.World.Plan.Hash);
        var seen = new List<Seen> { new(0, leg.World.Plan.Hash, [], chain, StateHash.Compute(world, 0, leg.World.Plan.SimPlan, arena)) };
        foreach (var played in recording.Inputs) {
            var t = played.Tick;
            var (input, neutral) = (played, false);
            if (legs.Skip(1).FirstOrDefault(l => l.From == t) is { } next) {
                input = played with { Switch = next.World.Plan.Hash };
                neutral = next.IsRefused;
                if (!next.IsRefused) {
                    if (next.World.Plan.ArenaDigest != leg.World.Plan.ArenaDigest) {
                        arena = Arena.Migrate(next.World.Plan.MigrationFrom(leg.World.Plan.ArenaDigest)!, arena, next.World.Plan, d => layouts[d], world, t);
                    }
                    leg = next;
                }
            }
            var plan = leg.World.Plan;
            var seat = arena.AsSpan((int)plan.Seats[0].Offset, 6);
            seat.Clear();
            foreach (var c in input.Commands.Where(_ => !neutral)) {
                c.Bytes.CopyTo(seat);
            }
            var shape = arena.AsSpan((int)plan.Blocks[1].Offset);
            long[] pos = [BinaryPrimitives.ReadInt64LittleEndian(shape), BinaryPrimitives.ReadInt64LittleEndian(shape[8..])];
            long[] vel = [BinaryPrimitives.ReadInt64LittleEndian(shape[16..]), BinaryPrimitives.ReadInt64LittleEndian(shape[24..])];
            Slice.Tick(pos, vel, BinaryPrimitives.ReadInt16LittleEndian(seat), BinaryPrimitives.ReadInt16LittleEndian(seat[2..]), leg.Accel);
            for (var k = 0; k < 2; k++) {
                BinaryPrimitives.WriteInt64LittleEndian(shape[(8 * k)..], pos[k]);
                BinaryPrimitives.WriteInt64LittleEndian(shape[(16 + (8 * k))..], vel[k]);
            }
            var bytes = input.Encode();
            chain = Chain.Next(chain, world, 0, t, plan.Hash, bytes);
            seen.Add(new Seen(t, plan.Hash, bytes, chain, StateHash.Compute(world, t, plan.SimPlan, arena)));
        }
        return seen;
    }

    // ---- node: the golden trace

    /// <summary>
    /// The node runs the golden trace (spec/vectors/chain/slice-trace.txt): its 600 recorded inputs, its constant edit offered
    /// while it runs and switched at 301. Every tick's sealed input, plan, chain and state hash are the trace's. The
    /// trace's plans name stand-ins for the two images, so the host gives those names the images puckc makes.
    /// </summary>
    [Law("node/golden-trace")]
    public static void GoldenTrace() {
        var (first, second) = (Slices.First, Slices.Constant);
        using var h = Host(first, second);
        h.Alias(Plans.Slice.Code[0].Image, Image(first));
        h.Alias(Plans.Constant.Code[0].Image, Image(second));
        h.Store.Put(Plans.Slice.Encode());
        h.Store.Put(Plans.Constant.Encode());
        var recording = h.Store.Put(Record(Slice.World, Trace.Ticks).Encode());
        Digest D(string s) => Digest.Parse(s, "LAW", "digest");
        var golden = File.ReadAllLines(Trace.Path).Select(l => l.Split(' ')).Where(w => w[0] is "genesis" or "tick")
            .Select(w => w[0] == "genesis" ? new Seen(0, D(w[2]), [], D(w[4]), D(w[6])) : new Seen(ulong.Parse(w[1], CultureInfo.InvariantCulture), D(w[5]), Convert.FromHexString(w[7]), D(w[9]), D(w[11]))).ToList();
        Assert.Equal(Trace.Ticks + 1, golden.Count, "the golden trace's lines");
        var seen = Follow(h, 0, t => {
            if (t == 1) {
                Assert.True(Offer(h, 0, Plans.Constant.Hash, Trace.SwitchAt), "the world takes the offer");
            }
        });
        h.Start(Boot(new BootWorld("slice", Plans.Slice.Hash, Slice.World, recording)));
        h.Settle();
        Same(golden, seen, h);
        Stop(h);
        Assert.Equal((3, 1), (h.Views, h.Mapped), "at the end it holds the plan that runs with its code and its seat's type, and the recording: nothing of the plan it left");
    }

    // ---- switch: slice step 6 without its frame

    /// <summary>
    /// Hot update from a save: puckc serve watches the slice's file while the node runs the plan it made. The constant edit is
    /// prepared, acknowledged and switched at the tick named, then a new field is, and each keeps the state; the chain runs
    /// through as the spec says. An edit of a field's type is refused at the save (LAY08): no plan is made, so the node is
    /// asked nothing and ticks on.
    /// </summary>
    [Law("node/serve-switch")]
    public static void ServeSwitch() {
        using var served = new Served(Slices.Text);
        var first = served.Plan("the first plan");
        using var h = Host();
        served.CopyTo(h.Store);
        var recording = Record(Slice.World, Trace.Ticks);
        var constant = Slices.Text.Replace("0.004", "0.006", StringComparison.Ordinal);
        var field = constant.Replace("  vel: vec2 = (0, 0)\n", "  vel: vec2 = (0, 0)\n  spin: fixed = 0.25\n", StringComparison.Ordinal);
        var typed = constant.Replace("pos: vec2 =", "pos: vec2<i32> =", StringComparison.Ordinal).Replace("clamp(pos + vel,", "clamp(sat(pos + sat(round(vel))),", StringComparison.Ordinal)
            .Replace("at: f32x2 = shown(pos)", "at: vec2<i32> = shown(pos)", StringComparison.Ordinal).Replace("size + at", "size + f32(at)", StringComparison.Ordinal);
        WorldProduct? second = null, third = null;
        var seen = Follow(h, 0, t => {
            if (t == 100) {
                served.Save(constant);
                second = served.Plan("the constant edit");
                served.CopyTo(h.Store);
                Assert.True(Offer(h, 0, second.Plan.Hash, 200), "the world takes the constant edit");
            } else if (t == 199) {
                // Ready, and not before its tick: the acknowledgement names what it was prepared for.
                Assert.Equal((1UL, first.Plan.Hash), (h.Number("worlds[0]/candidate/state"), Running(h, 0)), "prepared, and waiting for its tick");
                Assert.Bytes(new Prepare(Slice.World, 0, default, first.Plan.Hash, second!.Plan.Hash, Prepare.Ready, "").Body(), h.Store.Get(h.Digest("worlds[0]/prepared")), "the acknowledgement's body");
            } else if (t == 250) {
                Assert.Equal(new Report(Slice.World, default, 0, Release, second!.Plan.Hash, true, 200, "").SigningInput(), Reported(h, 0), "the switch's report");
            } else if (t == 300) {
                served.Save(typed);
                served.Next(l => l.Contains("error LAY08", StringComparison.Ordinal), "the type change refused");
                served.Next(l => l.EndsWith("the running version is unchanged", StringComparison.Ordinal), "what still runs");
                Assert.Equal(second!.Plan.Hash, served.Head.Plan.Hash, "no plan was made of it");
            } else if (t == 400) {
                served.Save(field);
                third = served.Plan("the new field");
                served.CopyTo(h.Store);
                Assert.True(Offer(h, 0, third.Plan.Hash, 450), "the world takes the new field");
            }
        });
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        Assert.True(second is not null && third is not null, $"both edits were made; {seen.Count} ticks seen, the node's log:\n{string.Join('\n', h.Log)}");
        Assert.True(first.Plan.ArenaDigest == second!.Plan.ArenaDigest && third!.Plan.Migrations.Count == 1, "the constant keeps the arena as it is, and the field has a program");
        Same(Model(Slice.World, recording, new Leg(0, first, "0.004"), new Leg(200, second, "0.006"), new Leg(450, third!, "0.006")), seen, h);
        Stop(h);
        Assert.Equal((3, 1), (h.Views, h.Mapped), "one plan stays, with its seat's type and the recording");
        Assert.Equal(3, h.Log.Count(l => l.Contains(": accepted ", StringComparison.Ordinal)), $"a line for each plan that ran:\n{string.Join('\n', h.Log)}");
    }

    /// <summary>The last report a world made, as it lies in the store.</summary>
    static string Reported(NodeHost h, int world) => System.Text.Encoding.ASCII.GetString(h.Store.Get(h.Digest($"worlds[{world}]/report")));
}

/// <summary>puckc serve over one file of its own directory, as a person's editor and their compiler are.</summary>
public sealed class Served : IDisposable {
    readonly string directory = Directory.CreateTempSubdirectory("puckc-serve-").FullName;
    readonly BlockingCollection<string> log = [];
    readonly List<string> lines = [];
    readonly CancellationTokenSource stop = new();
    readonly Thread serve;
    string File => Path.Combine(directory, "slice.puck");
    string Output => Path.Combine(directory, "out");

    public Served(string text) {
        Save(text);
        serve = new Thread(() => new Serve([File], Output, log.Add).Run(stop.Token)) { IsBackground = true };
        serve.Start();
    }

    public void Save(string text) => System.IO.File.WriteAllText(File, text);

    public string Next(Func<string, bool> wanted, string what) {
        while (log.TryTake(out var line, 20_000)) {
            lines.Add(line);
            if (wanted(line)) {
                return line;
            }
        }
        throw new LawFailure($"no log line for {what} within 20 s:\n{string.Join('\n', lines)}");
    }

    /// <summary>The plan of the next save that compiles.</summary>
    public WorldProduct Plan(string what) {
        var name = Next(l => l.StartsWith("  world slice plan", StringComparison.Ordinal), what).Split(' ')[^1];
        var head = Head;
        Assert.Equal(name, head.Plan.Hash.ToString(), $"{what}: the head serve wrote is the plan it logged");
        return head;
    }

    public WorldProduct Head => Files.Load(Output, "slice")!;

    public void CopyTo(StoreDirectory store) {
        foreach (var o in Directory.GetFiles(Path.Combine(Output, "o")).Where(o => !o.EndsWith(".part", StringComparison.Ordinal))) {
            store.Put(System.IO.File.ReadAllBytes(o));
        }
    }

    public void Dispose() {
        stop.Cancel();
        serve.Join(10_000);
        Directory.Delete(directory, true);
    }
}

/// <summary>The slice (worlds/slice) and its edits, each composed after the first as a session does it.</summary>
public static class Slices {
    public static string Text { get; } = File.ReadAllText(Path.Combine(Paths.Root, "worlds", "slice", "slice.puck")).ReplaceLineEndings("\n");

    static readonly Session Session = new();
    static readonly Lazy<Compiled> Made = new(() => {
        var c = Compile(Text);
        Session.Accept(c.Worlds.Single());
        return c;
    });

    static Compiled Compile(string text) {
        var c = Session.Compile([new Source("slice.puck", text)], true);
        Assert.True(c.Succeeded, $"the slice composes:\n{string.Join("\n", c.Diagnostics)}");
        return c;
    }

    public static Compiled First => Made.Value;
    static readonly Lazy<Compiled> Edited = new(() => Edit("0.004", "0.006"));
    public static Compiled Constant => Edited.Value;

    /// <summary>The slice with one text in place of another, composed as the next plan after <see cref="First"/>.</summary>
    public static Compiled Edit(string from, string to) {
        Assert.True(First.Succeeded && Text.Contains(from, StringComparison.Ordinal), $"the slice has '{from}'");
        return Compile(Text.Replace(from, to, StringComparison.Ordinal));
    }
}
