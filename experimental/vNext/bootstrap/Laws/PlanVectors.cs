using Puck.Formats;

namespace Puck.Laws;

/// <summary>The plans the vectors name, built from the slice's models.</summary>
public static class Plans {
    public static Plan Slice { get; } = Puck.Laws.Slice.WorldPlan();
    public static Plan Constant { get; } = Puck.Laws.Slice.WorldPlan("image shape accel 0.006", predecessors: [Slice]);
    public static Plan Color { get; } = Puck.Laws.Slice.WorldPlan(frame: Puck.Laws.Slice.Frame(0.2f, 0.8f, 1f), predecessors: [Slice]);
    public static Plan Spin { get; } = MakeSpin();

    static Plan MakeSpin() {
        var bare = Puck.Laws.Slice.WorldPlan("image shape spin", Puck.Laws.Slice.ShapeWithSpin, predecessors: [Slice]);
        var derived = Derive.Program(Slice, bare, Puck.Laws.Slice.Layout);
        return Puck.Laws.Slice.WorldPlan("image shape spin", Puck.Laws.Slice.ShapeWithSpin,
            migrations: new[] { new MigrationEntry(Slice.ArenaDigest, derived.Program) }, predecessors: [Slice]);
    }

    /// <summary>The refused edit's plan (pos: vec2&lt;i32&gt;), which Derive refuses with LAY08.</summary>
    public static Plan IntPos { get; } = Puck.Laws.Slice.WorldPlan("image shape intpos", Puck.Laws.Slice.ShapeIntPos, predecessors: [Slice]);

    /// <summary>Two instances of the caller image bound to two different answer images: two code entries.</summary>
    public static Plan TwoBindings { get; } = MakeTwo();

    static Plan MakeTwo() {
        var answer2 = Images.Answer with { Text = [0xB8, 0x2B, 0x00, 0x00, 0x00, 0xC3] };
        var code = new[] {
            new CodeEntry(Images.Answer.Encode() is var a ? Digest.Of(a) : default, Seq<CodeSlot>.Empty),
            new CodeEntry(Digest.Of(answer2.Encode()), Seq<CodeSlot>.Empty),
            new CodeEntry(Digest.Of(Images.Caller.Encode()), new[] { new CodeSlot(0, 0) }),
            new CodeEntry(Digest.Of(Images.Caller.Encode()), new[] { new CodeSlot(1, 0) }),
        };
        var w = Puck.Laws.Slice.WorldBlock;
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, w.Hash, 0, (uint)w.Size, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("left", Seq<string>.Empty, Puck.Laws.Slice.Shape.Hash, 64, 32, 2, 0, Block.None, new uint[] { 0 }, Seq<uint>.Empty),
            new("right", Seq<string>.Empty, Puck.Laws.Slice.Shape.Hash, 128, 32, 3, 0, Block.None, new uint[] { 0 }, Seq<uint>.Empty),
        };
        var plan = Slice with { Family = "pair", Code = code, Blocks = blocks, Schedule = new uint[] { 1, 2 }, PresentSize = 0, PresentFields = Seq<Copy>.Empty, FramePrograms = Seq<TargetProgram>.Empty };
        return plan with { Budget = plan.Budget with { CpuNeed = Budgets.CpuNeed(plan, [], Puck.Laws.Slice.Layout) } };
    }

    static LType U(Scalar k) => LType.Of(k);
    static LType Digest32 => new ArrayType(U(Scalar.U8), 32);

    /// <summary>A port entry (spec/input.md §5): seq, length, a zero word, then max bytes (32 here).</summary>
    static StructType Entry => new(new Field("seq", U(Scalar.U64)), new Field("length", U(Scalar.U32)), new Field("zero", U(Scalar.U32)), new Field("bytes", new ArrayType(U(Scalar.U8), 32)));

    /// <summary>The zone's world block: the seat, then each port's state laid out as spec/input.md §5 gives it.</summary>
    public static LayoutDescriptor PortsWorldBlock { get; } = WithNextSeq(new(LayoutRule.State, new StructType(
        new Field("seat_pad", "pad", Puck.Laws.Slice.Stick, Seq<string>.Empty),
        new Field("port_arrivals", "arrivals", new StructType(new Field("source", Digest32), new Field("floor", U(Scalar.U64)), new Field("count", U(Scalar.U32)),
            new Field("zero", U(Scalar.U32)), new Field("entries", new ArrayType(Entry, 4))), Seq<string>.Empty),
        new Field("port_departures", "departures", new StructType(new Field("next_seq", U(Scalar.U64)), new Field("acked", U(Scalar.U64)), new Field("destination", Digest32),
            new Field("entries", new ArrayType(Entry, 4))), Seq<string>.Empty),
        new Field("port_visitor", "visitor", new StructType(new Field("sender", Digest32), new Field("sender_tick", U(Scalar.U64)), new Field("record", Puck.Laws.Slice.Stick)), Seq<string>.Empty))));

    /// <summary>The composer's default image for port states: an outbound port's next seq starts at 1 (spec/input.md §5).</summary>
    static LayoutDescriptor WithNextSeq(LayoutDescriptor d) {
        var image = (byte[])d.Defaults.Clone();
        image[d.Locate("port_departures/next_seq").Offset] = 1;
        return new LayoutDescriptor(d.Rule, d.Root, image);
    }

    /// <summary>A plan with every port kind and an export.</summary>
    public static LayoutDescriptor Position { get; } = new(LayoutRule.State,
        new StructType(new Field("pos", Puck.Laws.Slice.Shape.Locate("pos").Type)));
    public static Plan Ports { get; } = MakePorts();

    static Plan MakePorts() {
        var wb = PortsWorldBlock;
        int Off(string key) => wb.Locate(key).Offset;
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, wb.Hash, 0, (uint)wb.Size, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("shape", Seq<string>.Empty, Puck.Laws.Slice.Shape.Hash, 576, 32, 0, 0, Block.None, new uint[] { (uint)Off("port_visitor/record") }, new uint[] { (uint)Off("port_departures") }),
        };
        var stick = Puck.Laws.Slice.StickLayout.Hash;
        var plan = Slice with {
            Family = "zone",
            Blocks = blocks,
            Ports = new Port[] {
                new("arrivals", PortKind.EventIn, stick, (uint)Off("port_arrivals"), 4, 32, "player.departures"),
                new("departures", PortKind.EventOut, stick, (uint)Off("port_departures"), 4, 32, ""),
                new("visitor", PortKind.SampledIn, stick, (uint)Off("port_visitor"), 1, 6, "player.intent"),
            },
            Exports = new PlanExport[] { new("pos", ExportKind.Sampled, Position.Hash, 576, (uint)Position.Size) },
            PresentFields = new[] { new Copy(576, 0, 16) },
        };
        return plan with { Budget = plan.Budget with { CpuNeed = Budgets.CpuNeed(plan, [], Puck.Laws.Slice.Layout) } };
    }

    public static LayoutDescriptor NodeBlock { get; } = new(LayoutRule.State, new StructType(
        new Field("worlds", LType.Of(Scalar.U32)), new Field("generation", LType.Of(Scalar.U64))));

    /// <summary>A node plan per OS: they differ in 'os' and in the os module's image only.</summary>
    public static Plan Node(PlanOs os) {
        var code = new[] {
            new CodeEntry(Puck.Laws.Slice.StandIn(os == PlanOs.Windows ? "image os.win" : "image os.linux"), Seq<CodeSlot>.Empty),
            new CodeEntry(Puck.Laws.Slice.StandIn("image sched"), new[] { new CodeSlot(0, 0), CodeSlot.DataCell }),
        };
        var w = new LayoutDescriptor(LayoutRule.State, new StructType());
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, w.Hash, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("sched", Seq<string>.Empty, NodeBlock.Hash, 64, (uint)NodeBlock.Size, 1, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 0, 64 * 1024, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 16,
            MaxRetiring = 2,
            Pools = new NodePool[] { new("code", 16 << 20), new("gpu", 256 << 20), new("scratch", 4 << 20), new("staging", 32 << 20), new("worlds", 64 << 20) },
        };
        return new Plan(PlanKind.Node, os, "node", 60, 4096, 1, 0, code, blocks, new uint[] { 1 }, Seq<Copy>.Empty,
            Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget);
    }

    /// <summary>A plan by its vector's name (plan/<name>).</summary>
    public static Plan Named(string name) => name switch {
        "slice" => Slice, "slice-constant" => Constant, "slice-color" => Color, "slice-spin" => Spin,
        "two-bindings" => TwoBindings, "ports" => Ports, "node-win" => Node(PlanOs.Windows), "node-linux" => Node(PlanOs.Linux),
        _ => throw new KeyNotFoundException($"no plan vector named {name}"),
    };

    public static LayoutDescriptor Layouts(Digest hash) =>
        hash == Position.Hash ? Position : hash == PortsWorldBlock.Hash ? PortsWorldBlock : hash == NodeBlock.Hash ? NodeBlock
        : hash == new LayoutDescriptor(LayoutRule.State, new StructType()).Hash ? new LayoutDescriptor(LayoutRule.State, new StructType())
        : Puck.Laws.Slice.Layout(hash);
}

public static partial class VectorFiles {
    static IEnumerable<(string, string)> ReadPlan(byte[] bytes) {
        var p = Plan.Decode(bytes);
        Assert.Bytes(bytes, p.Encode(), "plan re-encoded");
        yield return V("kind", p.Kind.ToString().ToLowerInvariant());
        yield return V("os", p.Os.ToString().ToLowerInvariant());
        yield return V("family", p.Family);
        yield return V("sim-plan", p.SimPlan);
        yield return V("present-schema", p.PresentSchema);
        yield return V("arena-digest", p.ArenaDigest);
        yield return V("code", string.Join(' ', p.Code.Select(c => $"{string.Join('+', c.Images.Select(i => $"{i.Isa}:{i.Image.ToString()[..8]}"))}[{string.Join(',', c.Slots.Select(s => s.Target == CodeSlot.Cell ? "cell" : $"{s.Target}#{s.Ordinal}"))}]")));
        yield return V("blocks", string.Join(' ', p.Blocks.Select(b => $"{b.Key}@{b.Offset}+{b.Size}")));
        yield return V("migrations", string.Join(' ', p.Migrations.Select(m => $"{m.From.ToString()[..8]}:{string.Join(',', m.Program)}")));
        yield return V("cpu-need", p.Budget.CpuNeed);
    }

    static IEnumerable<(string, string)> ReadFrame(byte[] bytes) {
        var f = FrameProgram.Decode(bytes);
        Assert.Bytes(bytes, f.Encode(), "frame program re-encoded");
        yield return V("passes", f.Passes.Count);
        yield return V("push", string.Join(' ', f.Passes.SelectMany(p => p.Push).Select(s => $"{s.Kind}:{s.To}x{s.Count}<-{s.From}{(s.Interpolate == 1 ? "~" : "")}")));
        yield return V("constants", Convert.ToHexStringLower(f.Constants));
    }

    static partial void RegisterPlan() {
        Reader("plan", ReadPlan);
        Reader("frame", ReadFrame);
        Source(PlanVectors);
        Source(FrameVectors);
    }

    static IEnumerable<Vector> PlanVectors() {
        const string D = "plan";
        yield return Accepted(D, "slice", Plans.Slice.Encode(), "the slice's world plan: one seat (pad: Stick), one instance (shape at 64, tick ordinal 0, reading the seat), one present field (pos), the frame program of frame/slice", ReadPlan);
        yield return Accepted(D, "slice-constant", Plans.Constant.Encode(), "after the constant edit (accel 0.006): only shape's image differs; the arena digest is the slice's, so the switch carries state by identity", ReadPlan);
        yield return Accepted(D, "slice-color", Plans.Color.Encode(), "after the colour edit: only the frame program differs, so sim-plan equals the slice's and state hashes run on unchanged", ReadPlan);
        yield return Accepted(D, "slice-spin", Plans.Spin.Encode(), "after the field edit (spin: fixed added): a derived migration from the slice's arena digest copies the world block, pos and vel", ReadPlan);
        yield return Accepted(D, "two-bindings", Plans.TwoBindings.Encode(), "two instances of the caller image, bound to two different answer images: two code entries, two mapped bindings", ReadPlan);
        yield return Accepted(D, "ports", Plans.Ports.Encode(), "a zone with a sampled inbound port, an inbound and an outbound event port, and a sampled export", ReadPlan);
        yield return Accepted(D, "node-win", Plans.Node(PlanOs.Windows).Encode(), "a node plan for Windows: entry block sched, run ordinal 0, a data-cell slot, node pools", ReadPlan);
        yield return Accepted(D, "node-linux", Plans.Node(PlanOs.Linux).Encode(), "the node plan for Linux: os 2 and the os.linux image, nothing else differs", ReadPlan);

        var slice = Plans.Slice;
        yield return RefusedBytes(D, "refuse-truncated", slice.Encode()[..60], "PLN01", "the slice's plan cut inside its sim section", "only the first 60 bytes");
        yield return Refused(D, "refuse-magic", slice.Encode(), b => b[3] = 0, "PLN02", "a plan whose magic is damaged", "byte 3 is 00");
        yield return RefusedBytes(D, "refuse-kind", (slice with { Os = PlanOs.Windows }).Encode(), "PLN03", "a world plan that names an OS", "os is 1 in a world plan");
        yield return RefusedBytes(D, "refuse-rate", (slice with { Rate = 11 }).Encode(), "PLN04", "a rate of 11, which does not divide 50400", "rate 11");
        yield return RefusedBytes(D, "refuse-block", (slice with { Blocks = new[] { slice.Blocks[0], slice.Blocks[1] with { Offset = 60 } } }).Encode(), "PLN05", "shape's block at 60, not 64-aligned", "block 1's offset is 60");
        var two = Plans.TwoBindings;
        yield return RefusedBytes(D, "refuse-slot", (two with { Code = new[] { two.Code[0], two.Code[1], two.Code[2], new CodeEntry(two.Code[3].Image, new[] { new CodeSlot(9, 0) }) } }).Encode(), "PLN06", "a slot naming code entry 9 of 4", "code entry 3's slot 0 targets 9");
        yield return RefusedBytes(D, "refuse-cycle", (two with { Code = new[] { new CodeEntry(two.Code[0].Image, new[] { new CodeSlot(1, 0) }), new CodeEntry(two.Code[1].Image, new[] { new CodeSlot(0, 0) }), two.Code[2], two.Code[3] } }).Encode(), "PLN06", "code entries 0 and 1 import each other", "a two-entry import cycle");
        yield return RefusedBytes(D, "refuse-schedule", (two with { Schedule = new uint[] { 1, 1 } }).Encode(), "PLN07", "a schedule listing 'left' twice and 'right' never", "schedule [1, 1]");
        yield return RefusedBytes(D, "refuse-present", (slice with { PresentFields = new[] { new Copy(4090, 0, 16) } }).Encode(), "PLN08", "a present field reading past the arena", "present field from 4090, 16 bytes");
        var ports = Plans.Ports;
        yield return RefusedBytes(D, "refuse-unsorted", (ports with { Ports = new[] { ports.Ports[1], ports.Ports[0], ports.Ports[2] } }).Encode(), "PLN09", "ports out of key order", "departures before arrivals");
        yield return RefusedBytes(D, "refuse-sampled", (ports with { Ports = new[] { ports.Ports[0], ports.Ports[1], ports.Ports[2] with { Capacity = 2 } } }).Encode(), "PLN16", "a sampled port with capacity 2: a sampled port holds one record", "visitor's capacity is 2");
        var spin = Plans.Spin;
        var badOps = spin.Migrations[0].Program.Append(new MigrationOp.CopyBytes(0, 8190, 16)).ToArray();
        yield return RefusedBytes(D, "refuse-op", (spin with { Migrations = new[] { new MigrationEntry(spin.Migrations[0].From, badOps) } }).Encode(), "PLN11", "a migration op writing past the new arena", "a copy to 8190 of 16 bytes in a 4096-byte arena");
        yield return Refused(D, "refuse-reserved", slice.Encode(), b => b[28] = 1, "PLN99", "a plan with a reserved header byte set", "byte 28 is 1");
        yield return RefusedBytes(D, "refuse-trailing", [.. slice.Encode(), 0], "PLN99", "the slice's plan with one byte after its budget section", "one zero byte appended");
    }

    static IEnumerable<Vector> FrameVectors() {
        const string D = "frame";
        var frame = Puck.Laws.Slice.Frame();
        var bytes = frame.Encode();
        yield return Accepted(D, "slice", bytes, "the slice's draw pass: clear (0.05, 0.05, 0.08, 1) to the swapchain, 3 vertices, push at <- shown(pos) interpolated, size 0.1 and color (1, 0.6, 0.1, 1) from the constant bytes", ReadFrame);
        yield return Accepted(D, "slice-color", Puck.Laws.Slice.Frame(0.2f, 0.8f, 1f).Encode(), "the colour edit: the constant bytes change, nothing else", ReadFrame);
        var pass = frame.Passes[0];
        yield return RefusedBytes(D, "refuse-push-size", (frame with { Passes = new[] { pass with { PushSize = 136 } } }).Encode(), "FRM03", "a push block of 136 bytes", "push size 136");
        yield return RefusedBytes(D, "refuse-truncated", bytes[..30], "FRM04", "the slice's frame program cut inside its first pass", "only the first 30 bytes");
        yield return Refused(D, "refuse-magic", bytes, b => b[7] = 9, "FRM05", "a frame program of version 9", "byte 7 is 09");
        yield return RefusedBytes(D, "refuse-passes", (frame with { Passes = Enumerable.Repeat(pass, 17).ToArray() }).Encode(), "FRM06", "a frame of 17 passes", "the pass seventeen times");
        yield return RefusedBytes(D, "refuse-vertices", (frame with { Passes = new[] { pass with { Vertices = 0 } } }).Encode(), "FRM06", "a pass that draws nothing", "0 vertices");
        yield return RefusedBytes(D, "refuse-source", (frame with { Passes = new[] { pass with { Push = new[] { pass.Push[0], pass.Push[1], pass.Push[2] with { Count = 5 } } } } }).Encode(), "FRM07", "the colour source writing 5 floats from offset 16 of a 32-byte block", "push source 2's count is 5");
        yield return RefusedBytes(D, "refuse-trailing", [.. bytes, 1], "FRM99", "the slice's frame program with one byte after its constants", "one byte appended");
    }
}
