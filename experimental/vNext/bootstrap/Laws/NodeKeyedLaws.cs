using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe partial class NodeLaws {
    /// <summary>
    /// Checks that a world which missed edits runs all of their migrations before it ticks or answers again. A box with a key sleeps while its family takes three edits. The second
    /// <c>migrate</c> reads what only the first one and a <c>begin</c> that came with it wrote. The third fails for the box that sleeps, and for no other one: when a question wakes the box, it
    /// stays as it was saved until the fourth edit takes the third one back. Each plan sets a bit of its own when it ticks or answers. At last a launch starts the shop from a save of three plans ago.
    /// </summary>
    public static void SleepsThroughEdits() {
        const string Sleeper = "1", Waker = "2";
        const int Box = 0;          // its place among the worlds of the boot record: `box` comes before `shop`
        const uint Rate = 10, Early = 5, Late = 7, WakesAt = 75 * Rate;      // The save that lets a box sleep comes after a minute.
        const int Failing = 3;      // the plan whose `migrate` does
        static uint Bit(int plan) => 1u << plan;
        static Source Boxes(int plan) => new("boxes.puck", $$"""
            module Boxes
            export state { paid: u32{{(plan == Failing ? " in 0..=1000000" : "")}} = 0 ticked: u32 = 0 answered: u32 = 0{{(plan >= 1 ? " doubled: u32 = 0" : "")}}{{(plan >= 2 ? " raised: u32 = 0" : "")}} }
            {{plan switch {
                1 => "migrate { doubled = wrap(old.paid * 2) }",
                2 => "migrate { raised = wrap(old.doubled + 1) }",
                Failing => $"migrate {{\n  var n: u32 = 0\n  while old.paid == {Early} and n < 9 bound 4 {{ n = wrap(n + 1) }}\n  paid = clamp(old.paid)\n}}",
                _ => "",
            }}}
            tick { ticked = ticked | {{Bit(plan)}} }
            /// Pays into the box of [id], and returns what is in it.
            export fn pay(own: &State, who: asker in 0..4, id: u32, sum: u32 in 0..100) -> u32 {
              own.paid = min(sat(own.paid + sum), 1000000)
              own.answered = own.answered | {{Bit(plan)}}
              return own.paid
            }
            world box by id for 2 seconds { rate {{Rate}} Boxes(){{(plan >= 1 ? " Bells()" : "")}} export pay = Boxes.pay budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        static Source Bells(int plan) => new("bells.puck", $"module Bells\nstate {{ rung: u32 = 0{(plan >= 2 ? " heard: u32 = 0" : "")} }}\nbegin {{ rung = 7 }}\n{(plan == 2 ? "migrate { heard = old.rung }\n" : "")}");
        static Source Shop(int plan) => new("shop.puck", $$"""
            module Shop
            import Boxes
            input payments: [Boxes.pay; 2]      // the first for the box that sleeps, the second for the one that stays awake
            state { ticks: u32 = 0 answers: u32 = 0 ticked: u32 = 0{{(plan >= 1 ? " kept: u32 = 0" : "")}}{{(plan >= 2 ? " more: u32 = 0" : "")}}{{(plan >= 3 ? " most: u32 = 0" : "")}} }
            {{plan switch { 1 => "migrate { kept = wrap(old.answers + 1) }", 2 => "migrate { more = wrap(old.kept * 3) }", 3 => "migrate { most = wrap(old.more + 1) }", _ => "" }}}
            tick {
              ticks = wrap(ticks + 1)
              ticked = ticked | {{Bit(plan)}}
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
        Compiled Compose(int boxes, int shop) {
            var c = session.Compile([Boxes(boxes), Bells(boxes), Shop(shop)], true);
            Assert.True(c.Succeeded, $"the worlds are refused:\n{string.Join('\n', c.Diagnostics)}");
            store.Put(c.Products);
            foreach (var w in c.Worlds) session.Accept(w);
            return c;
        }
        static Plan Of(Compiled c, string name) => c.Worlds.Single(w => w.World == name).Plan;
        var first = Compose(0, 0);
        Compiled[] edits = [Compose(1, 0), Compose(2, 0), Compose(Failing, 0), Compose(Failing + 1, 0)];
        Assert.True(edits.All(e => Of(e, "shop").Hash == Of(first, "shop").Hash), "an edit of the boxes gives the shop another plan");
        Identity[] of = [LocalPlayer.IdentityOf("box", "1"), LocalPlayer.IdentityOf("shop", "1")];
        new InstallRecord { Active = Digest.Of("the active stub"u8), Manifest = Release, Sequence = 1, Worlds = of.Select(x => new InstallRecord.World(x)).ToArray() }.Write(store.Path);
        // The file through which `puckc run` hands an edit to the node: a line for each family.
        void Give(Compiled c) => File.WriteAllText(Path.Combine(store.Path, "edit"), string.Concat(of.Select(x => $"{x.Family} {Of(c, x.Family).Hash}\n")));
        InstallRecord.World? Asleep() => InstallRecord.Of(store.Path).Worlds.SingleOrDefault(w => w.Of.Started && w.Asleep);

        InstallRecord.World? slept = null;
        Checkpoint? before = null;
        var (given, missed, stayed, end, second) = (0, false, false, ulong.MaxValue, 0UL);
        using (var host = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store, hearsFaults: true)) {
            Give(first);
            host.Between = () => {
                var tick = host.Number("worlds[1]/tick");
                if (tick >= Math.Min(end, WakesAt + (20 * Rate))) host.Quit();
                if (host.Now < second) return;
                second = host.Now + 1_000_000_000;
                if (given > Failing) return;
                if (missed) {
                    if (tick < WakesAt || !host.Log.Any(l => l.Contains(": it stays as it was saved", StringComparison.Ordinal))) return;
                    stayed = Asleep() == slept;
                    Give(edits[given++]);
                    end = tick + (3 * Rate);
                    return;
                }
                slept ??= Asleep();
                if (slept is null || (given > 0 && Running(host, Box) != Of(edits[given - 1], "box").Hash)) return;
                before ??= Checkpoint.Decode(store.Get(slept.Newer));      // The next save of the box can take this one away.
                if (given < Failing) Give(edits[given++]);
                else missed = Asleep() == slept;
            };
            host.Start(Boot([.. of.Select(x => new BootWorld(x, Of(first, x.Family).Hash, default))]) with { Follow = true });
            Assert.Equal(0u, host.Finish(), $"exit code of the node:\n{string.Join('\n', host.Log)}");
            var log = string.Join('\n', host.Log);
            Assert.True(missed, $"a box must sleep while its family takes {Failing} edits; {given} were given, and it {(slept is null ? "did not sleep" : "slept")}:\n{log}");
            Assert.True(stayed, $"a box must stay as it was saved when a `migrate` that it missed fails:\n{log}");
            Assert.True(log.Contains("its `migrate` failed: Boxes.migrate loop 1 reached its iteration limit", StringComparison.Ordinal), $"the log must say why the box does not wake:\n{log}");
            Assert.Equal(Of(first, "box").Hash, before!.Plan, "the plan that the box fell asleep on");
            var name = $"world box {slept!.Of.World.ToString()[..8]}: plan ";
            Assert.True(host.Log.Any(l => l.Contains($"{name}{Of(edits[^1], "box").Hash.ToString()[..8]} accepted {before.Tick + 1}", StringComparison.Ordinal)), $"the edits must be one switch, before tick {before.Tick + 1} of the box:\n{log}");
            var woken = InstallRecord.Of(store.Path).Worlds.Single(w => w.Of == slept.Of);
            Assert.Equal(Of(edits[^1], "box").Hash, Checkpoint.Decode(store.Get(woken.Newer)).Plan, $"the plan of the box that was woken:\n{log}");
            uint Has(string field) => SavedField(store, woken, edits[^1].Worlds.Single(w => w.World == "box"), field);
            Assert.Equal((Early + Late, 2 * Early, (2 * Early) + 1, 7u), (Has("Boxes.paid"), Has("Boxes.doubled"), Has("Boxes.raised"), Has("Bells.heard")), $"what was paid into the box, doubled by the first edit and raised by the second, and what the second one heard of a `begin` of the first:\n{log}");
            var own = Bit(0) | Bit(Failing + 1);
            Assert.Equal((own, own), (Has("Boxes.ticked"), Has("Boxes.answered")), $"the bits of the plans of the box that ticked and that answered:\n{log}");
            Assert.Equal(2u, SavedField(store, new Group([.. first.Worlds], []), "shop", "Shop.answers"), $"answers of the box, the second after it woke:\n{log}");
        }

        _ = Compose(Failing + 1, 1);
        _ = Compose(Failing + 1, 2);
        var last = Compose(Failing + 1, 3);
        Give(last);
        var saved = InstallRecord.Of(store.Path).Worlds.Where(w => !w.Asleep).ToArray();
        using var again = new NodeHost(Product, MappedModules.Headless.Value.Node.Products, store: store);
        again.Start(Boot([.. saved.Select(w => new BootWorld(w.Of, Of(last, w.Of.Family).Hash, default) { Checkpoint = w.Newer, Older = w.Older })]) with { Ticks = Rate });
        Assert.Equal(0u, again.Finish(), $"exit code of the second node:\n{string.Join('\n', again.Log)}");
        uint Holds(string field) => SavedField(store, new Group([.. last.Worlds], []), "shop", $"Shop.{field}");
        Assert.Equal((Bit(0) | Bit(3), 3u, 9u, 10u), (Holds("ticked"), Holds("kept"), Holds("more"), Holds("most")), $"the bits of the plans of the shop that ticked, and what three edits at once made of its answers:\n{string.Join('\n', again.Log)}");
        Console.WriteLine($"node/sleeps-through-edits: a box that fell asleep at tick {before!.Tick} took {edits.Length} edits at once, after one of them had failed, and a shop took 3 at its launch");
    }
}
