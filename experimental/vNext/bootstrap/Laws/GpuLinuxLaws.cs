using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The GPU modules (src/gpu) as the node drives them on Linux: compiled beside the Os interface and bound to os.linux
/// through it (spec/image.md §5, the platform thunks sealed for this platform's C convention), given the same HostTable
/// the stub gives, and run on this machine's Vulkan device under the X server. "not run" without either.
/// </summary>
public static unsafe class GpuLinuxLaws {
    /// <summary>
    /// Whether the display refreshes at a variable rate, and how that is known: gamescope's root atoms
    /// (STEAM_GAMESCOPE_VRR_ENABLED, _SUPPORTED), KDE's output report (kscreen-doctor's Vrr line), or not at all (null).
    /// </summary>
    static (bool? Variable, string How) Vrr(string compositor) {
        if (compositor == "gamescope") {
            var enabled = OsLinuxLaws.RootCardinal("STEAM_GAMESCOPE_VRR_ENABLED");
            var supported = OsLinuxLaws.RootCardinal("STEAM_GAMESCOPE_VRR_SUPPORTED");
            return (enabled is null && supported is null ? null : enabled == 1, $"gamescope's root atoms: VRR_SUPPORTED {supported?.ToString() ?? "unset"}, VRR_ENABLED {enabled?.ToString() ?? "unset"}");
        }
        if (compositor == "KWin's XWayland" && File.Exists("/usr/bin/kscreen-doctor")) {
            try {
                var p = Process.Start(new ProcessStartInfo("/usr/bin/kscreen-doctor", ["-o"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
                var text = System.Text.RegularExpressions.Regex.Replace(p.StandardOutput.ReadToEnd(), @"\x1b\[[0-9;]*m", "");
                p.WaitForExit(5000);
                var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("Vrr:", StringComparison.Ordinal));
                return line is null ? (null, "KDE reports no Vrr line") : (!line.Contains("incapable", StringComparison.Ordinal) && !line.Contains("never", StringComparison.OrdinalIgnoreCase), $"KDE: {line}");
            } catch (Exception e) {
                return (null, $"kscreen-doctor failed: {e.Message}");
            }
        }
        return (null, "no way to ask this compositor");
    }

    /// <summary>The compositor the window is under: gamescope, KWin's XWayland, WSLg, or what the session names.</summary>
    static string Compositor() {
        string E(string name) => Environment.GetEnvironmentVariable(name) ?? "";
        if (E("GAMESCOPE_WAYLAND_DISPLAY").Length > 0) {
            return "gamescope";
        }
        if (E("WSL_DISTRO_NAME").Length > 0 || Directory.Exists("/mnt/wslg")) {
            return "WSLg";
        }
        if (E("XDG_CURRENT_DESKTOP").Contains("KDE", StringComparison.Ordinal) && E("XDG_SESSION_TYPE") == "wayland") {
            return "KWin's XWayland";
        }
        return $"'{(E("XDG_CURRENT_DESKTOP").Length > 0 ? E("XDG_CURRENT_DESKTOP") : "unknown")}' ({(E("XDG_SESSION_TYPE").Length > 0 ? E("XDG_SESSION_TYPE") : "no session type")})";
    }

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
    static nint Region((double X, double Y) previous, (double X, double Y) now, bool previousValid, Digest? schema = null) {
        var r = (nint)NativeMemory.AllocZeroed(64 + 3 * 128);
        *(ulong*)r = (1UL << 2) | 0;
        var s = r + 64;
        *(ulong*)s = 1;
        *(ulong*)(s + 8) = 7;
        (schema ?? Plans.Slice.PresentSchema).Bytes.CopyTo(new Span<byte>((void*)(s + 16), 32));
        *(uint*)(s + 52) = previousValid ? 1u : 0u;
        *(long*)(s + 64) = (long)Math.Round(previous.X * 65536);
        *(long*)(s + 72) = (long)Math.Round(previous.Y * 65536);
        *(long*)(s + 80) = (long)Math.Round(now.X * 65536);
        *(long*)(s + 88) = (long)Math.Round(now.Y * 65536);
        return r;
    }

    static byte Srgb(float v) => (byte)Math.Round(255 * (v <= 0.0031308f ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));

    sealed class Session : IDisposable {
        public OsLinuxLaws.Loaded Os { get; }
        /// <summary>The GPU modules' block (Gpu.Block), and what is in it by the names the source has.</summary>
        public Places Gpu { get; private set; } = null!;
        nint memory, title;

        public Session(uint width, uint height) {
            if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
                throw new LawFailure("not run: the gpu module's Linux laws need an X server");
            }
            if (!NativeLibrary.TryLoad("libvulkan.so.1", out _)) {
                throw new LawFailure("not run: no Vulkan device (the Vulkan loader is not installed)");
            }
            _ = Laws.Gpu.Driver.Value;
            Os = new(gpu: true);  // after what may say the law does not run, since it takes the desktop
            try {
                Open(width, height);
            } catch {
                Os.Dispose();
                throw;
            }
        }

        void Open(uint width, uint height) {
            var t = Encoding.UTF8.GetBytes("puck gpu\0");
            title = (nint)NativeMemory.Alloc((nuint)t.Length);
            t.CopyTo(new Span<byte>((void*)title, t.Length));
            Assert.Equal(0L, Os.Call("open", Os.Table, Os.Os, width, height, title, t.Length - 1), "os.linux opens the window");
            var layout = new Layouts(Os.Compiled, "Gpu", "Block");
            memory = (nint)NativeMemory.AllocZeroed((nuint)layout.Size);
            Gpu = new(memory, layout);
            var opened = In("Gpu", "open", Os.Table, memory, Os.Os);
            Assert.Equal(0L, opened, "gpu opens Vulkan on the window (0 ready; 1 loader, 2 instance, 3 surface, 4 no device presents to it, 5 device, 6 swapchain)");
            // as the node's Frames does: the display mode's refresh (Os) is the pacer's first cycle
            var rate = (ulong)Os.Call("display_refresh", Os.Table, Os.Os);
            if (rate >> 32 != 0) {
                In("Pacer", "mode_cycle", Pacer, (long)(((rate & 0xFFFFFFFF) * 1_000_000_000 + (rate >> 32) / 2) / (rate >> 32)));
            }
        }

        public uint Features => (uint)Gpu["device.features"];
        public nint Device => Gpu.At("device");
        public nint Swapchains => Gpu.At("swapchains");
        public nint Pacer => Gpu.At("pacer");
        public nint Drawing => Gpu.At("drawing");

        public long In(string module, string export, params long[] args) => Os.In(module, export, args);

        /// <summary>One step of the swapchain worker.</summary>
        public void Work() => In("Swapchains", "work", Os.Table, Device, Swapchains, Pacer, (long)Gpu["timeline"]);
        /// <summary>The frame's parts, as the node's frame thread calls them.</summary>
        public void Pace() => In("Gpu", "pace", Os.Table, memory);
        public bool Begin() => (In("Gpu", "begin_frame", Os.Table, memory) & 1) != 0;
        public long Execute(nint region, long at) => In("Drawing", "execute", Os.Table, Device, Drawing, Gpu.At("view"), 0, region, at);
        public bool Present() => (In("Gpu", "present", Os.Table, memory) & 1) != 0;
        /// <summary>The swapchain's extent.</summary>
        public (ulong Width, ulong Height) Extent { get { var c = $"swapchains.chains[{Gpu["swapchains.current"] & 3}]"; return (Gpu[$"{c}.width"], Gpu[$"{c}.height"]); } }

        /// <summary>A view into the offscreen target: begun, the program of slot 0 recorded into it, and what that came to.</summary>
        public long View(nint region, long at) {
            In("Drawing", "begin_view", Device, Drawing);
            return In("Drawing", "execute", Os.Table, Device, Drawing, Gpu.At("drawing.offscreen.view"), 0, region, at);
        }
        public nint EndView() => (nint)In("Drawing", "end_view", Device, Drawing);

        /// <summary>prepare with the slice plan's present size and schema.</summary>
        public long Prepare(nint program, int length) {
            var schema = (nint)NativeMemory.Alloc(32);
            Plans.Slice.PresentSchema.Bytes.CopyTo(new Span<byte>((void*)schema, 32));
            var r = In("Drawing", "prepare", Os.Table, Device, Drawing, 0, program, length, 16, schema);
            NativeMemory.Free((void*)schema);
            return r;
        }
        public static string Named => string.Join(" ", OsLinuxLaws.Lines.TakeLast(4));

        public void Dispose() {
            In("Gpu", "close", memory);
            Os.Call("close", Os.Table, Os.Os);
            NativeMemory.Free((void*)memory);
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
    [Law("gpu-linux/shape", Alone = true, Slow = true)]
    public static void Shape() {
        using var s = new Session(320, 180);
        var (program, bytes) = SliceProgram();
        var p = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        try {
            Assert.Equal(0L, s.Prepare(p, bytes.Length), "prepare: the pipeline built and checked for spills (0 ready, 2 FRM02)");
            Assert.Equal(1L, s.In("Drawing", "offscreen", s.Device, s.Drawing, 256, 256) & 1, "an offscreen target");
            var pass = program.Passes[0];
            byte[] shape = [Srgb(1f), Srgb(0.6f), Srgb(0.1f)];
            byte[] clear = [Srgb(pass.Clear[0]), Srgb(pass.Clear[1]), Srgb(pass.Clear[2])];
            byte[] Draw(nint region, uint alpha) {
                Assert.Equal(0L, s.View(region, (7 << 16) + alpha), "execute");
                var px = s.EndView();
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
            // a slot of another schema is not read (spec/layout.md §10): FRM09, and no present fields drawn
            var foreign = Region((0, 0), (0.5, 0.5), true, Digest.Of([1, 2, 3]));
            Assert.Equal(3L, s.View(foreign, (7 << 16) + 32768), "execute refuses a slot of another schema (3, FRM09)");
            var dpx = s.EndView();
            var d = new ReadOnlySpan<byte>((void*)dpx, 256 * 256 * 4).ToArray();
            Near(d, clear, 0.25, 0.25 - 1 / 60.0, "another schema: no shape");
            Near(d, clear, 0.5, 0.5 - 1 / 60.0, "another schema: no shape at the current pos either");
            Assert.True(OsLinuxLaws.Lines.Any(l => l.StartsWith("FRM09", StringComparison.Ordinal)), "FRM09 is logged");
            NativeMemory.Free((void*)foreign);
            Console.WriteLine($"shape: drawn and read back on {Session.Named}; features 0x{s.Features:x}");
            NativeMemory.Free((void*)lerped);
            NativeMemory.Free((void*)current);
            NativeMemory.Free((void*)empty);
        } finally {
            NativeMemory.Free((void*)p);
        }
    }

    /// <summary>
    /// The frame session on the window, as the node runs it, on three threads: the frame thread (begin_frame, execute with
    /// a fixed present snapshot, present), the platform thread (os.linux's pump; a size event asks gpu for a check) and the
    /// swapchain worker (work, in a loop). The window is asked for two new sizes along the way. The swapchain follows
    /// the window where a window manager grants sizes (rebuilt only when the extent changed), old swapchains retire, the
    /// frame thread never stalls past the 100 ms bound, and present_wait2's observations pace it at the display's rate.
    /// Under gamescope (GAMESCOPE_WAYLAND_DISPLAY set) the window keeps the output's size, so no rebuild is expected.
    /// </summary>
    /// <remarks>
    /// The game has no JIT, and this law's own code has: .NET replaces a method some 0.3 s after it first ran, and stops every thread to do it, which on
    /// a busy machine held a frame for up to 20 ms, mostly at frames 16 to 22. So the law runs in a child that compiles each method once, fully
    /// (<see cref="ChildRun"/>), and a short session, which judges nothing, has it all compiled before the one that is measured.
    /// </remarks>
    [Law("gpu-linux/present", Alone = true, Slow = true)]
    public static void Present() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the gpu module's Linux laws need an X server");
        }
        if (InChild("gpu-linux/present")) {
            return;
        }
        Presented(30, [(8, 800, 450), (16, 960, 540)], false);
        Presented(300, [(90, 800, 450), (180, 960, 540)], true);
    }

    static void Presented(int Frames, (int At, uint W, uint H)[] asks, bool judged) {
        using var s = new Session(640, 360);
        var (_, bytes) = SliceProgram();
        var p = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        var region = Region((-0.5, -0.2), (0.5, 0.2), true);
        OsLinuxLaws.Loaded.Serve(bytes);
        try {
            Assert.Equal(0L, s.Prepare(p, bytes.Length), "prepare");
            var quit = 0;
            var frame = 0;
            var sizes = new List<string>();
            var worker = new Thread(() => {
                while (Volatile.Read(ref quit) == 0) {
                    s.Work();
                }
            }) { Name = "swapchain worker", IsBackground = true };
            var platform = new Thread(() => {
                var step = 0;
                while (Volatile.Read(ref quit) == 0) {
                    s.Os.Call("pump", s.Os.Table, s.Os.Os, s.Os.Ring);
                    foreach (var e in s.Os.Drain()) {
                        if (e.Kind == 7 && e.Code == 1) {
                            sizes.Add($"{e.Value >> 16}x{e.Value & 0xFFFF} at frame {Volatile.Read(ref frame)}");
                            s.In("Swapchains", "resized", s.Swapchains);
                        }
                    }
                    if (step < asks.Length && Volatile.Read(ref frame) >= asks[step].At) {
                        s.Os.Call("request_size", s.Os.Table, s.Os.Os, asks[step].W, asks[step].H);
                        step++;
                    }
                    Thread.Sleep(1);
                }
            }) { Name = "platform", IsBackground = true };
            worker.Start();
            platform.Start();
            var g = s.Gpu;
            var gaps = new List<double>();
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var last = started;
            ulong began = 0;
            var skips = new List<(int Frame, ulong Id, uint Count, uint Build)>();   // starts the pacer skipped, and the swapchain it was on
            var latency = new Dictionary<ulong, double>();                           // a present's first pixel after its start, ms, once its clock says
            var pixels = new Dictionary<ulong, (ulong Ns, int Frame)>();             // and the pixel itself
            var frameOf = new Dictionary<ulong, int>();
            var waits = new Dictionary<ulong, (ulong Ns, int Frame)>();  // when an earlier present took effect, where the wait blocked
            var (shown, refused) = (0, 0);
            var handoverFrames = new List<int>();
            var handed = 0u;
            var sources = new Dictionary<uint, int>();
            var stalls = new List<string>();
            var presented = new HashSet<string>();
            ulong Cost(ulong of, string part) => g[$"pacer.records[{of & 63}].{part}"];
            void Seen(ulong back) {
                var of = g["pacer.presented"] - back;
                if (Cost(of, "seen") is > 0 and var pixel) {
                    latency[Cost(of, "id")] = (pixel - (double)Cost(of, "start")) / 1e6;
                    pixels[Cost(of, "id")] = (pixel, frameOf.GetValueOrDefault(Cost(of, "id"), -1));
                }
            }
            for (var f = 0; f < Frames; f++) {
                Volatile.Write(ref frame, f);
                // the frame thread waits for its start, as the node's does (frames.puck): the pacer, not the wait for n - 2, paces
                s.Pace();
                var began_ = s.Begin();
                if (began_) {
                    Assert.Equal(0L, s.Execute(region, (7 << 16) + ((f * 655) % 65536)), $"frame {f}: execute");
                    refused += s.Present() ? 0 : 1;
                    presented.Add($"{s.Extent.Width}x{s.Extent.Height}");
                    shown++;
                }
                if (began_ && BlockedReturn(g) is { } observedWait) {
                    waits.TryAdd(observedWait.Id, (observedWait.At, frameOf.GetValueOrDefault(observedWait.Id, -1)));
                }
                last = System.Diagnostics.Stopwatch.GetTimestamp();
                // A frame's time is from the start of the one before to its own, as the node reports it (spec/frame.md §5): what
                // follows a queued present, the handover of a new swapchain, is late for no refresh unless it delays the next start.
                var id = g["pacer.presented"];
                var start = began_ ? Cost(id, "began") : 0;
                gaps.Add(start == 0 || began == 0 ? 0 : (start - began) / 1e6);
                began = start == 0 ? began : start;
                if (start != 0 && Cost(id, "skipped") is > 0 and var count) {
                    skips.Add((f, id, (uint)count, (uint)g["swapchains.builds"]));
                }
                frameOf[id] = f;
                Seen(32);
                if (gaps[^1] > 1.35 * (ulong)s.In("Pacer", "paced_cycle", s.Pacer) / 1e6 && gaps[^1] > 5) {
                    // where a long one went: the parts of the frame before, then what lay between, the pacer's skips and its clock
                    string[] parts = ["slot", "acquire", "record", "submit", "present", "wait", "handover"];
                    stalls.Add($"frame {f} took {gaps[^1]:F1} ms: " + string.Join(", ", parts.Select(name => (name, Ms: Cost(id - 1, name) / 1e6)).Where(x => x.Ms > 0.5).Select(x => $"{x.name} {x.Ms:F1}")) +
                        $"; between {Cost(id, "between") / 1e6:F1}, skipped {Cost(id, "skipped")}, lead {Cost(id, "lead") / 1e6:F2}, clock {(uint)s.In("Pacer", "clock_source", s.Pacer)}, cycle {(ulong)s.In("Pacer", "paced_cycle", s.Pacer) / 1e6:F3}");
                }
                // the clock that timed each frame, read eight presents later when its first pixel is in (spec/frame.md §5, §6)
                if (id > 8 && Cost(id - 8, "id") == id - 8) {
                    var clock = (uint)Cost(id - 8, "source");
                    sources[clock] = sources.GetValueOrDefault(clock) + 1;
                }
                var h = (uint)g["handovers"];
                if (h != handed) {
                    handoverFrames.Add(f);
                    handed = h;
                }
            }
            for (var back = 0UL; back < 32; back++) {
                Seen(back);
            }
            var wall = (last - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            var out_ = judged ? Console.Out : TextWriter.Null;
            string[] clocks = ["nothing", "IMAGE_FIRST_PIXEL_OUT", "present_wait2's returns"];
            out_.WriteLine($"clock: {string.Join(", ", sources.OrderBy(k => k.Key).Select(k => $"{(k.Key < clocks.Length ? clocks[k.Key] : $"source {k.Key}")} for {k.Value} frames"))}; paced cycle {(ulong)s.In("Pacer", "paced_cycle", s.Pacer) / 1e6:F3} ms");
            foreach (var stall in stalls) {
                out_.WriteLine("stall: " + stall);
            }
            Thread.Sleep(200);          // the worker retires what the last frames released
            Volatile.Write(ref quit, 1);
            worker.Join();
            platform.Join();
            if (!judged) {
                return;
            }
            var (frames, builds, retired, skipped, handovers) = (g["frames"], (uint)g["swapchains.builds"], (uint)g["swapchains.retired"], g["skipped"], g["handovers"]);
            var extent = s.Extent;
            var chains = string.Join("; ", Enumerable.Range(0, 4).Select(k => { ulong C(string place) => g[$"swapchains.chains[{k}].{place}"]; return $"chain {k}: state {C("state")} outstanding {C("outstanding")} released {C("released")} last {C("last")} {C("width")}x{C("height")}"; }));
            Console.WriteLine("chains at the end: " + chains + $"; current {g["swapchains.current"]}; fences in use {g["fenced_count"]}, free {g["free_count"]}");
            var n = (int)Math.Min(g["timing.returned"], 64);
            var observed = Enumerable.Range(0, n).Select(i => (Id: g[$"timing.returns[{i}].id"], Ns: g[$"timing.returns[{i}].at"])).OrderBy(o => o.Id).ToList();
            var intervals = observed.Zip(observed.Skip(1)).Where(x => x.Second.Id == x.First.Id + 1).Select(x => (x.Second.Ns - x.First.Ns) / 1e6).Order().ToList();
            var sorted = gaps.Skip(1).Order().ToList();
            // The period frames are measured against. A fixed-refresh display's refresh: the swapchain's present timing says it
            // where the surface reports it, else the present observations' median interval. Under variable refresh there is
            // no refresh to miss, so the frame thread's own target, the plan's rate (60).
            var compositorName = Compositor();
            var refreshDuration = (ulong)s.In("Pacer", "display_cycle", s.Pacer);
            var refreshInterval = s.In("Pacer", "display_mode", s.Pacer) switch { 2 => ulong.MaxValue, 1 => refreshDuration, _ => 0UL };
            // VkSwapchainTimingPropertiesEXT: an interval equal to the duration is fixed refresh, UINT64_MAX variable, 0 unknown
            var (variable, how) = refreshInterval == ulong.MaxValue ? (true, "present timing: refreshInterval UINT64_MAX")
                : refreshInterval != 0 && refreshInterval == refreshDuration ? (false, "present timing: refreshInterval equals refreshDuration")
                : Vrr(compositorName);
            var target = 1000.0 / 60;
            var (refresh, source) = variable == true ? (target, "variable refresh: the frame thread's target, 60 Hz")
                : refreshDuration > 0 ? (refreshDuration / 1e6, "present timing's refreshDuration")
                : intervals.Count > 10 ? (intervals[intervals.Count / 2], "present_wait2's median interval")
                : (target, "nothing measured it: the frame thread's target");
            Console.WriteLine($"display: {(variable is null ? "VRR unknown" : variable.Value ? "variable refresh" : "fixed refresh")} ({how}); frames measured against {refresh:F3} ms ({source}); present timing refreshDuration {refreshDuration} ns, refreshInterval {refreshInterval} ns");
            // a frame past that period by more than 1 ms, and whether it is a stall (1.5 periods, and one more for each start the pacer
            // skipped before it) or follows a handover
            var late = gaps.Select((ms, i) => (ms, i)).Skip(1).Where(x => x.ms > refresh + 1).ToList();
            // A start that comes late is no refresh missed when its frame was still shown one refresh after the one before: the queue covered it.
            // Only a frame seen to be so is excused; one whose times nothing gave exactly counts as missed.
            var long_ = late.Where(x => x.ms > refresh * (1.5 + skips.Where(k => k.Frame == x.i).Sum(k => (double)k.Count))).Select(x => x.i).ToList();
            var covered = long_.Where(f => OnTime(f, refresh, pixels) || OnTime(f, refresh, waits)).ToList();
            var missed = long_.Count - covered.Count;
            Console.WriteLine($"late starts whose frame was shown on time all the same: {(covered.Count == 0 ? "none" : string.Join(" ", covered.Select(f => $"{f}:{gaps[f]:F1}")))}");
            var (unallowed, queue) = Skips(skips, latency, refresh);
            Console.WriteLine($"skipped to empty the queue: {(queue.Count == 0 ? "none" : string.Join("; ", queue))}");
            // what the display did, where its clock said: a skip that helps leaves its frame one refresh after the one before, so a
            // longer interval is a frame that came late for its refresh, and is what the pacer skips for
            var shownLate = pixels.Keys.Order().Where(id => pixels.ContainsKey(id - 1)).Select(id => (pixels[id].Frame, Ms: (pixels[id].Ns - (double)pixels[id - 1].Ns) / 1e6)).Where(x => x.Ms > refresh * 1.5).ToList();
            Console.WriteLine($"presented frames shown more than a refresh after the one before, of {pixels.Count} whose first pixel a clock gave: {(shownLate.Count == 0 ? "none" : string.Join(" ", shownLate.Select(x => $"{x.Frame}:{x.Ms:F1}")))}");
            var afterHandover = late.Count(x => handoverFrames.Any(hf => x.i >= hf && x.i <= hf + 2));
            var ns = (int)Math.Min(g["timing.reported"], 64);
            var scans = Enumerable.Range(0, ns).Select(i => (Id: g[$"timing.pixels[{i}].id"], Ns: g[$"timing.pixels[{i}].at"])).OrderBy(o => o.Id).ToList();
            var scanIntervals = scans.Zip(scans.Skip(1)).Where(x => x.Second.Id == x.First.Id + 1).Select(x => (x.Second.Ns - x.First.Ns) / 1e6).Order().ToList();
            var nowNs = (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1e9 / System.Diagnostics.Stopwatch.Frequency));
            var lag = scans.Count > 0 ? (nowNs - scans[^1].Ns) / 1e6 : 0;
            var compositor = compositorName;
            var gamescope = compositor == "gamescope";
            Console.WriteLine($"present{(gamescope ? " (under gamescope)" : $" (under {compositor})")}: {frames} presented of {Frames} in {wall:F0} ms; frame call-to-call median {sorted[sorted.Count / 2]:F2} ms, max {sorted[^1]:F2} ms; " +
                $"frames over one refresh by more than 1 ms: {late.Count} [{string.Join(" ", late.Select(x => $"{x.i}:{x.ms:F1}"))}], {missed} of them missed vblanks (over 1.5 refreshes), {afterHandover} within two frames of a handover (handovers at frames {string.Join(" ", handoverFrames)}); {builds} swapchains built, {retired} retired, {skipped} frames skipped, {handovers} handovers (SUBOPTIMAL from acquire {g["suboptimal_acquires"]}, from present {g["suboptimal_presents"]}, OUT_OF_DATE from present {g["lost_presents"]}, size events {sizes.Count}); extent {extent.Width}x{extent.Height}; " +
                $"present observations {n}, interval median {(intervals.Count > 0 ? intervals[intervals.Count / 2] : 0):F2} ms; scan-out timestamps {ns} (IMAGE_FIRST_PIXEL_OUT), interval median {(scanIntervals.Count > 0 ? scanIntervals[scanIntervals.Count / 2] : 0):F2} ms, min {(scanIntervals.Count > 0 ? scanIntervals[0] : 0):F2}, max {(scanIntervals.Count > 0 ? scanIntervals[^1] : 0):F2}, the last {lag:F0} ms before now; sizes: {string.Join(", ", sizes)}; features 0x{s.Features:x}");
            Assert.True(frames >= (ulong)(Frames - 10), $"frames presented: {frames} of {Frames}");
            Assert.True(sorted[^1] < 150, $"the frame thread never stalls past its bounds: the longest frame took {sorted[^1]:F1} ms");
            Assert.Equal(2, sizes.Count, "two size events");
            Assert.Equal((960UL, 540UL), extent, "the swapchain follows the window to its last size");
            Assert.Equal(builds - 1, retired, "every replaced swapchain retired");
            Assert.True(handovers <= 2 * 2, $"the frame thread handed over {handovers} times for 2 resizes: at most twice a resize (the size event's check, the driver's ask), never again for one swapchain's SUBOPTIMAL");
            Assert.Equal(0, missed, "no missed vblank");
            Assert.True(unallowed.Count == 0, $"starts are skipped only as spec/frame.md §6 allows: {string.Join("; ", unallowed)}");
            if (gamescope) {
                Assert.True((s.Features & 16) != 0, "under gamescope the WSI layer gives present timing with IMAGE_FIRST_PIXEL_OUT");
            }
            if ((s.Features & 16) != 0) {
                Assert.True(scanIntervals.All(x => Math.Abs(x - refresh) < 1), $"consecutive scan-outs one refresh apart: {string.Join(" ", scanIntervals.Select(x => x.ToString("F2")))}");
                Assert.True(scanIntervals.Count > 10, $"scan-out timestamps for consecutive presents ({scanIntervals.Count} intervals)");
                Assert.True(lag is > 0 and < 2000, $"scan-out timestamps are CLOCK_MONOTONIC, the clock now_ns reads: the last was {lag:F0} ms before now");
            }
            if ((s.Features & 1) != 0) {
                Assert.True(intervals.Count > 10, $"present_wait2 observed presents ({intervals.Count} intervals)");
            }
            // rebuilds per resize (spec/frame.md §1), as correctness and not a compositor's habit: each resize at least one build
            // and at most two (the size event's check, and the driver's SUBOPTIMAL or OUT_OF_DATE of the swapchain built for it),
            // every new extent presented, and no frame presented to a swapchain already out of date: present says OUT_OF_DATE of
            // a swapchain at most once, which is then replaced
            var outOfDate = g["lost_presents"];
            Assert.Equal(outOfDate, (ulong)refused, "no present fails but for OUT_OF_DATE");
            Assert.True(builds >= 1 + 2 && builds <= 1 + 2 * 2, $"swapchains built: the first, then one or two per resize ({builds} for 2 resizes under {compositor})");
            foreach (var size in sizes.Select(z => z.Split(' ')[0])) {
                Assert.True(presented.Contains(size), $"the new extent {size} was presented (presented: {string.Join(", ", presented)})");
            }
            Assert.True(outOfDate <= builds - 1, $"no frame presented to a swapchain already out of date: OUT_OF_DATE from present {outOfDate} times, {builds - 1} swapchains replaced");
        } finally {
            NativeMemory.Free((void*)p);
            NativeMemory.Free((void*)region);
        }
    }

    /// <summary>The newest record measures the wait, the return names the earlier present it waited for (Timing.blocked).</summary>
    internal static (ulong Id, ulong At)? BlockedReturn(Places g) {
        var record = $"pacer.records[{g["pacer.presented"] & 63}]";
        if (g["timing.returned"] is > 0 and var observations && g[$"{record}.wait"] >= 100_000 && g[$"{record}.waited"] == 0) {
            var newest = $"timing.returns[{(observations - 1) & 63}]";
            return (g[$"{newest}.id"], g[$"{newest}.at"]);
        }
        return null;
    }

    /// <summary>Whether the frame's present is known to have taken effect one refresh after the present before it, by times of one source.</summary>
    internal static bool OnTime(int frame, double refresh, Dictionary<ulong, (ulong Ns, int Frame)> shown) =>
        shown.Any(x => x.Value.Frame == frame && shown.TryGetValue(x.Key - 1, out var before) && Math.Abs((x.Value.Ns - (double)before.Ns) / 1e6 - refresh) < refresh / 4);

    /// <summary>The rule that excuses a late start, on presents made up for it: only a frame seen one refresh after the one before is on time.</summary>
    [Law("gpu-linux/on-time")]
    public static void OnTimeRule() {
        static bool Judged(params (ulong Id, double Ms, int Frame)[] shown) => OnTime(12, 16.7, shown.ToDictionary(x => x.Id, x => ((ulong)(x.Ms * 1e6), x.Frame)));
        Assert.True(Judged((12, 100, 11), (13, 116.9, 12)), "shown one refresh after the one before");
        Assert.True(!Judged((12, 100, 11), (13, 133.4, 12)), "two refreshes after: one passed without a new frame");
        Assert.True(!Judged((12, 100, 11), (13, 104, 12)), "no refresh after: these times are not the display's");
        Assert.True(!Judged((13, 116.7, 12)), "nothing says when the one before was shown");
        Assert.True(!Judged((11, 83.3, 10), (12, 100, 11), (14, 133.4, 13)), "nothing says when it was shown");
        Assert.True(!Judged((11, 100, 10), (13, 116.7, 12)), "a present between the two has no time, so one refresh holds two");
    }

    /// <summary>The rule gpu-linux/present holds the pacer's skips to, on runs made up for it: each bound is passed and broken.</summary>
    [Law("gpu-linux/skips")]
    public static void SkipRule() {
        List<string> Broken(params (ulong Id, uint Count, double Before, double After)[] runs) {
            var latency = new Dictionary<ulong, double>();
            foreach (var (id, _, before, after) in runs) {
                (latency[id - 1], latency[id]) = (before, after);
            }
            return Skips([.. runs.Select(k => ((int)k.Id, k.Id, k.Count, 1u))], latency, 11.1).Unallowed;
        }
        Assert.Equal(0, Broken((20, 1, 16, 5), (26, 1, 16, 5), (32, 1, 16, 5)).Count, "skips that helped may follow each other");
        Assert.Equal(0, Broken((20, 1, 16, 16), (26, 1, 16, 16), (146, 1, 16, 16), (386, 1, 16, 16)).Count, "after two that changed nothing, 120 frames, then 240");
        Assert.Equal(1, Broken((20, 1, 16, 16), (26, 1, 16, 16), (145, 1, 16, 16)).Count, "119 frames after the second is too soon");
        Assert.Equal(1, Broken((20, 1, 16, 16), (26, 1, 16, 16), (146, 1, 16, 16), (385, 1, 16, 16)).Count, "239 frames after the third is too soon");
        Assert.Equal(0, Broken((20, 8, 100, 5)).Count, "eight starts");
        Assert.Equal(1, Broken((20, 9, 100, 5)).Count, "nine starts are too many");
    }

    /// <summary>
    /// The starts the pacer skipped to empty the queue, held to spec/frame.md §6: it skips once and sees what that changed. Where it
    /// changed nothing twice on one swapchain the compositor holds frames that long, and it asks again only 120 frames after, then
    /// 240 and so on. Whether a skip changed anything is read here from the frames' own latency, start to first pixel, across it, and
    /// not from the pacer's count; one whose latency no clock gave counts neither way. Gives what breaks the rule, and each skip.
    /// </summary>
    internal static (List<string> Unallowed, List<string> All) Skips(List<(int Frame, ulong Id, uint Count, uint Build)> skips, Dictionary<ulong, double> latency, double refresh) {
        var (unallowed, all) = (new List<string>(), new List<string>());
        foreach (var swapchain in skips.GroupBy(k => k.Build)) {
            var futile = 0;
            ulong last = 0;
            foreach (var (frame, id, count, _) in swapchain.OrderBy(k => k.Id)) {
                var wait = futile < 2 ? 0 : 30UL << futile;
                if (id - last < wait) {
                    unallowed.Add($"frame {frame} skipped {count}, {id - last} frames after the last of {futile} skips that changed nothing, where {wait} must pass");
                }
                if (count > 8) {
                    unallowed.Add($"frame {frame} skipped {count} starts, and eight are the most");
                }
                var before = Enumerable.Range(1, 16).Select(k => id - (ulong)k).Where(latency.ContainsKey).Select(k => (double?)latency[k]).FirstOrDefault();
                var after = Enumerable.Range(0, 16).Select(k => id + (ulong)k).Where(latency.ContainsKey).Select(k => (double?)latency[k]).FirstOrDefault();
                if (before is null || after is null) {
                    all.Add($"frame {frame} {count}, and no clock said what it changed");
                    continue;
                }
                var helped = before - after > refresh / 2;
                (futile, last) = helped ? (futile, last) : (futile + 1, id);
                all.Add($"frame {frame} {count}, start to first pixel {before:F1} then {after:F1} ms, {(helped ? "which helped" : "which changed nothing")}");
            }
        }
        return (unallowed, all);
    }

    /// <summary>
    /// The window, input and gpu laws again, nested in gamescope (the compositor of SteamOS's Gaming Mode) through its
    /// Wayland backend, so the xcb surface goes through VK_LAYER_FROG_gamescope_wsi: there the frame session must also get
    /// scan-out timestamps (VK_EXT_present_timing's IMAGE_FIRST_PIXEL_OUT) and one rebuild per resize.
    /// </summary>
    [Law("gpu-linux/gamescope", Alone = true, Slow = true)]
    public static void Gamescope() {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/gamescope")) {
            throw new LawFailure("not run: gamescope is not installed");
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))) {
            throw new LawFailure("not run: already under gamescope (the other gpu-linux laws are its check here)");
        }
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: no session for gamescope to nest in");
        }
        var lines = ChildRun.Of([.. ChildRun.Only("gpu-linux/present", "gpu-linux/shape"), "os-linux/"], start => start.Environment[ChildVariable] = "1", ["/usr/bin/gamescope", "-w", "1280", "-h", "800", "-W", "1280", "-H", "800", "-r", OsLinuxLaws.NestedRate(), "--"]).Lines;
        var mine = lines.Where(l => l.StartsWith("present", StringComparison.Ordinal) || l.StartsWith("skipped ", StringComparison.Ordinal) || l.StartsWith("late starts ", StringComparison.Ordinal) || l.StartsWith("stall: ", StringComparison.Ordinal) || l.StartsWith("display:", StringComparison.Ordinal) || l.StartsWith("pass ", StringComparison.Ordinal) || l.StartsWith("FAIL ", StringComparison.Ordinal) || l.Contains("laws hold", StringComparison.Ordinal)).ToList();
        foreach (var l in mine) {
            Console.WriteLine("gamescope: " + l);
        }
        Assert.True(mine.Any(l => l.StartsWith("present (under gamescope)", StringComparison.Ordinal)), "the nested run is under gamescope");
        Assert.True(mine.Any(l => l.Contains("laws hold, 0 failed, 0 not run", StringComparison.Ordinal)), $"under gamescope, every one of them holds: {string.Join(" | ", mine.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal) || l.Contains("laws hold", StringComparison.Ordinal)))}");
    }

    /// <summary>
    /// A frame resource the slice lacks: a 64 x 64 rgba8_unorm colour target, cleared red and drawn green by one pass,
    /// then drawn blue by a second that loads it after the program's barrier {0, color write, color write}
    /// (spec/frame.md §4.1, frame/color-write-after-write), then the screen pass as the slice's. Read back after the
    /// view: the red, the first pass's green (kept by the load) and the second's blue, each within 1 per channel.
    /// </summary>
    [Law("gpu-linux/resource-barriers", Alone = true, Slow = true)]
    public static void ResourceBarriers() {
        using var s = new Session(320, 180);
        var program = ResourceProgram();
        var bytes = program.Encode();
        Assert.Bytes(bytes, FrameProgram.Decode(bytes).Encode(), "the program round-trips through its reader");
        ResourceBarriersOn(s, program, bytes);
    }

    /// <summary>The slice's draw into a 64 x 64 frame resource twice across a barrier, then the screen pass.</summary>
    static FrameProgram ResourceProgram() {
        var (slice, _) = SliceProgram();
        var draw = slice.Passes[0];
        float[] green = [0, 0, 0.5f, 0, 1, 0, 1], blue = [0.5f, 0.5f, 0.5f, 0, 0, 1, 1];
        var constants = new ByteWriter();
        foreach (var x in slice.Constants.Chunk(4).Select(c => BitConverter.ToSingle(c)).Concat(green).Concat(blue)) {
            constants.F32(x);
        }
        var c0 = (uint)slice.Constants.Length;
        PushSource[] From(uint at) => [new(PushSource.Constant, 0, 2, at, 0), new(PushSource.Constant, 8, 1, at + 8, 0), new(PushSource.Constant, 16, 4, at + 12, 0)];
        var program = slice with {
            Resources = new FrameResource[] { new(1, TexelFormat.Rgba8Unorm, 64, 64, 0, Usage.ColorTarget | Usage.CopySource, 0) },
            Passes = new FramePass[] {
                draw with { Target = 0, Load = 0, Clear = new float[] { 1, 0, 0, 1 }, Push = From(c0) },
                draw with { Target = 0, Load = 1, Push = From(c0 + 28), Barriers = new FrameBarrier[] { new(0, Access.ColorWrite, Planted("layout") ? Access.CopyRead : Access.ColorWrite) } },
                draw,
            },
            Constants = constants.ToArray(),
        };
        OsLinuxLaws.Loaded.Serve(program.Encode());
        return program;
    }

    static void ResourceBarriersOn(Session s, FrameProgram program, byte[] bytes) {
        var p = (nint)NativeMemory.Alloc((nuint)bytes.Length);
        bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
        var region = Region((0, 0), (0, 0), true);
        try {
            Assert.Equal(0L, s.Prepare(p, bytes.Length), "prepare: pipelines for the resource's format and the screen's, the resource allocated in its alias group");
            Assert.Equal(1UL, s.Gpu["drawing.programs[0].groups"], "one frame allocation, for alias group 0, in program slot 0");
            Assert.Equal(1L, s.In("Drawing", "offscreen", s.Device, s.Drawing, 256, 256) & 1, "an offscreen target");
            Assert.Equal(0L, s.View(region, 7 << 16), "execute");
            Assert.Equal(1L, s.In("Drawing", "copy_resource", s.Device, s.Drawing, 0, 0, Planted("copy") ? Access.None : Access.ColorWrite) & 1, "copy_resource");
            var px = s.EndView();
            Assert.True(px != 0, "end_view");
            var res = new ReadOnlySpan<byte>((void*)(px + 256 * 256 * 4), 64 * 64 * 4).ToArray();
            void Near(byte[] rgb, double x, double y, string what) {
                var (ix, iy) = ((int)Math.Round((x + 1) / 2 * 64), (int)Math.Round((y + 1) / 2 * 64));
                var got = res[((iy * 64 + ix) * 4)..((iy * 64 + ix) * 4 + 3)];
                Assert.True(rgb.Zip(got).All(c => Math.Abs(c.First - c.Second) <= 1), $"{what} at ({ix}, {iy}) of the resource: expected {Convert.ToHexString(rgb)}, got {Convert.ToHexString(got)}");
            }
            Near([255, 0, 0], -0.8, -0.8, "the first pass's clear");
            Near([0, 255, 0], 0, -1 / 12.0, "the first pass's triangle, kept by the second pass's load");
            Near([0, 0, 255], 0.5, 0.5 - 1 / 12.0, "the second pass's triangle");
            Console.WriteLine($"resource-barriers: a 64 x 64 frame resource drawn by two passes across a color-write barrier, read back on {Session.Named}");
        } finally {
            NativeMemory.Free((void*)p);
            NativeMemory.Free((void*)region);
        }
    }

    /// <summary>
    /// The shape, resource-barriers, present and switch laws again under the Khronos validation layer with synchronization
    /// validation, in a child process: they hold and the layer reports nothing (no hazard, no missing feature). That it would is shown
    /// first, by two planted faults.
    /// </summary>
    [Law("gpu-linux/validated", Alone = true, Slow = true)]
    public static void Validated() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: the gpu module's Linux laws run on Linux");
        }
        string[] manifests = ["/usr/share/vulkan/explicit_layer.d/VkLayer_khronos_validation.json", "/etc/vulkan/explicit_layer.d/VkLayer_khronos_validation.json",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local/share/vulkan/explicit_layer.d/VkLayer_khronos_validation.json")];
        if (!manifests.Any(File.Exists)) {
            throw new LawFailure("not run: the Khronos validation layer is not installed");
        }
        // No report says something only of a layer that is there and sees: each planted fault is reported.
        foreach (var (fault, report) in new[] { ("copy", "SYNC-HAZARD-WRITE-AFTER-WRITE"), ("layout", "VUID-vkCmdBeginRendering-pRenderingInfo-09592") }) {
            var planted = Validating(fault, "gpu-linux/resource-barriers");
            Assert.True(planted.Reports.Any(l => l.Contains(report, StringComparison.Ordinal)), $"the layer reports the planted fault '{fault}' as {report}: {planted.Reports.Count} reports; {planted.Run.Summary}");
        }
        var (child, reports, watched) = Validating(null, "gpu-linux/shape", "gpu-linux/resource-barriers", "gpu-linux/present", "gpu-linux/switch");
        Assert.True(reports.Count == 0, $"the validation layer reports {reports.Count}: {string.Join(" | ", reports.Distinct().Take(5))}");
        Console.WriteLine($"validated: {child.Summary}; no validation reports, from {watched} instances with synchronization validation; two planted faults are reported");
        Assert.True(child.Held(4), $"under validation: {child.Summary} {string.Join(" | ", child.Failures)}");
        Assert.True(watched >= 4, $"each of the four laws' instances has the layer, with synchronization validation on ({watched} say so)");
    }

    /// <summary>Laws in a child under the Khronos layer with synchronization validation: what it reports, and how many instances say it watches them.</summary>
    static (ChildRun Run, List<string> Reports, int Watched) Validating(string? fault, params string[] laws) {
        var child = ChildRun.Of(ChildRun.Only(laws), start => {
            start.Environment["VK_INSTANCE_LAYERS"] = "VK_LAYER_KHRONOS_validation";
            start.Environment["VK_KHRONOS_VALIDATION_VALIDATE_SYNC"] = "true";
            start.Environment["VK_LAYER_REPORT_FLAGS"] = "error,warn,info";
            start.Environment[ChildVariable] = "1";
            if (fault is not null) {
                start.Environment[FaultVariable] = fault;
            }
        });
        return (child, [.. child.Lines.Where(l => l.StartsWith("Validation Error", StringComparison.Ordinal) || l.StartsWith("Validation Warning", StringComparison.Ordinal))],
            // each instance says what is on, older layers by the feature's name and 1.4.370 as an item of its list
            child.Lines.Count(l => l.Contains("VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT", StringComparison.Ordinal) || l.Trim() == "- Synchronization"));
    }

    /// <summary>
    /// Set for a child with a fault planted in resource-barriers' program: "layout", its barrier leaves the target in another access's layout,
    /// or "copy", the copy after it waits for nothing. A program with no barrier at all between its two passes is not reported: the layer
    /// takes colour attachment writes as ordered.
    /// </summary>
    const string FaultVariable = "PUCK_LAWS_FAULT";
    static bool Planted(string fault) => Environment.GetEnvironmentVariable(FaultVariable) == fault;

    /// <summary>
    /// A hot switch of frame programs while frames present, through the node's Frames and its threads: every 60 frames the
    /// scene's number goes up and its frame program alternates between the slice's and one with a frame resource (two
    /// passes across a barrier into it, then the screen). Each is prepared on the swapchain thread into the program slot
    /// the frame does not draw and taken at a frame boundary, and the frame says drawn only once every frame in flight
    /// draws the new one; nothing is rewritten under execute (gpu-linux/validated runs this under synchronization
    /// validation).
    /// </summary>
    [Law("gpu-linux/switch", Alone = true, Slow = true)]
    public static void Switch() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the gpu module's Linux laws need an X server");
        }
        if (InChild("gpu-linux/switch")) {
            return;
        }
        _ = Laws.Gpu.Driver.Value;
        using var os = new OsLinuxLaws.Loaded(frames: true);
        var area = (nint)NativeMemory.AlignedAlloc((nuint)os.Frames("room"), 64);
        new Span<byte>((void*)area, (int)os.Frames("room")).Clear();
        var (slice, sliceBytes) = SliceProgram();
        OsLinuxLaws.Loaded.Serve(sliceBytes);
        var resource = ResourceProgram();
        var digests = (nint)NativeMemory.Alloc(96);
        Digest.Of(sliceBytes).Bytes.CopyTo(new Span<byte>((void*)digests, 32));
        Digest.Of(resource.Encode()).Bytes.CopyTo(new Span<byte>((void*)(digests + 32), 32));
        Plans.Slice.PresentSchema.Bytes.CopyTo(new Span<byte>((void*)(digests + 64), 32));
        var region = Region((-0.5, -0.2), (0.5, 0.2), true);
        try {
            if (os.Frames("open", os.Table, area) == 0) {
                throw new LawFailure("the node's Frames open a window and a device, where there are an X server and a Vulkan device");
            }
            // As the node runs them: the swapchain worker until finish asks it to end, and the platform thread's pump until
            // the frame is done; this thread is the frame thread, then the platform thread's finish.
            var pumping = true;
            var helpers = new[] {
                new Thread(() => {
                    while (os.Frames("swapchain", os.Table, area) != 0) { }
                    os.Frames("ended", area);
                }) { IsBackground = true },
                new Thread(() => { while (Volatile.Read(ref pumping)) { os.Frames("platform", os.Table, area, 0); } }) { IsBackground = true },
            };
            foreach (var t in helpers) {
                t.Start();
            }
            const int Frames = 420, Every = 60;
            var held = new List<(int Frame, long Number)>();
            var last = 0L;
            var longest = 0.0;
            var at = Stopwatch.GetTimestamp();
            for (var f = 0; f < Frames; f++) {
                var number = 1 + (f / Every);
                var program = digests + (number % 2 == 1 ? 0 : 32);
                var now = os.Frames("frame", os.Table, area, number, region, digests + 64, program, 16, 60, 0);
                if (now != last) {
                    held.Add((f, now));
                    last = now;
                }
                var t = Stopwatch.GetTimestamp();
                longest = Math.Max(longest, (t - at) * 1000.0 / Stopwatch.Frequency);
                at = t;
            }
            var frames = new Places(area, new Layouts(os.Compiled, "Frames", "Area"))["gpu.frames"];
            Volatile.Write(ref pumping, false);
            Assert.True(helpers[1].Join(5000), "the platform pump ends");
            os.Frames("ended", area);                     // the frame thread is done
            var finished = Stopwatch.StartNew();          // the swapchain worker and the frame thread: asked until done
            while ((os.Frames("finish", os.Table, area, 0, 2) & 0xFF) == 0) {
                Assert.True(finished.Elapsed < TimeSpan.FromSeconds(30), "finish says done within 30 s");
            }
            Assert.True(helpers[0].Join(5000), "the swapchain worker ends at finish");
            Console.WriteLine($"switch: {frames} frames presented of {Frames}; drawn {string.Join(", ", held.Select(h => $"{h.Number} at frame {h.Frame}"))}; longest frame {longest:F1} ms");
            Assert.Equal(string.Join(" ", Enumerable.Range(1, Frames / Every)), string.Join(" ", held.Select(h => h.Number)), "every scene is drawn, in order, each once its frames in flight all draw it");
            Assert.True(held.Zip(held.Skip(1)).All(x => x.Second.Frame - x.First.Frame >= 3), "a scene is drawn only after three frames of it");
            Assert.True(frames >= Frames - 30, $"frames present through the switches ({frames} of {Frames})");
            Assert.True(longest < 150, $"no frame stalls across a switch: the longest took {longest:F1} ms");
        } finally {
            NativeMemory.Free((void*)digests);
            NativeMemory.Free((void*)region);
            NativeMemory.AlignedFree((void*)area);
        }
    }

    [DllImport("libc", EntryPoint = "mmap", SetLastError = true)] static extern nint mmap(nint address, nuint length, int protection, int flags, int fd, nint offset);
    [DllImport("libc", EntryPoint = "munmap", SetLastError = true)] static extern int munmap(nint address, nuint length);

    /// <summary>
    /// The window's helpers end before their area goes: the node's platform thread calls Frames.finish, then releases the
    /// area (the node's scratch pool, or a law's memory). With the swapchain worker held past finish's bound once quit is
    /// asked (a test hook in this law: a slow device's step), finish must not return done while the worker still runs,
    /// and the caller asks again until it does; the area is released only after both helpers have ended. The area is
    /// mapped pages, released by munmap, so a helper that touches it after that crashes this law's child run.
    /// </summary>
    [Law("gpu-linux/finish-slow-worker", Alone = true, Slow = true)]
    public static void FinishSlowWorker() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the gpu module's Linux laws need an X server");
        }
        if (InChild("gpu-linux/finish-slow-worker")) {
            return;
        }
        _ = Laws.Gpu.Driver.Value;
        using var os = new OsLinuxLaws.Loaded(frames: true);
        var room = (nuint)os.Frames("room");
        var area = mmap(0, room, 3, 0x22, -1, 0);       // PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS: zeroed
        Assert.True(area != -1, "mmap of the Frames area");
        var (_, sliceBytes) = SliceProgram();
        OsLinuxLaws.Loaded.Serve(sliceBytes);
        var digests = (nint)NativeMemory.Alloc(96);
        Digest.Of(sliceBytes).Bytes.CopyTo(new Span<byte>((void*)digests, 32));
        Plans.Slice.PresentSchema.Bytes.CopyTo(new Span<byte>((void*)(digests + 64), 32));
        var region = Region((-0.5, -0.2), (0.5, 0.2), true);
        var released = false;
        try {
            if (os.Frames("open", os.Table, area) == 0) {
                throw new LawFailure("the node's Frames open a window and a device, where there are an X server and a Vulkan device");
            }
            const int Hold = 3000;                       // ms the worker is held once quit is asked: past finish's bound
            var pumping = true;
            var held = Stopwatch.StartNew();
            var helpers = new[] {
                new Thread(() => {
                    var quitAsked = false;
                    var quit = new Places(area, new Layouts(os.Compiled, "Frames", "Area"));
                    while (true) {
                        if (!quitAsked && quit["quit"] != 0) {
                            quitAsked = true;
                            held.Restart();
                            Thread.Sleep(Hold);          // the hook: a step that outlasts finish's bound
                        }
                        if (os.Frames("swapchain", os.Table, area) == 0) {
                            break;
                        }
                    }
                    os.Frames("ended", area);
                }) { IsBackground = true },
                new Thread(() => { while (Volatile.Read(ref pumping)) { os.Frames("platform", os.Table, area, 0); } }) { IsBackground = true },
            };
            foreach (var t in helpers) {
                t.Start();
            }
            for (var f = 0; f < 120; f++) {
                os.Frames("frame", os.Table, area, 1, region, digests + 64, digests, 16, 60, 0);
            }
            Volatile.Write(ref pumping, false);
            Assert.True(helpers[1].Join(5000), "the platform pump ends");
            os.Frames("ended", area);                     // the frame thread is done
            // The platform thread's finish, asked again until it says the helpers have ended and the window is closed.
            var calls = new List<double>();
            var watch = Stopwatch.StartNew();
            while (true) {
                var call = Stopwatch.StartNew();
                var done = os.Frames("finish", os.Table, area, 0, 2) & 0xFF;
                calls.Add(call.Elapsed.TotalMilliseconds);
                if (done != 0 || watch.Elapsed > TimeSpan.FromSeconds(30)) {
                    break;
                }
            }
            var alive = helpers[0].IsAlive;
            Console.WriteLine($"finish-slow-worker: finish called {calls.Count} times ({string.Join(", ", calls.Select(c => $"{c:F0} ms"))}); the worker held {Hold} ms; alive when finish said done: {alive}");
            Assert.True(!alive, $"finish says done only once the swapchain worker has ended (it returned after {watch.Elapsed.TotalMilliseconds:F0} ms, the worker held {Hold} ms)");
            Assert.True(helpers[0].Join(5000), "the swapchain worker ends");
            Assert.True(calls.Count > 1, "the first finish said the worker had not stopped");
            munmap(area, room);
            released = true;
        } finally {
            NativeMemory.Free((void*)digests);
            NativeMemory.Free((void*)region);
            if (!released) {
                munmap(area, room);                      // a helper still running crashes here: this law's child fails
            }
        }
    }

    /// <summary>The variables that turn on Steam's implicit layers (each layer's enable_environment).</summary>
    static readonly string[] SteamLayerSwitches = ["ENABLE_VK_LAYER_VALVE_steam_overlay_1", "ENABLE_VK_LAYER_VALVE_steam_fossilize_1", "ENABLE_LAYER_MESA_ANTI_LAG"];

    /// <summary>
    /// The laws named, run by this runner in a child process (so a crash fails the caller's law, not the runner), with only
    /// the layers named in enable turned on, optionally under synchronization validation: its lines, its summary line and
    /// its exit code.
    /// </summary>
    static ChildRun Child(string[] enable, bool validate, params string[] laws) => ChildRun.Of(ChildRun.Only(laws), start => {
        start.Environment[ChildVariable] = "1";
        foreach (var name in SteamLayerSwitches.Append("MANGOHUD")) {
            start.Environment.Remove(name);
        }
        foreach (var name in enable) {
            start.Environment[name] = "1";
        }
        start.Environment["VK_LOADER_DEBUG"] = "layer";
        Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "puck-fossilize"));
        start.Environment["STEAM_FOSSILIZE_DUMP_PATH"] = Path.Combine(Path.GetTempPath(), "puck-fossilize", "dump");   // Steam's pipeline cache, not the working tree
        if (validate) {
            start.Environment["VK_INSTANCE_LAYERS"] = "VK_LAYER_KHRONOS_validation";
            start.Environment["VK_KHRONOS_VALIDATION_VALIDATE_SYNC"] = "true";
        }
    });

    /// <summary>Set in a child run's environment: a law that runs itself in a child runs inline there.</summary>
    const string ChildVariable = "PUCK_LAWS_CHILD";

    /// <summary>
    /// Runs the law in a child process (with this process's layers and validation), so a crash in the driver, a layer or
    /// gpu after the law's threads end fails this law instead of ending the runner: true when it did, its lines echoed and
    /// its outcome this law's; false inside the child, where the law runs inline.
    /// </summary>
    static bool InChild(string law) {
        if (Environment.GetEnvironmentVariable(ChildVariable) == "1") {
            return false;
        }
        var child = ChildRun.Of(ChildRun.Only(law), start => start.Environment[ChildVariable] = "1");
        var lines = child.Lines;
        foreach (var line in lines.Where(l => l.Length > 0 && !l.StartsWith("peak ", StringComparison.Ordinal) && !l.StartsWith("memory: ", StringComparison.Ordinal) && !l.Contains("laws hold", StringComparison.Ordinal) && !l.StartsWith("pass ", StringComparison.Ordinal) && !l.StartsWith("FAIL ", StringComparison.Ordinal))) {
            Console.WriteLine(line);
        }
        if (child.Summary == "(no summary)") {
            throw new LawFailure($"{law} in a child ended with {child.Exit} (signal {(child.Exit > 128 ? child.Exit - 128 : 0)}) before its summary: it did not end through the runner (a crash leaves its stacks with coredumpctl)");
        }
        var notRun = lines.FirstOrDefault(l => l.StartsWith(law + " (", StringComparison.Ordinal) && l.Contains("): not run: ", StringComparison.Ordinal));
        if (notRun is not null) {
            throw new LawFailure(notRun[(notRun.IndexOf("): not run: ", StringComparison.Ordinal) + 3)..]);
        }
        Assert.True(child.Held(1), $"{law} in a child: {child.Summary} {string.Join(" | ", child.Failures)}");
        return true;
    }

    /// <summary>The instance layers the loader inserted, by its VK_LOADER_DEBUG=layer lines.</summary>
    static List<string> Inserted(string[] lines) => lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, "Insert instance layer \"([^\"]+)\"")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();

    /// <summary>
    /// The present and validated laws again with Steam's implicit Vulkan layers enabled per process, as Steam enables them
    /// for a game (its overlay and pipeline cache, Mesa's anti-lag), beside a run without them: every layer the loader
    /// inserted is named, present_id2, present_wait2, swapchain maintenance and present timing survive (the same
    /// features), and the laws hold, validation's included. MangoHud (Gaming Mode's performance overlay, on only when a
    /// player turns it on; Gaming Mode's own performance overlay is mangoapp, another process) runs apart, without
    /// validation, and is reported, not failed. Here it stalls a resize's frames (41 to 43 ms) and synchronization
    /// validation reports only its own render passes (gpu records none); gpu-linux/mangohud-replace holds it to no crash
    /// when swapchains are replaced.
    /// No Steam setting is changed.
    /// </summary>
    [Law("gpu-linux/steam-layers", Alone = true, Slow = true, Within = 120)]   // three child runs, one of them of four laws under validation: 33 s
    public static void SteamLayers() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the gpu module's Linux laws need an X server");
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!File.Exists(Path.Combine(home, ".local/share/vulkan/implicit_layer.d/steamoverlay_x86_64.json"))) {
            throw new LawFailure("not run: Steam's implicit layers are not installed for this user");
        }
        static string Of(string[] lines, string prefix) => lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal)) ?? "(none)";
        static string Features(string present) => System.Text.RegularExpressions.Regex.Match(present, "features (0x[0-9a-f]+)").Groups[1].Value;
        static string Short(string present) => System.Text.RegularExpressions.Regex.Match(present, "frame call-to-call median [^;]*; frames over one refresh by more than 1 ms: \\d+ \\[[^\\]]*\\], \\d+ of them missed vblanks").Value;

        var plain = Child([], false, "gpu-linux/present");
        var steam = Child(SteamLayerSwitches, false, "gpu-linux/present", "gpu-linux/validated");
        var mango = Child(["MANGOHUD"], false, "gpu-linux/present");
        var (without, with, withMango) = (Inserted(plain.Lines), Inserted(steam.Lines), Inserted(mango.Lines));
        var (presentPlain, presentSteam, presentMango) = (Of(plain.Lines, "present (under"), Of(steam.Lines, "present (under"), Of(mango.Lines, "present (under"));
        Console.WriteLine($"steam-layers: none: layers {string.Join(", ", without)}; {Short(presentPlain)}; features {Features(presentPlain)}");
        Console.WriteLine($"steam-layers: Steam's: layers {string.Join(", ", with)}; {Short(presentSteam)}; features {Features(presentSteam)}; {Of(steam.Lines, "validated")}");
        Console.WriteLine($"steam-layers: MangoHud: layers {string.Join(", ", withMango)}; {(presentMango == "(none)" ? $"the process ended with {mango.Exit} before its report" : $"{Short(presentMango)}; features {Features(presentMango)}")}; {mango.Summary}");
        Assert.True(plain.Held(1), $"without Steam's layers: {plain.Summary}");
        Assert.True(steam.Held(2), $"with Steam's layers: {steam.Summary} {string.Join(" | ", steam.Failures)}");
        foreach (var layer in new[] { "VK_LAYER_VALVE_steam_overlay_64", "VK_LAYER_VALVE_steam_fossilize_64", "VK_LAYER_MESA_anti_lag" }) {
            Assert.True(with.Contains(layer), $"the loader inserted {layer} (it inserted {string.Join(", ", with)})");
            Assert.True(!without.Contains(layer), $"without Steam's layers, no {layer}");
        }
        Assert.True(withMango.Contains("VK_LAYER_MANGOHUD_overlay_x86_64"), $"the loader inserted MangoHud (it inserted {string.Join(", ", withMango)})");
        Assert.Equal(Features(presentPlain), Features(presentSteam), "present_id2, present_wait2, swapchain maintenance, statistics and present timing are the same under Steam's layers");
        if (presentMango != "(none)") {
            Assert.Equal(Features(presentPlain), Features(presentMango), "and under MangoHud");
        }
    }
    /// <summary>
    /// MangoHud (the Deck's performance overlay when a player turns it on) over gpu-linux/present, whose two resizes replace
    /// the swapchain and retire the old ones, in eight child runs: none crashes (each reaches its summary and exits 0 or 1)
    /// and each retires every swapchain it replaced. Its timing may fail: MangoHud's swapchain creation stalls a resize's
    /// handover frame by 40 ms or more, which misses vblanks and is reported, not failed here. MangoHud's
    /// layer frees a swapchain's state in vkDestroySwapchainKHR while its acquire and present hooks on another thread may
    /// still use it, which Vulkan allows; gpu's worker destroys a retired swapchain only while the frame thread is between
    /// presents (src/gpu/swapchains.puck, Gate).
    /// </summary>
    [Law("gpu-linux/mangohud-replace", Alone = true, Slow = true, Within = 180)]   // eight child runs of six seconds each
    public static void MangoHudReplace() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the gpu module's Linux laws need an X server");
        }
        const int Runs = 8;
        var runs = new List<ChildRun>();
        for (var i = 0; i < Runs; i++) {
            runs.Add(Child(["MANGOHUD"], false, "gpu-linux/present"));
            if (i == 0 && !Inserted(runs[0].Lines).Contains("VK_LAYER_MANGOHUD_overlay_x86_64")) {
                throw new LawFailure("not run: MangoHud's layer is not installed");
            }
        }
        static string Replaced(string[] lines) => lines.Select(l => System.Text.RegularExpressions.Regex.Match(l, "(\\d+) swapchains built, (\\d+) retired")).FirstOrDefault(m => m.Success)?.Value ?? "no report";
        static bool Retired(string[] lines) => System.Text.RegularExpressions.Regex.Match(string.Join("\n", lines), "(\\d+) swapchains built, (\\d+) retired") is { Success: true } m && int.Parse(m.Groups[1].Value) - 1 == int.Parse(m.Groups[2].Value) && int.Parse(m.Groups[1].Value) > 1;
        static string Failed(string[] lines) => System.Text.RegularExpressions.Regex.Replace(lines.FirstOrDefault(l => l.StartsWith("FAIL", StringComparison.Ordinal)) ?? "", " \\([0-9.]+ ms\\)", "");
        var crashed = runs.Where(r => r.Summary == "(no summary)" || r.Exit is not (0 or 1)).ToList();
        Console.WriteLine($"mangohud-replace: {Runs - crashed.Count} of {Runs} runs without a crash; exits {string.Join(" ", runs.Select(r => r.Exit))}; {string.Join("; ", runs.Select(r => Replaced(r.Lines)))}; present held in {runs.Count(r => r.Exit == 0)} ({string.Join(" | ", runs.Select(r => Failed(r.Lines)).Where(f => f != "").Distinct())})");
        Assert.Equal(0, crashed.Count, $"runs under MangoHud that crashed (exits {string.Join(" ", crashed.Select(r => r.Exit))})");
        Assert.True(runs.All(r => Retired(r.Lines)), "each run replaced swapchains and retired every one it replaced");
    }
    /// <summary>
    /// FRM02 (spec/frame.md §2): a pipeline whose driver reports a non-zero spill or scratch statistic is refused, the
    /// statistic logged by its name and value. Over a stand-in statistics table (VkPipelineExecutableStatisticKHR, 544
    /// bytes each) handed to Drawing's check: the statistic among zeroed others and NVIDIA's spill-free
    /// Local Memory Size is the one refused, and the line names the pass, the device, the statistic and its value.
    /// </summary>
    static void Refuses(string statistic, uint format, ulong value) {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: the gpu module's Linux laws run on Linux");
        }
        using var os = new OsLinuxLaws.Loaded(gpu: true);
        var before = OsLinuxLaws.Lines.Count;
        var refused = Statistics(os, [("Spilled SGPRs", 2, 0), ("Local Memory Size", 2, 68719476736), (statistic, format, value), ("Scratch size", 2, 0)], 3);
        var lines = OsLinuxLaws.Lines.Skip(before).Where(l => l.StartsWith("FRM02", StringComparison.Ordinal)).ToList();
        Assert.Equal(1L, refused, $"{statistic} = {value}: one statistic refused");
        Assert.Equal($"FRM02: pipeline 3 on Stand-in GPU reports {statistic} = {value}: it spills, which ACO has miscompiled; simplify the pass or split it", string.Join(" | ", lines), "the FRM02 line");
    }

    static long Statistics(OsLinuxLaws.Loaded os, (string Name, uint Format, ulong Value)[] stats, uint pass) {
        var table = (nint)NativeMemory.AllocZeroed((nuint)(544 * stats.Length));
        var named = (nint)NativeMemory.AllocZeroed(256);
        try {
            Encoding.ASCII.GetBytes("Stand-in GPU").CopyTo(new Span<byte>((void*)named, 256));
            for (var i = 0; i < stats.Length; i++) {
                var st = table + 544 * i;
                *(uint*)st = 1000269004;                 // VK_STRUCTURE_TYPE_PIPELINE_EXECUTABLE_STATISTIC_KHR
                Encoding.ASCII.GetBytes(stats[i].Name).CopyTo(new Span<byte>((void*)(st + 16), 255));
                *(uint*)(st + 528) = stats[i].Format;
                *(ulong*)(st + 536) = stats[i].Value;
            }
            return os.In("Drawing", "refused_statistics", os.Table, table, stats.Length, pass, named);
        } finally {
            NativeMemory.Free((void*)table);
            NativeMemory.Free((void*)named);
        }
    }

    /// <summary>RADV's spilled scalar registers (FRM02).</summary>
    [Law("gpu-linux/frm02-spilled-sgprs", Alone = true)]
    public static void Frm02SpilledSgprs() => Refuses("Spilled SGPRs", 2, 4);

    /// <summary>RADV's spilled vector registers (FRM02).</summary>
    [Law("gpu-linux/frm02-spilled-vgprs", Alone = true)]
    public static void Frm02SpilledVgprs() => Refuses("Spilled VGPRs", 2, 12);

    /// <summary>RADV's scratch, in bytes (FRM02).</summary>
    [Law("gpu-linux/frm02-scratch-size", Alone = true)]
    public static void Frm02ScratchSize() => Refuses("Scratch size", 2, 1024);

    /// <summary>NVIDIA's stack, in bytes (FRM02).</summary>
    [Law("gpu-linux/frm02-stack-size", Alone = true)]
    public static void Frm02StackSize() => Refuses("Stack Size", 2, 64);

    /// <summary>
    /// No refusal for a spill-free table: every spill and scratch statistic zero, NVIDIA's Local Memory Size of
    /// 68719476736 (spec/frame.md §2: not a spill), and statistics whose names merely mention spills or stacks.
    /// </summary>
    [Law("gpu-linux/frm02-spill-free", Alone = true)]
    public static void Frm02SpillFree() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: the gpu module's Linux laws run on Linux");
        }
        using var os = new OsLinuxLaws.Loaded(gpu: true);
        var before = OsLinuxLaws.Lines.Count;
        var refused = Statistics(os, [("Spilled SGPRs", 2, 0), ("Spilled VGPRs", 2, 0), ("Scratch size", 2, 0), ("Stack Size", 2, 0),
            ("Local Memory Size", 2, 68719476736), ("SGPRs", 2, 108), ("VGPRs", 2, 16), ("Spill-free waves", 2, 9), ("Stack frames", 2, 2)], 0);
        Assert.Equal(0L, refused, "nothing refused");
        Assert.True(!OsLinuxLaws.Lines.Skip(before).Any(l => l.StartsWith("FRM02", StringComparison.Ordinal)), "no FRM02 line");
    }
}
