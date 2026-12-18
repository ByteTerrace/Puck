using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>spec/plan.md and spec/budget.md: the properties the slice's edits rely on.</summary>
public static class PlanLaws {
    [Law("plan/edits")]
    public static void Edits() {
        Assert.Equal(Plans.Slice.SimPlan, Plans.Color.SimPlan, "a colour edit leaves sim_plan unchanged");
        Assert.True(Plans.Slice.Hash != Plans.Color.Hash, "a colour edit changes the plan hash");
        Assert.True(Plans.Slice.SimPlan != Plans.Constant.SimPlan, "a constant edit (a new image) changes sim_plan");
        Assert.Equal(Plans.Slice.ArenaDigest, Plans.Constant.ArenaDigest, "a constant edit keeps the arena digest: state carries by identity");
        Assert.True(Plans.Slice.ArenaDigest != Plans.Spin.ArenaDigest, "the field edit changes the arena digest");
        var program = Plans.Spin.Migrations.Single().Program;
        Assert.Equal(3, program.Count, "the field edit's derived program: the world block, pos, vel");
        var refusal = Assert.Refuses("LAY08", () => Derive.Program(Plans.Slice, Plans.IntPos, Slice.Layout), "pos: vec2<fixed> to vec2<i32>");
        Assert.Equal("'shape/pos' changes from vec2<fixed> to vec2<i32>, which cannot be derived; keep the type, or add a migrate that assigns it", refusal.Text, "the refused edit's wording");
        var rng = new LayoutDescriptor(LayoutRule.State, new StructType(
            new Field("pos", new VecType(Scalar.Fixed, 2)), new Field("vel", new VecType(Scalar.Fixed, 2)), new Field("rng", new StreamType())));
        var withRng = Plans.Slice with { Blocks = new[] { Plans.Slice.Blocks[0], Plans.Slice.Blocks[1] with { Layout = rng.Hash, Size = (uint)rng.Size } } };
        var seeded = Derive.Program(Plans.Slice, withRng, d => d == rng.Hash ? rng : Slice.Layout(d));
        Assert.True(seeded.Program.Any(op => op is MigrationOp.Seed { Instance: "shape", Path: "rng", To: 96 }), "a stream added by an edit is seeded at its offset from its instance and path");
        var withMigrate = Plans.IntPos with { Blocks = new[] { Plans.IntPos.Blocks[0], Plans.IntPos.Blocks[1] with { Migrate = 1 } } };
        var authored = Derive.Program(Plans.Slice, withMigrate, Slice.Layout);
        Assert.True(authored.Program[^1] is MigrationOp.Call, "with an authored migrate, the program ends with its call");
    }

    [Law("plan/migration-from")]
    public static void MigrationFrom() {
        Assert.True(Plans.Constant.MigrationFrom(Plans.Slice.ArenaDigest) is null, "an equal arena digest carries by identity");
        Assert.Equal(3, Plans.Spin.MigrationFrom(Plans.Slice.ArenaDigest)!.Count, "the field edit runs its derived program");
        Assert.Refuses("PLN10", () => Plans.Spin.MigrationFrom(Plans.Ports.ArenaDigest), "a switch from an arena compose was not given");
    }

    [Law("plan/migrate-runs")]
    public static void MigrateRuns() {
        var old = Arena.Genesis(Plans.Slice, Slice.Layout, Slice.World);
        long[] pos = [0, 0], vel = [0, 0];
        Slice.Tick(pos, vel, 32767, 0);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(old.AsSpan(64), pos[0]);
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(old.AsSpan(80), vel[0]);
        var next = Arena.Migrate(Plans.Spin.Migrations[0].Program, old, Plans.Spin, Slice.Layout, Slice.World, 5000);
        Assert.Bytes(old.AsSpan(64, 32), next.AsSpan(64, 32), "pos and vel carried across the field edit");
        Assert.Bytes(new byte[8], next.AsSpan(96, 8), "spin starts at its default, 0");
    }

    [Law("plan/shrink-refuses")]
    public static void ShrinkRefuses() {
        var pool8 = new LayoutDescriptor(LayoutRule.State, new StructType(new Field("p", new PoolType(LType.Of(Scalar.U32), 8)), new Field("h", new HandleType("p"))));
        var pool4 = new LayoutDescriptor(LayoutRule.State, new StructType(new Field("p", new PoolType(LType.Of(Scalar.U32), 4)), new Field("h", new HandleType("p"))));
        LayoutDescriptor Look(Digest d) => d == pool8.Hash ? pool8 : d == pool4.Hash ? pool4 : Slice.Layout(d);
        Plan With(LayoutDescriptor d) => Plans.Slice with { Blocks = new[] { Plans.Slice.Blocks[0], Plans.Slice.Blocks[1] with { Layout = d.Hash, Size = (uint)d.Size } }, PresentFields = Seq<Copy>.Empty };
        var a = With(pool8);
        var b = With(pool4);
        var program = Derive.Program(a, b, Look).Program;
        Assert.True(program.Any(op => op is MigrationOp.Shrink) && program.Any(op => op is MigrationOp.NullHandles), "shrinking a pool checks liveness and zeroes handles past the new end");
        var arena = Arena.Defaults(a, Look);
        arena[64] = 0b0010_0001;                                   // slots 0 and 5 live
        var r = Assert.Refuses("PLN20", () => Arena.Migrate(program, arena, b, Look, Slice.World, 4120), "a shrink over a live slot");
        Assert.True(r.Text.Contains("slot 5 is live", StringComparison.Ordinal), $"the refusal names the live slot: {r.Text}");
        arena[64] = 0b0000_0001;                                   // only slot 0 live; handle (6, 1) is stale
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(arena.AsSpan(64 + Measure.Pool((PoolType)pool8.Locate("p").Type, LayoutRule.State).Size), 6);
        var next = Arena.Migrate(program, arena, b, Look, Slice.World, 4120);
        Assert.Bytes(new byte[8], next.AsSpan(64 + pool4.Locate("h").Offset, 8), "the stale handle into the dropped range is zeroed");
    }

    [Law("budget/need")]
    public static void Need() {
        Assert.Equal(8236UL, Budgets.CpuNeed(Plans.Slice, [], Slice.Layout), "the slice's cpu need, spec/budget.md §3");
        Assert.Equal(12780UL, Budgets.CpuNeed(Plans.Constant, [Plans.Slice], Slice.Layout), "after an edit, with the slice as predecessor");
        Assert.Equal(61UL, Budgets.MaxTickInput(Plans.Slice, Slice.Layout), "the slice's largest TickInput");
        var tight = Plans.Slice with { Budget = Plans.Slice.Budget with { CpuDeclared = 8000 } };
        Assert.Refuses("BUD01", () => Budgets.CheckCpu("slice", tight, [], Slice.Layout), "a cpu declaration under the need");
        Budgets.CheckCpu("slice", Plans.Slice, [], Slice.Layout);
    }
}

public static class SourceLaws {
    static byte[] Unescape(string s) => Encoding.ASCII.GetBytes(s.Replace("\\s", " ").Replace("\\n", "\n"));
    static Digest Text(string s) => Digest.Of(Encoding.ASCII.GetBytes(s));

    static Digest Files(string spec) => BuildKey.Source(spec.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(f => {
        var eq = f.IndexOf('=');
        return (f[..eq], Unescape(f[(eq + 1)..]));
    }));

    [Law("source/keys")]
    public static void Keys() {
        var seen = new List<string>();
        var n = 0;
        foreach (var raw in File.ReadAllLines(Path.Combine(Paths.Vectors, "source", "keys.txt"))) {
            var line = raw.Split('#')[0].Trim();
            if (line.Length == 0) {
                continue;
            }
            var eq = line.LastIndexOf(" = ", StringComparison.Ordinal);
            var lhs = line[..eq];
            var want = line[(eq + 3)..].Trim();
            if (want.StartsWith("refuse ", StringComparison.Ordinal)) {
                Assert.Refuses(want[7..], () => Files(lhs[7..]), lhs);
                continue;
            }
            string got;
            if (lhs.StartsWith("source ", StringComparison.Ordinal)) {
                got = Files(lhs[7..]).ToString();
            } else {
                var parts = lhs[6..].Split(" | ");
                var imports = parts[4].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => (p[..p.IndexOf(':')], Text(p[(p.IndexOf(':') + 1)..])));
                got = BuildKey.Of(Files(parts[0]), Text(parts[1]), parts[2], parts[3] == "-" ? "" : parts[3], imports).ToString();
            }
            Assert.Equal(want, got, $"source/keys.txt: {lhs}");
            seen.Add(got);
            n++;
        }
        Assert.True(n == 6 && seen[1] == seen[2] && seen[3] != seen[4] && seen[3] != seen[5], "file order does not matter; swapped imports and another compiler change the key");
    }
}

public static class BindingLaws {
    /// <summary>spec/image.md §5 step 3: two-bindings seals; a wrong ordinal, interface or signature is refused.</summary>
    [Law("image/bindings")]
    public static void Bindings() {
        var answer2 = Images.Answer with { Text = [0xB8, 0x2B, 0x00, 0x00, 0x00, 0xC3] };
        var other = Images.Answer with { Interface = Images.Interface("not answer") };
        var badSig = Images.Answer with { Exports = new[] { Images.Answer.Exports[0] with { Signature = Signature.Puck(AbiType.U64).Hash } } };
        var all = new[] { Images.Answer, answer2, Images.Caller, other, badSig }.ToDictionary(p => Digest.Of(p.Encode()));
        Pkm Look(Digest d) => all[d];
        var plan = Plans.TwoBindings;
        Binding.Check(plan, Look);
        Plan WithTarget(Pkm target, uint ordinal = 0) => plan with { Code = new[] { new CodeEntry(Digest.Of(target.Encode()), Seq<CodeSlot>.Empty), plan.Code[1], plan.Code[2] with { Slots = new[] { new CodeSlot(0, ordinal) } }, plan.Code[3] } };
        Assert.Refuses("PKM21", () => Binding.Check(WithTarget(Images.Answer, 1), Look), "a slot whose ordinal is not its import's");
        Assert.Refuses("PKM22", () => Binding.Check(WithTarget(other), Look), "a slot bound to an image of another interface");
        Assert.Refuses("PKM23", () => Binding.Check(WithTarget(badSig), Look), "a slot bound to an export of another signature");
    }
}
