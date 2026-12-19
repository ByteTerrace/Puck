using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The gpu module (src/gpu) as the node drives it on Linux: compiled beside the Os interface and bound to os.linux
/// through it (spec/image.md §5, the platform thunks sealed for this platform's C convention), given the same HostTable
/// the stub gives, and run on this machine's Vulkan device under the X server. "not run" without either.
/// </summary>
public static unsafe class GpuLinuxLaws {
    const int Block = 65536;

    /// <summary>The slice's frame program with the shaders P2 compiles from the slice's source in place of stand-ins.</summary>
    static (FrameProgram Program, byte[] Bytes) SliceProgram() {
        var vertex = SpirVLaws.Shader("shape", "draw_vertex");
        var fragment = SpirVLaws.Shader("shape", "draw_fragment");
        OsLinuxLaws.Loaded.Serve(vertex);
        OsLinuxLaws.Loaded.Serve(fragment);
        var frame = Slice.Frame();
        var program = frame with { Passes = frame.Passes.Select(p => p with { Vertex = Digest.Of(vertex), Fragment = Digest.Of(fragment) }).ToArray() };
        return (program, program.Encode());
    }

    /// <summary>A present region (spec/layout.md §10) of the slice's present block (pos: two fixed, 16 bytes) with one
    /// publication in slot 0: pos was <paramref name="previous"/> after tick - 1 and is <paramref name="now"/>.</summary>
    static nint Region((double X, double Y) previous, (double X, double Y) now, bool previousValid) {
        var r = (nint)NativeMemory.AllocZeroed(64 + 3 * 128);
        *(ulong*)r = (1UL << 2) | 0;
        var s = r + 64;
        *(ulong*)s = 1;
        *(ulong*)(s + 8) = 7;
        *(uint*)(s + 52) = previousValid ? 1u : 0u;
        *(long*)(s + 64) = (long)Math.Round(previous.X * 65536);
        *(long*)(s + 72) = (long)Math.Round(previous.Y * 65536);
        *(long*)(s + 80) = (long)Math.Round(now.X * 65536);
        *(long*)(s + 88) = (long)Math.Round(now.Y * 65536);
        return r;
    }

    static byte Srgb(float v) => (byte)Math.Round(255 * (v <= 0.0031308f ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));

    sealed class Session : IDisposable {
        public OsLinuxLaws.Loaded Os { get; } = new(gpu: true);
        public nint Gpu { get; } = (nint)NativeMemory.AllocZeroed(Block);
        readonly nint title;

        public Session(uint width, uint height) {
            if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
                throw new LawFailure("not run: the gpu module's Linux laws need an X server");
            }
            if (!NativeLibrary.TryLoad("libvulkan.so.1", out _)) {
                throw new LawFailure("not run: no Vulkan device (the Vulkan loader is not installed)");
            }
            var t = Encoding.UTF8.GetBytes("puck gpu\0");
            title = (nint)NativeMemory.Alloc((nuint)t.Length);
            t.CopyTo(new Span<byte>((void*)title, t.Length));
            Assert.Equal(0L, Os.Call("open", Os.Table, Os.Os, width, height, title, t.Length - 1), "os.linux opens the window");
            var opened = Os.Gpu("open", Os.Table, Gpu, Os.Os);
            if (opened == 4) {
                throw new LawFailure("not run: no Vulkan 1.3 device with a graphics queue that presents to the window");
            }
            Assert.Equal(0L, opened, "gpu opens Vulkan on the window (0 ready; 1 loader, 2 instance, 3 surface, 4 device, 5 device, 6 swapchain)");
        }

        public uint Features => *(uint*)(Gpu + 64);
        public string Device => string.Join(" ", OsLinuxLaws.Lines.TakeLast(4));

        public void Dispose() {
            Os.Gpu("close", Os.Table, Gpu);
            Os.Call("close", Os.Table, Os.Os);
            NativeMemory.Free((void*)Gpu);
            NativeMemory.Free((void*)title);
            Os.Dispose();
        }
    }

    /// <summary>
    /// The slice's shape drawn by the gpu module's executor into an offscreen view of 256 x 256 in the swapchain's format
    /// (B8G8R8A8_SRGB): pos interpolated at alpha 1/2 between the slot's halves, then the current half alone when the
    /// slot says the previous half is not valid. Tolerance: each channel within 2 of the sRGB encoding of the linear
    /// colour, sampled at least 2 pixels inside the triangle (whose corners are at + 0.1 x (-0.5, -0.5), (0, 0.5),
    /// (0.5, -0.5)) and 10 pixels outside it.
    /// </summary>
    [Law("gpu-linux/shape", Slow = true)]
    public static void Shape() {
        using var s = new Session(320, 180);
        var (program, bytes) = SliceProgram();
        var p = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        try {
            Assert.Equal(0L, s.Os.Gpu("prepare", s.Os.Table, s.Gpu, p, bytes.Length, 16), "prepare: the pipeline built and checked for spills (0 ready, 2 FRM02)");
            Assert.Equal(16L, s.Os.Gpu("offscreen", s.Os.Table, s.Gpu, 256, 256), "an offscreen target");
            var pass = program.Passes[0];
            byte[] shape = [Srgb(1f), Srgb(0.6f), Srgb(0.1f)];
            byte[] clear = [Srgb(pass.Clear[0]), Srgb(pass.Clear[1]), Srgb(pass.Clear[2])];
            byte[] Draw(nint region, uint alpha) {
                Assert.Equal(16L, s.Os.Gpu("begin_view", s.Os.Table, s.Gpu), "begin_view");
                Assert.Equal(0L, s.Os.Gpu("execute", s.Os.Table, s.Gpu, p, region, alpha, 16), "execute");
                var px = (nint)s.Os.Gpu("end_view", s.Os.Table, s.Gpu);
                Assert.True(px != 0, "end_view gives the pixels");
                return new ReadOnlySpan<byte>((void*)px, 256 * 256 * 4).ToArray();
            }
            void Near(byte[] pixels, byte[] rgb, double x, double y, string what) {
                var (px, py) = ((int)Math.Round((x + 1) / 2 * 256), (int)Math.Round((y + 1) / 2 * 256));
                var at = (py * 256 + px) * 4;
                var got = new[] { pixels[at + 2], pixels[at + 1], pixels[at] };     // BGRA
                Assert.True(rgb.Zip(got).All(c => Math.Abs(c.First - c.Second) <= 2), $"{what} at pixel ({px}, {py}): expected {Convert.ToHexString(rgb)}, got {Convert.ToHexString(got)} (within 2 per channel)");
            }
            // the triangle's centroid is at + (0, -1/60)
            var lerped = Region((0, 0), (0.5, 0.5), true);
            var a = Draw(lerped, 32768);
            Near(a, shape, 0.25, 0.25 - 1 / 60.0, "interpolated: the shape at at = (0.25, 0.25)");
            Near(a, clear, 0.5, 0.5 - 1 / 60.0, "interpolated: nothing at the current pos");
            Near(a, clear, -0.8, -0.8, "interpolated: the clear colour in a corner");
            var current = Region((0, 0), (0.5, 0.5), false);
            var b = Draw(current, 32768);
            Near(b, shape, 0.5, 0.5 - 1 / 60.0, "previous half not valid: the shape at the current pos");
            Near(b, clear, 0.25, 0.25 - 1 / 60.0, "previous half not valid: nothing at the interpolated pos");
            var empty = (nint)NativeMemory.AllocZeroed(64 + 3 * 128);
            var c = Draw(empty, 32768);
            Near(c, clear, 0.25, 0.25 - 1 / 60.0, "nothing published: no shape");
            Console.WriteLine($"shape: drawn and read back on {s.Device}; features 0x{s.Features:x}");
            NativeMemory.Free((void*)lerped);
            NativeMemory.Free((void*)current);
            NativeMemory.Free((void*)empty);
        } finally {
            NativeMemory.Free((void*)p);
        }
    }
}
