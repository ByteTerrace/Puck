namespace Puck.Formats;

/// <summary>How a pass's colour meets what is there: instead of it, over it (the colour comes times its alpha already), or added to it.</summary>
public enum Blend : uint { None, Over, Add }

/// <summary>One draw: its shaders, its vertices, how many of it, and where in the present block what it shows begins, or <see cref="Nothing"/>.</summary>
public sealed record FramePass(Digest Vertex, Digest Fragment, uint Vertices, uint Instances, uint Shown) {
    /// <summary>Whether it is tested against the frame's depth, and writes its own where it does not blend.</summary>
    public bool Depth { get; init; }
    public Blend Blend { get; init; }
    public const uint Nothing = uint.MaxValue;
}

/// <summary>The frame program (spec/frame.md §4): the screen cleared, then each pass drawn over it in order.</summary>
public sealed record FrameProgram(Seq<float> Clear, Seq<FramePass> Passes) {
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x46, 0x52, 0x4D, 0x04];
    /// <summary>The GPU code target its shaders are for: 1, SPIR-V 1.6 for Vulkan 1.3.</summary>
    public uint Target { get; init; } = TargetProgram.SpirV;
    public const int MaxPasses = 16;

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).U32(Target).U32(Passes.Count);
        foreach (var c in Clear) {
            w.F32(c);
        }
        foreach (var p in Passes) {
            w.D(p.Vertex).D(p.Fragment).U32(p.Vertices).U32(p.Instances).U32(p.Shown).U32(p.Depth ? 1 : 0).U32((uint)p.Blend);
        }
        return w.ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    /// <summary>Reads and checks a frame program; <paramref name="presentSize"/> bounds what it shows when known.</summary>
    public static FrameProgram Decode(ReadOnlySpan<byte> bytes, uint? presentSize = null) {
        var r = new ByteReader(bytes, "FRM04", "frame program");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "FRM05", "magic is not PUCKFRM version 4; this is not a frame program, or it is from another composer");
        r.Position = 8;
        var codeTarget = r.U32("gpu code target");
        Require.That(codeTarget == TargetProgram.SpirV, "FRM06", $"pass 0: code target is {codeTarget}, which is not allowed: version 4 knows target 1 (SPIR-V 1.6 for Vulkan 1.3); recompose the plan");
        var np = r.U32("pass count");
        Require.That(np <= (uint)r.Remaining, "FRM04", $"frame program ends inside its passes: {np} do not fit; the bytes are truncated: fetch it again by hash");
        var clear = new[] { r.F32("clear"), r.F32("clear"), r.F32("clear"), r.F32("clear") };
        var passes = new List<FramePass>();
        for (var i = 0; i < np; i++) {
            var pass = new FramePass(r.D("vertex"), r.D("fragment"), r.U32("vertices"), r.U32("instances"), r.U32("shown"));
            var depth = r.U32("depth");
            Require.That(depth <= 1, "FRM06", $"pass {i}: depth is {depth}, which is not allowed: a pass is tested by depth or not, 1 or 0; recompose the plan");
            passes.Add(pass with { Depth = depth != 0, Blend = (Blend)r.U32("blend") });
        }
        r.End("FRM99");
        var program = new FrameProgram(clear, passes.ToArray()) { Target = codeTarget };
        program.Validate(presentSize);
        return program;
    }

    public void Validate(uint? presentSize = null) {
        Require.That(Passes.Count is > 0 and <= MaxPasses, "FRM06", $"pass 0: count is {Passes.Count}, which is not allowed: a frame has 1 to 16 passes; recompose the plan");
        for (var i = 0; i < Passes.Count; i++) {
            var p = Passes[i];
            void Field(bool ok, string field, object value, string why) =>
                Require.That(ok, "FRM06", $"pass {i}: {field} is {value}, which is not allowed: {why}; recompose the plan");
            Field(!p.Vertex.IsZero && !p.Fragment.IsZero, "stages", "zero", "a pass has a vertex and a fragment shader");
            Field(p.Vertices > 0, "vertices", p.Vertices, "a draw has at least one vertex");
            Field(p.Instances > 0, "instances", p.Instances, "a draw has at least one instance");
            Field(p.Shown == FramePass.Nothing || (p.Shown % 16 == 0 && p.Shown < (presentSize ?? uint.MaxValue)), "shown", p.Shown, "what it shows begins at a multiple of 16 in the present block");
            Field(p.Blend <= Blend.Add, "blend", (uint)p.Blend, "a pass blends not at all, over or by adding, 0 to 2");
        }
    }
}
