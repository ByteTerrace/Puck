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
public static unsafe partial class NodeLaws {
    internal static WorldProduct Product => ProductOf(MappedModules.Node.Value);

    internal static WorldProduct ProductOf(Compiled c) => c.Succeeded
        ? c.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"))
        : throw new LawFailure($"the node composes:\n{string.Join("\n", c.Diagnostics)}");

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
    internal static Recording Record(Digest world, int ticks) => new(world, Enumerable.Range(1, ticks).Select(t => Trace.Input(((t - 1) % Trace.Ticks) + 1) with { Tick = (ulong)t, Switch = null }).ToArray());

    static byte[] Image(Compiled slice) => slice.Modules["shape"].Bytes.Single(b => b.Key == slice.Modules["shape"].Image).Value;

    // ---- watching a world

    /// <summary>One tick of a world as the node leaves it; from the model, also the present fields before and after it.</summary>
    internal sealed record Seen(ulong Tick, Digest Plan, byte[] Input, Digest Chain, Fingerprint State) {
        public byte[] Before { get; init; } = [];
        public byte[] After { get; init; } = [];
        /// <summary>The state itself after it, raw: pos, vel, and the spin of a slice that has one.</summary>
        public long[] Values { get; init; } = [];
    }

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
                // The tick it began at: genesis, or its checkpoint's.
                var from = h.Number($"worlds[{world}]/resumed") & 63;
                seen.Add(new Seen(h.Number($"worlds[{world}]/marks[{from}]/tick"), Running(h, world), [], h.Digest($"worlds[{world}]/marks[{from}]/chain"), h.Fingerprint($"worlds[{world}]/marks[{from}]/state")));
            }
            var tick = h.Number($"worlds[{world}]/tick");
            if (seen[^1].Tick != tick) {
                seen.Add(new Seen(tick, Running(h, world), h.Sealed(world, tick), h.Digest($"worlds[{world}]/chain"), h.Fingerprint($"worlds[{world}]/hash")));
                then?.Invoke(tick);
            }
        };
        return seen;
    }

    static void Same(IReadOnlyList<Seen> want, IReadOnlyList<Seen> got, NodeHost h) {
        foreach (var (a, b) in want.Zip(got)) {
            if (a.Tick != b.Tick) {
                Assert.Equal(a.Tick, b.Tick, $"every tick, in order; the node's log:\n{string.Join('\n', h.Log)}");  // the log is joined only when it is shown
            }
            Assert.Bytes(a.Input, b.Input, $"tick {a.Tick}: the sealed input");
            Assert.Equal((a.Plan, a.State, a.Chain), (b.Plan, b.State, b.Chain), $"tick {a.Tick}: its plan, state hash and chain");
        }
        Assert.Equal(want.Count, got.Count, $"ticks seen; the node's log:\n{string.Join('\n', h.Log)}");
    }

    // ---- what a world should do, from the C# formats

    /// <summary>A plan the world runs from a tick on, with its shape's constant; or one whose switch at that tick its data refuses.</summary>
    internal sealed record Leg(ulong From, WorldProduct World, string Accel, bool IsRefused = false) {
        /// <summary>What the shape's spin gains a tick at full stick to the right, where its tick turns it.</summary>
        public string? Spin { get; init; }
    }

    /// <summary>spec/plan.md §4 and §6 and spec/input.md §3 over the slice, with the reference evaluator for its tick.</summary>
    /// <remarks>Shared with stub/play-trace, which runs it over the real composed plans to check the real stub's replay.</remarks>
    internal static List<Seen> Model(Digest world, Recording recording, params Leg[] legs) {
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
            byte[] Shown() => [.. plan.PresentFields.OrderBy(f => f.To).SelectMany(f => arena[(int)f.From..(int)(f.From + f.Length)])];
            var was = Shown();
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
            var held = 0L;
            if (leg.Spin is { } turns) {
                var spin = shape[layouts[plan.Blocks[1].Layout].Locate("spin").Offset..];
                BinaryPrimitives.WriteInt64LittleEndian(spin, held = Fixed.Add(Kind.Fixed64, BinaryPrimitives.ReadInt64LittleEndian(spin),
                    Fixed.Mul(Kind.Fixed64, Fixed.FromSnorm16(BinaryPrimitives.ReadInt16LittleEndian(seat)), Fixed.Literal(Kind.Fixed64, turns))));
            }
            var bytes = input.Encode();
            chain = Chain.Next(chain, world, 0, t, plan.Hash, bytes);
            seen.Add(new Seen(t, plan.Hash, bytes, chain, StateHash.Compute(world, t, plan.SimPlan, arena)) { Before = was, After = Shown(), Values = [.. pos, .. vel, held] });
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
        Fingerprint F(string s) => Fingerprint.Read(Convert.FromHexString(s));
        var golden = File.ReadAllLines(Trace.Path).Select(l => l.Split(' ')).Where(w => w[0] is "genesis" or "tick")
            .Select(w => w[0] == "genesis" ? new Seen(0, D(w[2]), [], D(w[4]), F(w[6])) : new Seen(ulong.Parse(w[1], CultureInfo.InvariantCulture), D(w[5]), Convert.FromHexString(w[7]), D(w[9]), F(w[11]))).ToList();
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

    // ---- the tick thread's clock

    /// <summary>
    /// A tick begins when it is due however long the one before it took: the thread waits from when its work ended, not from when its turn began. Each tick of
    /// a recording takes 3 ms here, and one takes 40, after which those that came due run at once and the next ones are on time again.
    /// </summary>
    [Law("node/tick-on-time")]
    public static void TickOnTime() {
        using var h = Host(Slices.First);
        var recording = h.Store.Put(Record(Slice.World, 300).Encode());
        var begins = new List<ulong>();
        h.Logged = line => {
            if (line.Contains(": tick ", StringComparison.Ordinal)) {
                begins.Add(h.Now);
                h.Work(begins.Count == 100 ? 40_000_000UL : 3_000_000);
            }
        };
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, recording)));
        h.Settle();
        Stop(h);
        Assert.Equal(300, begins.Count, "the ticks of the recording");
        var late = begins.Select((at, i) => (Tick: i + 1, By: (long)(at - begins[0]) - (i * 1_000_000_000L / 60))).Where(x => x.Tick is <= 100 or > 110).ToList();
        var wrong = late.Where(x => Math.Abs(x.By) > 1).ToList();   // a due time is a whole nanosecond
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {late.Count} ticks do not begin when due; the first, tick {wrong.FirstOrDefault().Tick}, is off by {wrong.FirstOrDefault().By} ns");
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
        var field = constant.Replace("  vel: fixed64x2 = (0, 0)\n", "  vel: fixed64x2 = (0, 0)\n  spin: fixed64 = 0.25\n", StringComparison.Ordinal);
        var typed = constant.Replace("pos: fixed64x2 =", "pos: i32x2 =", StringComparison.Ordinal).Replace("clamp(pos + vel,", "clamp(sat(pos + sat(round(vel))),", StringComparison.Ordinal)
            .Replace("at: float32x2 = shown(pos)", "at: i32x2 = shown(pos)", StringComparison.Ordinal).Replace("size + at", "size + float32(at)", StringComparison.Ordinal);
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

    /// <summary>
    /// A world whose state holds a struct and an enum of another module, through an edit of both while the node runs it: the
    /// members widened (including i64 and u64 to 128 bits), a name changed with its lineage and one added. The node's own reader takes the layouts, its migration
    /// carries the numbers, and every tick's hash is the model's.
    /// </summary>
    [Law("node/shared-struct-switch")]
    public static void SharedStructSwitch() {
        const string moods = "module Moods\nexport enum Mood: u8 { calm = 0 angry = 7 retired tired = 2 from sleepy }\nexport struct Face { mood: Mood age: i16 seen: u8 low: i64 high: u64 }\n";
        var edited = moods.Replace("u8 { calm = 0 angry = 7", "u32 { calm = 0 furious = 7 from angry glad = 9", StringComparison.Ordinal).Replace("age: i16", "years: i64 from age", StringComparison.Ordinal).Replace("seen: u8 low: i64 high: u64", "low: i128 high: u128 retired seen", StringComparison.Ordinal);
        string Shape(string face) => Slices.Text.Replace("input steer", "import Moods\ninput steer", StringComparison.Ordinal).Replace("  vel: fixed64x2 = (0, 0)\n", $"  vel: fixed64x2 = (0, 0)\n  face: Moods.Face = {face}\n", StringComparison.Ordinal);
        var session = new Session();
        Compiled Made(string module, string face) {
            var c = session.Compile([new Source("moods.puck", module), new Source("slice.puck", Shape(face))], true);
            Assert.True(c.Succeeded, $"it composes:\n{string.Join("\n", c.Diagnostics)}");
            session.Accept(c.Worlds.Single());
            return c;
        }
        var first = Made(moods, "Moods.Face(mood = Moods.Mood.angry, age = -3, seen = 1, low = -5, high = 18446744073709551615)");
        var second = Made(edited, "Moods.Face(mood = Moods.Mood.calm, years = 0, low = 0, high = 0)");
        var (a, b) = (first.Worlds.Single(), second.Worlds.Single());
        using var h = Host(first, second);
        var recording = Record(Slice.World, 60);
        var seen = Follow(h, 0, t => {
            if (t == 5) {
                Assert.True(Offer(h, 0, b.Plan.Hash, 20), "the world takes the edit");
            }
        });
        h.Start(Boot(new BootWorld("slice", a.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        Same(Model(Slice.World, recording, new Leg(0, a, "0.004"), new Leg(20, b, "0.004")), seen, h);
        Assert.Equal(b.Plan.Hash, seen[^1].Plan, "it ends on the edit");
        Stop(h);
    }

    /// <summary>
    /// Every way an update is refused before its tick: the node reports why, in the words of the code it names, holds nothing
    /// of the plan, and runs on as if it had never been offered. Then one that only the world's data refuses, at its tick
    /// (PLN20): the tick runs under the old plan with neutral input, and the world goes on.
    /// </summary>
    [Law("node/refusals")]
    public static void Refusals() {
        var first = Slices.First.Worlds.Single();
        var spin = Slices.Edit("  vel: fixed64x2 = (0, 0)\n", "  vel: fixed64x2 = (0, 0)\n  spin: fixed64 = 0.25\n").Worlds.Single();
        var constant = Slices.Constant.Worlds.Single();
        using var h = Host(Slices.First, Slices.Constant);
        h.Store.Put(spin.Bytes);
        Digest Put(Plan p) => h.Store.Put(p.Encode());
        // A name whose bytes are another's, and one that nothing has.
        var absent = Digest.Of("no such plan"u8);
        var torn = (constant.Plan with { Family = "torn" }).Encode();
        h.Store.Corrupt(Digest.Of(torn), torn);
        var wide = constant.Plan with { Blocks = constant.Plan.Blocks.Select((b, i) => i == 1 ? b with { Offset = 128 } : b).ToArray() };
        var (from, program) = (spin.Plan.Migrations[0].From, spin.Plan.Migrations[0].Program);
        var cases = new (string What, Digest Plan, string Code)[] {
            ("a plan the channel lacks", absent, "NOD05"),
            ("a plan whose bytes were altered", Digest.Of(torn), "PKM20"),
            ("bytes that are no plan", h.Store.Put([1, 2, 3]), "PLN02"),
            ("the node's own plan", Product.Plan.Hash, "NOD07"),
            ("another family's plan", Put(constant.Plan with { Family = "other" }), "NOD07"),
            ("a plan with ports", Plan("ports"), "NOD07"),
            ("no migration from the running arena", Put(spin.Plan with { Migrations = Seq<MigrationEntry>.Empty }), "PLN10"),
            ("a migration that reads past the running arena", Put(spin.Plan with { Migrations = new[] { new MigrationEntry(from, new MigrationOp[] { new MigrationOp.CopyBytes(4090, 64, 16) }) } }), "PLN11"),
            ("an image the channel lacks", Put(constant.Plan with { Code = new[] { new CodeEntry(absent, Seq<CodeSlot>.Empty) } }), "NOD05"),
            ("an image that is none", Put(constant.Plan with { Code = new[] { new CodeEntry(constant.Plan.Blocks[1].Layout, Seq<CodeSlot>.Empty) } }), "PKM02"),
            ("an export the image has not", Put(constant.Plan with { Blocks = constant.Plan.Blocks.Select((b, i) => i == 1 ? b with { Tick = 9 } : b).ToArray() }), "NOD08"),
            ("more code than the pool holds", Put(constant.Plan with { Code = Enumerable.Repeat(constant.Plan.Code[0], 4000).ToArray() }), "BUD04"),
            ("an arena larger than the pool", Put(constant.Plan with { ArenaSize = 1 << 30 }), "BUD04"),
        };
        Digest Plan(string named) => Put(Plans.Named(named));
        var steady = (Views: 0, Mapped: 0, Worlds: 0L, Scratch: 0L);
        (int, int, long, long) Held() => (h.Views, h.Mapped, h.Committed("worlds"), h.Committed("scratch"));
        var recording = Record(Slice.World, Trace.Ticks);
        var refuses = spin with { Plan = spin.Plan with { Migrations = new[] { new MigrationEntry(from, new Seq<MigrationOp>([.. program, new MigrationOp.Shrink(64, 64, 3)])) } } };
        Put(refuses.Plan);
        ulong before = 0;
        var seen = Follow(h, 0, t => {
            var (k, step) = ((int)(t / 10) - 1, t % 10);
            if (t == 5) {
                steady = Held();
            } else if (step == 0 && k >= 0 && k < cases.Length) {
                before = h.Number("worlds[0]/reports");
                Assert.True(Offer(h, 0, cases[k].Plan, 0), $"{cases[k].What}: the offer is taken");
            } else if (step == 5 && k >= 0 && k < cases.Length) {
                Assert.Equal(before + 1, h.Number("worlds[0]/reports"), $"{cases[k].What}: one report");
                var report = Reported(h, 0);
                var want = new Report(Slice.World, default, 0, Release, cases[k].Plan, false, null, "?").SigningInput().Split(" ?")[0];
                Assert.True(report.StartsWith(want + " " + cases[k].Code + " ", StringComparison.Ordinal) && report.EndsWith('\n') && report.Count(c => c == '\n') == 7, $"{cases[k].What}: expected {cases[k].Code}, got\n{report}");
                Assert.Equal(steady, Held(), $"{cases[k].What}: views, plans mapped, and bytes of the worlds and scratch pools held after it");
                Assert.Equal(0UL, h.Number("worlds[0]/candidate/state"), $"{cases[k].What}: no candidate stands");
            } else if (t == 200) {
                Assert.True(Offer(h, 0, refuses.Plan.Hash, 210), "the plan its data will refuse");
            } else if (t == 220) {
                var reason = Reported(h, 0).Split("refused 210 ")[1].TrimEnd('\n');
                Assert.Equal(new Report(Slice.World, default, 0, Release, refuses.Plan.Hash, false, 210, reason).SigningInput(), Reported(h, 0), "the report of a switch refused at its tick");
                Assert.True(reason.StartsWith("the pool at 64 would shrink to 3 but slot ", StringComparison.Ordinal) && reason.EndsWith(" is live", StringComparison.Ordinal), $"the migration's reason: '{reason}'");
                Assert.Equal(steady, Held(), "nothing of it stays");
                Assert.True(Offer(h, 0, spin.Plan.Hash, 0), "the same edit, recomposed without what refused it");
            }
        });
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        var switched = seen.FirstOrDefault(s => s.Plan == spin.Plan.Hash)?.Tick ?? 0;
        Assert.True(switched is > 220 and < 230, $"the next offer runs at the first tick after it is ready ({switched})");
        Same(Model(Slice.World, recording, new Leg(0, first, "0.004"), new Leg(210, refuses, "0.004", true), new Leg(switched, spin, "0.004")), seen, h);
        Stop(h);
    }

    /// <summary>
    /// Forty switches, back and forth between two arenas: each plan that is left gives back its views, its code and its pages, so
    /// the node holds after the last what it held after the first two. What it takes of the worlds pool while two plans stand is,
    /// to the byte, the cpu need that the composer gave the next one (spec/budget.md §3).
    /// </summary>
    [Law("node/memory")]
    public static void Memory() {
        var plain = Slices.First.Worlds.Single();
        var spun = Slices.Edit("  vel: fixed64x2 = (0, 0)\n", "  vel: fixed64x2 = (0, 0)\n  spin: fixed64 = 0.25\n").Worlds.Single();
        var back = plain with { Plan = plain.Plan with { Migrations = new[] { new MigrationEntry(spun.Plan.ArenaDigest, new MigrationOp[] { new MigrationOp.CopyBytes(64, 64, 32) }) } } };
        using var h = Host(Slices.First);
        h.Store.Put(spun.Bytes);
        h.Store.Put(back.Plan.Encode());
        var legs = new List<Leg> { new(0, plain, "0.004") };
        var held = new List<(int, int, long, long)>();
        var (most, taken) = (0L, 0UL);
        var seen = Follow(h, 0, t => {
            most = Math.Max(most, h.Committed("worlds"));
            taken = Math.Max(taken, Taken(h, 0));
            if (t % 5 == 0 && legs.Count <= 40) {
                held.Add((h.Views, h.Mapped, h.Committed("worlds"), h.Committed("scratch")));
                var next = legs.Count % 2 == 1 ? spun : back;
                Assert.True(Offer(h, 0, next.Plan.Hash, t + 4), $"switch {legs.Count} is offered");
                legs.Add(new Leg(t + 4, next, "0.004"));
            }
        });
        var recording = Record(Slice.World, 220);
        h.Start(Boot(new BootWorld("slice", plain.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        Same(Model(Slice.World, recording, [.. legs]), seen, h);
        held.Add((h.Views, h.Mapped, h.Committed("worlds"), h.Committed("scratch")));
        Assert.Equal(41, legs.Count, "plans run");
        Assert.True(held.Skip(2).Zip(held.Skip(4)).All(p => p.First == p.Second), $"each plan left gives back its views, code and pages: {string.Join(", ", held)}");
        // At a prepare both arenas and slots stand beside the running plan's TickEnvs and inputs, which the next takes over.
        Assert.Equal(new[] { plain, spun }.Max(l => l.Plan.Budget.CpuNeed), taken, "the most it took of the worlds pool is the cpu need its composer gave");
        Assert.True((ulong)most <= taken + 4095 && held[^1].Item3 < most, $"{most} bytes of pages committed at most for it, and {held[^1].Item3} at rest");
        Stop(h);
    }

    // ---- the world table

    /// <summary>
    /// Four worlds at once, with their own plans, rates and recordings, one of which the channel lacks a plan for: each of the
    /// others ticks as the model says it would alone, one of them through a switch; and the refused one leaves its place.
    /// </summary>
    [Law("node/worlds")]
    public static void Worlds() {
        var first = Slices.First.Worlds.Single();
        var constant = Slices.Constant.Worlds.Single();
        var slow = Slices.Edit("rate 60", "rate 30").Worlds.Single();
        Assert.Equal(30u, slow.Plan.Rate, "a slower world");
        using var h = Host(Slices.First, Slices.Constant);
        h.Store.Put(slow.Bytes);
        var ids = new[] { "a", "b", "c", "d" }.Select(n => Digest.Of(System.Text.Encoding.ASCII.GetBytes($"world {n}"))).Order().ToArray();
        var recordings = new[] { 300, 200, 250 }.Select((n, i) => Record(ids[i], n)).ToArray();
        var seen = new List<Seen>[3];
        seen[0] = Follow(h, 0);
        var times = new List<ulong>();
        seen[1] = Follow(h, 1, t => {
            times.Add(h.Now);
            if (t is 50 or 130) {
                Assert.True(Offer(h, 1, (t == 50 ? constant : slow).Plan.Hash, t == 50 ? 120u : 160u), "one world takes an offer, and later one that slows it");
            }
        });
        seen[2] = Follow(h, 2);
        var together = 0;
        h.Between += () => together += h.Number("worlds[0]/tick") is > 20 and < 290 && h.Number("worlds[2]/tick") == h.Number("worlds[0]/tick") / 2 ? 1 : 0;
        h.Start(Boot(
            new BootWorld("slice", first.Plan.Hash, ids[0], h.Store.Put(recordings[0].Encode())), new BootWorld("slice", first.Plan.Hash, ids[1], h.Store.Put(recordings[1].Encode())),
            new BootWorld("slice", slow.Plan.Hash, ids[2], h.Store.Put(recordings[2].Encode())), new BootWorld("slice", Digest.Of("no plan"u8), ids[3], Digest.Zero)));
        h.Settle();
        Same(Model(ids[0], recordings[0], new Leg(0, first, "0.004")), seen[0], h);
        Same(Model(ids[1], recordings[1], new Leg(0, first, "0.004"), new Leg(120, constant, "0.006"), new Leg(160, slow, "0.004")), seen[1], h);
        foreach (var (t, step) in times.Zip(times.Skip(1), (a, b) => b - a).Select((d, i) => (Tick: i + 2, Step: d))) {
            var period = 1_000_000_000ul / (t <= 161 ? 60u : 30u);
            Assert.True(step >= period - 1 && step <= period + 1, $"tick {t} comes {step} ns after the last, at the rate of the plan that ran it ({period})");
        }
        Same(Model(ids[2], recordings[2], new Leg(0, slow, "0.004")), seen[2], h);
        Assert.True(together > 50, $"the slower world ticks every other tick of the faster ({together} times seen)");
        Assert.Equal("3 3 3 0", string.Join(' ', Enumerable.Range(0, 4).Select(i => h.Number($"worlds[{i}]/state"))), $"three worlds dormant at their recordings' ends, and one place empty;\n{string.Join('\n', h.Log)}");
        Assert.Equal(new Report(ids[3], default, 0, Release, Digest.Of("no plan"u8), false, null, Reported(h, 3).Split("prepare ")[1].TrimEnd('\n')).SigningInput(), Reported(h, 3), "the refused world's report");
        Stop(h);
    }

    /// <summary>
    /// A plan the world has left stays in memory, with its code and its last snapshot, until the frame that watches it has
    /// drawn a newer one: then it goes, and an offer that waited for its place is prepared. With no frame it goes at once.
    /// </summary>
    [Law("node/frame-holds")]
    public static void FrameHolds() {
        var slices = new[] { Slices.First, Slices.Constant, Slices.Edit("0.004", "0.005"), Slices.Edit("0.004", "0.007") };
        var plans = slices.Select(c => c.Worlds.Single()).ToArray();
        using var h = Host(slices);
        using var scene = new Room(40);
        (ulong Number, nint Region) Scene() => (h.Call(Entry, "scene", h.Block, 0, scene), *(nint*)scene.At);
        void Drawn(ulong number) => h.Call(Entry, "drawn", h.Table, h.Block, 0, (long)number);
        nint region = 0;
        var seen = Follow(h, 0, t => {
            switch (t) {
                case 1:
                    h.Call(Entry, "watch", h.Block, 0, 1);
                    (var number, region) = Scene();
                    Assert.Equal(1UL, number, "the first scene");
                    Drawn(1);
                    Assert.True(Offer(h, 0, plans[1].Plan.Hash, 10), "a second plan");
                    break;
                case 30:
                    Assert.Equal((2, 3UL), (h.Mapped, h.Number("worlds[0]/generations[0]/state")), "twenty ticks after the switch both plans stand, the first retiring");
                    Assert.Equal(9UL, ReadSlot(region, 16)?.Tick ?? 0, "and its last snapshot is there to draw");
                    Assert.True(Offer(h, 0, plans[2].Plan.Hash, 0), "a third plan is offered");
                    break;
                case 50:
                    Assert.Equal((2, plans[1].Plan.Hash), (h.Mapped, Running(h, 0)), "it waits: one plan retires at a time");
                    Assert.Equal(2UL, Scene().Number, "the frame turns to the second");
                    Drawn(2);
                    break;
                case 60:
                    Assert.Equal(plans[2].Plan.Hash, Running(h, 0), "the first went, and the third was prepared and runs");
                    Assert.Equal(2, h.Mapped, "beside the second, which the frame may still draw");
                    h.Call(Entry, "watch", h.Block, 0, 0);
                    Assert.True(Offer(h, 0, plans[3].Plan.Hash, 0), "a fourth");
                    break;
                case 80:
                    Assert.Equal((plans[3].Plan.Hash, 1), (Running(h, 0), h.Mapped), "with no frame watching, what is left goes at once");
                    break;
            }
        });
        h.Start(Boot(new BootWorld("slice", plans[0].Plan.Hash, Slice.World, h.Store.Put(Record(Slice.World, 90).Encode()))));
        h.Settle();
        Assert.Equal(91, seen.Count, "every tick ran");
        Stop(h);
    }

    // ---- seats from devices, and the clock

    /// <summary>
    /// A world with no recording plays the pad: events put in the node's ring as an os module puts them, some between ticks and
    /// some many to a tick, are each tick's command. Time is the clock's here: a second of it is sixty ticks, and the
    /// node sleeps between them.
    /// </summary>
    [Law("node/devices")]
    public static void Played() {
        var first = Slices.First.Worlds.Single();
        using var h = Host(Slices.First);
        var rng = new Random(9);
        var (x, y, buttons) = (0, 0, 0);
        var inputs = new List<TickInput>();
        TickInput Expected(ulong t) {
            var command = new byte[6];
            BinaryPrimitives.WriteInt16LittleEndian(command, (short)x);
            BinaryPrimitives.WriteInt16LittleEndian(command.AsSpan(2), (short)y);
            BinaryPrimitives.WriteUInt16LittleEndian(command.AsSpan(4), (ushort)buttons);
            return TickInput.Empty(t) with { Commands = command.All(b => b == 0) ? Seq<Command>.Empty : new[] { new Command(0, command) } };
        }
        var seen = Follow(h, 0, t => {
            if (t == 1) {
                inputs.Add(Expected(1));
            }
            var ring = (nint)h.Call(Entry, "events");
            for (var k = rng.Next(5); k > 0; k--) {
                var (button, down, value) = (rng.Next(16), rng.Next(2), rng.Next(-32767, 32768));
                switch (rng.Next(4)) {
                    case 0: (x, _) = (value, DeviceRing.Put(ring, 1, 0, 5, value)); break;
                    case 1: (y, _) = (value, DeviceRing.Put(ring, 1, 1, 5, value)); break;
                    case 2: (buttons, _) = (down == 1 ? buttons | (1 << button) : buttons & ~(1 << button), DeviceRing.Put(ring, 2, 0x130 + button, 5, down)); break;
                    default:
                        // Let go of everything.
                        (x, y, _, _) = (0, 0, DeviceRing.Put(ring, 1, 0, 5, 0), DeviceRing.Put(ring, 1, 1, 5, 0));
                        for (; buttons != 0; buttons &= buttons - 1) {
                            DeviceRing.Put(ring, 2, 0x130 + System.Numerics.BitOperations.TrailingZeroCount(buttons), 5, 0);
                        }
                        break;
                }
            }
            if (t < 400) {
                inputs.Add(Expected(t + 1));
            } else {
                h.Call(Entry, "stop", h.Table, h.Block);
            }
        });
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), "stop ends the node");
        Same(Model(Slice.World, new Recording(Slice.World, inputs.ToArray()), new Leg(0, first, "0.004")), seen, h);
        Assert.True(inputs.Count(i => i.Commands.Count == 0) is > 5 and < 300, $"{inputs.Count(i => i.Commands.Count == 0)} of {inputs.Count} ticks at rest");
    }

    /// <summary>
    /// What a tick of the slice costs the node: its input sealed, the tick, the state hash, the chain and the present slot. Time is
    /// virtual, so each wake has one tick due or eight; the difference of the two over seven is a tick without the wake. A record, not a bar.
    /// </summary>
    [Law("measure/node-tick", Alone = true, Slow = true)]
    public static void TickCost() {
        using var h = Host(Slices.First);
        List<double>[] took = [[], []];
        var (left, was, many) = (0L, 0UL, false);
        h.Between += () => {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (h.Number("worlds[0]/state") != 2) {
                return;
            }
            var tick = h.Number("worlds[0]/tick");
            if (was >= 2000) {
                Assert.Equal(many ? 8UL : 1UL, tick - was, "the ticks of one wake");
                took[many ? 1 : 0].Add(System.Diagnostics.Stopwatch.GetElapsedTime(left, now).TotalMicroseconds);
            }
            if (tick >= 40_000) {
                h.Call(Entry, "stop", h.Table, h.Block);
                return;
            }
            (was, many) = (tick, !many);
            if (many) {
                h.Delay(8 * 1_000_000_000UL / 60);
            }
            left = System.Diagnostics.Stopwatch.GetTimestamp();
        };
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), $"run returns 0; its log:\n{string.Join('\n', h.Log)}");
        var ticks = took[1].Order().Zip(took[0].Order(), (eight, one) => (eight - one) / 7).ToArray();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  a tick of the slice in the node: {ticks[ticks.Length / 2]:0.00} us ({ticks[ticks.Length / 10]:0.00} to {ticks[ticks.Length * 9 / 10]:0.00}), from {ticks.Length} wakes of eight ticks and as many of one"));
    }

    /// <summary>
    /// The moment a frame is drawn for is a time of the world's: tick t is due at origin + t / rate, from which the frame program's blend is made,
    /// as the scheduler has it due. It holds from the first tick, and after the world fell behind and goes on from now.
    /// </summary>
    [Law("node/frame-time")]
    public static void FrameTime() {
        using var h = Host(Slices.First);
        var (seen, starts, wrong) = (0, new HashSet<ulong>(), (string?)null);
        h.Between += () => {
            if (h.Number("worlds[0]/state") != 2) {
                return;
            }
            ulong Of(string name) => h.Number($"worlds[0]/{name}");
            var (began, since, tick) = (Of("began"), Of("since"), Of("tick"));
            var due = Of("origin") + ((since + 1) * 1_000_000_000 / 60);
            if (due != began) {
                wrong ??= $"at tick {tick} the scheduler has tick {since + 1} due at {began}, and the frame's origin at {due}";
            }
            starts.Add(since);
            seen++;
            if (tick == 20) {
                h.Delay(1_000_000_000);
            } else if (tick > 60 || wrong is not null) {
                h.Call(Entry, "stop", h.Table, h.Block);
            }
        };
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), $"run returns 0; its log:\n{string.Join('\n', h.Log)}");
        Assert.True(wrong is null, wrong ?? "");
        Assert.True(seen > 30 && starts.Count > 1 && starts.Contains(0), $"{seen} looks, with the ticks counted from {string.Join(", ", starts.Order())}");
    }

    [Law("node/real-time", Alone = true, Slow = true)]
    public static void RealTime() {
        using var h = new NodeHost(Product, MappedModules.Node.Value.Products.Concat(Slices.First.Products), true);
        h.Start(Boot(new BootWorld("slice", Slices.First.Worlds.Single().Plan.Hash, Slice.World, Digest.Zero)));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (h.Number("worlds[0]/state") != 2) {
            h.Check();
            Assert.True(watch.ElapsedMilliseconds < 20_000, "the world starts within 20 s");
            Thread.Sleep(1);
        }
        (ulong Tick, double At) Now() => (h.Number("worlds[0]/tick"), watch.Elapsed.TotalSeconds);
        var from = Now();
        Thread.Sleep(2000);
        var to = Now();
        var rate = (to.Tick - from.Tick) / (to.At - from.At);
        Assert.True(Math.Abs(rate - 60) < 1.5, $"{rate:0.00} ticks a second");
        Stop(h);
    }

    /// <summary>
    /// The stub itself, as a person starts it: 'puck run' over a store with a release of this node and the slice, and an install
    /// record that has no world yet. The stub makes the world's identity, maps the node plan and calls run with its own
    /// HostTable, threads and waits; the node maps the world's plan through it, starts the world and reports it.
    /// </summary>
    [Law("node/stub-program", Alone = true, Slow = true)]
    public static void StubProgram() {
        var slice = Slices.First.Worlds.Single().Plan;
        using var store = new StoreDirectory();
        store.Put(MappedModules.Node.Value.Products.Concat(Slices.First.Products));
        store.Put(Product.Plan.Encode());
        store.Put(slice.Encode());
        var zero = new string('0', 64);
        var platform = OperatingSystem.IsWindows() ? "win" : "linux";
        var manifest = store.Put(System.Text.Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {platform} {Product.Plan.Hash} {Product.Plan.Encode().Length}\nworld slice {slice.Hash} {slice.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n"));
        var install = Path.Combine(store.Path, "install");
        File.WriteAllText(install, InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Digest.Of("the active stub"u8)}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {manifest}\nsequence 1\n"));
        using var turn = Desktop.Turn();
        using var p = StubLaws.Start("run", store.Path);
        try {
            var line = p.StandardOutput.ReadLineAsync();
            Assert.True(line.Wait(20_000), "the node says something within 20 s");
            var world = InstallRecord.Parse(File.ReadAllText(install)).Worlds.Single();
            Assert.Equal($"world slice {world.World.ToString()[..8]}: accepted 0", line.Result ?? $"nothing, and the stub ended with {(p.WaitForExit(5000) ? p.ExitCode : -1)}", "the node's first line");
            var report = new Report(world.World, default, 0, manifest, slice.Hash, true, 0, "").SigningInput();
            Assert.True(store.Has(Digest.Of(System.Text.Encoding.ASCII.GetBytes(report))), $"the report is in the store:\n{report}");
            // With a display the platform thread opens the window, the Vulkan device and the first pipeline now (about 330 ms
            // of CPU on the RTX 4070). That ends within ten seconds; a node that spins never has a quiet quarter second.
            TimeSpan Used() {
                p.Refresh();
                Assert.True(!p.HasExited, "the node runs on");
                return p.TotalProcessorTime;
            }
            for (var i = 0; i < 40; i++) {
                var from = Used();
                Thread.Sleep(250);
                if ((Used() - from).TotalMilliseconds < 50) {
                    break;
                }
            }
            var before = Used();
            Thread.Sleep(2000);
            _ = Used();
            var busy = (p.TotalProcessorTime - before).TotalMilliseconds / 2000;
            if (busy >= 0.25) {
                // Where the device is the processor itself, drawing is processor time too, and how long the node sleeps cannot be told apart.
                using var gpu = Gpu.Open();
                if (gpu.Software) {
                    throw new LawFailure($"not run: the Vulkan device {gpu.DeviceName} is a CPU implementation, so its frames take the processor time this would measure ({busy:0.0%}); the rest held");
                }
            }
            Assert.True(busy < 0.25, $"it sleeps between ticks ({busy:0.0%} of a processor)");
        } finally {
            p.Kill(true);
            p.WaitForExit(10_000);
        }
    }

    // ---- snapshot: what a frame reads, from a thread of its own

    /// <summary>The frame's read of a present region (spec/layout.md §10), and its slot left pinned when asked.</summary>
    static PresentSlot? ReadSlot(nint region, int bytes, bool keep = false) {
        for (var attempt = 0; attempt < 3; attempt++) {
            var latest = Volatile.Read(ref *(ulong*)region);
            if (latest >> 2 == 0) {
                return null;
            }
            var slot = region + 64 + ((nint)(latest & 3) * PresentSlot.Stride(bytes));
            Interlocked.Increment(ref *(int*)(slot + 48));
            if ((ulong)Interlocked.Read(ref *(long*)slot) == latest >> 2) {
                var read = PresentSlot.Decode(new ReadOnlySpan<byte>((void*)slot, PresentSlot.Size(bytes)), bytes);
                if (!keep) {
                    Interlocked.Decrement(ref *(int*)(slot + 48));
                }
                return read;
            }
            Interlocked.Decrement(ref *(int*)(slot + 48));
        }
        return null;
    }

    /// <summary>
    /// A frame on its own thread reads the present snapshot while 12,000 ticks run as fast as they can, across three switches,
    /// the last two to other present fields. Every snapshot it reads is one whole tick's, both halves, of the plan that ran
    /// it, and they never go back. The frame holds a slot for a while now and then, and at last for good, and still every tick runs
    /// and is the model's: publication never waits. A plan the frame may still draw keeps its memory until it says otherwise.
    /// </summary>
    [Law("node/snapshot")]
    public static void Snapshot() {
        const int Ticks = 12_000;
        var first = Slices.First.Worlds.Single();
        var spin = Slices.Edit("  vel: fixed64x2 = (0, 0)\n", "  vel: fixed64x2 = (0, 0)\n  spin: fixed64 = 0.25\n").Worlds.Single();
        var constant = Slices.Constant.Worlds.Single();
        var other = Slices.Edit("shown(pos)", "shown(vel)").Worlds.Single();
        Assert.True(other.Plan.PresentSchema != first.Plan.PresentSchema, "the third plan shows other fields");
        var recording = Record(Slice.World, Ticks);
        var legs = new Leg[] { new(0, first, "0.004"), new(3000, constant, "0.006"), new(6000, other, "0.004"), new(9000, spin, "0.004") };
        var model = Model(Slice.World, recording, legs);
        using var h = Host(Slices.First, Slices.Constant);
        h.Store.Put(other.Bytes);
        h.Store.Put(spin.Bytes);
        var done = false;
        var reads = new List<(PresentSlot Slot, ulong Number)>();
        Exception? wrong = null;
        var started = new ManualResetEventSlim();
        var frame = new Thread(() => {
            try {
                using var scene = new Room(40);
                started.Wait();
                h.Call(Entry, "watch", h.Block, 0, 1);
                ulong drawn = 0;
                var holds = 0;
                while (!Volatile.Read(ref done)) {
                    var number = h.Call(Entry, "scene", h.Block, 0, scene);
                    if (number == 0) {
                        continue;
                    }
                    var (region, bytes) = (*(nint*)scene.At, (int)*(uint*)(scene.At + 24));
                    if (ReadSlot(region, bytes) is not { } slot) {
                        continue;
                    }
                    if (reads.Count == 0 || reads[^1].Slot.Tick != slot.Tick) {
                        reads.Add((slot, number));
                    }
                    // Now and then a slow frame, and in the last plan one that never ends.
                    if (number == 4 && holds == 0) {
                        holds++;
                        ReadSlot(region, bytes, true);
                    } else if (reads.Count % 64 == 0) {
                        Thread.Sleep(1);
                    }
                    if (number != drawn) {
                        h.Call(Entry, "drawn", h.Table, h.Block, 0, (long)number);
                        drawn = number;
                    }
                }
            } catch (Exception e) {
                wrong = e;
            }
        }) { IsBackground = true };
        frame.Start();
        var next = 1;
        var seen = Follow(h, 0, t => {
            if (t == 1) {
                started.Set();
            }
            // A plan may not be free yet: the frame says when. The offer then waits its turn, so each is made early.
            if (next < legs.Length && t >= legs[next].From - 2000 && t < legs[next].From && Offer(h, 0, legs[next].World.Plan.Hash, legs[next].From)) {
                next++;
            }
        });
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        Volatile.Write(ref done, true);
        Assert.True(frame.Join(10_000), "the frame ends");
        Assert.True(wrong is null, $"the frame read without a fault: {wrong}");
        Same(model, seen, h);
        var last = 0UL;
        foreach (var (slot, number) in reads) {
            var want = model[(int)slot.Tick];
            Assert.True(slot.Tick >= last, $"tick {slot.Tick} read after {last}");
            last = slot.Tick;
            Assert.Equal(legs.Last(l => l.From <= slot.Tick).World.Plan.PresentSchema, slot.Schema, $"tick {slot.Tick}: its plan's present schema");
            Assert.Equal((ulong)legs.Count(l => l.From <= slot.Tick), number, $"tick {slot.Tick}: the scene it was read from");
            Assert.Bytes(want.After, slot.Current, $"tick {slot.Tick}: the fields after it");
            Assert.Bytes(want.Before, slot.Previous, $"tick {slot.Tick}: the fields before it");
            Assert.Equal(slot.Tick is 6000 or 9000 ? 0u : 1u, slot.Flags, $"tick {slot.Tick}: whether the previous half may be drawn");
        }
        Assert.True(reads.Count >= 200 && reads.Select(r => r.Number).Distinct().Count() == 4, $"{reads.Count} ticks read, of scenes {string.Join(", ", reads.Select(r => r.Number).Distinct())}");
        Stop(h);
    }

    /// <summary>Bytes of the worlds pool that a world's generations and rings have now.</summary>
    static ulong Taken(NodeHost h, int world) =>
        Enumerable.Range(0, 3).Aggregate(0UL, (n, k) => n + h.Number($"worlds[{world}]/generations[{k}]/memory_bytes")) + Enumerable.Range(0, 2).Aggregate(0UL, (n, k) => n + h.Number($"worlds[{world}]/rings[{k}]/bytes"));

    /// <summary>The last report a world made, as it lies in the store.</summary>
    static string Reported(NodeHost h, int world) => System.Text.Encoding.ASCII.GetString(h.Store.Get(h.Digest($"worlds[{world}]/report")));
}

/// <summary>puckc serve over one file of its own directory, as a person's editor and their compiler are.</summary>
public sealed class Served : IDisposable {
    readonly string directory = Directory.CreateTempSubdirectory("serve-").FullName;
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
        lock (Session) {
            var c = Session.Compile([new Source("slice.puck", text)], true);
            Assert.True(c.Succeeded, $"the slice composes:\n{string.Join("\n", c.Diagnostics)}");
            return c;
        }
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
