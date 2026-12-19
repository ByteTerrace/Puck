using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Run the linked GUI stub on the Windows desktop, with the real gates, HostTable, workers and store.</summary>
public static partial class StubLaws {
    internal static Source SourceFile(string file) => new(Path.GetFileName(file), File.ReadAllText(file));

    internal static Compiled Build(IEnumerable<Source> sources, bool compose = false) {
        var c = new Session().Compile([.. sources], compose);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c;
    }

    sealed class Report(byte[] bytes) {
        public uint Word(int offset) => BitConverter.ToUInt32(bytes, offset);
        public ulong Long(int offset) => BitConverter.ToUInt64(bytes, offset);
        public uint Features => Word(4);
    }

    // Check the real Scheduler plans as well as the isolated GUI workloads. This needs no GPU.
    [Law("os-win/binding")]
    public static void PlatformBinding() {
        var c = MappedModules.Node.Value;
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var gpu = c.Modules["Gpu"];
        foreach (var (name, implementation) in new[] { ("Windows", "Win"), ("Linux", "Linux") }) {
            var plan = c.Worlds.Single(w => w.World == name).Plan;
            var os = c.Modules[implementation];
            Assert.True(plan.Code.Any(e => e.Image == os.Image), $"{name} plan instances {implementation}");
            var entry = plan.Code.Single(e => e.Image == gpu.Image);
            var imports = gpu.Code!.Imports.Zip(entry.Slots).Where(p => p.First.Interface == os.Interface.Hash).ToArray();
            Assert.True(imports.Length > 0 && imports.All(p => plan.Code[(int)p.Second.Target].Image == os.Image),
                $"the shared GPU image calls {implementation} on {name}");
        }
    }

    static Report Run(int test) {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
        var slice = Slices.First;
        var world = slice.Worlds.Single().Plan;
        Assert.Equal(16u, world.PresentSize, "two fixed coordinates");
        var frame = slice.Worlds.Single().Bytes[world.FrameProgram];
        if (test == 5) {
            frame = WithResource(FrameProgram.Decode(frame)).Encode();
        }
        var dir = Path.Combine(Paths.Root, "bootstrap", "Laws", "Win");
        var source = File.ReadAllText(Path.Combine(dir, "Driver.puck")) +
            $"\nconst test: u32 = {test}\nconst program: [u8; 32] = ({Table(Digest.Of(frame))})\nconst schema: [u8; 32] = ({Table(world.PresentSchema)})\n";
        var os = SourceFile(Path.Combine(Src, "os", "os.puck"));
        var gpu = SourceFile(Path.Combine(Src, "gpu", "gpu.puck"));
        var win = Path.Combine(Src, "os", "win", "win.puck");
        Assert.True(File.Exists(win), "missing Os implementation src/os/win/win.puck");
        var xcb = SourceFile(Path.Combine(Src, "os", "linux", "linux.puck"));
        var c = Build([os, gpu, xcb, SourceFile(win), new Source("Driver.puck", source),
            SourceFile(Path.Combine(dir, "Desktop.puck")), SourceFile(Path.Combine(dir, "Stimulus.puck")),
            SourceFile(Path.Combine(dir, "Node.puck"))], true);
        Assert.Equal("Os", c.Modules["Win"].Implements, "Win implements Os");
        var plan = c.Worlds.Single().Plan;
        Assert.True(plan.Code.Any(e => e.Image == c.Modules["Win"].Image) &&
            plan.Code.All(e => e.Image != c.Modules["Linux"].Image), "only the instanced Os is in the Windows plan");
        if (test == 2) {
            var linux = Build([os, xcb, gpu]);
            Assert.Equal(linux.Modules["Gpu"].Image, c.Modules["Gpu"].Image, "identical GPU image in both compositions");
            Console.WriteLine($"gpu PKM {c.Modules["Gpu"].Image}, frame {world.FrameProgram}");
        }
        var store = Fresh($"win-{test}");
        var objects = Directory.CreateDirectory(Path.Combine(store, "objects")).FullName;
        foreach (var (id, bytes) in c.Products.Concat(slice.Products)) {
            File.WriteAllBytes(Path.Combine(objects, id.ToString()), bytes);
        }
        if (test == 5) { Put(store, frame); }
        var (exit, output) = RunProgram(Linked.Value, "plan", store, plan.Hash.ToString());
        Console.Write(output);
        Assert.Equal(0, exit, "GUI stub exit");
        Assert.True(!output.Contains("Validation Error", StringComparison.Ordinal), "Vulkan validation rejected a call");
        Assert.True(output.Contains("finished", StringComparison.Ordinal), "the mapped driver finished");
        var report = new Report(Directory.EnumerateFiles(objects).Where(f => new FileInfo(f).Length == 32768)
            .Select(File.ReadAllBytes).Single(b => BitConverter.ToUInt32(b) == 0x57554B50));
        Assert.Equal((640UL << 32) | 360, report.Long(32), "initial client size");
        Assert.Equal(1u, report.Word(20), "WM_CLOSE delivered before destruction");
        return report;
    }

    static void Near(uint pixel, bool shape, string what) {
        static int Srgb(double v) => (int)Math.Round(255 * (1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        double[] expected = shape ? [1, 0.6, 0.1] : [0.05, 0.05, 0.08];
        for (var i = 0; i < 3; i++) {
            var value = (byte)(pixel >> ((2 - i) * 8));
            Assert.True(Math.Abs(value - Srgb(expected[i])) <= 2, $"{what}: {pixel:x8}, channel {i} expected {Srgb(expected[i])} within 2");
        }
    }

    static void Client(Report r, bool shape) {
        var bgr = r.Word(100); // GetPixel returns a COLORREF.
        Near(((bgr & 255) << 16) | (bgr & 0xff00) | (bgr >> 16), shape, "DWM client pixel");
        Console.WriteLine($"client COLORREF 0x{bgr:x8}, features 0x{r.Features:x}");
    }

    [Law("os-win/window", Slow = true)]
    public static void Window() {
        var r = Run(1);
        Client(r, false);
        Assert.Equal(1u, r.Word(8), "one WM_SIZE event");
        Assert.Equal((800u << 16) | 450, r.Word(12), "event dimensions");
        Assert.Equal((800UL << 32) | 450, r.Long(40), "resized client");
        Assert.Equal((512u << 16) | 288, r.Word(208), "second window resized before first pump");
    }

    [Law("gpu-win/shape", Slow = true)]
    public static void Shape() {
        var r = Run(2);
        for (var i = 0; i < 3; i++) {
            Near(r.Word(64 + i * 12), i == 0, "interpolated centroid");
            Near(r.Word(68 + i * 12), i == 1, "current centroid");
            Near(r.Word(72 + i * 12), false, "corner");
        }
        Assert.Equal((640UL << 32) | 360, r.Long(24), "worker and platform agree on client pixels");
        Client(r, true);
    }

    [Law("os-win/input", Slow = true)]
    public static void Input() {
        var r = Run(4);
        var events = new List<string>();
        uint last = 0;
        for (var i = 0; i < (int)r.Long(64); i++) {
            var p = 128 + i * 16;
            var kind = r.Word(p) & 65535;
            if (r.Word(p) == 5) { continue; } // real mouse motion
            Assert.True(last <= r.Word(p + 12), "event time never went backwards");
            last = r.Word(p + 12);
            events.Add($"{kind}:{r.Word(p) >> 16}@{r.Word(p + 4)}={unchecked((int)r.Word(p + 8))}");
        }
        Assert.Equal("3:119@0=1 4:2@0=43459 4:4@0=-2103861264 3:119@0=0 6:1@0=1 6:1@0=0 5:1@0=-120 " +
            "1:0@2=32767 1:1@2=32767 1:3@2=-1234 1:2@2=32767 2:544@2=1 2:304@2=1 " +
            "1:2@2=0 2:544@2=0 2:304@2=0 1:0@2=0 1:1@2=0 1:3@2=0",
            string.Join(" ", events), "key, UTF-8, pointer, XInput changes and disconnect");
        Console.WriteLine($"input: {events.Count} ordered events across ring wrap, last at {last} ms");
    }

    /// <summary>
    /// 300 frames and two resizes on the desktop. The display is what the swapchain's surface says of it
    /// (VkSwapchainTimingPropertiesEXT): fixed, and a frame is then late by its refreshes, or variable, where a frame is its own
    /// refresh and only steadiness and stalls count. DWM's composition rate is another monitor's on a desk with two.
    /// </summary>
    [Law("gpu-win/present", Slow = true)]
    public static void Present() {
        var r = Run(3);
        var (cycle, mode) = (r.Long(31488) / 1e6, r.Word(31496));
        var gaps = Enumerable.Range(1, 299).Select(i => (Frame: i, Ms: (r.Long(264 + 8 * i) - r.Long(256 + 8 * i)) / 1e6)).ToArray();
        var sorted = gaps.Select(g => g.Ms).Order().ToArray();
        // the interval the frame thread keeps: the display's cycle where that is fixed, else what it did
        var target = mode == 1 ? cycle : Math.Max(cycle, sorted[149]);
        var stalls = gaps.Where(g => g.Ms > target * 1.5).ToArray();
        var late = gaps.Count(g => g.Ms > target + 1);
        var changes = Enumerable.Range(0, 300).Where(i => r.Word(2688 + i * 4) != (i == 0 ? 0 : r.Word(2684 + i * 4))).ToArray();
        var builds = r.Word(128);
        var extent = r.Long(24);
        Console.WriteLine($"display {(mode == 1 ? $"fixed, {cycle:F3} ms" : mode == 2 ? $"variable (VRR), at shortest {cycle:F3} ms" : "does not say its refresh")}; " +
            $"{r.Long(120) - r.Word(212)}/300 presented, {r.Word(136)} skipped, call-to-call median {sorted[149]:F3} ms, p5 {sorted[15]:F3}, p95 {sorted[283]:F3}, max {sorted[^1]:F3} ms, " +
            $"{stalls.Length} over 1.5 targets of {target:F3} ms{(mode == 1 ? $", {late} over one refresh by 1 ms" : "")}, SUBOPTIMAL acquire {r.Word(148)} present {r.Word(152)}, OUT_OF_DATE {r.Word(156)}, " +
            $"handovers [{string.Join(" ", changes)}], builds {builds} ({r.Word(112) - r.Word(108)}, {builds - r.Word(112)} per resize), " +
            $"retired {r.Word(132)}, extent {extent >> 32}x{(uint)extent}, features 0x{r.Features:x}");
        // where the frame thread was in each stall (gpu.puck, costs)
        string[] parts = ["slot fence", "acquire", "record", "submit", "present", "wait for n - 2", "handover"];
        foreach (var (frame, ms) in stalls) {
            var at = 12288 + frame * 64;
            Console.WriteLine($"stall: frame {frame}, {ms:F1} ms: " + string.Join(", ", parts.Select((name, i) => (name, Ms: r.Word(at + 16 + i * 4) / 1e6)).Where(p => p.Ms > 0.5).Select(p => $"{p.name} {p.Ms:F1}")) +
                (r.Word(at + 44) == 0 ? "" : $" (VkResult {(int)r.Word(at + 44)})"));
        }
        if ((r.Features & 1) != 0) {
            var waits = Enumerable.Range(0, (int)Math.Min(r.Word(144), 64)).Select(i => (Id: r.Long(4096 + i * 16), Ns: r.Long(4104 + i * 16))).OrderBy(o => o.Id).ToArray();
            Assert.True(waits.Length > 10 && Math.Abs((double)waits[^1].Ns - r.Long(2656)) < 1e9, "present_wait2 observes presents, in host nanoseconds");
        }
        if ((r.Features & 16) != 0) {
            Assert.Equal(0u, r.Word(180), "query timing domains");
            Assert.True(Enumerable.Range(0, (int)r.Word(184)).Any(i => r.Word(6208 + 4 * i) == r.Word(176) && r.Long(6272 + 8 * i) == r.Long(168)),
                "the swapchain advertised the chosen timing domain");
            Assert.True(mode != 0 && cycle is > 1 and < 100, $"the surface says what its display does: mode {mode}, {cycle} ms");
            // frame f is present f + 1; a clock of 0 is now_ns's
            var shown = Enumerable.Range(0, 300).Select(f => (Frame: f, Began: r.Long(12288 + f * 64 + 8) / 1e6, Pixel: r.Long(7176 + f * 16) / 1e6, Clock: r.Word(7168 + f * 16), Serial: r.Word(7172 + f * 16)))
                .Where(o => o.Pixel != 0).ToArray();
            Assert.True(shown.All(o => o.Clock == 0), "scan-outs are in host nanoseconds");
            var steps = shown.Zip(shown.Skip(1)).Where(p => p.First.Frame + 1 == p.Second.Frame).Select(p => (p.Second.Frame, Pixel: p.Second.Pixel - p.First.Pixel, Call: p.Second.Began - p.First.Began)).ToArray();
            var latency = shown.Select(o => o.Pixel - o.Began).Order().ToArray();
            var pixel = steps.Select(s => s.Pixel).Order().ToArray();
            // a moving thing is drawn where it is when its frame begins: what the screen shows is uneven by the difference
            var uneven = steps.Select(s => Math.Abs(s.Pixel - s.Call)).Order().ToArray();
            var offGrid = pixel.Count(ms => Math.Abs(ms / cycle - Math.Round(ms / cycle)) > 0.05);
            Console.WriteLine($"first pixel: {shown.Length}/300 reported (domain {r.Word(176)}, {r.Word(184)} offered), intervals median {pixel[pixel.Length / 2]:F3} ms, max {pixel[^1]:F3}, " +
                $"{pixel.Count(ms => ms > target * 1.5)} over 1.5 targets, {offGrid} not whole refreshes; after its call min {latency[0]:F1}, median {latency[latency.Length / 2]:F1}, max {latency[^1]:F1} ms; " +
                $"motion uneven by median {uneven[uneven.Length / 2]:F2}, max {uneven[^1]:F2} ms, {uneven.Count(ms => ms > cycle / 2)} frames by over half a refresh");
            Assert.True(steps.Length > 250, $"first pixels of consecutive frames: {steps.Length}");
            Assert.True(latency[0] > 0 && latency[^1] < 500, "a first pixel follows its frame's call");
            Assert.True(mode != 1 || offGrid == 0, $"a fixed display refreshes by whole cycles ({offGrid} intervals did not)");
        }
        Assert.Equal(r.Word(156), r.Word(212), "no failed present except OUT_OF_DATE on resize");
        Assert.True(r.Long(120) - r.Word(212) >= 290 && sorted[^1] < 150, "frame session within bounds");
        Assert.Equal(2u, r.Word(8), "two size events");
        Assert.Equal((800u << 16) | 450, r.Word(12), "first resize");
        Assert.Equal((960u << 16) | 540, r.Word(16), "second resize");
        Assert.Equal((960UL << 32) | 540, extent, "swapchain follows the last resize");
        Assert.True(r.Word(108) == 1 && r.Word(112) > 1 && builds > r.Word(112) && builds <= 5, "bounded rebuilds for both resizes");
        Assert.Equal(builds - 1, r.Word(132), "all old swapchains retired");
    }

    // The workload of gpu-linux/resource-barriers with the compiled slice's own shaders.
    static FrameProgram WithResource(FrameProgram slice) {
        var draw = slice.Passes[0];
        var constants = new ByteWriter();
        foreach (var x in new float[] { 0, 0, .5f, 0, 1, 0, 1, .5f, .5f, .5f, 0, 0, 1, 1 }) {
            constants.F32(x);
        }
        var start = (uint)slice.Constants.Length;
        PushSource[] From(uint at) => [new(PushSource.Constant, 0, 2, at, 0), new(PushSource.Constant, 8, 1, at + 8, 0), new(PushSource.Constant, 16, 4, at + 12, 0)];
        return slice with {
            Resources = new FrameResource[] { new(1, TexelFormat.Rgba8Unorm, 64, 64, 0, Usage.ColorTarget | Usage.CopySource, 0) },
            Passes = new FramePass[] {
                draw with { Target = 0, Clear = new float[] { 1, 0, 0, 1 }, Push = From(start) },
                draw with { Target = 0, Load = 1, Push = From(start + 28), Barriers = new FrameBarrier[] { new(0, Access.ColorWrite, Access.ColorWrite) } },
                draw,
            },
            Constants = [.. slice.Constants, .. constants.ToArray()],
        };
    }

    [Law("gpu-win/resource-barriers", Slow = true)]
    public static void ResourceBarriers() {
        var r = Run(5);
        Assert.Equal(0xff0000ffu, r.Word(192), "red clear");
        Assert.Equal(0xff00ff00u, r.Word(196), "green first draw survives the second pass");
        Assert.Equal(0xffff0000u, r.Word(200), "blue second draw");
    }

    [Law("gpu-win/validated", Slow = true)]
    public static void Validated() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
        var start = new System.Diagnostics.ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"),
            "gpu-win/shape", "gpu-win/resource-barriers", "gpu-win/present"]) {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        start.Environment["VK_INSTANCE_LAYERS"] = "VK_LAYER_KHRONOS_validation";
        start.Environment["VK_LAYER_VALIDATE_SYNC"] = "1";
        start.Environment["VK_LAYER_REPORT_FLAGS"] = "error,warn,perf,info";
        using var process = System.Diagnostics.Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000)) {
            process.Kill(true);
            throw new LawFailure("the validated run did not end in 180 s");
        }
        var lines = (output.Result + errors.Result).Split('\n');
        var reports = lines.Where(l => l.Contains("Validation Error", StringComparison.Ordinal) ||
            l.Contains("Validation Warning", StringComparison.Ordinal) || l.Contains("Performance Warning", StringComparison.Ordinal) ||
            l.Contains("SYNC-HAZARD-", StringComparison.Ordinal)).ToList();
        Assert.True(reports.Count == 0, $"Khronos reports {reports.Count}: {string.Join(" | ", reports.Distinct().Take(5))}");
        Assert.True(process.ExitCode == 0 && lines.Any(l => l.StartsWith("3 of 3 laws hold", StringComparison.Ordinal)),
            string.Join(" | ", lines.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal))));
        Assert.True(lines.Count(l => l.Trim() == "- Synchronization") == 3,
            $"missing confirmation of synchronization validation: {string.Join(" | ", lines.Take(12))}");
        Console.WriteLine("validated: shape, resource barriers and present with synchronization validation, zero reports");
    }
}
