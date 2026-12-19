using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// M2 as the charter asks it: 10,000 ticks of a recorded stick, with hot updates on the way, the same on every machine. The world is the
/// slice at 2,520 ticks a second, so that the node, which runs a world no faster than its plan says, plays three minutes in four seconds.
/// </summary>
public static class M2Replay {
    public const int Ticks = 10_000;
    /// <summary>A recorded line stands for this many ticks: it holds the hash of every line up to it.</summary>
    const int Every = 100;

    /// <summary>The slice and its three updates, each composed after the one before, and the tick each begins at.</summary>
    static readonly Shared<(Compiled Compiled, NodeLaws.Leg Leg)[]> Worlds = new("the worlds of m2/replay", () => {
        var session = new Session();
        (Compiled, NodeLaws.Leg) Made(ulong from, string text, string accel, string? spin) {
            var c = session.Compile([new Source("slice.puck", text)], true);
            Assert.True(c.Succeeded, $"the world from tick {from} composes:\n{string.Join("\n", c.Diagnostics)}");
            session.Accept(c.Worlds.Single());
            return (c, new(from, c.Worlds.Single(), accel) { Spin = spin });
        }
        static string Edit(string text, string from, string to) {
            Assert.True(text.Split(from).Length == 2, $"the slice has '{from}' once");
            return text.Replace(from, to, StringComparison.Ordinal);
        }
        var first = Edit(Edit(Slices.Text, "rate 60", "rate 2520"), "cpu 64 KiB", "cpu 1 MiB");
        var constant = Edit(first, "accel: fixed = 0.004", "accel: fixed = 0.006");
        // The layout grows a field, which the composer's migration gives its default, and the tick turns it.
        var spin = Edit(Edit(constant, "  vel: vec2 = (0, 0)\n", "  vel: vec2 = (0, 0)\n  spin: fixed = 0.25\n"), "  pos = clamp(pos + vel, (-1, -1), (1, 1))\n", "  pos = clamp(pos + vel, (-1, -1), (1, 1))\n  spin = spin + steer.x * 0.01\n");
        var last = Edit(spin, "accel: fixed = 0.006", "accel: fixed = 0.002");
        return [Made(0, first, "0.004", null), Made(2501, constant, "0.006", null), Made(5001, spin, "0.006", "0.01"), Made(7501, last, "0.002", "0.01")];
    });

    /// <summary>
    /// What a hand does with a stick, from PCG32 (spec/arithmetic.md §4): it goes to a place in 6 to 30 ticks, stays there for up to 90, and
    /// every fourth time lets go. Integers alone, so the recording is one everywhere.
    /// </summary>
    static Recording Stick() {
        var g = Pcg32.Seed(0x7075636B, 2);
        var inputs = new List<TickInput>();
        int x = 0, y = 0;
        while (inputs.Count < Ticks) {
            var go = g.Next() % 4 != 0;
            var (toX, toY) = go ? ((int)(g.Next() % 65535) - 32767, (int)(g.Next() % 65535) - 32767) : (0, 0);
            var (fromX, fromY, moves, stays) = (x, y, 6 + (int)(g.Next() % 25), (int)(g.Next() % 91));
            for (var i = 1; i <= moves + stays && inputs.Count < Ticks; i++) {
                (x, y) = (fromX + ((toX - fromX) * Math.Min(i, moves) / moves), fromY + ((toY - fromY) * Math.Min(i, moves) / moves));
                var bytes = new ByteWriter().U16((ushort)(short)x).U16((ushort)(short)y).U16(0).ToArray();
                inputs.Add(new TickInput((ulong)inputs.Count + 1, null, Seq<Route>.Empty, x == 0 && y == 0 ? Seq<Command>.Empty : new[] { new Command(0, bytes) }, Seq<Sample>.Empty, Seq<Event>.Empty, Seq<Ack>.Empty));
            }
        }
        return new Recording(Slice.World, inputs.ToArray());
    }

    /// <summary>The run's name under evidence/m2: of its plans, its switches and its recording.</summary>
    internal static string Run => $"replay-{Digest.Of(System.Text.Encoding.ASCII.GetBytes(string.Join('\n', Worlds.Value.Select(w => $"{w.Leg.From} {w.Leg.World.Plan.Hash}")) + "\n" + Digest.Of(Stick().Encode()))).ToString()[..16]}";

    /// <summary>
    /// The recording played through the real stub and node, with no display, and the three updates scheduled: every tick's chain and state
    /// are the model's, and the evidence of it is the machine's to compare (m2/agree).
    /// </summary>
    [Law("m2/replay", Most = 96)]  // the model of 10,000 ticks
    public static void Replay() {
        var worlds = Worlds.Value;
        var legs = worlds.Select(w => w.Leg).ToArray();
        Assert.True(legs[2].World.Plan.ArenaDigest != legs[1].World.Plan.ArenaDigest, "the middle update changes the layout, so the state migrates");
        // The node as it is but for its platform module, which here opens nothing on any OS.
        var node = new Session().Compile([.. MappedModules.Sources("src/node", "src/std", "src/os", "src/gpu").Select(s => s.Path != "src/node/scheduler.puck" ? s
            : new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal).Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal)))], true);
        Assert.True(node.Succeeded, $"the node composes without a display:\n{string.Join("\n", node.Diagnostics)}");
        var product = node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
        Assert.True(product.Plan.Code.Any(c => c.Image == node.Modules["Headless"].Image), "its plan has the headless platform");
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(worlds.SelectMany(w => w.Compiled.Products)));
        foreach (var leg in legs) {
            store.Put(leg.World.Plan.Encode());
        }
        StubLaws.Install(store.Path, product.Plan, legs[0].World.Plan);
        var recording = Stick();
        var tape = store.Put(recording.Encode());
        var id = Slice.World.ToString()[..8];
        var (lines, said) = StubLaws.Played(store.Path, id, [tape.ToString(), .. legs[1..].SelectMany(l => new[] { "--switch", $"{l.From}", l.World.Plan.Hash.ToString() })]);
        List<string> model = [.. NodeLaws.Model(Slice.World, recording, legs).Skip(1).Select(s => $"world slice {id}: tick {s.Tick} chain {s.Chain} state {s.State}")];
        M2.Held(Run, "m2/replay", model, lines, said, Every, [("world plan", legs[0].World.Plan.Hash.ToString()), .. legs[1..].Select(l => ("switch", $"{l.From} {l.World.Plan.Hash}")), ("node plan", product.Plan.Hash.ToString()), ("recording", tape.ToString())]);
    }
}
