using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>
    /// A node told to record (spec/abi.md §1, flags) keeps what a live world's seats do, from tick 1, across a switch, and stores
    /// it as a recording when it ends: the very commands its devices gave, with no switch in them. Played in the model with the
    /// same switch it gives every tick the live world had.
    /// </summary>
    [Law("node/records")]
    public static void Records() {
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        using var h = Host(Slices.First, Slices.Constant);
        var rng = new Random(31);
        var inputs = new List<TickInput>();
        var seen = Follow(h, 0, t => {
            inputs.Add(TickInput.Decode(h.Sealed(0, t)) with { Switch = null });
            var ring = (nint)h.Call(Entry, "events");
            if (t % 7 == 0) {
                DeviceRing.Put(ring, 1, rng.Next(2), 5, rng.Next(3) == 0 ? 0 : rng.Next(-32767, 32768));
            }
            if (t == 120) {
                Assert.True(Offer(h, 0, constant.Plan.Hash, 200), "the node takes the offer");
            }
            if (t == 400) {
                h.Call(Entry, "stop", h.Table, h.Block);
            }
        });
        h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)) with { Record = true });
        Assert.Equal(0u, h.Finish(), "stop ends the node");
        var expected = new Recording(Slice.World, inputs.ToArray());
        var said = h.Log.Single(l => l.Contains(" recorded ", StringComparison.Ordinal));
        Assert.True(said.EndsWith($": recorded {inputs.Count} ticks as {Digest.Of(expected.Encode())}", StringComparison.Ordinal), $"the log names what the seat did: {said}");
        Assert.Bytes(expected.Encode(), h.Store.Get(Digest.Of(expected.Encode())), "the recording in the store");
        Assert.True(inputs.Count(i => i.Commands.Count > 0) > 100, "the stick moved");
        Same(Model(Slice.World, Recording.Decode(expected.Encode()), new Leg(0, first, "0.004"), new Leg(200, constant, "0.006")), seen, h);
    }

    /// <summary>What ends a recording, or keeps one from starting, is said in the log, and the world runs on regardless.</summary>
    [Law("node/records-bounds")]
    public static void RecordsBounds() {
        var first = Slices.First.Worlds.Single();
        // Full: the recording is whole up to the tick that did not fit. Its length is moved up to three records from the end,
        // which the law then finds at the end of the bytes stored.
        using (var h = Host(Slices.First)) {
            Follow(h, 0, t => {
                if (t == 10) {
                    var (length, bytes) = (h.Place("worlds[0]/kept/length").At, h.Number("worlds[0]/kept/bytes"));
                    Assert.Equal(16777216UL, bytes, "a recording's memory");
                    Assert.Equal(50UL + (10 * 19), h.Number("worlds[0]/kept/length"), "ten ticks at rest");
                    *(ulong*)length = bytes - (3 * 19) - 5;
                }
                if (t == 40) {
                    h.Call(Entry, "stop", h.Table, h.Block);
                }
            });
            h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)) with { Record = true });
            Assert.Equal(0u, h.Finish(), "stop ends the node");
            Assert.Equal(40UL, h.Number("worlds[0]/tick"), "the world ran on");
            var said = h.Log.Single(l => l.Contains(" recorded ", StringComparison.Ordinal));
            Assert.True(said.Contains(": recorded 13 ticks as ", StringComparison.Ordinal) && said.EndsWith(", as many as a recording holds", StringComparison.Ordinal), $"three more ticks fit: {said}");
        }
        // Not told to: nothing is kept, and nothing is said.
        using (var h = Host(Slices.First)) {
            Follow(h, 0, t => {
                if (t == 5) {
                    Assert.Equal(0UL, h.Number("worlds[0]/kept/bytes"), "no memory for a recording nobody asked for");
                    h.Call(Entry, "stop", h.Table, h.Block);
                }
            });
            h.Start(Boot(new BootWorld("slice", first.Plan.Hash, Slice.World, Digest.Zero)));
            Assert.Equal(0u, h.Finish(), "stop ends the node");
            Assert.True(!h.Log.Any(l => l.Contains(" recorded", StringComparison.Ordinal)), $"nothing about recordings: {string.Join(" | ", h.Log)}");
        }
    }
}
