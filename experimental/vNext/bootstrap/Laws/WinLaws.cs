using System.Runtime.InteropServices;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>Run the linked GUI stub on the Windows desktop, with the real gates, HostTable, workers and store.</summary>
public static class WinLaws {
    static string Src => Path.Combine(Paths.Root, "src");
    static Source SourceFile(string file) => new(Path.GetFileName(file), File.ReadAllText(file));
    static readonly Lazy<string> Stub = new(() => {
        var path = Path.Combine(StubLaws.Fresh("win"), "puck.exe");
        var root = Path.Combine(Src, "stub");
        Assert.Equal(0, Compiler.Program.Main(["link", Path.Combine(Src, "std"), .. Directory.GetFiles(root, "*.puck"),
            Path.Combine(root, "win"), "--platform", "windows", "--subsystem", "gui", "--out", path]), "link GUI stub");
        return path;
    });

    static Compiled Build(IEnumerable<Source> sources, bool compose = false) {
        var c = new Session().Compile([.. sources], compose);
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        return c;
    }

    // Same node layout as stub/step1-plan. Entry block 1 names Driver, with two worker invocations of ordinal 1.
    static Plan Node(Compiled c) {
        var modules = new[] { "Driver", "Win", "Gpu", "Stimulus" }.Select(name => c.Modules[name]).ToArray();
        CodeSlot Slot(PkmImport i) => i.Kind switch {
            ImportKind.DataCell => CodeSlot.DataCell,
            ImportKind.Platform => CodeSlot.PlatformThunk,
            _ => new CodeSlot((uint)Array.FindIndex(modules, m => m.Interface.Hash == i.Interface), i.Ordinal),
        };
        var code = modules.Select(m => new CodeEntry(m.Image, m.Code!.Imports.Select(Slot).ToArray())).ToArray();
        var empty = new LayoutDescriptor(LayoutRule.State, new StructType()).Hash;
        var blocks = new Block[] {
            new("_world", Seq<string>.Empty, empty, 0, 0, Block.None, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
            new("driver", Seq<string>.Empty, empty, 64, 64, 0, Block.None, Block.None, Seq<uint>.Empty, Seq<uint>.Empty),
        };
        var budget = new Budget(0, 0, 0, 0, 0, 0, 1048576, 0, Seq<TimeTarget>.Empty) {
            MaxWorlds = 1, MaxRetiring = 2, Pools = new NodePool[] { new("code", 16 << 20), new("scratch", 90112) },
        };
        var plan = new Plan(PlanKind.Node, PlanOs.Windows, "node", 60, 4096, 1, 0, code, blocks, new uint[] { 1 }, Seq<Copy>.Empty,
            Seq<Seat>.Empty, Seq<Port>.Empty, Seq<PlanExport>.Empty, Seq<MigrationEntry>.Empty, 0, Seq<Copy>.Empty, Seq<TargetProgram>.Empty, budget);
        Binding.Check(plan, d => modules.Single(m => m.Image == d).Code!);
        return plan;
    }

    sealed class Report(byte[] bytes) {
        public uint Word(int offset) => BitConverter.ToUInt32(bytes, offset);
        public ulong Long(int offset) => BitConverter.ToUInt64(bytes, offset);
        public uint Features => Word(4);
    }

    static Report Run(int test) {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
        var slice = Build([new Source("slice.puck", FrontLaws.Fixture("slice"))], true);
        var world = slice.Worlds.Single().Plan;
        Assert.Equal(16u, world.PresentSize, "two fixed coordinates");
        var dir = Path.Combine(Paths.Root, "bootstrap", "Laws", "Win");
        var source = File.ReadAllText(Path.Combine(dir, "Driver.puck")) +
            $"\nconst test: u32 = {test}\nconst program: [u8; 32] = ({string.Join(", ", world.FrameProgram.Bytes.ToArray())})\n";
        var os = SourceFile(Path.Combine(Src, "os", "os.puck"));
        var gpu = SourceFile(Path.Combine(Src, "gpu", "gpu.puck"));
        var win = Path.Combine(Src, "os", "win", "win.puck");
        Assert.True(File.Exists(win), "missing Os implementation src/os/win/win.puck");
        var c = Build([os, gpu, SourceFile(win), new Source("Driver.puck", source),
            SourceFile(Path.Combine(dir, "Desktop.puck")), SourceFile(Path.Combine(dir, "Stimulus.puck"))]);
        Assert.Equal("Os", c.Modules["Win"].Implements, "Win implements Os");
        if (test == 2) {
            var linux = Build([os, SourceFile(Path.Combine(Src, "os", "linux", "linux.puck")), gpu]);
            Assert.Equal(linux.Modules["Gpu"].Image, c.Modules["Gpu"].Image, "identical GPU image in both compositions");
            Console.WriteLine($"gpu PKM {c.Modules["Gpu"].Image}, frame {world.FrameProgram}");
        }
        var plan = Node(c).Encode();
        var store = StubLaws.Fresh($"win-{test}");
        var objects = Directory.CreateDirectory(Path.Combine(store, "objects")).FullName;
        foreach (var (id, bytes) in c.Products.Concat(slice.Products)) {
            File.WriteAllBytes(Path.Combine(objects, id.ToString()), bytes);
        }
        File.WriteAllBytes(Path.Combine(objects, Digest.Of(plan).ToString()), plan);
        var (exit, output) = StubLaws.RunProgram(Stub.Value, "plan", store, Digest.Of(plan).ToString());
        Console.Write(output);
        Assert.Equal(0, exit, "GUI stub exit");
        Assert.True(output.Contains("finished", StringComparison.Ordinal), "the mapped driver finished");
        var report = new Report(Directory.EnumerateFiles(objects).Where(f => new FileInfo(f).Length == 8192)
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
    }

    [Law("gpu-win/shape", Slow = true)]
    public static void Shape() {
        var r = Run(2);
        for (var i = 0; i < 3; i++) {
            Near(r.Word(64 + i * 12), i == 0, "interpolated centroid");
            Near(r.Word(68 + i * 12), i == 1, "current centroid");
            Near(r.Word(72 + i * 12), false, "corner");
        }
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
            if (kind == 5) { continue; } // real mouse motion
            Assert.True(last <= r.Word(p + 12), "event time never went backwards");
            last = r.Word(p + 12);
            events.Add($"{kind}:{r.Word(p) >> 16}@{r.Word(p + 4)}={unchecked((int)r.Word(p + 8))}");
        }
        Assert.Equal("3:119@0=1 4:2@0=43459 4:4@0=-2103861264 3:119@0=0 6:1@0=1 6:1@0=0 " +
            "1:0@2=32767 1:1@2=32767 1:3@2=-1234 2:304@2=1 2:304@2=0 1:0@2=0 1:1@2=0 1:3@2=0",
            string.Join(" ", events), "key, UTF-8, pointer, XInput changes and disconnect");
        Console.WriteLine($"input: {events.Count} ordered events across ring wrap, last at {last} ms");
    }

    [DllImport("dwmapi.dll")] static extern unsafe int DwmGetCompositionTimingInfo(nint window, byte* timing);

    // DWM_TIMING_INFO (dwmapi.h, pack 1). Use the actual desktop refresh, including fractional rates.
    static unsafe double Refresh() {
        var info = stackalloc uint[81];
        info[0] = 324;
        Assert.Equal(0, DwmGetCompositionTimingInfo(0, (byte*)info), "DWM composition timing");
        Assert.True(info[1] != 0 && info[2] != 0, "DWM refresh rate");
        return 1000.0 * info[2] / info[1];
    }

    [Law("gpu-win/present", Slow = true)]
    public static void Present() {
        var r = Run(3);
        var refresh = Refresh();
        var gaps = Enumerable.Range(1, 299).Select(i => (Frame: i, Ms: (r.Long(264 + 8 * i) - r.Long(256 + 8 * i)) / 1e6)).ToArray();
        var late = gaps.Where(g => g.Ms > refresh + 1).ToArray();
        var missed = gaps.Count(g => g.Ms > refresh * 1.5);
        var changes = Enumerable.Range(0, 300).Where(i => r.Word(2688 + i * 4) != (i == 0 ? 0 : r.Word(2684 + i * 4))).ToArray();
        var builds = r.Word(128);
        var extent = r.Long(24);
        Console.WriteLine($"DWM refresh {refresh:F3} ms, {r.Long(120)}/300 presented, {r.Word(136)} skipped, " +
            $"call-to-call median {gaps.OrderBy(g => g.Ms).ElementAt(149).Ms:F3} ms, max {gaps.Max(g => g.Ms):F3} ms, " +
            $"{late.Length} over refresh + 1 ms [{string.Join(" ", late.Select(g => $"{g.Frame}:{g.Ms:F1}"))}], {missed} over 1.5 refreshes, " +
            $"handovers [{string.Join(" ", changes)}], builds {builds} ({r.Word(112) - r.Word(108)}, {builds - r.Word(112)} per resize), " +
            $"retired {r.Word(132)}, extent {extent >> 32}x{(uint)extent}, features 0x{r.Features:x}");
        foreach (var (offset, count, mask, label) in new[] { (4096, 144, 1u, "present_wait2"), (5120, 160, 16u, "IMAGE_FIRST_PIXEL_OUT") }) {
            var observations = Enumerable.Range(0, (int)Math.Min(r.Word(count), 64))
                .Select(i => (Id: r.Long(offset + i * 16), Ns: r.Long(offset + i * 16 + 8))).OrderBy(o => o.Id).ToArray();
            var intervals = observations.Zip(observations.Skip(1)).Where(p => p.First.Id + 1 == p.Second.Id)
                .Select(p => ((double)p.Second.Ns - p.First.Ns) / 1e6).Order().ToArray();
            Console.WriteLine($"{label}: {r.Word(count)} observations, {intervals.Length} consecutive intervals, " +
                $"median {(intervals.Length > 0 ? intervals[intervals.Length / 2] : 0):F3} ms");
            if ((r.Features & mask) != 0) {
                Assert.True(intervals.Length > 10, $"{label} records consecutive frames");
                Assert.True(Math.Abs((double)observations[^1].Ns - r.Long(2656)) < 1e9, $"{label} in host nanoseconds");
            }
        }
        Assert.True(r.Long(120) >= 290 && gaps.Max(g => g.Ms) < 150, "frame session within bounds");
        Assert.Equal(2u, r.Word(8), "two size events");
        Assert.Equal((800u << 16) | 450, r.Word(12), "first resize");
        Assert.Equal((960u << 16) | 540, r.Word(16), "second resize");
        Assert.Equal((960UL << 32) | 540, extent, "swapchain follows the last resize");
        Assert.True(r.Word(108) == 1 && r.Word(112) > 1 && builds > r.Word(112) && builds <= 5, "bounded rebuilds for both resizes");
        Assert.Equal(builds - 1, r.Word(132), "all old swapchains retired");
    }
}
