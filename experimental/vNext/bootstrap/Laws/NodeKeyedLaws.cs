using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>
    /// Checks that a world with a key that slept while its family took two edits goes through both when a question wakes it. The second `migrate` reads what only the first one
    /// writes, so neither edit alone leaves the same state. A second world of the family stays awake and takes each edit when it comes.
    /// </summary>
    public static void SleepsThroughEdits() {
        const string Sleeper = "1", Waker = "2";
        const int Box = 0;          // its place among the worlds of the boot record: `box` comes before `shop`
        const uint Rate = 10, Early = 5, Late = 7, WakesAt = 75 * Rate;      // The save that lets a box sleep comes after a minute.
        static string Text(string more, string migrate) => $$"""
            module Boxes
            export state { paid: u32 = 0{{more}} }
            {{migrate}}
            /// Pays into the box of [id], and returns what is in it.
            export fn pay(own: &State, who: asker in 0..4, id: u32, sum: u32 in 0..100) -> u32 {
              own.paid = sat(own.paid + sum)
              return own.paid
            }
            world box by id for 2 seconds { rate {{Rate}} Boxes() export pay = Boxes.pay budget { cpu 64 KiB, gpu 1 MiB } }
            """;
        var shop = new Source("shop.puck", $$"""
            module Shop
            import Boxes
            input payments: [Boxes.pay; 2]      // the first for the box that sleeps, the second for the one that stays awake
            state { ticks: u32 = 0 answers: u32 = 0 }
            tick {
              ticks = wrap(ticks + 1)
              if let _ = payments[0].answer { answers = wrap(answers + 1) }
              if ticks == 1 { let _ = payments[0].ask(id = {{Sleeper}}, sum = {{Early}}) }
              if ticks == {{WakesAt}} { let _ = payments[0].ask(id = {{Sleeper}}, sum = {{Late}}) }
              if not payments[1].waits { let _ = payments[1].ask(id = {{Waker}}, sum = 1) }
            }
            world shop {
              rate {{Rate}}
              port payments from box.pay
              Shop(payments = payments)
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        var session = new Session();
        using var store = new StoreDirectory();
        Compiled Compose(string more, string migrate) {
            var c = session.Compile([new Source("boxes.puck", Text(more, migrate)), shop], true);
            Assert.True(c.Succeeded, $"the boxes are refused:\n{string.Join('\n', c.Diagnostics)}");
            store.Put(c.Products);
            foreach (var w in c.Worlds) session.Accept(w);
            return c;
        }
        static Plan Of(Compiled c, string name) => c.Worlds.Single(w => w.World == name).Plan;
        var first = Compose("", "");
        Compiled[] edits = [
            Compose(" doubled: u32 = 0", "migrate { doubled = wrap(old.paid * 2) }"),
            Compose(" doubled: u32 = 0 raised: u32 = 0", "migrate { raised = wrap(old.doubled + 1) }"),
        ];
        Assert.True(edits.All(e => Of(e, "shop").Hash == Of(first, "shop").Hash), "an edit of the boxes gives the shop another plan");
        Identity[] of = [LocalPlayer.IdentityOf("box", "1"), LocalPlayer.IdentityOf("shop", "1")];
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = of.Select(x => new InstallRecord.World(x)).ToArray() }.Write(store.Path);

        using var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store);
        // The file through which `puckc run` hands an edit to the node: a line for each family.
        void Give(Compiled c) => File.WriteAllText(Path.Combine(store.Path, "edit"), string.Concat(of.Select(x => $"{x.Family} {Of(c, x.Family).Hash}\n")));
        Give(first);
        InstallRecord.World? Asleep() => InstallRecord.Of(store.Path).Worlds.SingleOrDefault(w => w.Of.Started && w.Asleep);
        InstallRecord.World? slept = null;
        Checkpoint? before = null;
        var (given, missed, second) = (0, false, 0UL);
        host.Between = () => {
            var tick = host.Number("worlds[1]/tick");
            if (tick >= WakesAt + (2 * Rate)) host.Quit();
            if (tick >= WakesAt || missed || host.Now < second) return;
            second = host.Now + 1_000_000_000;
            slept ??= Asleep();
            if (slept is null || (given > 0 && Running(host, Box) != Of(edits[given - 1], "box").Hash)) return;
            before ??= Checkpoint.Decode(store.Get(slept.Newer));      // The next save of the box can take this one away.
            if (given < edits.Length) Give(edits[given++]);
            else missed = Asleep() == slept;
        };
        host.Start(Boot([.. of.Select(x => new BootWorld(x, Of(first, x.Family).Hash, default))]) with { Follow = true });
        Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
        var log = string.Join('\n', host.Log);
        Assert.True(missed, $"a box must sleep while its family takes {edits.Length} edits; {given} were given, and it {(slept is null ? "did not sleep" : "slept")}:\n{log}");
        Assert.Equal(Of(first, "box").Hash, before!.Plan, "the plan that the box fell asleep on");
        var woken = InstallRecord.Of(store.Path).Worlds.Single(w => w.Of == slept!.Of);
        Assert.Equal(Of(edits[^1], "box").Hash, Checkpoint.Decode(store.Get(woken.Newer)).Plan, $"the plan of the box that was woken:\n{log}");
        uint Has(string field) => SavedField(store, woken, edits[^1].Worlds.Single(w => w.World == "box"), $"Boxes.{field}");
        Assert.Equal((Early + Late, 2 * Early, (2 * Early) + 1), (Has("paid"), Has("doubled"), Has("raised")), $"what was paid into the box, doubled by the first edit and raised by the second:\n{log}");
        Assert.Equal(2u, SavedField(store, new Group([.. first.Worlds], []), "shop", "Shop.answers"), $"answers of the box, the second after it woke:\n{log}");
        Console.WriteLine($"node/sleeps-through-edits: a box that fell asleep at tick {before.Tick} went through {edits.Length} edits when a question woke it");
    }
}
