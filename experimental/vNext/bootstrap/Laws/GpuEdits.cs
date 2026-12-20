using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

public static unsafe class GpuEdits {
    static WorldProduct World => Slices.First.Worlds.Single();

    static nint Region(GpuStandIn s) {
        var r = s.Room(64 + (3 * 128));
        Name(r, World.Plan.PresentSchema);
        return r;
    }
    static void Name(nint region, Digest schema) {
        for (var k = 0; k < 3; k++) schema.Bytes.CopyTo(new Span<byte>((void*)(region + 64 + (128 * k) + 16), 32));
    }

    // Publishes presentation slot for tick t with previous and current positions.
    static void Publish(nint region, ulong t) {
        var slot = region + 64 + (128 * (nint)(t % 3));
        (*(ulong*)slot, *(ulong*)(slot + 8), *(uint*)(slot + 52)) = (t, t, t > 1 ? 1u : 0);
        (*(long*)(slot + 64), *(long*)(slot + 72)) = ((long)(t - 1) * 655, -(long)(t - 1) * 327);
        (*(long*)(slot + 80), *(long*)(slot + 88)) = ((long)t * 655, -(long)t * 327);
        *(ulong*)region = (t << 2) | (t % 3);
    }
    // Replaces the frame program 40 times through Frames, verifying old Vulkan objects are freed and invalid
    // programs (missing shader, truncated bytes, absent object) log FRM10 once while keeping the previous program.
    public static void Edits() {
        using var s = new GpuStandIn();
        var slice = World.Frame!.Encode();
        var pass = World.Frame.Passes.Single();
        byte[] Shader(Digest name) => Slices.First.Products.Single(p => p.Key == name).Value;
        s.Serve(Shader(pass.Vertex));
        var fragment = Shader(pass.Fragment);
        var (schema, region, area) = (s.Room(World.Plan.PresentSchema.Bytes), Region(s), s.Room((int)s.Call("Frames", "room")));
        var type = GpuStandIn.Compiled.Modules["Frames"].Symbol!.Structs["Area"];
        var layout = new LayoutDescriptor(LayoutRule.State, (StructType)type.InMemory());
        var drawing = layout.Locate("drawing_number");
        Assert.Equal(8, Measure.Of(drawing.Type, LayoutRule.State).Size, "drawing_number field size in bytes");
        *(ulong*)(area + layout.Locate("os").Offset) = (1280UL << 32) | 720;
        Publish(region, 1);
        Assert.Equal(0L, s.Call("Frames", "open", s.Table, area, 0) & 0xFFFF, "Frames.open must succeed with Refusals.Why == 0");
        ulong Drawn(int scene, nint program) {
            // Match the presentation schema digest to the frame program digest.
            var named = Digest.Of(new ReadOnlySpan<byte>((void*)program, 32));
            Name(region, named);
            named.Bytes.CopyTo(new Span<byte>((void*)schema, 32));
            for (var f = 0; f < 6; f++) {
                s.Call("Frames", "frame", s.Table, area, scene, region, schema, program, 16, 60, 0);
                s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
            }
            return Volatile.Read(ref *(ulong*)(area + drawing.Offset));
        }
        nint Edited(int edit, bool served = true) {
            byte[] shader = [.. fragment, (byte)edit, 0, 0, 0];
            if (served) s.Serve(shader);
            var program = FrameProgram.Decode(slice);
            return s.Serve((program with { Passes = program.Passes.Select(p => p with { Fragment = Digest.Of(shader) }).ToArray() }).Encode());
        }
        var objects = 0;
        for (var edit = 1; edit <= 40; edit++) {
            Assert.Equal((ulong)edit, Drawn(edit, Edited(edit)), $"drawn scene after edit {edit}");
            objects = edit == 3 ? s.Objects : objects;
        }
        Assert.Equal(objects, s.Objects, "live Vulkan object count must stay constant between edit 3 and edit 40");
        Assert.Equal(40UL, Drawn(41, Edited(41, served: false)), "missing shader must keep edit 40 drawn");
        Assert.Equal(40UL, Drawn(42, s.Serve(slice[..40])), "truncated frame program must keep edit 40 drawn");
        Assert.Equal(40UL, Drawn(43, s.Room(Digest.Of("none"u8).Bytes)), "missing frame program must keep edit 40 drawn");
        foreach (var why in new[] { "a shader is missing, or the driver makes no pipeline of it", "its bytes are cut short", "the store does not have it" }) {
            Assert.Equal(1, s.Lines.Count(l => l.StartsWith("log FRM10: ", StringComparison.Ordinal) && l.Contains(why, StringComparison.Ordinal)), $"expected one FRM10 log containing '{why}'");
        }
        Assert.Equal(44UL, Drawn(44, Edited(44)), "valid edit 44 must resume drawing");
    }
}
