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

    /// <summary>What Win/Driver.puck kept, read by the names its struct Report gives.</summary>
    sealed class Report(byte[] bytes, Layouts at) {
        public ulong this[string place] => at.SizeOf(place) switch { 4 => BitConverter.ToUInt32(bytes, at[place]), 8 => BitConverter.ToUInt64(bytes, at[place]), var n => throw new LawFailure($"{place} has {n} bytes, which are no number") };
        public uint Word(string place) => checked((uint)this[place]);
        public uint Features => Word("features");
    }

    // Check the real Scheduler plans as well as the isolated GUI workloads. This needs no GPU.
    [Law("os-win/binding")]
    public static void PlatformBinding() {
        var c = MappedModules.Node.Value;
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var device = c.Modules["Device"];
        foreach (var (name, implementation) in new[] { ("Windows", "Win"), ("Linux", "Linux") }) {
            var plan = c.Worlds.Single(w => w.World == name).Plan;
            var os = c.Modules[implementation];
            Assert.True(plan.Code.Any(e => e.Image == os.Image), $"{name} plan instances {implementation}");
            Assert.True(GpuModules.All(m => plan.Code.Count(e => e.Image == c.Modules[m].Image) == 1), $"{name} plan has each GPU module once, and the same image as the other's");
            var entry = plan.Code.Single(e => e.Image == device.Image);
            var imports = device.Code!.Imports.Zip(entry.Slots).Where(p => p.First.Interface == os.Interface.Hash).ToArray();
            Assert.True(imports.Length > 0 && imports.All(p => plan.Code[(int)p.Second.Target].Image == os.Image),
                $"the shared device image calls {implementation} on {name}");
        }
    }

    /// <summary>The GPU's modules: every file of src/gpu is one, and one image of each serves every OS.</summary>
    static IEnumerable<string> GpuModules => MappedModules.Sources("src/gpu").Select(s => System.Text.RegularExpressions.Regex.Match(s.Text, @"^module (\w+)", System.Text.RegularExpressions.RegexOptions.Multiline).Groups[1].Value);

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
        var gpu = GpuCallLaws.Sources().ToArray();
        var win = Path.Combine(Src, "os", "win", "win.puck");
        Assert.True(File.Exists(win), "missing Os implementation src/os/win/win.puck");
        var xcb = SourceFile(Path.Combine(Src, "os", "linux", "linux.puck"));
        var c = Build([os, .. gpu, xcb, SourceFile(win), new Source("Driver.puck", source),
            SourceFile(Path.Combine(dir, "Desktop.puck")), SourceFile(Path.Combine(dir, "Stimulus.puck")),
            SourceFile(Path.Combine(dir, "Node.puck"))], true);
        Assert.Equal("Os", c.Modules["Win"].Implements, "Win implements Os");
        var plan = c.Worlds.Single().Plan;
        Assert.True(plan.Code.Any(e => e.Image == c.Modules["Win"].Image) &&
            plan.Code.All(e => e.Image != c.Modules["Linux"].Image), "only the instanced Os is in the Windows plan");
        if (test == 2) {
            var linux = Build([os, xcb, .. gpu]);
            foreach (var module in GpuModules) {
                Assert.Equal(linux.Modules[module].Image, c.Modules[module].Image, $"identical {module} image in both compositions");
            }
            Console.WriteLine($"gpu PKM {c.Modules["Gpu"].Image}, frame {world.FrameProgram}");
        }
        var store = Fresh($"win-{test}");
        var objects = Directory.CreateDirectory(Path.Combine(store, "objects")).FullName;
        foreach (var (id, bytes) in c.Products.Concat(slice.Products)) {
            File.WriteAllBytes(Path.Combine(objects, id.ToString()), bytes);
        }
        if (test == 5) { Put(store, frame); }
        using var turn = Desktop.Turn();
        var (exit, output) = RunProgram(Linked.Value, "plan", store, plan.Hash.ToString());
        Console.Write(output);
        NotCovered(output.Split('\n'));
        Assert.Equal(0, exit, "GUI stub exit");
        Assert.True(!output.Contains("Validation Error", StringComparison.Ordinal), "Vulkan validation rejected a call");
        Assert.True(output.Contains("finished", StringComparison.Ordinal), "the mapped driver finished");
        var layout = new Layouts(c, "Driver", "Report");
        var report = new Report(Directory.EnumerateFiles(objects).Where(f => new FileInfo(f).Length == layout.Size)
            .Select(File.ReadAllBytes).Single(b => BitConverter.ToUInt32(b, layout["magic"]) == 0x57554B50), layout);
        Assert.Equal((640UL << 32) | 360, report["client"], "initial client size");
        Assert.Equal(1u, report.Word("closed"), "WM_CLOSE delivered before destruction");
        return report;
    }

    // Another program's window over the law's is the desktop's business, not a defect: the GPU lease does not reserve the screen.
    static void NotCovered(IEnumerable<string> lines) {
        if (lines.Select(l => l[(l.IndexOf("covered by ", StringComparison.Ordinal) is var at && at >= 0 ? at : l.Length)..].Trim()).FirstOrDefault(l => l.Length > 0) is { } by) {
            throw new LawFailure($"not run: window {(by == "covered by" ? "covered by one with no title" : by)}");
        }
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
        var bgr = r.Word("pixel"); // GetPixel returns a COLORREF.
        Near(((bgr & 255) << 16) | (bgr & 0xff00) | (bgr >> 16), shape, "DWM client pixel");
        Console.WriteLine($"client COLORREF 0x{bgr:x8}, features 0x{r.Features:x}");
    }

    [Law("os-win/window", Alone = true, Slow = true)]
    public static void Window() {
        var r = Run(1);
        Client(r, false);
        Assert.Equal(1u, r.Word("sizes"), "one WM_SIZE event");
        Assert.Equal((800u << 16) | 450, r.Word("size_events[0]"), "event dimensions");
        Assert.Equal((800UL << 32) | 450, r["resized"], "resized client");
        Assert.Equal((512u << 16) | 288, r.Word("second"), "second window resized before first pump");
    }

    [Law("gpu-win/shape", Alone = true, Slow = true)]
    public static void Shape() {
        var r = Run(2);
        for (var i = 0; i < 3; i++) {
            Near(r.Word($"samples[{i * 3}]"), i == 0, "interpolated centroid");
            Near(r.Word($"samples[{(i * 3) + 1}]"), i == 1, "current centroid");
            Near(r.Word($"samples[{(i * 3) + 2}]"), false, "corner");
        }
        Assert.Equal((640UL << 32) | 360, r["extent"], "worker and platform agree on client pixels");
        Client(r, true);
    }

    [Law("os-win/input", Alone = true, Slow = true)]
    public static void Input() {
        var r = Run(4);
        var events = new List<string>();
        uint last = 0;
        for (var i = 0; i < (int)r["events"]; i++) {
            var (first, second) = (r[$"event[{i * 2}]"], r[$"event[{(i * 2) + 1}]"]);     // u16 kind, u16 code, u32 device; i32 value, u32 milliseconds
            if ((uint)first == 5) { continue; } // real mouse motion
            Assert.True(last <= second >> 32, "event time never went backwards");
            last = (uint)(second >> 32);
            events.Add($"{first & 65535}:{(first >> 16) & 65535}@{first >> 32}={unchecked((int)second)}");
        }
        Assert.Equal("3:119@0=1 4:2@0=43459 4:4@0=-2103861264 3:119@0=0 6:1@0=1 6:1@0=0 5:1@0=-120 " +
            "1:0@2=32767 1:1@2=32767 1:3@2=-1234 1:2@2=32767 2:544@2=1 2:304@2=1 " +
            "1:2@2=0 2:544@2=0 2:304@2=0 1:0@2=0 1:1@2=0 1:3@2=0",
            string.Join(" ", events), "key, UTF-8, pointer, XInput changes and disconnect");
        Console.WriteLine($"input: {events.Count} ordered events across ring wrap, last at {last} ms");
    }

    /// <summary>
    /// 300 frames and two resizes on the desktop. The judge is the display, whose refreshes the law counts by the kernel's own event: once
    /// start-up and each resize have settled, each frame has one, and the moments frames are drawn for lie a cycle apart.
    /// </summary>
    /// <remarks>
    /// The pacing (spec/frame.md §6) must come out clean once in three sessions: another program may take the GPU or the compositor for some
    /// milliseconds and make a frame late, and what paces wrongly does so in every session.
    /// Under the validation layer (gpu-win/validated) one session is enough and its pace is printed, not judged: the layer is on
    /// the frame thread's time.
    /// </remarks>
    [Law("gpu-win/present", Alone = true, Slow = true)]
    public static void Present() {
        var faults = new List<string>();
        LawFailure? covered = null;
        for (var session = 0; session < 3; session++) {
            try {
                var fault = Presented();
                if (fault.Length == 0 || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("VK_INSTANCE_LAYERS"))) {
                    return;
                }
                faults.Add(fault);
            } catch (LawFailure f) when (f.NotRun) {
                covered = f;
            }
        }
        throw faults.Count == 3 || covered is null ? new LawFailure("no session was paced evenly: " + string.Join("; ", faults)) : covered;
    }

    /// <summary>When the first display refreshed, by the kernel's own event and not by what is judged.</summary>
    sealed unsafe partial class Blanks : IDisposable {
        readonly List<double> at = [];
        readonly Thread thread;
        volatile bool stop;

        public Blanks() {
            if (!OperatingSystem.IsWindows()) {
                throw new LawFailure("not run: Win32 desktop required");
            }
            var opened = stackalloc byte[80];
            for (var n = 1; ; n++) {
                new Span<byte>(opened, 80).Clear();
                $@"\\.\DISPLAY{n}".CopyTo(new Span<char>(opened, 32));
                if (D3DKMTOpenAdapterFromGdiDisplayName(opened) == 0) {
                    break;
                }
                Assert.True(n < 16, "a display to count");
            }
            var (adapter, source) = (*(uint*)(opened + 64), *(uint*)(opened + 76));
            thread = new Thread(() => {
                var wait = stackalloc uint[3] { adapter, 0, source };
                while (!stop && D3DKMTWaitForVerticalBlankEvent(wait) == 0) {
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    lock (at) {
                        at.Add(now * 1e9 / System.Diagnostics.Stopwatch.Frequency);
                    }
                }
                D3DKMTCloseAdapter(&wait[0]);
            }) { Priority = ThreadPriority.Highest, IsBackground = true };
            thread.Start();
        }

        public int Between(double from, double to) {
            lock (at) {
                return at.Count(t => t > from && t <= to);
            }
        }

        public void Dispose() {
            stop = true;
            thread.Join();
        }

        [System.Runtime.InteropServices.LibraryImport("gdi32")] private static partial int D3DKMTOpenAdapterFromGdiDisplayName(byte* opened);
        [System.Runtime.InteropServices.LibraryImport("gdi32")] private static partial int D3DKMTWaitForVerticalBlankEvent(uint* wait);
        [System.Runtime.InteropServices.LibraryImport("gdi32")] private static partial int D3DKMTCloseAdapter(uint* adapter);
    }

    static string Presented() {
        using var display = new Blanks();
        var r = Run(3);
        var fault = "";
        // what each present cost (Pacer.Record), in ms
        ulong Cost(int id, string part) => r[$"costs[{id - 1}].{part}"];
        var frames = Enumerable.Range(1, 300).Where(id => Cost(id, "id") == (ulong)id)
            .Select(id => (Id: id, Start: Cost(id, "start") / 1e6, Began: Cost(id, "began") / 1e6)).ToArray();
        Assert.True(frames.Length >= 290, $"frames presented: {frames.Length} of 300");
        var gaps = frames.Zip(frames.Skip(1)).Select(p => (p.Second.Id, Before: p.First.Id, Ms: p.Second.Began - p.First.Began)).ToArray();
        var sorted = gaps.Select(g => g.Ms).Order().ToArray();
        double At(double[] a, double part) => a.Length == 0 ? 0 : a[(int)((a.Length - 1) * part)];
        // what the pacer keeps (spec/frame.md §6)
        var target = r["cycle"] == 0 ? At(sorted, 0.5) : (r["cycle"] / 1e6) + (r["varies"] == 0 ? 0 : 0.3);
        var handovers = Enumerable.Range(0, 300).Where(i => r.Word($"handed[{i}]") != (i == 0 ? 0 : r.Word($"handed[{i - 1}]"))).Select(i => i + 1).ToArray();
        // Windows composes a new swapchain's first frames and then gives them to the display itself.
        const int Settled = 24;
        bool Settling(int id) => id <= Settled || handovers.Any(h => id >= h && id <= h + Settled);
        var builds = r.Word("builds");
        var extent = r["extent"];
        Console.WriteLine($"display {(r["cycle"] == 0 ? "not known" : r["varies"] == 0 ? "fixed" : "variable")}, target {target:F3} ms, started {r["lead"] / 1e6:F2} ms before a refresh; " +
            $"{frames.Length} presented, {r["skipped"]} skipped, SUBOPTIMAL acquire {r["suboptimal_acquires"]} present {r["suboptimal_presents"]}, OUT_OF_DATE {r["lost_presents"]}, " +
            $"handovers at presents [{string.Join(" ", handovers)}], builds {builds} ({r["builds_at[1]"] - r["builds_at[0]"]}, {builds - r["builds_at[1]"]} per resize), " +
            $"retired {r["retired"]}, extent {extent >> 32}x{(uint)extent}, features 0x{r.Features:x}");
        Console.WriteLine($"starts apart: median {At(sorted, 0.5):F3} ms, p5 {At(sorted, 0.05):F3}, p95 {At(sorted, 0.95):F3}, max {sorted[^1]:F3}; over 1.5 targets: " +
            $"{gaps.Count(g => g.Ms > target * 1.5 && Settling(g.Id))} within {Settled} frames of the first or a handover, {gaps.Count(g => g.Ms > target * 1.5 && !Settling(g.Id))} elsewhere");
        (string Name, string Part)[] parts = [("slot fence", "slot"), ("acquire", "acquire"), ("record", "record"), ("submit", "submit"), ("present", "present"), ("wait for n - 2", "wait"), ("handover", "handover")];
        // what the frame thread spends that is not waiting: the engine's own code, and the driver's under it
        string Spent(string part) => $"{part} {At([.. frames.Where(f => !Settling(f.Id)).Select(f => Cost(f.Id, part) / 1e3).Order()], 0.5):F1}";
        Console.WriteLine($"the processor's part of a frame, median us: {string.Join(", ", new[] { "gate", "record", "submit", "present", "release" }.Select(Spent))}");
        foreach (var (id, before, ms) in gaps.Where(g => g.Ms > target * 1.5)) {
            Console.WriteLine($"stall before present {id}, {ms:F1} ms: " + string.Join(", ", parts.Select(p => (p.Name, Ms: Cost(before, p.Part) / 1e6)).Where(p => p.Ms > 0.5).Select(p => $"{p.Name} {p.Ms:F1}")) +
                (Cost(before, "waited") == 0 ? "" : $" (VkResult {(int)Cost(before, "waited")})"));
        }
        var stalls = gaps.Count(g => g.Ms > target * 1.5 && !Settling(g.Id));
        // The judge from outside: the display's own refreshes while the settled frames were presented, and how far apart the moments lie that
        // two frames were drawn for, which is the motion on the screen when each is shown for one refresh.
        var settled = frames.Zip(frames.Skip(1)).Where(p => p.First.Id + 1 == p.Second.Id && !Settling(p.Second.Id)).ToArray();
        var refreshes = settled.Sum(p => display.Between(Cost(p.First.Id, "presented"), Cost(p.Second.Id, "presented")));
        var uneven = settled.Select(p => Math.Abs(p.Second.Start - p.First.Start - target)).Order().ToArray();
        Console.WriteLine($"{settled.Length} settled frames in {refreshes} refreshes of the display; drawn for moments uneven by median {At(uneven, 0.5):F3} ms, p95 {At(uneven, 0.95):F3}, worst {At(uneven, 1):F3}");
        if (stalls > 0 || r["varies"] == 0 && (refreshes > settled.Length + 2 || At(uneven, 0.95) > 0.5)) {
            fault = $"{stalls} starts over 1.5 targets after the last, {settled.Length} settled frames in {refreshes} refreshes, drawn for moments uneven by {At(uneven, 0.95):F2} ms";
        }
        Assert.Equal(r["lost_presents"], r["refused"], "no failed present except OUT_OF_DATE on resize");
        Assert.True(sorted[^1] < 150, "frame session within bounds");
        Assert.Equal(2u, r.Word("sizes"), "two size events");
        Assert.Equal((800u << 16) | 450, r.Word("size_events[0]"), "first resize");
        Assert.Equal((960u << 16) | 540, r.Word("size_events[1]"), "second resize");
        Assert.Equal((960UL << 32) | 540, extent, "swapchain follows the last resize");
        var second = r.Word("builds_at[1]");
        Assert.True(r.Word("builds_at[0]") == 1 && second > 1 && builds > second && builds <= 5, "bounded rebuilds for both resizes");
        Assert.Equal(builds - 1, r.Word("retired"), "all old swapchains retired");
        return fault;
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

    [Law("gpu-win/resource-barriers", Alone = true, Slow = true)]
    public static void ResourceBarriers() {
        var r = Run(5);
        Assert.Equal(0xff0000ffu, r.Word("resource[0]"), "red clear");
        Assert.Equal(0xff00ff00u, r.Word("resource[1]"), "green first draw survives the second pass");
        Assert.Equal(0xffff0000u, r.Word("resource[2]"), "blue second draw");
    }

    [Law("gpu-win/validated", Alone = true, Slow = true, Within = 180)]   // three laws of frames under validation, in a child
    public static void Validated() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
        string[] laws = ["gpu-win/shape", "gpu-win/resource-barriers", "gpu-win/present"];
        var child = ChildRun.Of(ChildRun.Only(laws), start => {
            start.Environment["VK_INSTANCE_LAYERS"] = "VK_LAYER_KHRONOS_validation";
            start.Environment["VK_LAYER_VALIDATE_SYNC"] = "1";
            start.Environment["VK_LAYER_REPORT_FLAGS"] = "error,warn,perf,info";
        });
        var lines = child.Lines;
        var reports = lines.Where(l => l.Contains("Validation Error", StringComparison.Ordinal) ||
            l.Contains("Validation Warning", StringComparison.Ordinal) || l.Contains("Performance Warning", StringComparison.Ordinal) ||
            l.Contains("SYNC-HAZARD-", StringComparison.Ordinal)).ToList();
        NotCovered(lines);
        Assert.True(reports.Count == 0, $"Khronos reports {reports.Count}: {string.Join(" | ", reports.Distinct().Take(5))}");
        // A law this machine's GPU or window cannot run is no failure, but the others must have run, each accounted for.
        var held = laws.Where(n => lines.Any(l => l.StartsWith($"pass {n} (", StringComparison.Ordinal))).ToArray();
        var unable = lines.Where(l => laws.Any(n => l.StartsWith($"{n} (", StringComparison.Ordinal)) && l.Contains("): not run: ", StringComparison.Ordinal)).ToArray();
        Assert.True(child.Held(laws.Length) || (child.Exit == 0 && !child.Failures.Any() && held.Length > 0 && held.Length + unable.Length == laws.Length),
            $"under validation: {child.Summary} {string.Join(" | ", [.. child.Failures, .. unable])}");
        Assert.True(lines.Count(l => l.Trim() == "- Synchronization") >= held.Length,
            $"missing confirmation of synchronization validation: {string.Join(" | ", lines.Take(12))}");
        if (unable.Length > 0) {
            throw new LawFailure($"not run: {string.Join("; ", unable.Select(l => $"{l[..l.IndexOf(' ', StringComparison.Ordinal)]}, since {l[(l.IndexOf("not run: ", StringComparison.Ordinal) + 9)..]}"))}. Under synchronization validation {string.Join(" and ", held)} ran and held, and nothing that ran was reported");
        }
        Console.WriteLine("validated: shape, resource barriers and present with synchronization validation, zero reports");
    }
}
