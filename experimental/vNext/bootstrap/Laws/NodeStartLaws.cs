using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>The tick rates of the worlds of <see cref="StartsTogether"/>, in ticks per second.</summary>
    const uint FastRate = 60, SlowRate = 20, CounterRate = 7;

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

    /// <summary>A world that neither reads the others nor is read by them.</summary>
    static readonly string AloneSource = $$"""
        module Counter
        state { count: u32 = 0 }
        tick { count = wrap(count * 3 + 1) }
        world counter { rate {{CounterRate}} Counter() budget { cpu 64 KiB, gpu 1 MiB } }
        """;

    /// <summary>
    /// Checks that the worlds of a boot tick for the first time at one instant, whichever thread runs first, and that a run of a given number of ticks
    /// (<see cref="Boot.Ticks"/>) ends each world at the last instant within it. Runs that continue each other's saves end as one long run does: wherever the
    /// first ends, also if the node was closed there or could not play for a while.
    /// </summary>
    public static void StartsTogether() {
        var made = new Session().Compile([new Source("server.puck", ServerSource), new Source("client.puck", ClientSource), new Source("counter.puck", AloneSource)], true);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
        var worlds = new[] { "client", "counter", "server" }.Select(name => made.Worlds.Single(w => w.World == name)).ToArray();
        // A boot record lists its worlds in the order of their identities.
        var identities = worlds.Select((w, i) => new Identity(Release, default, w.World, new string((char)('1' + i), 32))).ToArray();
        var node = MappedModules.Headless.Value.Node.Products;
        const int client = 0, counter = 1;
        const ulong total = 601, stall = 3_000_000_000;

        foreach (var threadsFirst in new[] { true, false }) {
            foreach (var ticks in (ulong[])[1, 2, 7]) Whole(ticks);
            var whole = Whole(total);
            // The worlds are due together at the first cut, two of them at the second, and one alone at the others.
            foreach (var cut in (ulong[])[60, 300, 301, 302, 598]) Same($"a run of {cut} ticks and the rest", Played(new Part(cut), new Part(total - cut)));
            Same("four runs", Played(new Part(1), new Part(1), new Part(598), new Part(1)));
            foreach (var cut in (ulong[])[60, 301, 305]) {
                Same($"a node closed after tick {cut}, and the rest", Played(new Part(cut) { Closed = true }, new Part(total - cut)));
                Same($"a node that stalls and is closed after tick {cut}, and the rest", Played(new Part(cut) { Closed = true, Stalls = true }, new Part(total - cut)));
            }

            (ulong Tick, Fingerprint State)[] Whole(ulong ticks) {
                var (end, _) = Played(new Part(ticks));
                for (var i = 0; i < worlds.Length; i++) {
                    Assert.Equal(((ticks - 1) * worlds[i].Plan.Rate / FastRate) + 1, end[i].Tick, $"ticks of `{worlds[i].World}` in a run of {ticks} (new threads run first: {threadsFirst})");
                }
                Assert.True(end.SequenceEqual(Played(new Part(ticks)).End), $"equal runs of {ticks} ticks end in different states");
                return end;
            }

            void Same(string what, ((ulong Tick, Fingerprint State)[] End, IReadOnlyList<string> Log) parts) {
                for (var i = 0; i < worlds.Length; i++) {
                    Assert.True(whole[i] == parts.End[i], $"{what}: `{worlds[i].World}` ends at tick {parts.End[i].Tick} in state {parts.End[i].State}, and at tick {whole[i].Tick} in {whole[i].State} without a break");
                }
                Assert.True(!parts.Log.Any(OtherInstants), $"{what}: the node says that the saves are not of one instant");
            }

            // The counter goes on from the save before its last one.
            var apart = Played(new Part(100), new Part(100), new Part(50) { CounterBack = true });
            Assert.True(apart.Log.Any(OtherInstants), $"the node must say that the saves are not of one instant:\n{string.Join('\n', apart.Log)}");
            Assert.Equal(250UL, apart.End[client].Tick, "ticks of `client` after saves that are not of one instant");

            ((ulong Tick, Fingerprint State)[] End, IReadOnlyList<string> Log) Played(params Part[] parts) {
                using var store = new StoreDirectory();
                store.Put(made.Products);
                foreach (var world in worlds) store.Put(world.Plan.Encode());
                new InstallRecord {
                    Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = identities.Select(of => new InstallRecord.World(of)).ToArray()
                }.Write(store.Path);
                IReadOnlyList<string> log = [];
                foreach (var part in parts) {
                    if (part.CounterBack) {
                        var record = InstallRecord.Of(store.Path);
                        (record with { Worlds = record.Worlds.Select((w, i) => i == counter ? w with { Newer = w.Older, Older = default } : w).ToArray() }).Write(store.Path);
                    }
                    var saved = InstallRecord.Of(store.Path).Worlds;
                    using var host = new NodeHost(Product, node, store: store) { NewThreadsRunFirst = threadsFirst };
                    var stalls = part.Stalls;
                    if (part.Closed) {
                        host.Between = () => {
                            var tick = host.Number($"worlds[{client}]/tick");
                            if (stalls && tick >= part.Ticks / 2) {
                                stalls = false;
                                host.Delay(stall);
                            } else if (tick >= part.Ticks) {
                                host.Quit();
                            }
                        };
                    }
                    host.Start(Boot([.. worlds.Select((w, i) => new BootWorld(identities[i], w.Plan.Hash, default) { Checkpoint = saved[i].Newer, Older = saved[i].Older })]) with { Ticks = part.Closed ? 0 : part.Ticks });
                    Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
                    if (part.Closed) Assert.Equal(part.Ticks, host.Number($"worlds[{client}]/tick"), "the tick after which the node was closed");
                    log = host.Log;
                }
                return ([.. InstallRecord.Of(store.Path).Worlds.Select(w => {
                    if (w.Newer.IsZero) return default;
                    var end = Checkpoint.Decode(store.Get(w.Newer));
                    return (end.Tick, end.State);
                })], log);
            }
        }

        static bool OtherInstants(string line) => line.Contains("not of one instant", StringComparison.Ordinal);
    }

    /// <summary>One start of the node, which plays until the client has ticked so many times.</summary>
    sealed record Part(ulong Ticks) {
        /// <summary>Whether the node plays by the clock and is closed, instead of being told the number of ticks.</summary>
        public bool Closed { get; init; }
        /// <summary>Whether no thread runs for some seconds, half of the way.</summary>
        public bool Stalls { get; init; }
        public bool CounterBack { get; init; }
    }
}
