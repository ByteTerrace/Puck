using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// Slice step 4 on Linux, as a player's machine runs it: the real stub (puck run over a release store) launches the Linux
/// node plan, the node ticks the slice world with the stick from a pad os.linux reads (a uinput pad as Steam Input makes
/// one), and gpu presents the moving shape on this machine's Vulkan device under the session's compositor. What the law
/// sees is the node's log on the stub's output: its frame reports (frames.puck) every 300 frames.
/// </summary>
public static partial class Step4LinuxLaws {
    [GeneratedRegex(@"^frames: (\d+) in (\d+) ms, call-to-call mean (\d+) us, longest (\d+) us, (\d+) over one refresh by 1 ms; shown tick (\d+) pos (-?\d+) (-?\d+)$")]
    private static partial Regex FrameReport();

    sealed record Report(int Frames, int Ms, int MeanUs, int LongestUs, int Late, ulong Tick, long X, long Y);

    [Law("step4/linux", Slow = true)]
    public static void Linux() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: slice step 4 on Linux needs Linux and an X server");
        }
        var node = MappedModules.Node.Value;
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        var product = node.Worlds.Single(w => w.World == "Linux");
        var slice = Slices.First.Worlds.Single().Plan;
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(Slices.First.Products));
        store.Put(product.Plan.Encode());
        store.Put(slice.Encode());
        var zero = new string('0', 64);
        var manifest = store.Put(System.Text.Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode linux {product.Plan.Hash} {product.Plan.Encode().Length}\nworld slice {slice.Hash} {slice.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n"));
        File.WriteAllText(Path.Combine(store.Path, "install"), $"puck-install 1\nchannel test\nactive {Digest.Of("the active stub"u8)}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {manifest}\nsequence 1\n");
        using var pad = new OsLinuxLaws.Pad("puck step4 Steam Virtual Gamepad", 0x28DE, 0x11FF, 0, 255);
        OsLinuxLaws.Await(pad.Name);
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var p = StubLaws.Start("run", store.Path);
        p.OutputDataReceived += (_, e) => { if (e.Data is { } l) { lines.Enqueue(l); } };
        p.BeginOutputReadLine();
        var reports = new List<Report>();
        bool Wait(Func<bool> done, int ms) {
            var until = Environment.TickCount64 + ms;
            while (Environment.TickCount64 < until && !p.HasExited) {
                foreach (var l in lines) {
                    var m = FrameReport().Match(l);
                    if (m.Success && !reports.Any(r => r.Tick == ulong.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture))) {
                        int I(int g) => int.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
                        reports.Add(new Report(I(1), I(2), I(3), I(4), I(5), ulong.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[8].Value, CultureInfo.InvariantCulture)));
                    }
                }
                if (done()) {
                    return true;
                }
                Thread.Sleep(50);
            }
            return done();
        }
        try {
            Assert.True(Wait(() => lines.Any(l => l.EndsWith(": accepted 0", StringComparison.Ordinal)), 20_000), $"the node accepts the slice; its log: {string.Join(" | ", lines)}");
            Assert.True(Wait(() => reports.Count >= 1, 20_000), $"the frame thread reports 300 frames presented; the log: {string.Join(" | ", lines)}");
            var still = reports[^1];
            pad.Emit(3, 0, 255);          // the stick full right, held
            pad.Emit(0, 0, 0);
            Assert.True(Wait(() => reports.Count >= 3, 20_000), $"two more reports; the log: {string.Join(" | ", lines)}");
            var moved = reports[^1];
            foreach (var r in reports) {
                Console.WriteLine($"step4: {r.Frames} frames in {r.Ms} ms, call-to-call mean {r.MeanUs} us, longest {r.LongestUs} us, {r.Late} over one refresh by 1 ms; shown tick {r.Tick} pos {r.X / 65536.0:F3} {r.Y / 65536.0:F3}");
            }
            Assert.True(moved.Tick > still.Tick, $"the world ticks on while frames present (tick {still.Tick}, then {moved.Tick})");
            Assert.True(moved.X > still.X, $"the shape moves right with the stick: pos x {still.X / 65536.0:F3}, then {moved.X / 65536.0:F3}");
            Assert.True(reports.All(r => r.MeanUs is > 15_000 and < 18_500), $"frames come at the display's rate: means {string.Join(" ", reports.Select(r => r.MeanUs))} us");
            Assert.True(reports.All(r => r.LongestUs < 50_000), $"no frame stalls past three refreshes: longest {string.Join(" ", reports.Select(r => r.LongestUs))} us");
            Assert.True(!p.HasExited, "the node runs on");
        } finally {
            if (!p.HasExited) {
                p.Kill(true);
            }
            p.WaitForExit(10_000);
        }
    }

    /// <summary>step4/linux nested in gamescope, through its WSI layer, as SteamOS's Gaming Mode runs a game.</summary>
    [Law("step4/gamescope", Slow = true)]
    public static void Gamescope() {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/gamescope")) {
            throw new LawFailure("not run: gamescope is not installed");
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))) {
            throw new LawFailure("not run: already under gamescope (step4/linux is its check here)");
        }
        var start = new ProcessStartInfo("/usr/bin/gamescope", ["-w", "1280", "-h", "720", "-W", "1280", "-H", "720", "-r", "60", "--", "dotnet", Path.Combine(AppContext.BaseDirectory, "Puck.Laws.dll"), "step4/linux"]) {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(240_000)) {
            p.Kill(true);
            throw new LawFailure("the nested run did not end in 240 s");
        }
        var lines = (output.Result + errors.Result).Split('\n');
        var mine = lines.Where(l => l.StartsWith("step4:", StringComparison.Ordinal) || l.StartsWith("FAIL ", StringComparison.Ordinal) || l.Contains("laws hold", StringComparison.Ordinal)).ToList();
        foreach (var l in mine) {
            Console.WriteLine("gamescope: " + l);
        }
        Assert.True(mine.Any(l => l.StartsWith("1 of 1 laws hold", StringComparison.Ordinal)), $"under gamescope, step4/linux holds: {string.Join(" | ", mine.Where(l => l.StartsWith("FAIL", StringComparison.Ordinal)))}");
    }
}
