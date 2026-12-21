using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    // Each hand is a mask over one shuffled word, so every tick deposits and extracts under masks that nobody knew before.
    const string Hands = """
        module Table
        const count = 40
        random shuffle
        state {
          deck: u64 = 0x9E3779B97F4A7C15
          held: [u64; count]
          ranks: [u64; count]
          sum: u64 = 0
        }
        begin { for i in 0..count { held[i] = (u64(next_random(shuffle)) << 32) | u64(next_random(shuffle)) } }
        tick {
          deck = rotl(deck, 7) ^ ((u64(next_random(shuffle)) << 32) | u64(next_random(shuffle)))
          for i in 0..count {
            ranks[i] = extract(deck, held[i])
            held[i] = held[i] ^ deposit(ranks[i], deck)
            sum = wrap(sum * 31 + ranks[i])
          }
        }
        world hands {
          rate 60
          Table()
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    /// <summary>
    /// Plays worlds whose modules have an image for each instruction set. What was recorded at one replays at the other to the same checkpoint, which
    /// holds the chain and the state, and a save made at one goes on at the other.
    /// </summary>
    public static void Ends() {
        var cells = MappedModules.Sources("worlds/cells");
        Source[] hands = [new Source("hands.puck", Hands)];
        foreach (var (name, sources, low) in new[] { ("hands", hands, false), ("hands", hands, true), ("cells", cells, false) }) {
            var c = new Session().Compile(sources, true);
            Assert.True(c.Succeeded, $"`{name}` failed to compose:\n{string.Join('\n', c.Diagnostics)}");
            var world = c.Worlds.Single();
            Assert.True(world.Plan.Code.Any(x => x.Images.Count == 2), $"`{name}` must have a module with two images");
            using var store = new StoreDirectory();
            store.Put(c.Products);
            if (Across(store, world, low) is { } wrong) throw new LawFailure($"`{name}`: {wrong}");
        }
        if (Tier.UpperRuns) Planted();
        Console.WriteLine($"node/ends: 3 sessions recorded at one instruction set, replayed at the other and resumed there{EndLaws.Unrun}");
    }

    /// <summary>An image for ISA 2 that loses the top bit of one mask must part from the other in the replay.</summary>
    static void Planted() {
        var session = new Session();
        var (right, wrong) = (session.Compile([new Source("hands.puck", Hands)], true), new Session().Compile([new Source("hands.puck", Hands.Replace("extract(deck, held[i])", "extract(deck, held[i] & 0x7FFFFFFFFFFFFFFF)", StringComparison.Ordinal))], true));
        Assert.True(right.Succeeded && wrong.Succeeded, "both forms of `hands` must compose");
        using var store = new StoreDirectory();
        store.Put(right.Products);
        store.Put(wrong.Products);
        var world = right.Worlds.Single();
        var plan = world.Plan with { Code = world.Plan.Code.Select(e => new CodeEntry(e.Image, wrong.Modules["Table"].UpperImage, e.Slots)).ToArray() };
        store.Put(plan.Encode());
        Assert.True(Across(store, world with { Plan = plan }, false) is not null, "planted: a replay must find an image for ISA 2 that loses the top bit of a mask");
    }

    /// <summary>Records a play, replays it at the other instruction set, and goes on there from its save. Returns the first difference.</summary>
    /// <param name="low">Whether the play is recorded at ISA 1. The replay then takes the images of this processor.</param>
    static string? Across(StoreDirectory store, WorldProduct world, bool low) {
        var of = new Identity(Release, default, world.World, new string('4', 32));
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = new[] { new InstallRecord.World(of) } }.Write(store.Path);
        var node = MappedModules.Headless.Value.Node.Products;
        (Checkpoint At, Digest Name, IReadOnlyList<string> Log) Play(bool low, ulong stop, BootWorld from, bool record) {
            using var host = new NodeHost(Product, node, store: store, low: low);
            // A replay ends by itself, and its world is dormant then.
            host.Between = () => { if (stop == 0 ? host.Number("worlds[0]/state") == 3 : host.Number("worlds[0]/tick") >= stop) host.Quit(); };
            host.Start(Boot(from) with { Record = record });
            Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
            var said = !low && Tier.UpperRuns ? "runs code for ISA 2 where a module has it" : "runs code for ISA 1";
            Assert.True(host.Log.Contains(said), $"the node must log `{said}`:\n{string.Join('\n', host.Log)}");
            var name = InstallRecord.Of(store.Path).Worlds.Single().Newer;
            return (Checkpoint.Decode(store.Get(name)), name, host.Log);
        }
        var played = Play(low, 60, new BootWorld(of, world.Plan.Hash, default), true);
        var tape = Digest.Parse(played.Log.Single(l => l.Contains(": recorded ", StringComparison.Ordinal)).Split(' ')[^1], "LAW", "recording");
        var again = Play(!low, 0, new BootWorld(of, world.Plan.Hash, tape), false);
        if (!again.Log.Any(l => l.EndsWith($"checkpoint {played.Name} after tick {played.At.Tick}", StringComparison.Ordinal))) {
            return $"the replay did not reach checkpoint {played.Name} after tick {played.At.Tick}: {again.Log[^1]}";
        }
        // The save goes on at the other instruction set, and what is recorded there would be replayed from the same state.
        var on = Play(!low, played.At.Tick + 30, new BootWorld(of, world.Plan.Hash, default) { Checkpoint = played.Name }, false);
        if (!on.Log.Any(l => l.EndsWith($"resumes after tick {played.At.Tick} from checkpoint {played.Name}", StringComparison.Ordinal))) return "the save did not go on at the other instruction set";
        return on.At.Tick > played.At.Tick ? null : "nothing was played after the save";
    }
}
