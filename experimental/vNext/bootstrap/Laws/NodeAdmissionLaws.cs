using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Admission and retirement across worlds, recordings and releases, through the mapped node's exports.</summary>
public static class NodeAdmissionLaws {
    static Compiled Node => MappedModules.Node.Value;
    static WorldProduct Product => Node.Worlds.Single(w => w.World == (OperatingSystem.IsWindows() ? "Windows" : "Linux"));
    static ModuleProduct Scheduler => Node.Modules["Scheduler"];
    static Digest First => Slices.First.Worlds.Single().Plan.Hash;
    static Digest Next => Slices.Constant.Worlds.Single().Plan.Hash;
    static readonly Digest Release = Digest.Of("release 2"u8);

    static NodeHost Host() => new(Product, Node.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products));

    static Boot Boot(params BootWorld[] worlds) => new(BootReason.Fresh, Product.Plan.RunOrdinal, 1, Digest.Of("release 1"u8), Product.Plan.Hash, worlds);

    static BootWorld Recorded(NodeHost h, Digest id, int count) {
        var records = Enumerable.Range(1, count).Select(t => TickInput.Empty((ulong)t)).ToArray();
        return new BootWorld("slice", First, id, h.Store.Put(new Recording(id, records).Encode()));
    }

    static void Stop(NodeHost h) {
        h.Call(Scheduler, "stop", h.Table, h.Block);
        Assert.Equal(0u, h.Finish(), "the node stops");
    }

    static void Offer(NodeHost h, int i, Digest plan, int at) {
        using var names = new Room([.. plan.Bytes, .. Release.Bytes]);
        Assert.Equal(1UL, h.Call(Scheduler, "offer", h.Table, h.Block, i, names, names + 32, at), $"world {i} takes the offer");
    }

    [Law("node/boot-refusal")]
    public static void BootRefusal() {
        using var h = Host();
        var wrong = Recorded(h, Slice.World, 1) with { World = Digest.Of("another world"u8) };
        h.Start(Boot(wrong));
        h.Settle();
        Stop(h);
        Assert.True(h.Log.Any(l => l.Contains("refused prepare NOD04", StringComparison.Ordinal)), "the recording belongs to another world");
        Assert.Equal((0UL, 0, 0, 0L), (h.Number("worlds[0]/state"), h.Views, h.Mapped, h.Committed("worlds")), "a refused world leaves its place, views, code and all the world's pages free");
    }

    [Law("node/pad-identity")]
    public static void PadIdentity() {
        using var h = Host();
        byte[]? input = null;
        h.Between = () => {
            switch (h.Number("worlds[0]/tick")) {
                case 1 when h.Number("pads[0]") == 0:
                    var ring = (nint)h.Call(Scheduler, "events");
                    DeviceRing.Put(ring, 1, 0, uint.MaxValue, 123);
                    DeviceRing.Put(ring, 1, 1, 0, 45);
                    break;
                case 2:
                    input = h.Sealed(0, 2);
                    h.Call(Scheduler, "stop", h.Table, h.Block);
                    break;
            }
        };
        h.Start(Boot(new BootWorld("slice", First, Slice.World, Digest.Zero)));
        Assert.Equal(0u, h.Finish(), "the node stops");
        var want = TickInput.Empty(2) with { Commands = new[] { new Command(0, [123, 0, 0, 0, 0, 0]) } };
        Assert.Bytes(want.Encode(), input ?? [], "only the first pad drives the slice's seat, for every u32 device id");
    }

    [Law("node/unchanged-release")]
    public static void UnchangedRelease() {
        using var h = Host();
        var offered = false;
        h.Between = () => {
            if (!offered && h.Number("worlds[0]/tick") == 2) {
                offered = true;
                Offer(h, 0, First, 0);
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 5)));
        h.Settle();
        Stop(h);
        Assert.Equal(2UL, h.Number("worlds[0]/reports"), "one report per release, even when the plan is unchanged");
        var actual = h.Store.Get(h.Digest("worlds[0]/report"));
        var expected = new Report(Slice.World, default, 0, Release, First, true, 0, "").SigningInput();
        Assert.Equal(expected, System.Text.Encoding.ASCII.GetString(actual), "the new release names the plan already running from genesis");
        Assert.Equal(1UL, h.Number("worlds[0]/numbered"), "no second generation");
        Assert.True(Enumerable.Range(1, 5).All(t => TickInput.Decode(h.Sealed(0, (ulong)t)).Switch is null), "no switch in the stream");
    }

    [Law("node/recording-end")]
    public static void RecordingEnd() {
        using var h = Host();
        var offered = false;
        h.Between = () => {
            if (!offered && h.Number("worlds[0]/tick") == 2) {
                offered = true;
                Offer(h, 0, Next, 6);
            }
        };
        h.Start(Boot(Recorded(h, Slice.World, 5)));
        h.Settle();
        Stop(h);
        Assert.Equal((5UL, 3UL), (h.Number("worlds[0]/tick"), h.Number("worlds[0]/state")), "dormant at the last tick");
        Assert.Equal((1, 3, 0UL), (h.Mapped, h.Views, h.Number("worlds[0]/candidate/state")), "a switch past the recording's end leaves no pending plan");
        Assert.True(h.Log.Any(l => l.Contains("refused prepare NOD13", StringComparison.Ordinal)), "the release has a refusal");
    }

    [Law("node/retirement-limit")]
    public static void RetirementLimit() => Retire(simultaneous: true, stopWatching: false);

    [Law("node/retirement-order")]
    public static void RetirementOrder() => Retire(simultaneous: false, stopWatching: false);

    [Law("node/retirement-unwatch")]
    public static void RetirementUnwatch() => Retire(simultaneous: false, stopWatching: true);

    // The two later worlds have frames in flight. An offer for the first world must resume as soon as one
    // frame releases its old plan, even if that world comes last in the worker's traversal.
    static void Retire(bool simultaneous, bool stopWatching) {
        using var h = Host();
        var worlds = Enumerable.Range(0, 3).Select(i => Digest.Of([(byte)i])).Order().Select(id => Recorded(h, id, 16)).ToArray();
        var peak = 0;
        var last = 0UL;
        var released = false;
        h.Between = () => {
            var tick = h.Number("worlds[0]/tick");
            if (tick == last) {
                return;
            }
            last = tick;
            var retiring = Enumerable.Range(0, 3).Where(i => h.Number($"worlds[{i}]/generations[0]/state") == 3).ToList();
            peak = Math.Max(peak, retiring.Count);
            switch (tick) {
                case 2:
                    for (var i = simultaneous ? 0 : 1; i < 3; i++) {
                        h.Call(Scheduler, "watch", h.Block, i, 1);
                        Offer(h, i, Next, 5);
                    }
                    break;
                case 7 when !simultaneous:
                    Offer(h, 0, Next, 10);
                    break;
                case 9:
                    var world = retiring.Last();
                    if (stopWatching) {
                        h.Call(Scheduler, "watch", h.Block, world, 0);
                    } else {
                        using var scene = new Room(32);
                        var number = h.Call(Scheduler, "scene", h.Block, world, scene);
                        h.Call(Scheduler, "drawn", h.Table, h.Block, world, (long)number);
                    }
                    released = true;
                    break;
            }
        };
        h.Start(Boot(worlds));
        h.Settle();
        Stop(h);
        Assert.True(released, "a frame released its old plan");
        Assert.Equal((int)Product.Plan.Budget.MaxRetiring, peak, "retiring generations never exceed the node plan's limit");
        for (var i = 0; i < worlds.Length; i++) {
            var switched = Enumerable.Range(1, 16).Where(t => TickInput.Decode(h.Sealed(i, (ulong)t)).Switch == Next).ToArray();
            Assert.True(switched.Length == 1 && switched[0] is 5 or 10, $"world {i} switches at its named tick or the first one after a frame leaves, got [{string.Join(", ", switched)}]");
        }
    }
}
