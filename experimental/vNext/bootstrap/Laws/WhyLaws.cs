using System.Diagnostics;
using Puck.Formats;

namespace Puck.Laws;

public static class WhyLaws {
    static string World(string text) {
        var folder = Scratch.Fresh("why");
        File.WriteAllText(Path.Combine(folder, "case.puck"), text + "\n");
        return folder;
    }

    static string Ask(string folder, string field, int tick, params string[] options) => Query(0, folder, field, tick, options);

    static string Query(int status, string folder, string field, int tick, params string[] options) {
        using var process = Process.Start(new ProcessStartInfo("dotnet",
            [typeof(Compiler.Program).Assembly.Location, "why", folder, field, "--tick", tick.ToString(), .. options]) {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(status, process.ExitCode, errors.Result);
        return status == 0 ? output : errors.Result;
    }

    static void Includes(string output, params string[] expected) {
        foreach (var part in expected) Assert.True(output.Contains(part, StringComparison.Ordinal), $"Missing '{part}' in:\n{output}");
    }

    public static void Loops() {
        const string source = """
            module Moths
            struct Lamp { on: bool heat: u32 }
            state {
              glow: [Lamp; 2]
              outage: bool = false
              safe: u32 in 0..=256 = 0
            }
            begin { glow[1].heat = 11 }
            tick {
              if outage { for j in 0..2 { glow[j].heat = 0 } }
              glow[0].heat = 12
              safe = 0
              for i in 0..256 {
                let tile: u32 in 0..2 = if i < 68 then 0 else 1
                if glow[tile].heat >= 6 { safe += 1 }
              }
              outage = true
            }
            world shelter {
              rate 30
              Moths()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """;
        var game = World(source);
        Includes(Ask(game, "Moths.safe", 2), "Moths.safe = 68 (was 67, tick 2, i = 67)",
            "68 writes", "false 188 times", "12 >= 6 was true, i = 67", "case.puck:11");
        var reversed = World(source.Replace(">= 6 { safe", "< 6 { outage = true } else { safe", StringComparison.Ordinal));
        Includes(Ask(reversed, "Moths.safe", 2), "68 writes", "true 188 times", "12 < 6 was false, i = 67");
        Includes(Ask(game, "Moths.glow[1].heat", 2), "was 11", "j = 1", "case.puck:10", "outage = true");
        Includes(Ask(game, "Moths.glow[0].heat", 2), "was 0", "case.puck:11");
        Includes(Ask(game, "Moths.glow[1].on", 2), "never written");

        // A turn that writes nothing is no cause, whether the variable is a local or a field and however deep the loops are.
        foreach (var (before, add, after) in new[] { ("var c: u32 in 0..=120 = 0", "c += 1", "n = c"), ("n = 0", "n += 1", "") }) {
            var grid = World($$"""
                module Grid
                state { a: [[u32; 12]; 10] n: u32 in 0..=120 = 0 }
                begin { a[3][2] = 1 a[8][4] = 1 }
                tick {
                  {{before}}
                  for y in 0..10 {
                    for x in 0..12 {
                      if a[y][x] == 1 { {{add}} }
                    }
                  }
                  {{after}}
                }
                world grid { rate 30 Grid() budget { cpu 64 KiB, gpu 1 MiB } }
                """);
            var answer = Ask(grid, "Grid.n", 1);
            Includes(answer, "2 writes", "1 == 1 was true, y = 8, x = 4", "Grid.a[8][4] = 1", $"case.puck:5  {before}");
            Assert.True(!answer.Contains("was false", StringComparison.Ordinal) && !answer.Contains("at the start", StringComparison.Ordinal), answer);
        }
    }

    /// <summary>A number of 256 bits is one number in an answer, though the code reads, writes and returns its words one by one.</summary>
    public static void Wide() {
        var game = World("""
            module M
            state { low: i256 = -7 row: [u256; 3] = 9 last: u256 = 0 }
            fn halved(n: u256) -> u256 { return n / 2 }
            tick {
              low = wrap(low * 3)
              for i in 0..3 { row[i] = wrap(row[i] * row[i]) }
              let twice = wrap(row[1] * 2)
              last = halved(n = twice)
            }
            world m { rate 30 M() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        Includes(Ask(game, "M.low", 2), "M.low = -63 after tick 2", "M.low = -63 (was -21, tick 2)", "M.low was -21 from tick 1");
        // 9 to the power of 64 is taken modulo 2^256 only one tick later.
        var ninth = System.Numerics.BigInteger.Pow(9, 64);
        Includes(Ask(game, "M.row[1]", 6), $"M.row[1] = {ninth} (was {System.Numerics.BigInteger.Pow(9, 32)}, tick 6, i = 1)", $"M.row[1] was {System.Numerics.BigInteger.Pow(9, 32)} from tick 5");
        var last = Ask(game, "M.last", 6, "--deeper");
        Includes(last, $"halved returned {ninth}", $"= {2 * ninth}");
        Assert.True(!last.Contains(((ulong)(ninth & ulong.MaxValue)).ToString(), StringComparison.Ordinal), last);
    }

    public static void Nested() {
        const string inner = "for i in 0..2 { x[j] = wrap(x[j] + i + 1) }";
        void Check(string body, string helper = "") {
            var game = World($$"""
                module M
                state { x: [u32; 5] }
                {{helper}}
                tick { for j in 0..5 { if j != 3 { {{body}} } } }
                world m { rate 30 M() budget { cpu 64 KiB, gpu 1 MiB } }
                """);
            var answer = Ask(game, "M.x[0]", 1, "--dice", "1");
            Includes(answer, "M.x[0] = 3", "2 writes.", "0 != 3 was true, j = 0");
            Assert.True(!answer.Contains("3 != 3 was false", StringComparison.Ordinal), answer);
        }
        Check(inner);
        Check("for k in 0..1 { " + inner + " }");
        Check("for i in 0..4 { if i == 2 { break } x[j] = wrap(x[j] + i + 1) }");
        Check("fill(own = &state, j = j)",
            "fn fill(own: &State, j: u32 in 0..5) { for i in 0..2 { own.x[j] = wrap(own.x[j] + i + 1) } }");

        // Neither a value copied partway through a loop nor an indexed destination
        // can claim every later decision of the loop for itself.
        var game = World("""
            module M
            state { step: u32 = 0 copy: u32 = 0 bucket: [u32; 2] }
            tick {
              for j in 0..5 {
                if j != 3 {
                  step = wrap(step + 1)
                  bucket[j % 2] = wrap(bucket[j % 2] + 1)
                }
                if j == 1 { copy = step }
              }
            }
            world m { rate 30 M() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var copy = Ask(game, "M.copy", 1);
        Includes(copy, "M.copy = 2", "2 writes.", "1 != 3 was true");
        Assert.True(!copy.Contains("3 != 3 was false", StringComparison.Ordinal), copy);
        var bucket = Ask(game, "M.bucket[0]", 1);
        Includes(bucket, "M.bucket[0] = 3", "3 writes.", "4 != 3 was true");
        Assert.True(!bucket.Contains("3 != 3 was false", StringComparison.Ordinal), bucket);
    }

    public static void Rebound() {
        var game = World("""
            module Ball
            import Cushions
            state { v: fixed64x2 = (0, 0) }
            tick {
              v = Cushions.bounce(v = (0, from_raw(-2)), normal = (2, 1), restitution = 0)
            }
            world rebound {
              rate 60
              Ball()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        File.WriteAllText(Path.Combine(game, "cushions.puck"), """
            /// Rebounds.
            module Cushions
            import Vectors
            /// Turns `v` back at a surface with this normal, and never adds speed by rounding.
            export fn bounce(v: fixed64x2 in -64..=64, normal: fixed64x2, restitution: fixed64 in 0..=1) -> fixed64x2 {
              let n = Vectors.unit(v = normal) else { return v }
              if sum(n * v) >= 0 { return v }
              let w = v - n * ((1 + restitution) * sum(n * v))
              if sum(w * w) <= sum(v * v) { return w }
              let step = fixed64x2(from_raw(1))
              return w - clamp(w, -step, step)
            }

            """);
        Includes(Ask(game, "Ball.v", 1, "--dice", "1", "--deeper"), "case.puck:5", "raw (0, -1)", "cushions.puck:11",
            "cushions.puck:9", "5 <= 4 was false", "cushions.puck:8", "raw (1, -2)");
    }

    public static void Against() {
        const string source = """
            module Door
            random toss
            state { age: u32 = 0 coins: u32 = 0 face: u32 = 0 }
            tick {
              age = sat(age + 1)
              coins = 7
              if age == 2 { coins = 8 }
              face = next_random(toss)
            }
            world hall {
              rate 30
              Door()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """;
        var game = World(source);
        var edited = World(source.Replace("coins = 8", "coins = 9", StringComparison.Ordinal));
        Includes(Ask(game, "Door.coins", 3, "--dice", "1", "--against", edited),
            "first difference at tick 2", "Door.coins = 8", "Door.coins = 9", "case.puck:7");
        Includes(Ask(game, "Door.coins", 3, "--dice", "1", "--against", "2"), "no difference through tick 3");
        var difference = Ask(game, "Door.face", 3, "--dice", "1", "--against", "2");
        Includes(difference, "first difference at tick 1", "case.puck:8");
        // Compare the explanation lowering with the ordinary interpreter used by --record.
        var made = new Compiler.Session().Compile([Compiler.Files.Read(game, Path.Combine(game, "case.puck"))], true);
        var world = made.Worlds.Single();
        var door = world.Plan.Blocks.Single(b => b.Key == "Door");
        var offset = (int)door.Offset + world.Layout(door.Layout).Locate("face").Offset;
        foreach (var dice in new[] { "1", "2" }) {
            var id = Compiler.LocalPlayer.IdentityOf(world.World, dice);
            var arena = Compiler.CallRecords.Played(made.Modules, world, id.World, 1).Arena;
            var face = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(arena.AsSpan(offset));
            Includes(difference, $"Door.face = {face} ");
        }
    }

    public static void Scoop() {
        string Setup(bool old) {
            var folder = Scratch.Fresh("why");
            foreach (var file in Directory.GetFiles(Path.Combine(Paths.Root, "worlds", "pinball"), "*.puck")) {
                var text = File.ReadAllText(file);
                if (Path.GetFileName(file) == "eclipse.puck") {
                    text = text.Replace("begin {", "begin {\n  manual = true\n  live = true\n  balls.add(Marble(ball = eject(right = false)))", StringComparison.Ordinal);
                    if (old) text = text.Replace("p = (sign * 10.25, -18), v = (sign * 0.16, 0.8)",
                        "p = (sign * 8, -20), v = (-sign * 0.48, 0.85)", StringComparison.Ordinal);
                }
                File.WriteAllText(Path.Combine(folder, Path.GetFileName(file)), text);
            }
            return folder;
        }
        Includes(Ask(Setup(true), "Eclipse.totals[0].scoops", 14, "--dice", "1", "--against", Setup(false)),
            "first difference at tick 14", "scoops = 1", "scoops = 0", "sat(t.scoops + 1)", "sunk = true",
            "at tick 1 in eject", "sign * 8, -20", "Field.roll returned sunk = true");
    }

    public static void Crossing() {
        var meadow = Path.Combine(Paths.Root, "worlds", "meadow");
        var folder = Scratch.Fresh("why");
        var tape = Path.Combine(folder, "west.inputs");
        // The fast sheep reach distance 4 on tick 134. The other strip takes number 4.
        var inputs = Enumerable.Range(1, 136).Select(i => TickInput.Empty((ulong)i)).ToArray();
        var west = new Identity(default, default, "west", new string('1', 32));
        var east = west with { Family = "east" };
        inputs[0] = inputs[0] with { Routes = new[] { new Route(0, east.World) } };
        inputs[^1] = inputs[^1] with { Replies = new[] { new Reply(0, 3, 134, [1, 1]) } };
        File.WriteAllBytes(tape, new Recording(west, inputs).Encode());
        Includes(Ask(meadow, "Meadow.flock[3]", 1, "--recording", tape), "mark = 4");
        Includes(Ask(meadow, "Meadow.flock[3].mark", 136, "--recording", tape), "Meadow.flock[3].mark = none");
        Includes(Ask(meadow, "Meadow.gone", 135, "--recording", tape), "Meadow.gone = 0");
        Includes(Ask(meadow, "Meadow.gone", 136, "--recording", tape),
            "Meadow.gone = 1", "answer from east.enter", "asked at tick 134", "received at tick 136");
    }

    public static void Decision() {
        var meadow = Path.Combine(Paths.Root, "worlds", "meadow");
        var east = new Identity(default, default, "east", new string('1', 32));
        var west = east with { Family = "west" };
        // The optional question begins with a tag. A Sheep has two fixed64s and then its mark.
        var question = new byte[32];
        question[0] = 1;
        question[8 + 2 * sizeof(long)] = 7;
        var input = TickInput.Empty(1) with {
            Joins = new[] { new Joined(0, 0, west.World, 3) },
            Questions = new[] { new Question(0, 0, 134, question) },
        };
        var tape = Path.Combine(Scratch.Fresh("why"), "east.inputs");
        File.WriteAllBytes(tape, new Recording(east, new[] { input }).Encode());
        Includes(Ask(meadow, "Meadow.flock[0].mark", 1, "--recording", tape, "--deeper"),
            "Meadow.flock[0].mark = 7", "own.flock.add(sheep)", $"question from world {west.World}", "at tick 134, decided at tick 1");
    }

    public static void Save() {
        var game = World("""
            module Door
            state { age: u32 = 0 price: u32 = 7 }
            tick { age = sat(age + 1) }
            world hall {
              rate 30
              Door()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        var product = new Compiler.Session().Compile([Compiler.Files.Read(game, Path.Combine(game, "case.puck"))], true).Worlds.Single();
        var plan = product.Plan;
        var identity = new Identity(default, default, "hall", new string('1', 32));
        var bytes = Arena.Genesis(plan, product.Layout);
        bytes[plan.Blocks.Single(b => b.Key == "Door").Offset] = 9;
        var store = Path.Combine(game, "run", "hall");
        var saves = Directory.CreateDirectory(Path.Combine(store, "saves")).FullName;
        Digest SaveBytes(byte[] content) {
            var digest = Digest.Of(content);
            File.WriteAllBytes(Path.Combine(saves, digest.ToString()), content);
            return digest;
        }
        var snapshot = SaveBytes(PlaySnapshot.Encode(identity.World, 9, bytes));
        var state = StateHash.Compute(identity.World, 9, plan.SimPlan, bytes);
        var head = SaveBytes(new Checkpoint(identity, 0, 9, default, plan.Hash, state, snapshot).Encode());
        new InstallRecord { Worlds = new[] { new InstallRecord.World(identity, head) } }.Write(store);
        Includes(Ask(game, "Door.price", 10, "--out", game), "already in the save at tick 9");
        Includes(Ask(game, "Door.age", 10, "--out", game), "Door.age = 10", "was 9 in the save at tick 9");
    }

    public static void Lanes() {
        var game = World("""
            module Pair
            state {
              v: fixed64x2 = (0, 0)
              age: u32 = 0
              height: fixed64 = 0
            }
            tick {
              age = sat(age + 1)
              if age == 1 { v.y = 9 }
              if age == 2 { height = v.y }
            }
            world hall {
              rate 30
              Pair()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Pair.height", 2, "--dice", "1"), "Pair.v.y was 9", "from tick 1", "Pair.v.y = 9", "tick 1)");
        Includes(Ask(game, "Pair.v.x", 2, "--dice", "1"), "never written");
    }

    public static void Population() {
        var game = World("""
            module Grove
            struct Bird { at: u32 }
            state {
              flock: [Bird; ..=65]
              id: flock.Id
              age: u32 = 0
            }
            begin {
              let first = flock.add(Bird(at = 4)) else { return }
              id = first
            }
            tick {
              age = sat(age + 1)
              if age == 2 {
                flock.remove(id)
                flock.add(Bird(at = 88))
              }
              if age == 3 { flock.add(Bird(at = 12)) }
            }
            world grove {
              rate 60
              Grove()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Grove.flock.count", 3), "Grove.flock.count = 2", "at tick 3", "flock.add(Bird(at = 12))");
        Includes(Ask(game, "Grove.flock[id].at", 1), "Grove.flock[id].at = 4", "flock.add(Bird(at = 4))");
        Includes(Ask(game, "Grove.flock[id].at", 3), "none", "gone", "removed at tick 2", "flock.remove(id)");
        Includes(Ask(game, "Grove.flock[0:1].at", 2), "none", "removed at tick 2", "flock.remove(id)");
        Includes(Ask(game, "Grove.flock[0].at", 3), "Grove.flock[0].at = 88", "flock.add(Bird(at = 88))");
    }

    public static void Facts() {
        var game = World("""
            module Purse
            state { coins: u32 = 12 price: u32 = 7 balance: u32 = 0 }
            fn left(bag: u32, taken: u32) -> u32 where taken <= bag {
              return bag - taken
            }
            tick {
              if price <= coins { balance = left(bag = coins, taken = price) }
            }
            world shop {
              rate 60
              Purse()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Purse.balance", 1), "Purse.balance = 5", "return bag - taken", "case.puck:3",
            "where taken <= bag", "taken = 7", "bag = 12", "7 <= 12 was true");

        // Forward a block alongside another that changes a local. The generated adapter
        // has a dotted name, but both blocks and the fact belong to the same module.
        var handed = World("""
            module Purse
            state { balance: u32 = 0 }
            fn split(bag: u32, taken: u32, keep: fn(n: u32), pay: fn(n: u32)) where taken <= bag {
              keep(n = bag - taken)
              pay(n = taken)
            }
            fn settle(keep: fn(n: u32)) {
              var paid: u32 = 0
              split(bag = 12, taken = 7, keep = keep, pay = (n) { paid = n })
            }
            tick {
              var left: u32 = 0
              settle(keep = (n) { left = n })
              balance = left
            }
            world shop {
              rate 60
              Purse()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(handed, "Purse.balance", 1), "Purse.balance = 5", "case.puck:3", "where taken <= bag", "taken = 7", "bag = 12");
    }

    public static void Operands() {
        var port = World("""
            module Port
            struct Bag { slots: u32x2 }
            state { left: u32 = 0 gold: Bag = Bag(slots = (0, 0)) price: u32 = 6 }
            fn trade(bag: Bag, price: u32) -> u32 where price <= bag.slots.y {
              return bag.slots.y - price
            }
            tick {
              gold = Bag(slots = (2, 17))
              left = trade(bag = gold, price = price) else 0
            }
            world shop { rate 30 Port() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var answer = Ask(port, "Port.left", 1);
        Includes(answer, "Port.left = 11", "bag.slots.y = 17", "price = 6", "6 <= 17 was true");
        Assert.True(!answer.Contains("proved at compile time", StringComparison.Ordinal), answer);
    }

    public static void Closed() {
        var cards = World("""
            module Market
            struct Card { suit: u32 rank: u32 }
            state { paid: u32 = 0 offer: Card = Card(suit = 0, rank = 0) }
            fn trade(it: T, purse: u32, price: u32, take: fn(item: T) -> bool) -> u32 where T in any where price <= purse {
              if take(item = it) { return purse - price }
              return purse
            }
            tick {
              offer = Card(suit = 2, rank = 9)
              paid = trade(it = offer, purse = 17, price = 6, take = (item) { item.rank > 4 })
            }
            world shop { rate 30 Market() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        Includes(Ask(cards, "Market.paid", 1), "Market.paid = 11", "trade returned 11", "where price <= purse", "purse = 17", "price = 6");

        var nested = World("""
            module Market
            struct Card { suit: u32 rank: u32 }
            struct Offer { card: T price: u32 } where T in any
            state { paid: u32 = 0 offer: Card = Card(suit = 0, rank = 0) }
            fn trade(it: Offer(T), purse: u32) -> u32 where T in any where it.price <= purse {
              return purse - it.price
            }
            tick {
              offer = Card(suit = 2, rank = 9)
              paid = trade(it = Offer(card = offer, price = 6), purse = 17)
            }
            world shop { rate 30 Market() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        Includes(Ask(nested, "Market.paid", 1), "Market.paid = 11", "trade returned 11", "where it.price <= purse", "it.price = 6", "purse = 17");
    }

    public static void Scripts() {
        var lift = World("""
            module Lift
            state { age: u32 = 0 light: u32 = 0 floor: u32 = 0 }
            script ride(to: u32) {
              wait 2
              light = 1
              wait until age >= 5
              floor = to
            }
            begin { ride(to = 7) }
            tick { age = sat(age + 1) }
            pass lamps: compute(2) {
              kernel(n: element_index) -> u32 { max(shown(ride.ticks_left), u32(n)) }
            }
            world foyer { rate 30 Lift() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var floor = Ask(lift, "Lift.floor", 5);
        Includes(floor, "Lift.floor = 7", "wait until age >= 5", "since tick 3", "5 >= 5 was true", "tick 5", "to = 7");
        Assert.True(!floor.Contains("30064771075", StringComparison.Ordinal), floor); // tag and kept destination in one word
        Includes(Ask(lift, "Lift.light", 3), "wait 2", "since tick 1", "due at tick 3");
        Includes(Ask(lift, "Lift.ride", 4), "waiting", "since tick 3", "4 >= 5 was false", "Lift.age = 4");
        Includes(Ask(lift, "Lift.ride.ticks_left", 2), "Lift.ride.ticks_left = 1", "due at tick 3");
        Includes(Ask(lift, "Lift.ride.running", 5), "Lift.ride.running = false");

        var pair = World("""
            module Lifts
            struct Car { floor: u32 = 0 }
            state { cars: [Car; 2] }
            script ride(car: &Car, to: u32) {
              wait 0.5 seconds
              car.floor = to
              wait 2
              car.floor = 0
            }
            begin { cars[1].ride(to = 7) }
            world foyer { rate 30 Lifts() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        Includes(Ask(pair, "Lifts.cars[1].floor", 16), "Lifts.cars[1].floor = 7", "wait 0.5 seconds", "since tick 1", "due at tick 16");
        Includes(Ask(pair, "Lifts.cars[1].ride.ticks_left", 17), "ride.ticks_left = 1", "wait 2", "since tick 16", "due at tick 18");
        Includes(Ask(pair, "Lifts.cars[0].ride.running", 17), "ride.running = false", "never");
        var later = World(File.ReadAllText(Path.Combine(lift, "case.puck")).Replace("wait 2", "wait 3", StringComparison.Ordinal));
        Includes(Ask(lift, "Lift.ride.ticks_left", 4, "--against", later), "first difference at tick 1", "left = 2", "left = 3");
        Includes(Ask(lift, "Lift.ride.running", 4, "--against", later), "no difference through tick 4");
    }

    public static void Compute() {
        var lamps = World("""
            module Lamps
            state { glow: fixed64 = 0 }
            tick { glow = 2.5 }
            pass light: compute(3) {
              kernel(i: element_index) -> fixed64 { latest(glow) }
            }
            pass bloom: compute(3) {
              kernel(i: element_index) -> fixed64 { light[i] + 1 }
            }
            world lamps { rate 30 Lamps() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        Includes(Ask(lamps, "Lamps.glow", 1), "glow = 2.5");
        Includes(Query(1, lamps, "Lamps.bloom[0]", 1), "compute pass", "bloom", "case.puck:8", "frame", "tick");
        Includes(Query(1, lamps, "Lamps.light[1]", 1), "Lamps.glow", "case.puck:5");
    }

    public static void Resume() {
        var gate = World("""
            module Gate
            state { open: bool = false age: u32 = 0 }
            script knock() {
              if age == 1 {
                wait until age == 3
                open = true
              }
            }
            begin { knock() }
            tick { age = sat(age + 1) }
            world hall { rate 30 Gate() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var opened = Ask(gate, "Gate.open", 3);
        Includes(opened, "Gate.open = true", "3 == 3 was true", "age = 1 (was 0, tick 1)");
        Assert.True(!opened[..opened.IndexOf("3 == 3 was true", StringComparison.Ordinal)].Contains("age == 1", StringComparison.Ordinal), opened);

        var round = World("""
            module Lift
            state { floor: u32 = 0 }
            script ride() {
              for n in 0..3 {
                wait 2
                floor = n
              }
            }
            begin { ride() }
            world hall { rate 30 Lift() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var floor = Ask(round, "Lift.floor", 5);
        Includes(floor, "Lift.floor = 1", "n = 1", "since tick 3");
        Assert.True(!floor.Contains("begun =", StringComparison.Ordinal) && !floor.Contains("for n in 0..3 {  was false", StringComparison.Ordinal), floor);
    }

    public static void Scalar() {
        var game = World("""
            module Door
            state {
              age: u32 = 0
              coins: u32 = 0
              price: u32 = 0
              empty: u32 = 0
            }
            begin { price = 7 }
            fn advance(own: &State) { own.age = sat(own.age + 1) }
            tick {
              advance(own = &state)
              if age == 1 { coins = price }
              if age == 3 { coins = 7 }
            }
            world hall {
              rate 30
              Door()
              budget { cpu 64 KiB, gpu 1 MiB }
            }
            """);
        Includes(Ask(game, "Door.coins", 2, "--dice", "1"), "Door.coins = 7", "tick 1", "case.puck:12", "age == 1", "case.puck:8", "price = 7");
        Includes(Ask(game, "Door.coins", 4, "--dice", "1"), "last written at tick 3", "case.puck:13", "was 7");
        // Two values of tick 1 depend on one call. Its causes stand once.
        var ferry = World("""
            module Ferry
            state { x: u32 = 0 driving: bool = false }
            fn take(boat: u32) -> bool { return boat == 1 }
            begin { driving = take(boat = 1) }
            tick {
              if not driving { return }
              x = sat(x + 1)
            }
            world ferry { rate 30 Ferry() budget { cpu 64 KiB, gpu 1 MiB } }
            """);
        var crossed = Ask(ferry, "Ferry.x", 2, "--deeper");
        Includes(crossed, "Ferry.driving = true (was false, tick 1) (shown above)");
        Assert.Equal(1, crossed.Split("take returned true").Length - 1, crossed);
        Includes(Ask(game, "Door.empty", 2, "--dice", "1"), "never written");
    }

    /// <summary>A script that waits at a `wait until` that never holds is named at the end of a run, with the tick since which it waits; one
    /// whose condition comes to hold is not.</summary>
    public static void Waiting() {
        foreach (var (opens, named) in new[] { ("false", true), ("ticks >= 10", false) }) {
            var home = Scratch.Fresh("why-waiting");
            var (sources, output) = (Directory.CreateDirectory(Path.Combine(home, "gate")).FullName, Path.Combine(home, "out"));
            File.WriteAllText(Path.Combine(sources, "gate.puck"), $"module Gate\nstate {{ ticks: u32 = 0 open: bool = false }}\nscript pass() {{\n  wait until {opens}\n  open = true\n}}\nbegin {{ pass() }}\ntick {{ ticks = sat(ticks + 1) }}\n\nworld gate {{\n  rate 60\n  Gate()\n  budget {{ cpu 64 KiB, gpu 1 MiB }}\n}}\n");
            var ran = StubLaws.RunProgram("dotnet", Path.Combine(AppContext.BaseDirectory, "puckc.dll"), "run", sources, "--out", output, "--fresh", "--dice", "1", "--ticks", "700");
            var text = ran.Output.ReplaceLineEndings("\n");
            Assert.Equal(0, ran.Exit, $"exit code of `puckc run`:\n{text}");
            const string Told = "Gate.pass has waited at `until_";
            Assert.True(text.Contains(Told, StringComparison.Ordinal) == named && (!named || text.Contains("since tick 2, 698 ticks", StringComparison.Ordinal)), $"`wait until {opens}`: the run {(named ? "must" : "must not")} say `{Told}...`:\n{text}");
        }
        Console.WriteLine("why/waiting: a `wait until` that never holds is named at the end of a run, and one that holds is not");
    }

    /// <summary>
    /// Checks what an author is told when a world stops: <c>puckc run</c> and <c>puckc why</c> name the tick, the source line and the values, and an exception that the
    /// interpreter does not meet is called an error of puckc.
    /// </summary>
    public static void Stopped() {
        var home = Scratch.Fresh("why-stopped");
        var (sources, output) = (Directory.CreateDirectory(Path.Combine(home, "group")).FullName, Path.Combine(home, "out"));
        foreach (var s in NodeLaws.FaultGroup) File.WriteAllText(Path.Combine(sources, s.Path), s.Text);
        var ran = StubLaws.RunProgram("dotnet", Path.Combine(AppContext.BaseDirectory, "puckc.dll"), "run", sources, "--out", output, "--fresh", "--dice", "1", "--ticks", "200", "--headless");
        Assert.Equal(1, ran.Exit, $"exit code of `puckc run` after a world has stopped:\n{ran.Output}");
        var text = ran.Output.ReplaceLineEndings("\n");
        var code = NodeLaws.FaultGroup.Single(s => s.Path == "mill.puck").Text.Split('\n');
        var at = Array.FindIndex(code, l => l.Contains("while done < work", StringComparison.Ordinal));
        var line = $"  mill.puck:{at + 1}  {code[at].Trim().TrimEnd('{', ' ')}      done = 99, work = 100";
        const string Headline = "World `mill` stopped after tick 100. Tick 101 did not end: a loop in `Mill.tick` needs more iterations than its `bound` allows.";
        var told = $"{Headline}\n{line}\nThe other worlds go on without it. Change the code and run it again, and `mill` goes on from tick 100.\n";
        Assert.True(text.Contains(told, StringComparison.Ordinal), $"`puckc run` must say:\n{told}and says:\n{text}");
        Assert.True(text.Contains("door tick 200,", StringComparison.Ordinal) && text.Contains("shop tick 200,", StringComparison.Ordinal), $"`door` and `shop` must complete the run:\n{text}");

        List<string> said = [];
        Compiler.Why.SayStop(sources, said.Add, null, "mill", output);
        Assert.Equal($"{Headline}\n{line}", string.Join('\n', said), "`puckc why` without a field");

        // The same tick with four people at the door completes. An exception in it can come only from the machine code.
        var root = Path.Combine(output, "run", "door+mill+shop");
        var made = new Compiler.Session().Compile([.. Compiler.Files.Find([sources]).Select(p => Compiler.Files.Read(sources, p))], true);
        var (world, mill) = (made.Worlds.Single(w => w.World == "mill"), made.Modules["Mill"]);
        var stop = File.ReadLines(Path.Combine(root, "log.txt")).Select(Compiler.Why.Stopped.Read).Last(s => s is not null)!;
        var input = TickInput.Decode(File.ReadAllBytes(Path.Combine(root, "saves", stop.Input)));
        var fewer = (input with { Samples = input.Samples.Select(s => s with { Bytes = [4, 0, 0, 0] }).ToArray() }).Encode();
        File.WriteAllBytes(Path.Combine(root, "saves", Digest.Of(fewer).ToString()), fewer);
        var function = mill.Machine!.Functions.Single(f => f.Name == "tick");
        var wrong = Compiler.Why.Explained(made, world, root, stop with { Input = Digest.Of(fewer).ToString(), Cause = $"an access to memory at address 0x0000000000000008, which the process cannot use in this way, at byte {function.Offset} of image {mill.Image}" });
        Assert.True(wrong is ["World `mill` stopped after tick 100. Tick 101 did not end: an access to memory at address 0x0000000000000008, which the process cannot use in this way.", var place, var error]
            && place.StartsWith("  mill.puck:", StringComparison.Ordinal) && error.Contains("this is an error of puckc and not of your code", StringComparison.Ordinal), $"an exception that the interpreter does not meet:\n{string.Join('\n', wrong)}");
        Console.WriteLine($"why/stopped: {line.Trim()}");
    }
}
