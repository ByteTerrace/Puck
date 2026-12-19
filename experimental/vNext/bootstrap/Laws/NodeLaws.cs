using System.Buffers.Binary;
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

    // ---- node: the golden trace

    sealed record Golden(ulong Tick, string Plan, byte[] Input, string Chain, string State, long[] Pos) {
        public static IReadOnlyList<Golden> Read() => [.. File.ReadAllLines(Trace.Path).Where(l => l.StartsWith("tick ", StringComparison.Ordinal)).Select(l => {
            var w = l.Split(' ');
            return new Golden(ulong.Parse(w[1], CultureInfo.InvariantCulture), w[5], Convert.FromHexString(w[7]), w[9], w[11], [long.Parse(w[13], CultureInfo.InvariantCulture), long.Parse(w[14], CultureInfo.InvariantCulture)]);
        })];
    }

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
        var trace = Golden.Read();
        Assert.Equal(Trace.Ticks, trace.Count, "the golden trace's ticks");
        var seen = new List<(ulong Tick, string Chain, string State, string Plan, byte[] Input)>();
        var offered = false;
        (string Chain, string State) origin = default;
        h.Between = () => {
            if (h.Number("worlds[0]/state") < 2) {
                return;
            }
            if (!offered) {
                origin = (h.Digest("worlds[0]/marks[0]/chain").ToString(), h.Digest("worlds[0]/marks[0]/state").ToString());
                offered = Offer(h, 0, Plans.Constant.Hash, Trace.SwitchAt);
            }
            var tick = h.Number("worlds[0]/tick");
            if (seen.Count == 0 || seen[^1].Tick != tick) {
                seen.Add((tick, h.Digest("worlds[0]/chain").ToString(), h.Digest("worlds[0]/hash").ToString(), h.Digest($"worlds[0]/generations[{h.Number("worlds[0]/current")}]/plan").ToString(), h.Sealed(0, tick)));
            }
        };
        h.Start(Boot(new BootWorld("slice", Plans.Slice.Hash, Slice.World, recording)));
        h.Settle();
        var genesis = File.ReadAllLines(Trace.Path).Single(l => l.StartsWith("genesis ", StringComparison.Ordinal)).Split(' ');
        Assert.Equal(Trace.Ticks, seen.Count, $"ticks seen; the node's log:\n{string.Join('\n', h.Log)}");
        Assert.Equal((genesis[4], genesis[6]), (origin.Chain, origin.State), "the pair of tick 0");
        foreach (var (want, got) in trace.Zip(seen)) {
            Assert.Equal(want.Tick, got.Tick, "every tick, in order");
            Assert.Bytes(want.Input, got.Input, $"tick {want.Tick}: the sealed input");
            Assert.Equal((want.Plan, want.State, want.Chain), (got.Plan, got.State, got.Chain), $"tick {want.Tick}: its plan, state hash and chain");
        }
        Stop(h);
        Assert.Equal((3, 1), (h.Views, h.Mapped), "at the end it holds the plan that runs with its code and its seat's type, and the recording: nothing of the plan it left");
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
