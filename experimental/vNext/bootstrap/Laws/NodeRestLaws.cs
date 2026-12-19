using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>
    /// The slice comes to rest (worlds/slice/slice.puck): once the stick is let go, every speed decays to exactly 0 and the
    /// shape stops. The bound comes from the damping. While the stick is still, a speed of u units becomes RNE(0.9 u) less
    /// one, at most 0.9 u - 1/2, so it is under 0.9^n u0 after n ticks and 0 once that is under one unit:
    /// n = ceil(ln u0 / ln(10/9)). Held at full stick, each axis's speed settles at u* = (262 - 1) / (1 - 0.9) = 2610
    /// units (accel 0.004 is raw 262), so rest comes within 75 ticks of letting go, and the shape never moves again.
    /// </summary>
    [Law("node/slice-rest")]
    public static void SliceRest() {
        const int Held = 240, Released = 160, Bound = 75;
        var first = Slices.First.Worlds.Single();
        var shape = (long)first.Plan.Blocks.Single(b => b.Key == "shape").Offset;
        var inputs = Enumerable.Range(1, Held + Released).Select(t => TickInput.Empty((ulong)t) with {
            Commands = t <= Held ? new[] { new Command(0, [0xFF, 0x7F, 0xFF, 0x7F, 0, 0]) } : Seq<Command>.Empty,
        }).ToArray();
        var recording = new Recording(Slice.World, inputs);
        using var h = Host(Slices.First);
        var seen = new Dictionary<ulong, (long X, long Y, long Vx, long Vy)>();
        h.Between += () => {
            if (h.Number("worlds[0]/state") < 2) {
                return;
            }
            var tick = h.Number("worlds[0]/tick");
            if (seen.ContainsKey(tick)) {
                return;
            }
            var at = (long*)h.In("worlds", h.Number($"worlds[0]/generations[{h.Number("worlds[0]/current")}]/memory") + (ulong)shape);
            seen[tick] = (at[0], at[1], at[2], at[3]);
        };
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, h.Store.Put(recording.Encode()))));
        h.Settle();
        Stop(h);
        Assert.True(seen.ContainsKey(Held) && seen.ContainsKey(Held + Released), $"the world was seen through tick {Held + Released}");
        var (_, _, vx, vy) = seen[Held];
        Assert.True(Math.Abs(vx) > 2000 && Math.Abs(vy) > 2000, $"held at full stick it moves: vel ({vx}, {vy}) after tick {Held}");
        var rest = Enumerable.Range(Held + 1, Released).Select(t => (ulong)t).FirstOrDefault(t => seen.TryGetValue(t, out var s) && s.Vx == 0 && s.Vy == 0);
        Assert.True(rest != 0 && rest <= Held + Bound, $"at rest within {Bound} ticks of letting go: {(rest == 0 ? "never" : $"{rest - Held} ticks")}; vel at the end ({seen[Held + Released].Vx}, {seen[Held + Released].Vy})");
        for (var t = rest; t <= Held + Released; t++) {
            Assert.Equal((seen[rest].X, seen[rest].Y, 0L, 0L), (seen[t].X, seen[t].Y, seen[t].Vx, seen[t].Vy), $"tick {t}: still at rest");
        }
        Console.WriteLine($"slice-rest: vel ({vx}, {vy}) units at tick {Held}; at rest {rest - Held} ticks after letting go (bound {Bound})");
    }
}
