using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>The tick rates of the two worlds of <see cref="StartsTogether"/>, in ticks per second.</summary>
    const uint FastRate = 60, SlowRate = 20;

    /// <summary>Two worlds of different rates. The fast one reads a field of the slow one through a port, and asks it for a function.</summary>
    static readonly string ServerSource = $$"""
        module Server
        export state { level: u32 = 1 given: u32 = 0 }
        export fn take(own: &State, client: asker in 0..4, count: u32 in 1..=9) -> u32 {
          own.given = wrap(own.given * 31 + count)
          return own.given
        }
        tick { level = wrap(level * 5 + 1) }
        world server { rate {{SlowRate}} Server() export level = Server.level export take = Server.take budget { cpu 64 KiB, gpu 1 MiB } }
        """;

    static readonly string ClientSource = $$"""
        module Client
        import Server
        input level: u32?
        input takes: [Server.take; 2]
        state { seen: u32 = 0 answers: u32 = 0 }
        tick {
          seen = wrap(seen * 33 + 1)
          if let l = level { seen = wrap(seen + l) }
          for i in 0..2 {
            if let given = takes[i].answer { answers = wrap(answers * 37 + given) }
            let _ = takes[i].ask(count = i + 1)
          }
        }
        world client {
          rate {{FastRate}}
          port level from server.level
          port takes from server.take
          Client(level = level, takes = takes)
          budget { cpu 64 KiB, gpu 1 MiB }
        }
        """;

    /// <summary>
    /// Checks that the worlds of a boot tick for the first time at one instant, whichever thread runs first, and that a run of a given number of ticks
    /// (<see cref="Boot.Ticks"/>) ends each world at the last instant within it. So equal runs end in equal states, and a save continues as one long run does.
    /// </summary>
    public static void StartsTogether() {
        var made = new Session().Compile([new Source("server.puck", ServerSource), new Source("client.puck", ClientSource)], true);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
        var worlds = new[] { "client", "server" }.Select(name => made.Worlds.Single(w => w.World == name)).ToArray();
        // A boot record lists its worlds in the order of their identities.
        var identities = worlds.Select((w, i) => new Identity(Release, default, w.World, new string((char)('1' + i), 32))).ToArray();
        var node = MappedModules.Headless.Value.Node.Products;

        // The length of a run and of the one that continues its save, in ticks of the fast world. The first ends where both worlds are due next.
        foreach (var (ticks, more) in new (ulong, ulong)[] { (1, 0), (2, 0), (7, 0), (300, 300) }) {
            (ulong Tick, Fingerprint State)[]? expected = null;
            foreach (var threadsFirst in new[] { true, false }) {
                var one = Run([ticks + more]);
                for (var i = 0; i < worlds.Length; i++) {
                    var due = ((ticks + more - 1) * worlds[i].Plan.Rate / FastRate) + 1;
                    Assert.Equal(due, one[i].Tick, $"ticks of `{worlds[i].World}` in a run of {ticks + more} (new threads run first: {threadsFirst})");
                }
                Assert.True((expected ??= one).SequenceEqual(one), $"equal runs of {ticks + more} ticks end in different states");
                if (more != 0) Assert.True(one.SequenceEqual(Run([ticks, more])), $"{ticks} ticks and {more} from their save end in another state than {ticks + more} at once");

                (ulong Tick, Fingerprint State)[] Run(ulong[] lengths) {
                    using var store = new StoreDirectory();
                    store.Put(made.Products);
                    foreach (var world in worlds) store.Put(world.Plan.Encode());
                    new InstallRecord {
                        Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = identities.Select(of => new InstallRecord.World(of)).ToArray()
                    }.Write(store.Path);
                    foreach (var length in lengths) {
                        var saved = InstallRecord.Of(store.Path).Worlds;
                        using var host = new NodeHost(Product, node, store: store) { NewThreadsRunFirst = threadsFirst };
                        host.Start(Boot([.. worlds.Select((w, i) => new BootWorld(identities[i], w.Plan.Hash, default) { Checkpoint = saved[i].Newer, Older = saved[i].Older })]) with { Ticks = length });
                        Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
                    }
                    return [.. InstallRecord.Of(store.Path).Worlds.Select(w => {
                        if (w.Newer.IsZero) return default;
                        var end = Checkpoint.Decode(store.Get(w.Newer));
                        return (end.Tick, end.State);
                    })];
                }
            }
        }
    }
}
