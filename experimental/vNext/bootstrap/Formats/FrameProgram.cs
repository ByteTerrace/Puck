namespace Puck.Formats;

public sealed record FrameResource(uint Kind, uint Format, uint MaxWidth, uint MaxHeight, ulong Bytes, uint Usage, uint AliasGroup);

public sealed record PushSource(uint Kind, uint To, uint Count, uint From, uint Interpolate) {
    public const uint Constant = 1, PresentFixed = 2, PresentFixed32 = 3, PresentRaw = 4;
}

/// <summary>Our texel formats (spec/frame.md §4); each executor maps them (Vulkan: VK_FORMAT_*).</summary>
public static class TexelFormat {
    public const uint Rgba8Unorm = 1, Rgba8Srgb = 2, Bgra8Srgb = 3, Rgba16Float = 4, R32Float = 5, Depth32Float = 6;
}

/// <summary>Our usage bits for a resource.</summary>
public static class Usage {
    public const uint ColorTarget = 1, Sampled = 2, Storage = 4, CopySource = 8, CopyTarget = 16, DepthTarget = 32;
}

/// <summary>How a pass touches a resource; barriers are pairs of these (spec/frame.md §4).</summary>
public static class Access {
    public const uint None = 0, ColorWrite = 1, SampledRead = 2, StorageRead = 3, StorageWrite = 4, CopyRead = 5, CopyWrite = 6, DepthWrite = 7, Present = 8;
    public const uint Last = Present;
}

/// <summary>A barrier between two accesses of one resource, in our terms; the executor derives stages and layouts.</summary>
public sealed record FrameBarrier(uint Resource, uint Before, uint After);

public sealed record FramePass(
    uint Kind, uint Target, uint Load, Seq<float> Clear,
    Digest Vertex, Digest Fragment, Digest Compute, Digest PushLayout, uint PushSize,
    uint Vertices, uint Instances, Seq<uint> Groups,
    Seq<PushSource> Push, Seq<FrameBarrier> Barriers) {
    public const uint Swapchain = 0xFFFFFFFF;
}

/// <summary>The frame program (spec/frame.md §4).</summary>
public sealed record FrameProgram(Seq<FrameResource> Resources, Seq<FramePass> Passes, byte[] Constants) {
    public static readonly byte[] Magic = [0x50, 0x55, 0x43, 0x4B, 0x46, 0x52, 0x4D, 0x01];
    /// <summary>The GPU code target its shaders are for: 1, SPIR-V 1.6 for Vulkan 1.3.</summary>
    public uint Target { get; init; } = TargetProgram.SpirV;
    public const int MaxPush = 128;

    public byte[] Encode() {
        var w = new ByteWriter().Bytes(Magic).U32(Target).U32(Resources.Count).U32(Passes.Count).U32(Constants.Length);
        foreach (var r in Resources) {
            w.U32(r.Kind).U32(r.Format).U32(r.MaxWidth).U32(r.MaxHeight).U64(r.Bytes).U32(r.Usage).U32(r.AliasGroup);
        }
        foreach (var p in Passes) {
            w.U32(p.Kind).U32(p.Target).U32(p.Load);
            foreach (var c in p.Clear) {
                w.F32(c);
            }
            w.D(p.Vertex).D(p.Fragment).D(p.Compute).D(p.PushLayout).U32(p.PushSize).U32(p.Vertices).U32(p.Instances);
            foreach (var g in p.Groups) {
                w.U32(g);
            }
            w.U32(p.Push.Count);
            foreach (var s in p.Push) {
                w.U32(s.Kind).U32(s.To).U32(s.Count).U32(s.From).U32(s.Interpolate);
            }
            w.U32(p.Barriers.Count);
            foreach (var b in p.Barriers) {
                w.U32(b.Resource).U32(b.Before).U32(b.After);
            }
        }
        return w.Bytes(Constants).ToArray();
    }

    public Digest Hash => Digest.Of(Encode());

    /// <summary>Reads and checks a frame program; <paramref name="presentSize"/> bounds present-block reads when known.</summary>
    public static FrameProgram Decode(ReadOnlySpan<byte> bytes, uint? presentSize = null) {
        var r = new ByteReader(bytes, "FRM04", "frame program");
        Require.That(bytes.Length >= 8 && bytes[..8].SequenceEqual(Magic), "FRM05", "magic is not PUCKFRM version 1; this is not a frame program, or it is from a newer composer");
        r.Position = 8;
        var codeTarget = r.U32("gpu code target");
        Require.That(codeTarget == TargetProgram.SpirV, "FRM06", $"pass 0: code target is {codeTarget}, which is not allowed: v1 knows target 1 (SPIR-V 1.6 for Vulkan 1.3); recompose the plan");
        var nr = r.U32("resource count");
        var np = r.U32("pass count");
        var nc = r.U32("constant bytes length");
        Require.That(nr <= (uint)r.Remaining && np <= (uint)r.Remaining && nc <= (uint)r.Remaining, "FRM04", $"frame program ends inside its tables: {nr} resources, {np} passes and {nc} constant bytes cannot fit; fetch it again by hash");
        var resources = new List<FrameResource>();
        for (var i = 0; i < nr; i++) {
            resources.Add(new FrameResource(r.U32("resource kind"), r.U32("resource format"), r.U32("max width"), r.U32("max height"), r.U64("buffer bytes"), r.U32("usage"), r.U32("alias group")));
        }
        var passes = new List<FramePass>();
        for (var i = 0; i < np; i++) {
            var kind = r.U32("pass kind");
            var target = r.U32("pass target");
            var load = r.U32("pass load");
            var clear = new[] { r.F32("clear"), r.F32("clear"), r.F32("clear"), r.F32("clear") };
            var vs = r.D("vertex");
            var fs = r.D("fragment");
            var cs = r.D("compute");
            var pushLayout = r.D("push layout");
            var pushSize = r.U32("push size");
            var vertices = r.U32("vertices");
            var instances = r.U32("instances");
            var groups = new[] { r.U32("groups"), r.U32("groups"), r.U32("groups") };
            var ns = r.U32("push source count");
            Require.That(ns <= (uint)r.Remaining, "FRM04", "frame program ends inside push sources; the bytes are truncated: fetch it again by hash");
            var push = new List<PushSource>();
            for (var k = 0; k < ns; k++) {
                push.Add(new PushSource(r.U32("source kind"), r.U32("source to"), r.U32("source count"), r.U32("source from"), r.U32("source interpolate")));
            }
            var nb = r.U32("barrier count");
            Require.That(nb <= (uint)r.Remaining, "FRM04", "frame program ends inside barriers; the bytes are truncated: fetch it again by hash");
            var barriers = new List<FrameBarrier>();
            for (var k = 0; k < nb; k++) {
                barriers.Add(new FrameBarrier(r.U32("barrier resource"), r.U32("access before"), r.U32("access after")));
            }
            passes.Add(new FramePass(kind, target, load, clear, vs, fs, cs, pushLayout, pushSize, vertices, instances, groups, push.ToArray(), barriers.ToArray()));
        }
        var constants = r.Bytes((int)nc, "constant bytes").ToArray();
        r.End("FRM99");
        var program = new FrameProgram(resources.ToArray(), passes.ToArray(), constants) { Target = codeTarget };
        program.Validate(presentSize);
        return program;
    }

    public void Validate(uint? presentSize = null) {
        for (var k = 0; k < Resources.Count; k++) {
            var res = Resources[k];
            var ok = res.Kind is 1 or 2 && (res.Kind == 2 ? res.Format == 0 && res.Bytes > 0 : res.Format is >= TexelFormat.Rgba8Unorm and <= TexelFormat.Depth32Float && res.MaxWidth > 0 && res.MaxHeight > 0 && res.Bytes == 0) && res.Usage != 0 && res.Usage < 64;
            Require.That(ok, "FRM06", $"pass 0: resource {k} is {res}, which is not allowed: an image has a format and extent, a buffer bytes, and each a usage; recompose the plan");
        }
        for (var i = 0; i < Passes.Count; i++) {
            var p = Passes[i];
            void Field(bool ok, string field, object value, string why) =>
                Require.That(ok, "FRM06", $"pass {i}: {field} is {value}, which is not allowed: {why}; recompose the plan");
            Field(p.Kind is 1 or 2, "kind", p.Kind, "passes are graphics (1) or compute (2)");
            Field(p.Target == FramePass.Swapchain || p.Target < Resources.Count, "target", p.Target, "a target is the swapchain or a resource");
            Field(p.Load <= 2, "load", p.Load, "load is clear (0), load (1) or don't care (2)");
            if (p.Kind == 1) {
                Field(!p.Vertex.IsZero && p.Compute.IsZero, "stages", "vertex/compute", "a graphics pass has a vertex shader and no compute shader");
                Field(p.Vertices > 0 && p.Instances > 0, "vertices", p.Vertices, "a draw has at least one vertex and one instance");
            } else {
                Field(!p.Compute.IsZero && p.Vertex.IsZero && p.Fragment.IsZero, "stages", "compute", "a compute pass has only a compute shader");
            }
            Require.That(p.PushSize <= MaxPush, "FRM03", $"push block of {p.PushSize} bytes is over 128; move data to a uniform or storage buffer");
            Field(p.PushLayout.IsZero == (p.PushSize == 0), "push layout", p.PushLayout.IsZero ? "zero" : "set", "a push block has both a layout and a size, or neither");
            foreach (var b in p.Barriers) {
                var repeatedWrite = b.Before is Access.ColorWrite or Access.StorageWrite or Access.CopyWrite or Access.DepthWrite;
                Field(b.Resource < Resources.Count && b.Before <= Access.Last && b.After <= Access.Last &&
                    (b.Before != b.After || repeatedWrite), "barrier", $"{b.Resource}:{b.Before}->{b.After}",
                    "a barrier names a resource and two accesses, which may be identical for consecutive writes");
            }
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
