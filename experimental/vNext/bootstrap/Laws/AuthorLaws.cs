using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static partial class FrontLaws {
    // Apply the edits in spec/author.md, then play the two speeds through the real launcher.
    public static void Crossing() {
        var guide = File.ReadAllText(Path.Combine(Paths.Root, "spec", "author.md")).ReplaceLineEndings("\n");
        var parts = guide.Split("```puck\n").Skip(1).Select(p => p[..p.IndexOf("```", StringComparison.Ordinal)]).ToArray();
        Assert.Equal(4, parts.Length, "ferry, pass, river and replacement tick");
        using var store = new StoreDirectory();
        var session = new Session();
        WorldProduct Compose(string ferry, bool river = false) {
            List<Source> sources = [new("ferry.puck", ferry)];
            if (river) sources.Add(new("river.puck", parts[2]));
            var c = session.Compile([.. sources], true);
            Assert.True(c.Succeeded, string.Join('\n', c.All));
            var world = c.Worlds.Single();
            session.Accept(world);
            store.Put(c.Products);
            store.Put(world.Plan.Encode());
            return world;
        }
        Compose(parts[0]);
        var drawn = parts[0].Replace("world slice", parts[1] + "\nworld slice", StringComparison.Ordinal);
        Compose(drawn);
        var shared = (drawn[..drawn.IndexOf("tick {", StringComparison.Ordinal)] + parts[3] + "\n" +
            drawn[drawn.IndexOf("pass paint", StringComparison.Ordinal)..]).Replace("module Ferry", "module Ferry\nimport River", StringComparison.Ordinal);
        var first = Compose(shared, true);
        var faster = Compose(shared.Replace("0.125", "0.25", StringComparison.Ordinal), true);
        var (node, product) = MappedModules.Headless.Value;
        store.Put(node.Products);
        StubLaws.Install(store.Path, product.Plan, first.Plan);
        var right = new ByteWriter().U16(32767).U16(0).U16(0).ToArray();
        var tape = new Recording(Slice.Of, Enumerable.Range(1, 4).Select(t => new TickInput((ulong)t, null,
            Seq<Route>.Empty, new[] { new Command(0, right) }, Seq<Sample>.Empty, Seq<Event>.Empty, Seq<Ack>.Empty)).ToArray());
        var id = Slice.World.ToString()[..8];
        var (lines, said) = StubLaws.Played(store.Path, id, [store.Save(tape.Encode()).ToString(), "--switch", "3", faster.Plan.Hash.ToString()]);
        var chain = Chain.Genesis(Slice.World, first.Plan.Hash);
        string[] positions = ["0.125", "0.25", "0.5", "0.75"];
        List<string> expected = [];
        foreach (var input in tape.Inputs) {
            var t = input.Tick;
            var world = t < 3 ? first : faster;
            var plan = world.Plan;
            var arena = Arena.Genesis(plan, d => world.Layouts[d], Slice.World);
            right.CopyTo(arena, (int)plan.Seats[0].Offset);
            var ferry = plan.Blocks[1];
            var x = (int)ferry.Offset + world.Layouts[ferry.Layout].Locate("x").Offset;
            BinaryPrimitives.WriteInt64LittleEndian(arena.AsSpan(x), Formats.Fixed.Literal(Kind.Fixed64, positions[t - 1]));
            var sealedInput = t == 3 ? input with { Switch = plan.Hash } : input;
            chain = Chain.Next(chain, Slice.World, 0, t, plan.Hash, sealedInput.Encode());
            expected.Add($"world slice {id}: tick {t} chain {chain} state {StateHash.Compute(Slice.World, t, plan.SimPlan, arena)}");
        }
        M2Replay.Same(expected, lines, said);
        Console.WriteLine($"Ferry positions: {string.Join(", ", positions)}");
    }
}
