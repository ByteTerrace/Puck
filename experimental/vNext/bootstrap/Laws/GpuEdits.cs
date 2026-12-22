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
    // Check drawing_number after 40 replacements on the stand-in and compare live handle counts at edits 3 and 40.
    // Three bad edits must keep the program of scene 40 without its region, log FRM10 once per reason and allow edit 44. No pixels are read.
    // At last the passes take the times that the stand-in gives them.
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
        var (drawing, prepared) = (layout.Locate("drawing_number"), layout.Locate("drawing_made"));
        Assert.Equal(8, Measure.Of(drawing.Type, LayoutRule.State).Size, "drawing_number field size in bytes");
        *(ulong*)(area + layout.Locate("os").Offset) = (1280UL << 32) | 720;
        Publish(region, 1);
        Assert.Equal(0L, s.Call("Frames", "open", s.Table, area, 0, 0) & 0xFFFF, "Frames.open must succeed with Refusals.Why == 0");
        ulong Drawn(int scene, nint program) {
            // Use the hash of the program digest as a synthetic schema in both the frame request and the slots.
            var named = Digest.Of(new ReadOnlySpan<byte>((void*)program, 32));
            Name(region, named);
            named.Bytes.CopyTo(new Span<byte>((void*)schema, 32));
            for (var f = 0; f < 6; f++) {
                s.Call("Frames", "frame", s.Table, area, scene, region, schema, program, 16, 60, 0);
                s.Apart(() => s.Call("Frames", "swapchain", s.Table, area));
            }
            return Volatile.Read(ref *(ulong*)(area + drawing.Offset));
        }
        // The program of the last good scene goes on, and its region is given back.
        void Kept(ulong last, int scene, nint program, string why) {
            Assert.Equal(0UL, Drawn(scene, program), $"{why} must give the region of scene {last} back");
            Assert.Equal(last, *(ulong*)(area + prepared.Offset), $"{why} must keep the program of scene {last}");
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
        Assert.Equal(objects, s.Objects, "live Vulkan handle count at edit 40 compared with edit 3");
        Kept(40, 41, Edited(41, served: false), "missing shader");
        Kept(40, 42, s.Serve(slice[..40]), "truncated frame program");
        Kept(40, 43, s.Room(Digest.Of("none"u8).Bytes), "missing frame program");
        foreach (var why in new[] { "a shader is missing, or the driver makes no pipeline of it", "its bytes are cut short", "the store does not have it" }) {
            Assert.Equal(1, s.Lines.Count(l => l.StartsWith("log FRM10: ", StringComparison.Ordinal) && l.Contains(why, StringComparison.Ordinal)), $"expected one FRM10 log containing '{why}'");
        }
        Assert.Equal(44UL, Drawn(44, Edited(44)), "valid edit 44 must resume drawing");
        byte[] wide = [.. fragment];
        BitConverter.GetBytes(0x00020011u).CopyTo(wide, 28);
        BitConverter.GetBytes(11u).CopyTo(wide, 32);
        s.Serve(wide);
        nint With(params FramePass[] passes) => s.Serve((World.Frame! with { Passes = passes }).Encode());
        Kept(44, 45, With(pass with { Fragment = Digest.Of(wide) }), "missing shaderInt64");
        Assert.True(s.Lines.Any(l => l.Contains("FRM10") && l.Contains("shaderInt64")), "name the missing device feature");
        s.Serve(fragment);
        var kernel = new FramePass(pass.Vertex, Digest.Zero, 777, 1, FramePass.Nothing);
        Assert.Equal(46UL, Drawn(46, With(kernel, kernel, pass)), "compute followed by compute and draw");
        Assert.True(s.Dispatches >= 2, "both dispatches must be recorded");
        // The card's clock starts anew on the way, and each command takes a known time of it.
        for (var f = 0; f < 700; f++) s.Call("Frames", "frame", s.Table, area, 46, region, schema, s.Room(32), 16, 60, 0);
        static string Took(uint steps) => string.Join('/', Enumerable.Repeat((steps * 2 / 1000.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture), 3));
        const uint kernels = GpuStandIn.DispatchSteps, draws = GpuStandIn.DrawSteps;
        var times = $"us middle/mean/longest: 0 {Took(kernels)} 1 {Took(kernels)} 2 {Took(draws)} all {Took(kernels + kernels + GpuStandIn.ClearSteps + draws)}";
        var told = s.Lines.Last(l => l.StartsWith("log passes: ", StringComparison.Ordinal));
        Assert.Equal($"log passes: 300 frames of {Convert.ToHexStringLower(new ReadOnlySpan<byte>((void*)schema, 4))}, {times}", told, "the time of each pass");
    }
}
