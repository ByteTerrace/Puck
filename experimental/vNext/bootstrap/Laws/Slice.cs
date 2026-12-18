using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The slice as models: the layouts, plan and inputs a compiler would produce for design/claude/core.md §9's world
/// (one shape steered by a stick). The vectors are made from these, so every piece checks against the same slice.
/// </summary>
public static class Slice {
    static LType S(Scalar s) => LType.Of(s);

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

    /// <summary>The slice's shape block keyed by numeric tags (pos#1, vel#2): the other spelling of identity.</summary>
    public static LayoutDescriptor ShapeTagged { get; } = new(LayoutRule.State, new StructType(
        new Field("1", "pos", new VecType(Scalar.Fixed, 2), Seq<string>.Empty),
        new Field("2", "vel", new VecType(Scalar.Fixed, 2), Seq<string>.Empty)));

    public const string Accel = "0.004";
    public const string Drag = "0.9";

    /// <summary>shape.tick on the reference evaluator: vel = vel × drag + dir × accel; pos = clamp(pos + vel, -1, 1).</summary>
    public static void Tick(Span<long> pos, Span<long> vel, short stickX, short stickY, string accel = Accel) {
        var f = FixedType.Fixed;
        var a = Fixed.Literal(f, accel);
        var d = Fixed.Literal(f, Drag);
        long[] dir = [Fixed.FromSnorm16(stickX), Fixed.FromSnorm16(stickY)];
        for (var i = 0; i < 2; i++) {
            vel[i] = Fixed.Add(f, Fixed.Mul(f, vel[i], d), Fixed.Mul(f, dir[i], a));
            pos[i] = Fixed.Clamp(f, Fixed.Add(f, pos[i], vel[i]), -Fixed.One, Fixed.One);
        }
    }
}
