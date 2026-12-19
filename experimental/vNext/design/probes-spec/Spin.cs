using System.Buffers.Binary;
using Puck.Formats;
using Puck.Laws;
using Puck.Pir;
using static Puck.SpecProbe.Compare;

namespace Puck.SpecProbe;

// The expected bytes and hashes are direct evaluations of the equations in the specs.
// --write-vectors cannot update them along with the implementation.
static class Spin {
    [Law("probe/switch-spin")]
    static void Switch() {
        var before = Plan.Decode(Bytes("plan/slice"));
        var plan = Bytes("plan/slice-spin");
        var after = Plan.Decode(plan);
        var descriptors = new[] { "stick", "slice-world", "slice-shape", "slice-shape-spin" }
            .Select(file => LayoutDescriptor.Decode(Bytes($"layout/{file}"))).ToDictionary(d => d.Hash);
        LayoutDescriptor Lookup(Digest hash) => descriptors[hash];
        var old = Bytes("state/slice-tick1");
        Arena.CheckRestore(before, Lookup, old);
        var wire = Bytes("input/slice-spin");
        Assert.Bytes(Convert.FromHexString("02000000000000000187f821cb492da89c52b2ae88140688316fafbc25670044c7ee9062d36b6411fc0000010000000600018000400100000000000000"), wire, "switch + seat");
        var input = TickInput.Decode(wire);
        Assert.Equal(after.Hash, input.Switch!.Value, "switch selects B");
        input.Check(after, Lookup);
        Assert.Bytes(before.ArenaDigest.Bytes, plan.AsSpan(319, 32), "predecessor");
        Assert.Bytes(Convert.FromHexString("03000000010000000000000000000000060000000100000040000000400000001000000001000000500000005000000010000000"),
            plan.AsSpan(351, 52), "three copy instructions");
        var ops = after.MigrationFrom(before.ArenaDigest)!;
        Assert.Equal(Derive.Program(before, after, Lookup).Program, ops, "program in plan");
        var arena = Arena.Migrate(ops, old, after, Lookup, Slice.World, 2);
        Assert.Bytes(old, arena, "all 4096 bytes after migration, including zero spin");
        Assert.Equal(96, (int)after.Blocks[1].Offset + Lookup(after.Blocks[1].Layout).Locate("spin").Offset, "spin address");
        Assert.Equal(0, after.PrevCopies.Count, "prev copies");
        var seat = (int)after.Seats.Single().Offset;
        arena.AsSpan(seat, 6).Clear();
        input.Commands.Single().Bytes.CopyTo(arena, seat);

        // Run the unchanged part of the tick from hand.pir, with TickEnv outside the hashed arena.
        var env = arena.Length;
        var memory = new byte[env + 64];
        arena.CopyTo(memory, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(env), input.Tick);
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(env + 8), (ulong)env + 32);
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(env + 16), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(env + 24), after.Blocks[1].Reads[0]);
        Slice.World.Bytes.CopyTo(memory.AsSpan(env + 32));
        var module = Parser.Parse(File.ReadAllText(Path.Combine(Paths.Root, "design", "probes-spec", "hand.pir")));
        Verifier.Verify(module);
        new Interpreter(module, memory).Call("tick", [after.Blocks[1].Offset], [(ulong)env]);
        arena = memory[..env];
        var x = Fixed.FromSnorm16(BinaryPrimitives.ReadInt16LittleEndian(arena.AsSpan(seat)));
        var delta = Fixed.Mul(FixedType.Fixed, x, Fixed.Literal(FixedType.Fixed, "0.01"));
        BinaryPrimitives.WriteInt64LittleEndian(arena.AsSpan(96), delta); // spin starts at 0
        var expected = new byte[4096];
        Convert.FromHexString("018000400100").CopyTo(expected, 0);
        Convert.FromHexString("eb000000000000008300000000000000e5ffffffffffffff830000000000000071fdffffffffffff").CopyTo(expected, 64);
        Assert.Bytes(expected, arena, "every byte after the switch tick");
        Arena.CheckRestore(after, Lookup, arena);
        Assert.Bytes(Bytes("state/slice-tick1"), old, "migration did not mutate A");
        var block = Xxh3.Of(arena).ToString();
        Assert.Equal("2a51f234824e1b3432feee0e85b5efbb", block, "block hash");
        // Layout §9 written out: "puck.state.v2" and its zero, the world, tick 2, the sim plan, one block and its hash.
        var hashed = Convert.FromHexString("7075636b2e73746174652e763200" + Slice.World + "0200000000000000" + after.SimPlan + "01000000" + block);
        Assert.Equal(106, hashed.Length, "bytes under the state hash");
        Assert.Equal("e0d1ce95a77f72f3b3ba137b333cd24c", Xxh3.Of(hashed).ToString(), "state at 2, from its bytes");
        Assert.Equal("e0d1ce95a77f72f3b3ba137b333cd24c", StateHash.Compute(Slice.World, 2, after.SimPlan, arena).ToString(), "state at 2");
        var first = Chain.Next(Chain.Genesis(Slice.World, before.Hash), Slice.World, 0, 1, before.Hash, Bytes("input/slice-right"));
        Assert.Equal("1c9199b164c40693f833a09ab4d8255c185398e61030a6d7eb2cd3a4f1267364",
            Chain.Next(first, Slice.World, 0, 2, after.Hash, wire).ToString(), "chain at 2");
        Assert.Equal(before.PresentSchema, after.PresentSchema, "position schema");
        var copy = after.PresentFields.Single();
        Assert.Equal(new Copy(64, 0, 16), copy, "position field");
        var slot = new PresentSlot(2, 2, after.PresentSchema, 0, PresentSlot.PreviousValid, old[64..80], arena[64..80]).Encode();
        Assert.Bytes(expected.AsSpan(64, 16), slot.AsSpan(80), "current half");
    }
}
