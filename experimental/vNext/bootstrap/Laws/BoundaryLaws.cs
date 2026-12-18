using Puck.Formats;

namespace Puck.Laws;

static class BoundaryLaws {
    [Law("frame/color-write-after-write")]
    static void Writes() {
        var f = Slice.Frame();
        var first = f.Passes[0] with { Target = 0 };
        var next = first with { Barriers = new[] { new FrameBarrier(0, Access.ColorWrite, Access.ColorWrite) } };
        var p = f with {
            Resources = new[] { new FrameResource(1, TexelFormat.Rgba8Unorm, 64, 64, 0, Usage.ColorTarget, 0) },
            Passes = new[] { first, next }
        };
        Assert.Bytes(p.Encode(), FrameProgram.Decode(p.Encode()).Encode(), "same access kind on two overlapping writes");
    }

    [Law("pir/ssa-use-type")]
    static void TypeOfUse() {
        var m = Pir.Parser.Parse("module a\nfn @f(%n: i32) -> (u32) effect pure { return %n }\n");
        var f = m.Functions.Single();
        var ret = new Pir.Return(new Pir.Value[] { new("n", Pir.PType.U32) });
        var forged = f with { Body = new Pir.Region(f.Params, new Pir.Instr[] { ret }) };
        Assert.Refuses("PIR04", () => Pir.Verifier.Verify(m with { Functions = new[] { forged } }), "i32 parameter reused as u32");
    }
    [LawSource]
    static IEnumerable<Law> PlansAtBoundary() {
        var p = Plans.Ports;
        var block = p.Blocks[1];
        var first = p.Blocks[0];
        var pair = Plans.TwoBindings;
        var left = pair.Blocks[1];
        var right = pair.Blocks[2];
        static Law Bad(string name, Plan plan, string code) => new("plan/refuse-" + name,
            () => Assert.Refuses(code, () => Plan.Decode(plan.Encode()), name));
        yield return Bad("world-offset", p with { Blocks = new[] { first with { Offset = 64 }, block with { Offset = 640 } } }, "PLN05");
        yield return Bad("world-entry", p with { EntryBlock = 1, RunOrdinal = 0 }, "PLN03");
        yield return Bad("node-entry", Plans.Node(PlanOs.Windows) with { EntryBlock = 9 }, "PLN03");
        yield return Bad("port-range", p with { Ports = new[] { p.Ports[0], p.Ports[1], p.Ports[2] with { Offset = 496 } } }, "PLN08");
        yield return Bad("port-capacity", p with { Ports = new[] { p.Ports[0] with { Capacity = uint.MaxValue }, p.Ports[1], p.Ports[2] } }, "PLN08");
        yield return Bad("export-range", p with { Exports = new[] { p.Exports[0] with { Offset = 4090 } } }, "PLN08");
        yield return Bad("duplicate-block", pair with { Blocks = new[] { pair.Blocks[0], left, right with { Key = left.Key } } }, "PLN09");
        yield return Bad("ambiguous-block", pair with { Blocks = new[] { pair.Blocks[0], left, right with { Was = new[] { left.Key } } } }, "PLN09");
        yield return Bad("read-before-writer", pair with { Blocks = new[] { pair.Blocks[0], left with { Reads = new[] { right.Offset } }, right } }, "PLN07");
    }

    [Law("plan/rename-history")]
    static void Rename() {
        var old = Slice.ShapeRenamed;
        var fields = old.Root.Fields.ToArray();
        fields[0] = fields[0] with { Was = Seq<string>.Empty };
        var next = new LayoutDescriptor(LayoutRule.State, new StructType(fields));
        Plan With(LayoutDescriptor d) => Plans.Slice with {
            Blocks = new[] { Plans.Slice.Blocks[0], Plans.Slice.Blocks[1] with { Layout = d.Hash } }
        };
        Assert.Refuses("LAY07", () => Derive.Program(With(old), With(next),
            h => h == next.Hash ? next : Slice.Layout(h)), "dropping 'from pos' breaks migration from the original shape");
    }

    [Law("plan/migration-read-bounds")]
    static void Reads() {
        var old = Arena.Defaults(Plans.Slice, Slice.Layout);
        Seq<MigrationOp> program = new MigrationOp[] { new MigrationOp.Shrink(4092, 8, 4) };
        Assert.Refuses("PLN11", () => Arena.Migrate(program, old, Plans.Spin, Slice.Layout, Slice.World, 2), "truncated occupancy word");
    }

    [Law("input/sequence-wrap")]
    static void Sequence() {
        var t = TickInput.Empty(1) with { Events = new[] { new Event(0, Slice.World, 0, [1]) } };
        Assert.Refuses("INP08", () => t.Check(Plans.Ports, Plans.Layouts, _ => new EventState(Slice.World, ulong.MaxValue, 0)), "seq 0 is empty");
    }

    [Law("chain/mismatched-tick")]
    static void ChainTick() {
        var plan = Plans.Slice.Hash;
        Assert.Refuses("INP11", () => Chain.Next(Chain.Genesis(Slice.World, plan), Slice.World, 0, 1, plan,
            TickInput.Empty(2).Encode()), "chain prefix tick 1 but TickInput tick 2");
    }

    [Law("source/duplicate-path")]
    static void DuplicatePath() {
        Assert.Refuses("PLN99", () => BuildKey.Source([("a.pk", "a"u8.ToArray()), ("a.pk", "b"u8.ToArray())]), "duplicate path changes hash with input order");
    }
}
