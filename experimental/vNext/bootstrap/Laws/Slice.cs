using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The slice as models: the layouts, plan and inputs a compiler would produce for worlds/slice
/// (one shape steered by a stick). The vectors are made from these, so every piece checks against the same slice.
/// </summary>
public static class Slice {
    static LType S(Scalar s) => LType.Of(s);

    /// <summary>Enums and a set (spec/layout.md §4): one in a struct in an array, a signed one that defaults to -4, a retired value, and a number in state that no name has.</summary>
    public static LayoutDescriptor Named { get; } = MakeNamed();
    static LayoutDescriptor MakeNamed() {
        static EnumValue V(string key, Int128 number, params string[] was) => new(key, number, was);
        var phase = new EnumType(Scalar.U32, false, new[] { V("idle", 0), V("busy", 1, "working"), V("gone", 4000000000) }, new[] { V("lost", 2, "missing") });
        var error = new EnumType(Scalar.I16, false, new[] { V("out", -1000), V("refused", -4), V("none", 0) }, Seq<EnumValue>.Empty);
        var usage = new EnumType(Scalar.U64, true, new[] { V("read", 1), V("write", 2), V("last", 0x8000000000000000) }, Seq<EnumValue>.Empty);
        var root = new StructType(new Field("phase", phase), new Field("error", error), new Field("rows", new ArrayType(new StructType(new Field("small", S(Scalar.U8)), new Field("phase", phase)), 2)), new Field("usage", usage));
        var image = new byte[Measure.Of(root, LayoutRule.State).Size];
        BitConverter.GetBytes((short)-4).CopyTo(image, 4);
        BitConverter.GetBytes(77).CopyTo(image, 12);
        return new LayoutDescriptor(LayoutRule.State, root, image);
    }

    /// <summary>std.input's Stick: x and y as snorm16, then buttons (6 bytes, alignment 2).</summary>
    public static StructType Stick { get; } = new(
        new Field("x", S(Scalar.Snorm16)),
        new Field("y", S(Scalar.Snorm16)),
        new Field("buttons", S(Scalar.U16)));

    public static LayoutDescriptor StickLayout { get; } = new(LayoutRule.State, Stick);

    /// <summary>shape's state: pos and vel, each vec2&lt;fixed&gt; (32 bytes).</summary>
    public static LayoutDescriptor Shape { get; } = new(LayoutRule.State, new StructType(
        new Field("pos", new VecType(Scalar.Fixed, 2)),
        new Field("vel", new VecType(Scalar.Fixed, 2))));

    /// <summary>The world block the composer writes for the slice: the seat 'pad' (spec/layout.md §6).</summary>
    public static LayoutDescriptor WorldBlock { get; } = new(LayoutRule.State, new StructType(
        new Field("seat_pad", "pad", Stick, Seq<string>.Empty)));

    /// <summary>The draw pass's push block by the gpu rule: at (vec2&lt;f32&gt;), size (f32), color (vec4&lt;f32&gt;): 32 bytes.</summary>
    public static LayoutDescriptor Push { get; } = new(LayoutRule.Gpu, new StructType(
        new Field("at", new VecType(Scalar.F32, 2)),
        new Field("size", S(Scalar.F32)),
        new Field("color", new VecType(Scalar.F32, 4))));

    /// <summary>The layout edit 'add spin: fixed = 0': 40 bytes, derived.</summary>
    public static LayoutDescriptor ShapeWithSpin { get; } = new(LayoutRule.State, new StructType(
        new Field("pos", new VecType(Scalar.Fixed, 2)),
        new Field("vel", new VecType(Scalar.Fixed, 2)),
        new Field("spin", S(Scalar.Fixed))));

    /// <summary>The refused edit 'pos: vec2&lt;i32&gt;'.</summary>
    public static LayoutDescriptor ShapeIntPos { get; } = new(LayoutRule.State, new StructType(
        new Field("pos", new VecType(Scalar.I32, 2)),
        new Field("vel", new VecType(Scalar.Fixed, 2))));

    /// <summary>A block with every state kind: a pool, a handle into it, a stream, an array, a bool and a default.</summary>
    public static LayoutDescriptor Rich { get; } = MakeRich();

    static LayoutDescriptor MakeRich() {
        var person = new StructType(new Field("pos", new VecType(Scalar.Fixed, 2)), new Field("hp", S(Scalar.I32)));
        var root = new StructType(new Seq<Field>([
            new Field("count", S(Scalar.U32)),
            new Field("alive", S(Scalar.Bool)),
            new Field("people", new PoolType(person, 3)),
            new Field("target", new HandleType("people")),
            new Field("rng", new StreamType()),
            new Field("history", new ArrayType(S(Scalar.I16), 3)),
            new Field("speed", "speed", S(Scalar.Fixed), new Seq<string>(["velocity"])),
        ]), new Seq<string>(["old_score"]));
        var (size, _, _) = Measure.Struct(root, LayoutRule.State);
        var image = new byte[size];
        var probe = new LayoutDescriptor(LayoutRule.State, root, image);
        var (at, _) = probe.Locate("speed");
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(at), Fixed.Literal(FixedType.Fixed, "0.5"));
        var (alive, _) = probe.Locate("alive");
        image[alive] = 1;
        return new LayoutDescriptor(LayoutRule.State, root, image);
    }

    /// <summary>128-bit integers as a field, a vector and a pool's elements, each at a multiple of 16.</summary>
    public static LayoutDescriptor Wide { get; } = MakeWide();

    static LayoutDescriptor MakeWide() {
        var root = new StructType(new Field("on", S(Scalar.Bool)), new Field("total", S(Scalar.U128)), new Field("last", S(Scalar.I128)),
            new Field("pair", new VecType(Scalar.I128, 2)), new Field("odd", S(Scalar.U8)), new Field("sums", new PoolType(S(Scalar.U128), 2)));
        var image = new byte[Measure.Struct(root, LayoutRule.State).Size];
        image.AsSpan(new LayoutDescriptor(LayoutRule.State, root, image).Locate("last").Offset, 16).Fill(0xFF);
        return new LayoutDescriptor(LayoutRule.State, root, image);
    }

    /// <summary>The rename edit, form A's 'position: vec2 = (0, 0) from pos'.</summary>
    public static LayoutDescriptor ShapeRenamed { get; } = new(LayoutRule.State, new StructType(
        new Field("position", "position", new VecType(Scalar.Fixed, 2), new Seq<string>(["pos"])),
        new Field("vel", new VecType(Scalar.Fixed, 2))));

    /// <summary>Every layout the slice's vectors name, by hash.</summary>
    public static LayoutDescriptor Layout(Digest hash) =>
        Layouts.TryGetValue(hash, out var d) ? d : throw new KeyNotFoundException($"no slice layout {hash}");

    static readonly Dictionary<Digest, LayoutDescriptor> Layouts = new[] { StickLayout, Shape, WorldBlock, Push, ShapeWithSpin, ShapeIntPos, Rich, ShapeRenamed }
        .ToDictionary(d => d.Hash);

    /// <summary>Stand-in product names for what P1 and P2 will compile (a real image or SPIR-V replaces each).</summary>
    public static Digest StandIn(string what) => Digest.Of(System.Text.Encoding.ASCII.GetBytes($"puck-stand-in {what}"));

    static readonly float[] Clear = [0.05f, 0.05f, 0.08f, 1f];

    /// <summary>The draw pass's frame program: at from shown(pos), size 0.1 and the colour as constants.</summary>
    public static FrameProgram Frame(float r = 1f, float g = 0.6f, float b = 0.1f) {
        var constants = new ByteWriter().F32(0.1f).F32(r).F32(g).F32(b).F32(1f).ToArray();
        var pass = new FramePass(StandIn("spirv draw.vertex"), StandIn("spirv draw.fragment"), Push.Hash, (uint)Push.Size, 3, new PushSource[] {
            new(PushSource.PresentFixed, 0, 2, 0, 1),   // at = shown(pos), interpolated
            new(PushSource.Constant, 8, 1, 0, 0),       // size = 0.1
            new(PushSource.Constant, 16, 4, 4, 0),      // color
        });
        return new FrameProgram(Clear, new[] { pass }, constants);
    }

    /// <summary>
    /// The slice's draw in three passes over each other: green in the middle, blue over it up and to the right, then the slice's own where it is.
    /// </summary>
    public static FrameProgram Three(FrameProgram slice) {
        var constants = new ByteWriter();
        foreach (var x in new float[] { 0, 0, .5f, 0, 1, 0, 1, .25f, .25f, .5f, 0, 0, 1, 1 }) {
            constants.F32(x);
        }
        var (draw, start) = (slice.Passes[0], (uint)slice.Constants.Length);
        PushSource[] From(uint at) => [new(PushSource.Constant, 0, 2, at, 0), new(PushSource.Constant, 8, 1, at + 8, 0), new(PushSource.Constant, 16, 4, at + 12, 0)];
        return slice with { Passes = new[] { draw with { Push = From(start) }, draw with { Push = From(start + 28) }, draw }, Constants = [.. slice.Constants, .. constants.ToArray()] };
    }

    /// <summary>The declared budget; the composer fills the needs (spec/budget.md §3, §4).</summary>
    public static Budget SliceBudget { get; } = new(64 * 1024, 0, 1 << 20, 0, 40, 60, 256, 0,
        new TimeTarget[] { new("deck", 20_000, 1_000_000) });

    /// <summary>The slice's world plan; <paramref name="shapeImage"/> and <paramref name="frame"/> change with the edits.</summary>
    public static Plan WorldPlan(string shapeImage = "image shape", LayoutDescriptor? shape = null, FrameProgram? frame = null, Seq<MigrationEntry>? migrations = null, Plan[]? predecessors = null) {
        var plan = Compose(shapeImage, shape, frame, migrations);
        return plan with { Budget = plan.Budget with { CpuNeed = Budgets.CpuNeed(plan, predecessors ?? [], Layout) } };
    }

    static Plan Compose(string shapeImage, LayoutDescriptor? shape, FrameProgram? frame, Seq<MigrationEntry>? migrations) {
        shape ??= Shape;
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, WorldBlock.Hash, 0, (uint)WorldBlock.Size, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("shape", Seq<string>.Empty, shape.Hash, 64, (uint)shape.Size, 0, 0, Block.None, new uint[] { 0 }, Seq<uint>.Empty),
        };
        return new Plan(PlanKind.World, PlanOs.Any, "slice", 60, 4096, Block.None, Block.None,
            new[] { new CodeEntry(StandIn(shapeImage), Seq<CodeSlot>.Empty) }, blocks, new uint[] { 1 }, Seq<Copy>.Empty,
            new[] { new Seat("pad", StickLayout.Hash, 0) }, Seq<Port>.Empty, Seq<PlanExport>.Empty,
            migrations ?? Seq<MigrationEntry>.Empty, 16, new[] { new Copy(64, 0, 16) }, new[] { new TargetProgram(TargetProgram.SpirV, (frame ?? Frame()).Hash) }, SliceBudget);
    }

    /// <summary>A world id for the vectors: owner key 32 × 0x01, family 'slice', nonce zero (spec/input.md §1).</summary>
    public static Digest World { get; } = WorldId.Make(new Digest(Enumerable.Repeat((byte)1, 32).ToArray()), "slice", new byte[16]);

    public const string Accel = "0.004";
    public const string Drag = "0.9";

    /// <summary>
    /// shape.tick on the reference evaluator: vel = vel × drag + dir × accel - clamp(vel, -unit, unit), unit one raw step, so
    /// every speed comes to exactly 0 once the stick is still; pos = clamp(pos + vel, -1, 1).
    /// </summary>
    public static void Tick(Span<long> pos, Span<long> vel, short stickX, short stickY, string accel = Accel) {
        var f = FixedType.Fixed;
        var a = Fixed.Literal(f, accel);
        var d = Fixed.Literal(f, Drag);
        long[] dir = [Fixed.FromSnorm16(stickX), Fixed.FromSnorm16(stickY)];
        for (var i = 0; i < 2; i++) {
            vel[i] = Fixed.Sub(f, Fixed.Add(f, Fixed.Mul(f, vel[i], d), Fixed.Mul(f, dir[i], a)), Fixed.Clamp(f, vel[i], -1, 1));
            pos[i] = Fixed.Clamp(f, Fixed.Add(f, pos[i], vel[i]), -Fixed.One, Fixed.One);
        }
    }
}
