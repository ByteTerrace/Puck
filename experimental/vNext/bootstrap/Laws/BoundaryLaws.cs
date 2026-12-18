using Puck.Formats;

namespace Puck.Laws;

static class BoundaryLaws {
    [Law("restore/live-pool-padding")]
    static void PoolPadding() {
        var item = new StructType(new Field("a", LType.Of(Scalar.U8)), new Field("b", LType.Of(Scalar.U32)));
        var pool = new PoolType(item, 1);
        var layout = new LayoutDescriptor(LayoutRule.State, new StructType(new Field("pool", pool)));
        var bytes = layout.Defaults.ToArray();
        var offsets = Measure.Pool(pool, LayoutRule.State);
        bytes[0] = 1;
        bytes[offsets.Generations] = 1;
        Restore.Check(layout, bytes);
        bytes[offsets.Slots + 1] = 1;
        Assert.Refuses("LAY10", () => Restore.Check(layout, bytes), "nonzero padding inside a live pool slot");
    }

    [Law("layout/stream-starts-zero")]
    static void Stream() {
        var image = new byte[16];
        image[8] = 1;
        var root = new StructType(new Field("seed", new StreamType()));
        var bytes = LayoutDescriptor.EncodeUnchecked(LayoutRule.State, root, image);
        Assert.Refuses("LAY10", () => LayoutDescriptor.Decode(bytes), "streams must start zero before seeding");
    }

    [LawSource]
    static IEnumerable<Law> ResultTypes() {
        var z = new Pir.Value("z", Pir.PType.I32);
        var v = new Pir.Value("v", Pir.PType.Vec(Pir.Kind.I32, 2));
        var p = new Pir.Value("p", Pir.PType.Ptr);
        var bad = new Pir.Value("bad", Pir.PType.U32);
        var f = Pir.Parser.Parse("module test\nfn @test() -> () effect node { return }").Functions.Single();
        Pir.Instr[] operations = [
            new Pir.Unary(bad, Pir.UnaryOp.Neg, z), new Pir.Compare(bad, Pir.Cmp.Eq, z, z),
            new Pir.Clamp(bad, z, z, z), new Pir.Extract(bad, v, 1), new Pir.Insert(bad, v, 0, z),
            new Pir.Offset(bad, p, 4)
        ];
        foreach (var instr in operations) {
            var body = new Pir.Region(new[] { z, v, p }, new Pir.Instr[] { instr, new Pir.Return(Seq<Pir.Value>.Empty) });
            var test = f with { ParamBindings = new Pir.Binding?[3], Body = body };
            var m = new Pir.Module("test", Seq<Pir.PushBlock>.Empty, new[] { test });
            yield return new Law("pir/result-" + instr.GetType().Name, () =>
                Assert.Refuses("PIR04", () => Pir.Verifier.Verify(m), "wrong u32 result"));
        }
    }

    [Law("layout/no-invalid-default")]
    static void BadDefault() {
        var bytes = new byte[Slice.Shape.Size];
        bytes[7] = 128;
        var encoded = LayoutDescriptor.EncodeUnchecked(LayoutRule.State, Slice.Shape.Root, bytes);
        Assert.Refuses("LAY10", () => LayoutDescriptor.Decode(encoded), "the default starts the arena with fixed MIN");
    }

    [Law("report/one-ascii-line")]
    static void Reason() {
        var r = new Report(Slice.World, Slice.World, 1, Digest.Zero, Plans.Spin.Hash, false, 2, "missed deadline");
        var text = r.SigningInput().Replace("missed deadline", "missed\rdeadline", StringComparison.Ordinal);
        Assert.Refuses("INP12", () => Report.Decode(text + $"signature {Schemes.Signer} {Schemes.Unsigned(Schemes.SignerSignatureBytes)}\n"), "CR in reason");
    }

    [Law("plan/unsigned-sections")]
    static void SectionSizes() {
        var bytes = Plans.Slice.Encode();
        bytes.AsSpan(16, 4).Fill(255);
        Assert.Refuses("PLN01", () => Plan.Decode(bytes), "file does not contain 4294967295 sim bytes");
    }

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
