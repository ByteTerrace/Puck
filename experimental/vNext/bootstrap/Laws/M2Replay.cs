using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

// Replays 10,000 recorded stick ticks through the headless stub and node with three hot updates.
// At 2,520 ticks/s the plan allows playback in about 4 s instead of nearly 3 minutes at 60 ticks/s.
public static class M2Replay {
    public const int Ticks = 10_000;
    // SHA-256 of (pos, vel, spin) as five little-endian i64 values per tick (spin = 0 before the field is added),
    // computed independently in Python integer arithmetic from spec/arithmetic.md and worlds/slice/slice.puck.
    // Changes only if the stick recording, hot updates, or slice rules change.
    const string Right = "ba32fd13984f1af22cc3e2a46eb9fbcf3e2d116bd7693834e5fbea2d0bd1b4d9";
    // Initial slice plan and three hot updates, composed sequentially, with activation ticks.
    static readonly Lazy<(Compiled Compiled, NodeLaws.Leg Leg)[]> Worlds = new(() => {
        var session = new Session();
        (Compiled, NodeLaws.Leg) Made(ulong from, string text, string accel, int? ticksPerTurn) {
            var c = session.Compile([new Source("slice.puck", text), Slices.Pads], true);
            Assert.True(c.Succeeded, $"slice plan for tick {from} failed to compose:\n{string.Join("\n", c.Diagnostics)}");
            session.Accept(c.Worlds.Single());
            return (c, new(from, c.Worlds.Single(), accel) { TicksPerTurn = ticksPerTurn });
        }
        static string Edit(string text, string from, string to) {
            Assert.True(text.Split(from).Length == 2, $"expected '{from}' to appear exactly once in slice source");
            return text.Replace(from, to, StringComparison.Ordinal);
        }
        var first = Edit(Edit(Slices.Text, "rate 60", "rate 2520"), "cpu 64 KiB", "cpu 1 MiB");
        var constant = Edit(first, "accel: fixed64 = 0.004", "accel: fixed64 = 0.006");
        // Add the spin state field so automatic migration populates its default value.
        var spin = Edit(Edit(constant, "  vel: fixed64x2 = (0, 0)\n", "  vel: fixed64x2 = (0, 0)\n  spin: fixed64 = 0.25\n"), "  pos = clamp(pos + vel, (-1, -1), (1, 1))\n", "  pos = clamp(pos + vel, (-1, -1), (1, 1))\n  spin = spin + steer.left_stick.x * 0.01\n");
        var last = Edit(spin, "accel: fixed64 = 0.006", "accel: fixed64 = 0.002");
        return [Made(0, first, "0.004", null), Made(2501, constant, "0.006", null), Made(5001, spin, "0.006", 100), Made(7501, last, "0.002", 100)];
    });

    // PCG32 (spec/arithmetic.md §4) chooses a centered target with probability 1/4. Move in 6..=30 ticks,
    // hold for 0..=90 and stop at tick 10,000, even mid-gesture. Integer interpolation truncates toward zero.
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
                var bytes = new ByteWriter().U64((ulong)Fixed.FromSnorm16((short)x)).U64((ulong)Fixed.FromSnorm16((short)y)).U64(0).ToArray();
                inputs.Add(new TickInput((ulong)inputs.Count + 1, null, Seq<Route>.Empty, x == 0 && y == 0 ? Seq<Command>.Empty : new[] { new Command(0, bytes) }, Seq<Sample>.Empty, Seq<Joined>.Empty, Seq<Question>.Empty, Seq<Reply>.Empty));
            }
        }
        return new Recording(Slice.Of, inputs.ToArray());
    }

    // Compares logged chain and state hashes with `NodeLaws.Model`, and the digest of position, velocity,
    // and spin across all ticks with the independent Python reference.
    public static void Replay() {
        var worlds = Worlds.Value;
        var legs = worlds.Select(w => w.Leg).ToArray();
        Assert.True(legs[2].World.Plan.ArenaDigest != legs[1].World.Plan.ArenaDigest, "update at tick 5001 must change arena layout to trigger migration");
        var (node, product) = MappedModules.Headless.Value;
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(worlds.SelectMany(w => w.Compiled.Products)));
        foreach (var leg in legs) store.Put([.. leg.World.Plan.Bytes]);
        StubLaws.Install(store.Path, product.Plan, legs[0].World.Plan);
        var recording = Stick();
        var tape = store.Save(recording.Encode());
        var id = Slice.World.ToString()[..8];
        var (lines, said) = StubLaws.Played(store.Path, id, [tape.ToString(), .. legs[1..].SelectMany(l => new[] { "--switch", $"{l.From}", l.World.Plan.Hash.ToString() })]);
        var model = NodeLaws.Model(Slice.World, recording, legs);
        var values = new ByteWriter();
        foreach (var v in model.SelectMany(t => t.Values)) values.U64((ulong)v);
        Assert.Equal(Right, Digest.Of(values.ToArray()).ToString(), "digest of per-tick state values against independent Python reference");
        Same([.. model.Select(t => $"world slice {id}: tick {t.Tick} chain {t.Chain} state {t.State}")], lines, said);
    }

    // Verifies that actual replay tick lines match the model line by line with no omissions.
    internal static void Same(IReadOnlyList<string> model, IReadOnlyList<string> lines, string said) {
        for (var i = 0; i < Math.Min(model.Count, lines.Count); i++) {
            Assert.True(lines[i] == model[i], $"tick {i + 1} mismatch: got '{lines[i]}', expected '{model[i]}'");
        }
        Assert.True(lines.Count == model.Count, $"replay tick count mismatch: got {lines.Count}, expected {model.Count}; extra output: {said}");
    }
}
