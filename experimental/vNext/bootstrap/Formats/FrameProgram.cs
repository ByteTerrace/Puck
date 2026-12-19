namespace Puck.Formats;

public sealed record PushSource(uint Kind, uint To, uint Count, uint From, uint Interpolate) {
    public const uint Constant = 1, PresentFixed = 2, PresentFixed32 = 3, PresentRaw = 4;
}

/// <summary>One draw: its shaders, its vertices, and where its push block comes from.</summary>
public sealed record FramePass(Digest Vertex, Digest Fragment, Digest PushLayout, uint PushSize, uint Vertices, Seq<PushSource> Push);

/// <summary>The frame program (spec/frame.md §4): the screen cleared, then each pass drawn over it in order.</summary>
public sealed record FrameProgram(Seq<float> Clear, Seq<FramePass> Passes, byte[] Constants) {
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x46, 0x52, 0x4D, 0x02];
    /// <summary>The GPU code target its shaders are for: 1, SPIR-V 1.6 for Vulkan 1.3.</summary>
    public uint Target { get; init; } = TargetProgram.SpirV;
    public const int MaxPush = 128, MaxPasses = 16;

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).U32(Target).U32(Passes.Count).U32(Constants.Length);
        foreach (var c in Clear) {
            w.F32(c);
        }
        foreach (var p in Passes) {
            w.D(p.Vertex).D(p.Fragment).D(p.PushLayout).U32(p.PushSize).U32(p.Vertices).U32(p.Push.Count);
            foreach (var s in p.Push) {
                w.U32(s.Kind).U32(s.To).U32(s.Count).U32(s.From).U32(s.Interpolate);
            }
        }
        return w.Bytes(Constants).ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    /// <summary>Reads and checks a frame program; <paramref name="presentSize"/> bounds present-block reads when known.</summary>
    public static FrameProgram Decode(ReadOnlySpan<byte> bytes, uint? presentSize = null) {
        var r = new ByteReader(bytes, "FRM04", "frame program");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "FRM05", "magic is not PUCKFRM version 2; this is not a frame program, or it is from another composer");
        r.Position = 8;
        var codeTarget = r.U32("gpu code target");
        Require.That(codeTarget == TargetProgram.SpirV, "FRM06", $"pass 0: code target is {codeTarget}, which is not allowed: version 2 knows target 1 (SPIR-V 1.6 for Vulkan 1.3); recompose the plan");
        var np = r.U32("pass count");
        var nc = r.U32("constant bytes length");
        Require.That(np <= (uint)r.Remaining && nc <= (uint)r.Remaining, "FRM04", $"frame program ends inside its tables: {np} passes and {nc} constant bytes do not fit; the bytes are truncated: fetch it again by hash");
        var clear = new[] { r.F32("clear"), r.F32("clear"), r.F32("clear"), r.F32("clear") };
        var passes = new List<FramePass>();
        for (var i = 0; i < np; i++) {
            var (vertex, fragment, pushLayout) = (r.D("vertex"), r.D("fragment"), r.D("push layout"));
            var (pushSize, vertices, ns) = (r.U32("push size"), r.U32("vertices"), r.U32("push source count"));
            Require.That(ns <= (uint)r.Remaining, "FRM04", "frame program ends inside push sources; the bytes are truncated: fetch it again by hash");
            var push = new List<PushSource>();
            for (var k = 0; k < ns; k++) {
                push.Add(new PushSource(r.U32("source kind"), r.U32("source to"), r.U32("source count"), r.U32("source from"), r.U32("source interpolate")));
            }
            passes.Add(new FramePass(vertex, fragment, pushLayout, pushSize, vertices, push.ToArray()));
        }
        var constants = r.Bytes((int)nc, "constant bytes").ToArray();
        r.End("FRM99");
        var program = new FrameProgram(clear, passes.ToArray(), constants) { Target = codeTarget };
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
            Require.That(p.PushSize <= MaxPush, "FRM03", $"push block of {p.PushSize} bytes is over 128; move data to a uniform or storage buffer");
            Field(p.PushLayout.IsZero == (p.PushSize == 0), "push layout", p.PushLayout.IsZero ? "zero" : "set", "a push block has both a layout and a size, or neither");
            uint lastTo = 0;
            for (var k = 0; k < p.Push.Count; k++) {
                var s = p.Push[k];
                var width = s.Kind is PushSource.PresentFixed ? 8u : 4u;
                var (place, size) = s.Kind == PushSource.Constant ? ("constant bytes", (uint)Constants.Length) : ("present block", presentSize ?? uint.MaxValue);
                var ok = s.Kind is >= 1 and <= 4 && s.Count > 0 && (k == 0 || s.To > lastTo)
                    && (ulong)s.To + 4UL * s.Count <= p.PushSize
                    && (ulong)s.From + (ulong)width * s.Count <= size
                    && (s.Interpolate == 0 || (s.Interpolate == 1 && s.Kind is PushSource.PresentFixed or PushSource.PresentFixed32));
                Require.That(ok, "FRM07", $"pass {i}'s push source {k} reads {s.From}..{(ulong)s.From + (ulong)width * s.Count} of a {size}-byte {place} or writes past the push block; recompose the plan");
                lastTo = s.To;
            }
        }
    }
}
