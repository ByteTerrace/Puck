namespace Puck.Formats;

/// <summary>Selects how a fragment pass blends onto the color target (none, premultiplied alpha over, or additive).</summary>
public enum Blend : uint { None, Over, Add }

/// <summary>Defines one draw pass: vertex and fragment shader digests, vertex and instance counts, and present-block offset (or <see cref="Nothing"/>).</summary>
public sealed record FramePass(Digest Vertex, Digest Fragment, uint Vertices, uint Instances, uint Shown) {
    /// <summary>Gets whether the pass depth-tests against the frame depth buffer (and writes depth when blending is <see cref="Blend.None"/>).</summary>
    public bool Depth { get; init; }
    public Blend Blend { get; init; }
    public const int Group = 64;
    public bool Computes => Fragment.IsZero;
    public const uint Nothing = uint.MaxValue;
}

/// <summary>Represents a frame program v4: clear color followed by ordered draw passes.</summary>
public sealed record FrameProgram(Seq<float> Clear, Seq<FramePass> Passes) {
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x46, 0x52, 0x4D, 0x04];
    /// <summary>Gets the GPU code target identifier (<c>1</c> is SPIR-V 1.6 for Vulkan 1.3).</summary>
    public uint Target { get; init; } = TargetProgram.SpirV;
    public const int MaxPasses = 16;

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).U32(Target).U32(Passes.Count);
        foreach (var c in Clear) {
            w.F32(c);
        }
        foreach (var p in Passes) {
            w.D(p.Vertex).D(p.Fragment).U32(p.Vertices).U32(p.Instances).U32(p.Shown).U32(p.Computes ? 2 : p.Depth ? 1 : 0).U32((uint)p.Blend);
        }
        return w.ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    /// <summary>Decodes and validates a frame program; when <paramref name="presentSize"/> is given, validates pass <c>Shown</c> offsets against it.</summary>
    public static FrameProgram Decode(ReadOnlySpan<byte> bytes, uint? presentSize = null) {
        var r = new ByteReader(bytes, "FRM04", "frame program");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "FRM05", "Frame program header magic is not `PUCKFRM` version 4. Compose the plan again.");
        r.Position = 8;
        var codeTarget = r.U32("gpu code target");
        Require.That(codeTarget == TargetProgram.SpirV, "FRM06", $"Unsupported GPU code target {codeTarget}; version 4 expects target {TargetProgram.SpirV} (SPIR-V 1.6 for Vulkan 1.3). Compose the plan again.");
        var np = r.U32("pass count");
        Require.That(np <= (uint)r.Remaining, "FRM04", $"Invalid frame program pass count. {np} {(np == 1 ? "pass cannot" : "passes cannot")} fit in {r.Remaining} remaining {(r.Remaining == 1 ? "byte" : "bytes")}. Fetch the frame program again by content digest.");
        var clear = new[] { r.F32("clear"), r.F32("clear"), r.F32("clear"), r.F32("clear") };
        var passes = new List<FramePass>();
        for (var i = 0; i < np; i++) {
            var pass = new FramePass(r.D("vertex"), r.D("fragment"), r.U32("vertices"), r.U32("instances"), r.U32("shown"));
            var depth = r.U32("depth");
            Require.That(depth <= 2 && (depth == 2) == pass.Computes, "FRM06", $"Pass {i} mode {depth} does not match its shader stages. Compose the plan again.");
            passes.Add(pass with { Depth = depth == 1, Blend = (Blend)r.U32("blend") });
        }
        r.End("FRM99");
        var program = new FrameProgram(clear, passes.ToArray()) { Target = codeTarget };
        program.Validate(presentSize);
        return program;
    }

    public void Validate(uint? presentSize = null) {
        Require.That(Passes.Count is > 0 and <= MaxPasses, "FRM06", $"Frame program pass count is {Passes.Count}; expected 1..={MaxPasses}. Compose the plan again.");
        for (var i = 0; i < Passes.Count; i++) {
            var p = Passes[i];
            void Field(bool ok, string field, object value, string why) =>
                Require.That(ok, "FRM06", $"Pass {i} field `{field}` value {value} is invalid: {why}. Compose the plan again.");
            Field(!p.Vertex.IsZero, "stages", "zero", "missing vertex or kernel shader");
            if (p.Computes) {
                Field(p.Vertices <= 65535 * FramePass.Group && p.Instances is 1 or 2 or 3 or 4 or 6 or 8 && !p.Depth && p.Blend == Blend.None,
                    "kernel", p.Vertices, "invalid dispatch extent, element stride or graphics options");
            }
            Field(p.Vertices > 0, "vertices", p.Vertices, "expected at least one vertex");
            Field(p.Instances > 0, "instances", p.Instances, "expected at least one instance");
            Field(p.Shown == FramePass.Nothing || (p.Shown % 16 == 0 && p.Shown < (presentSize ?? uint.MaxValue)), "shown", p.Shown, "expected `0xffffffff` or a 16-byte aligned offset in the present block");
            Field(p.Blend <= Blend.Add, "blend", (uint)p.Blend, "expected `0` (replace), `1` (over) or `2` (add)");
        }
    }
}
