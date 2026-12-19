using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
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
    [GeneratedRegex(@"^frames: (\d+) in (\d+) ms, call-to-call mean (\d+) us, longest (\d+) us, (\d+) over (?:one refresh by 1 ms|1\.5 targets); shown tick (\d+) pos (-?\d+) (-?\d+); extent (\d+)x(\d+) builds (\d+);")]
    private static partial Regex FrameReport();

    // Up to the target and no further: what follows names the clock the pacer trusts, in as many words as there are clocks.
    [GeneratedRegex(@"; display \w+ \d+ us, target (\d+) us, ")]
    private static partial Regex PaceTarget();

    sealed record Report(int Frames, int Ms, int MeanUs, int LongestUs, int Late, ulong Tick, long X, long Y, int Width, int Height, int Builds, int TargetUs);

    /// <summary>Another client of the X server, as a person dragging the window's frame is: it finds the node's window by its
    /// name and asks for a size.</summary>
    static unsafe class X {
        [DllImport("libxcb.so.1")] static extern nint xcb_connect(string? display, nint screen);
        [DllImport("libxcb.so.1")] static extern uint xcb_kill_client(nint c, uint resource);
        [DllImport("libxcb.so.1")] static extern uint xcb_destroy_window(nint c, uint window);
        [DllImport("libxcb.so.1")] static extern void xcb_disconnect(nint c);
        [DllImport("libxcb.so.1")] static extern nint xcb_get_setup(nint c);
        [DllImport("libxcb.so.1")] static extern Iterator xcb_setup_roots_iterator(nint setup);
        [DllImport("libxcb.so.1")] static extern uint xcb_query_tree(nint c, uint window);
        [DllImport("libxcb.so.1")] static extern nint xcb_query_tree_reply(nint c, uint cookie, nint e);
        [DllImport("libxcb.so.1")] static extern uint* xcb_query_tree_children(nint reply);
        [DllImport("libxcb.so.1")] static extern int xcb_query_tree_children_length(nint reply);
        [DllImport("libxcb.so.1")] static extern uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [DllImport("libxcb.so.1")] static extern nint xcb_get_property_reply(nint c, uint cookie, nint e);
        [DllImport("libxcb.so.1")] static extern nint xcb_get_property_value(nint reply);
        [DllImport("libxcb.so.1")] static extern int xcb_get_property_value_length(nint reply);
        [DllImport("libxcb.so.1")] static extern uint xcb_configure_window(nint c, uint window, ushort mask, uint* values);
        [DllImport("libc", EntryPoint = "free")] static extern void free(nint p);
        [StructLayout(LayoutKind.Sequential)] struct Iterator { public nint Data; public int Rem; public int Index; }

        [DllImport("libxcb.so.1")] static extern uint xcb_send_event(nint c, byte propagate, uint destination, uint mask, uint* e);
        [DllImport("libxcb.so.1")] static extern uint xcb_intern_atom(nint c, byte onlyIfExists, ushort length, string name);
        [DllImport("libxcb.so.1")] static extern nint xcb_intern_atom_reply(nint c, uint cookie, nint e);

        static uint Atom(nint c, string name) {
            var reply = xcb_intern_atom_reply(c, xcb_intern_atom(c, 0, (ushort)name.Length, name), 0);
            var atom = reply == 0 ? 0 : *(uint*)(reply + 8);
            free(reply);
            return atom;
        }

        /// <summary>Waits until the server has done what it was asked, by asking it something more: a server may drop what it has not
        /// yet read of a client that hangs up.</summary>
        static void Done(nint c) => Atom(c, "WM_NAME");

        static string? Name(nint c, uint w) {
            var reply = xcb_get_property_reply(c, xcb_get_property(c, 0, w, 39, 31, 0, 16), 0);    // WM_NAME, STRING
            if (reply == 0) {
                return null;
            }
            var name = Marshal.PtrToStringUTF8(xcb_get_property_value(reply), xcb_get_property_value_length(reply));
            free(reply);
            return name;
        }

        /// <summary>The root's child named name, or 0.</summary>
        static uint Find(nint c, uint root, string name) {
            var tree = xcb_query_tree_reply(c, xcb_query_tree(c, root), 0);
            if (tree == 0) {
                return 0;
            }
            var children = xcb_query_tree_children(tree);
            var n = xcb_query_tree_children_length(tree);
            uint found = 0;
            for (var i = 0; i < n && found == 0; i++) {
                if (Name(c, children[i]) == name) {
                    found = children[i];
                }
            }
            free(tree);
            return found;
        }

        /// <summary>What another client can do to a window: ask it to close as a window manager does, destroy it, or have the server end its client's whole
        /// connection (KillClient), as xkill does.</summary>
        public enum End { Ask, Destroy, Cut }

        /// <summary>Does that to the window named name as soon as it is there. False when none came within 20 s, or one that was taken still stands.</summary>
        public static bool Ends(string display, string name, End how) {
            var c = xcb_connect(display, 0);
            try {
                var root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data;
                uint found = 0;
                if (!SpinWait.SpinUntil(() => (found = Find(c, root, name)) != 0, 20_000)) {
                    return false;
                }
                if (how == End.Ask) {
                    var message = stackalloc uint[8];
                    new Span<uint>(message, 8).Clear();
                    (message[0], message[1], message[2], message[3]) = (33 | 32 << 8, found, Atom(c, "WM_PROTOCOLS"), Atom(c, "WM_DELETE_WINDOW"));
                    xcb_send_event(c, 0, found, 0, message);
                } else {
                    _ = how == End.Cut ? xcb_kill_client(c, found) : xcb_destroy_window(c, found);
                }
                Done(c);
                return how == End.Ask || Find(c, root, name) == 0;
            } finally {
                xcb_disconnect(c);
            }
        }

        /// <summary>How many windows the root has.</summary>
        public static int Windows(string display) {
            var c = xcb_connect(display, 0);
            var tree = xcb_query_tree_reply(c, xcb_query_tree(c, *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data), 0);
            var n = xcb_query_tree_children_length(tree);
            free(tree);
            xcb_disconnect(c);
            return n;
        }

        /// <summary>Asks the window named name for width x height; false when there is no such window.</summary>
        public static bool Resize(string name, uint width, uint height) {
            var c = xcb_connect(null, 0);
            try {
                var root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data;
                var found = Find(c, root, name);
                if (found == 0) {
                    return false;
                }
                // A window manager may have maximized a window as large as the desktop's free part (KWin does on the Deck's 1280 x 800),
                // and a maximized one keeps its size: it is restored first (_NET_WM_STATE, remove), as dragging its frame does.
                var restore = stackalloc uint[8];
                new Span<uint>(restore, 8).Clear();
                (restore[0], restore[1], restore[2], restore[4], restore[5], restore[6]) = (33 | 32 << 8, found, Atom(c, "_NET_WM_STATE"), Atom(c, "_NET_WM_STATE_MAXIMIZED_VERT"), Atom(c, "_NET_WM_STATE_MAXIMIZED_HORZ"), 1);
                xcb_send_event(c, 0, root, 0x180000, restore);
                var values = stackalloc uint[] { width, height };
                xcb_configure_window(c, found, 0x4 | 0x8, values);
                Done(c);
                return true;
            } finally {
                xcb_disconnect(c);
            }
        }
    }

    [Law("step4/linux", Slow = true, Within = 120)]   // five frame reports of 300 frames each at 60 Hz: 26 s
    public static void Linux() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: slice step 4 on Linux needs Linux and an X server");
        }
        var node = MappedModules.Node.Value;
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        using var store = new StoreDirectory();
        Install(store, node);
        using var pad = OsLinuxLaws.Pad.Steam("puck step4 Steam Virtual Gamepad");
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var turn = Desktop.Turn();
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
                        reports.Add(new Report(I(1), I(2), I(3), I(4), I(5), ulong.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[7].Value, CultureInfo.InvariantCulture), long.Parse(m.Groups[8].Value, CultureInfo.InvariantCulture), I(9), I(10), I(11), PaceTarget().Match(l) is { Success: true } t ? int.Parse(t.Groups[1].Value, CultureInfo.InvariantCulture) : 0));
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
            pad.Emit(3, 0, pad.Full);     // the stick full right, held
            pad.Emit(0, 0, 0);
            Assert.True(Wait(() => reports.Count >= 3, 20_000), $"two more reports; the log: {string.Join(" | ", lines)}");
            var moved = reports[^1];
            // The window resized as a person would: the platform thread sees the size, gpu's worker rebuilds the swapchain,
            // and frames present through it.
            Assert.True(X.Resize("puck", 960, 540), "the node's window, named puck, is on the X server");
            Assert.True(Wait(() => reports.Count >= 5, 20_000), $"two more reports after the resize; the log: {string.Join(" | ", lines)}");
            var resized = reports[^1];
            foreach (var r in reports) {
                Console.WriteLine($"step4: {r.Frames} frames in {r.Ms} ms, call-to-call mean {r.MeanUs} us, longest {r.LongestUs} us, {r.Late} over one refresh by 1 ms; shown tick {r.Tick} pos {r.X / 65536.0:F3} {r.Y / 65536.0:F3}; extent {r.Width}x{r.Height}, {r.Builds} swapchains built");
            }
            Assert.Equal((960, 540), (resized.Width, resized.Height), "the swapchain follows the window to 960 x 540");
            Assert.True(resized.Builds > moved.Builds, $"the worker rebuilt it ({moved.Builds}, then {resized.Builds} swapchains built)");
            Assert.True(resized.Tick > moved.Tick, "the world ticks on through the resize");
            Assert.True(moved.Tick > still.Tick, $"the world ticks on while frames present (tick {still.Tick}, then {moved.Tick})");
            Assert.True(moved.X > still.X, $"the shape moves right with the stick: pos x {still.X / 65536.0:F3}, then {moved.X / 65536.0:F3}");
            OfTheDisplay([.. reports.Select(r => r.TargetUs)]);
            Assert.True(reports.All(r => r.MeanUs > r.TargetUs * 0.9 && r.MeanUs < r.TargetUs * 1.11), $"frames come at the display's rate, {reports[0].TargetUs} us: means {string.Join(" ", reports.Select(r => r.MeanUs))} us");
            Assert.True(reports.All(r => r.LongestUs < 50_000), $"no frame stalls past three refreshes: longest {string.Join(" ", reports.Select(r => r.LongestUs))} us");
            Assert.True(!p.HasExited, "the node runs on");
        } finally {
            if (!p.HasExited) {
                p.Kill(true);
            }
            p.WaitForExit(10_000);
        }
    }

    /// <summary>
    /// Every end of the window is the node's: it keeps the world's checkpoint and exits 0, nothing of it is left on the server, and the next
    /// start resumes after that tick. The window is asked to close, or taken, of which one line says why: another client destroys it, or the
    /// connection goes (the server ends this one client's, or is killed itself), while frames present and before the GPU is open on the
    /// window. The server is an Xwayland of the law's own.
    /// </summary>
    [Law("step4/x-ends", Slow = true, Within = 120)]
    public static void XEnds() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) || !File.Exists("/usr/bin/Xwayland")) {
            throw new LawFailure("not run: an X server of the law's own needs Xwayland and a Wayland session");
        }
        var node = MappedModules.Node.Value;
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        using var store = new StoreDirectory();
        Install(store, node);
        using var turn = Desktop.Turn();
        ulong kept = 0;
        var newest = Digest.Zero;
        const string connection = "the X server's connection is gone", window = "another client destroyed the window";
        foreach (var (what, presenting, says, end) in new (string, bool, string?, X.End?)[] {
            ("asked to close", true, null, X.End.Ask), ("the window destroyed", true, window, X.End.Destroy), ("the window destroyed as it opens", false, window, X.End.Destroy),
            ("the client cut off as its window opens", false, connection, X.End.Cut), ("the X server killed", true, connection, null),
        }) {
            using var server = new XServer();
            var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
            string Log() => string.Join(" | ", lines);
            bool Wait(Func<string, bool> line, int ms) => SpinWait.SpinUntil(() => lines.Any(line), ms);
            using var p = StubLaws.Start(start => start.Environment["DISPLAY"] = server.Display, "run", store.Path);
            p.OutputDataReceived += (_, e) => { if (e.Data is { } l) { lines.Enqueue(l); } };
            p.BeginOutputReadLine();
            try {
                Assert.True(!presenting || Wait(l => FrameReport().IsMatch(l), 30_000), $"{what}: frames present on the law's server first: {Log()}");
                Assert.True(end is { } how ? X.Ends(server.Display, "puck", how) : server.Kill(), $"{what}: the node's window, named puck, was on the law's server: {Log()}");
                var since = Stopwatch.StartNew();
                Assert.True(p.WaitForExit(10_000), $"{what}: the node ends within 10 s; its log: {Log()}");
                p.WaitForExit();
                var took = since.ElapsedMilliseconds;
                Assert.True(kept == 0 || lines.Any(l => l.Contains($": resumes after tick {kept} ", StringComparison.Ordinal)), $"{what}: the world resumes after tick {kept}: {Log()}");
                Assert.Equal(0, p.ExitCode, $"{what}: the exit code");
                Assert.Equal(says ?? "", string.Join(" | ", new[] { connection, window }.SelectMany(why => lines.Where(l => l.StartsWith(why, StringComparison.Ordinal)).Select(_ => why))), $"{what}: one line says why, where the window was taken: {Log()}");
                Assert.True(end is null || X.Windows(server.Display) == 0, $"{what}: no window is left on the server");
                var checkpoint = lines.Select(l => Regex.Match(l, "^world slice [0-9a-f]+: checkpoint ([0-9a-f]{64}) after tick ([0-9]+)$")).SingleOrDefault(m => m.Success);
                Assert.True(checkpoint is not null, $"{what}: the world is saved: {Log()}");
                var record = InstallRecord.Parse(File.ReadAllText(Path.Combine(store.Path, "install"))).Checkpoints.Single();
                Assert.Equal((checkpoint!.Groups[1].Value, newest), (record.Checkpoint.ToString(), record.Older), $"{what}: the install record names the checkpoint, and the one it continued");
                newest = record.Checkpoint;
                var tick = ulong.Parse(checkpoint.Groups[2].Value, CultureInfo.InvariantCulture);
                Assert.True(tick > kept, $"{what}: it ticked on, {kept} then {tick}");
                kept = tick;
                Console.WriteLine($"x-ends: {what}: the node ended {took} ms later, saved after tick {tick}");
            } finally {
                if (!p.HasExited) {
                    p.Kill(true);
                }
                p.WaitForExit(10_000);
            }
        }
    }

    /// <summary>An Xwayland of a law's own, a window on the session's desktop, on a display number it finds free.</summary>
    sealed class XServer : IDisposable {
        readonly Process p;
        public string Display { get; } = null!;

        public XServer() {
            p = Process.Start(new ProcessStartInfo("/usr/bin/Xwayland", ["-geometry", "1280x720", "-noreset", "-displayfd", "1"]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();
            var number = p.StandardOutput.ReadLineAsync();
            if (!number.Wait(10_000) || string.IsNullOrEmpty(number.Result)) {
                Dispose();
                throw new LawFailure("not run: the law's Xwayland did not start");
            }
            Display = ":" + number.Result;
        }

        public bool Kill() {
            p.Kill();
            return p.WaitForExit(10_000);
        }

        public void Dispose() {
            if (!p.HasExited) {
                Kill();
            }
            p.Dispose();
            // a killed server leaves its socket behind (it makes no lock file for a number it chose by -displayfd)
            if (Display is not null) {
                File.Delete($"/tmp/.X11-unix/X{Display[1..]}");
            }
        }
    }

    /// <summary>A release of the node and the slice in a store, installed.</summary>
    static void Install(StoreDirectory store, Puck.Compiler.Compiled node) {
        var product = node.Worlds.Single(w => w.World == "Linux").Plan;
        var slice = Slices.First.Worlds.Single().Plan;
        store.Put(node.Products.Concat(Slices.First.Products));
        store.Put(product.Encode());
        store.Put(slice.Encode());
        var zero = new string('0', 64);
        var manifest = store.Put(System.Text.Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode linux {product.Hash} {product.Encode().Length}\nworld slice {slice.Hash} {slice.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n"));
        File.WriteAllText(Path.Combine(store.Path, "install"), InstallRecord.Sealed($"puck-install 1\nchannel test\nactive {Digest.Of("the active stub"u8)}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {manifest}\nsequence 1\n"));
    }

    /// <summary>The pacer's targets are RandR's current mode, where it gives one.</summary>
    static void OfTheDisplay(List<int> targets) {
        var mode = OsLinuxLaws.Mode();
        Assert.True(mode is null || (targets.Count > 0 && targets.All(t => Math.Abs((t * mode.Value / 1e6) - 1) < 0.01)), $"the pacer's target is RandR's mode, {mode:F3} Hz, {1e6 / mode:F0} us: {string.Join(" ", targets)} us");
    }

    /// <summary>step4/linux nested in gamescope, through its WSI layer, as SteamOS's Gaming Mode runs a game.</summary>
    [Law("step4/gamescope", Slow = true, Within = 120)]   // step4/linux in a child: 28 s
    public static void Gamescope() => Nested("step4/linux", "step4:");

    /// <summary>A step4 law run nested in gamescope (1280 x 720 at OsLinuxLaws.NestedRate); its lines that start with prefix are echoed.</summary>
    static void Nested(string law, string prefix) {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/gamescope")) {
            throw new LawFailure("not run: gamescope is not installed");
        }
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))) {
            throw new LawFailure($"not run: already under gamescope ({law} is its check here)");
        }
        var child = ChildRun.Of(ChildRun.Only(law), under: ["/usr/bin/gamescope", "-w", "1280", "-h", "720", "-W", "1280", "-H", "720", "-r", OsLinuxLaws.NestedRate(), "--"]);
        foreach (var l in child.Lines.Where(l => l.StartsWith(prefix, StringComparison.Ordinal) || l.StartsWith("FAIL ", StringComparison.Ordinal) || l.Contains("laws hold", StringComparison.Ordinal))) {
            Console.WriteLine("gamescope: " + l);
        }
        Assert.True(child.Summary.StartsWith("1 of 1 laws hold", StringComparison.Ordinal), $"under gamescope, {law} holds: {child.Summary} {string.Join(" | ", child.Failures)}");
    }
    /// <summary>
    /// The review point's replay, on Linux and Windows: the golden trace's recording played through the real stub with the window up,
    /// 'puck run <store> --play slice <recording> --switch 301 <edit>' over this OS's node plan and the slice composed by puckc. Every tick
    /// line the node logs (world slice <id>: tick <t> chain <hex> state <hex>) is NodeLaws.Model's over the same real plans,
    /// in order and none missing, while the frame thread presents: its frame reports come during the replay at the
    /// display's rate.
    /// </summary>
    [Law("step4/replay", Slow = true)]
    public static void Replay() => Replayed(MappedModules.Node.Value, "step4/replay");

    static void Replayed(Puck.Compiler.Compiled node, string law) {
        var windows = OperatingSystem.IsWindows();
        if (!windows && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: the replay's window needs an X server");
        }
        using var turn = Desktop.Turn();
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        var product = node.Worlds.Single(w => w.World == (windows ? "Windows" : "Linux"));
        var (first, constant) = (Slices.First.Worlds.Single(), Slices.Constant.Worlds.Single());
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(Slices.First.Products).Concat(Slices.Constant.Products));
        store.Put(product.Plan.Encode());
        store.Put(first.Plan.Encode());
        store.Put(constant.Plan.Encode());
        var zero = new string('0', 64);
        var manifest = store.Put(System.Text.Encoding.ASCII.GetBytes($"puck-release 1\nchannel test\nsequence 1\nparent {zero}\nstub linux {zero} 0\nstub win {zero} 0\nnode {(windows ? "win" : "linux")} {product.Plan.Hash} {product.Plan.Encode().Length}\nworld slice {first.Plan.Hash} {first.Plan.Encode().Length}\nsigner {zero}\nsignature ecdsa-p384-sha384 {new string('0', 192)}\n"));
        var install = $"puck-install 1\nchannel test\nactive {Digest.Of("the active stub"u8)}\nprevious {zero}\ntrial {zero}\nattempts 0\nmanifest {manifest}\nsequence 1\n";
        File.WriteAllText(Path.Combine(store.Path, "install"), InstallRecord.Sealed(install));
        var recording = NodeLaws.Record(Slice.World, Trace.Ticks);
        var tape = recording.Encode();
        store.Put(tape);
        var id = Slice.World.ToString()[..8];
        var seen = NodeLaws.Model(Slice.World, recording, new NodeLaws.Leg(0, first, "0.004"), new NodeLaws.Leg(Trace.SwitchAt, constant, "0.006"));
        var model = seen.Skip(1).Select(s => $"world slice {id}: tick {s.Tick} chain {s.Chain} state {s.State}").ToList();
        // The screen is read three times while the shape crosses the window along an edge, twice furthest apart before the switch and
        // once at its fastest after; and once at the end, where the last tick stands.
        var path = seen.Select(s => s.Tick == 0 ? (X: 0.0, Y: 0.0) : (X: BitConverter.ToInt64(s.After) / 65536.0, Y: BitConverter.ToInt64(s.After, 8) / 65536.0)).ToArray();
        bool Crossing(int t) => Math.Min(Math.Abs(path[t].X), Math.Abs(path[t].Y)) < 0.8;
        double Far(int a, int b) => Math.Max(Math.Abs(path[a].X - path[b].X), Math.Abs(path[a].Y - path[b].Y));
        var pair = (from a in Enumerable.Range(60, 200) where Crossing(a) from b in Enumerable.Range(a + 1, 290 - a) where Crossing(b) orderby Far(a, b) descending select (a, b)).First();
        var after = Enumerable.Range(320, 260).Where(Crossing).MaxBy(t => Far(t, t - 1));
        var shots = new Dictionary<int, Picture?> { [pair.a] = null, [pair.b] = null, [after] = null, [Trace.Ticks] = null };
        var looks = $"world slice {id}: tick ";
        var lines = new List<string>();
        string? cover = null;
        var raised = false;
        var clock = Stopwatch.StartNew();
        using (var p = StubLaws.Start("run", store.Path, "--play", "slice", Digest.Of(tape).ToString(), "--switch", Trace.SwitchAt.ToString(CultureInfo.InvariantCulture), constant.Plan.Hash.ToString())) {
            Picture? Look() {
                p.Refresh();
                return windows ? Picture.OfWindow(p.MainWindowHandle) : Picture.OfProcess(p.Id);
            }
            try {
                while (clock.Elapsed < TimeSpan.FromSeconds(90)) {
                    var line = p.StandardOutput.ReadLineAsync();
                    if (!line.Wait(TimeSpan.FromSeconds(20)) || line.Result is null) {
                        break;
                    }
                    lines.Add(line.Result);
                    // A window that another covers is shown to nobody: Windows then holds each present back, and few frames come.
                    if (windows && cover is null && lines.Count % 20 == 0) {
                        p.Refresh();
                        if (!raised && p.MainWindowHandle != 0) {
                            WinDesk.Raise(p.MainWindowHandle);
                            raised = true;
                        }
                        cover = WinDesk.Cover(p.MainWindowHandle);
                    }
                    if (line.Result.StartsWith(looks, StringComparison.Ordinal) && int.Parse(line.Result.AsSpan(looks.Length, line.Result.IndexOf(' ', looks.Length) - looks.Length), CultureInfo.InvariantCulture) is var t && t < Trace.Ticks && shots.ContainsKey(t)) {
                        shots[t] = Look();
                    }
                    if (line.Result.Contains("its recording is played", StringComparison.Ordinal)) {
                        Thread.Sleep(300);          // the last tick is on the screen, and nothing follows it
                        shots[Trace.Ticks] = Look();
                        break;
                    }
                }
            } finally {
                if (!p.HasExited) {
                    p.Kill(true);
                }
                p.WaitForExit(10_000);
            }
        }
        var ticks = lines.Where(l => l.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal)).ToList();
        var others = string.Join(" | ", lines.Where(l => !l.StartsWith($"world slice {id}: tick ", StringComparison.Ordinal)).Take(8));
        var reports = lines.Select(l => FrameReport().Match(l)).Where(m => m.Success).Select(m => (Frames: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), MeanUs: int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture), LongestUs: int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture), Tick: ulong.Parse(m.Groups[6].Value, CultureInfo.InvariantCulture))).ToList();
        var device = lines.FirstOrDefault(l => l.Contains("RADV", StringComparison.Ordinal) || l.Contains("NVIDIA", StringComparison.Ordinal) || l.Contains("llvmpipe", StringComparison.Ordinal)) ?? "(no device line)";
        Console.WriteLine($"replay: {ticks.Count} tick lines of {model.Count} in {clock.Elapsed.TotalMilliseconds:F0} ms on {device}; frame reports {string.Join("; ", reports.Select(r => $"{r.Frames} frames to tick {r.Tick}, mean {r.MeanUs} us, longest {r.LongestUs} us"))}");
        M2.Held($"slice-{first.Plan.Hash}-switch{Trace.SwitchAt}-{constant.Plan.Hash}", law, model, ticks, others,
            ("world plan", first.Plan.Hash.ToString()), ("switch", $"{Trace.SwitchAt} {constant.Plan.Hash}"), ("node plan", product.Plan.Hash.ToString()), ("recording", Digest.Of(tape).ToString()));
        if (cover is not null) {
            throw new LawFailure($"not run: window covered by {cover}, so its frames are not the display's ({reports.Count} reports of 300); the {ticks.Count} ticks are the model's");
        }
        Assert.True(reports.Count >= 1, $"the window is up and presenting through the replay (a frame report every 300 frames); it said: {others}");
        // Each picture is the slice drawn at a moment of the model's: from ten ticks before it was asked for, since a frame shows the
        // world a tick behind and waits in the driver's queue where nothing paces it, to four after; and at the end exactly the last
        // tick. The shape moves some ten pixels a tick there, and a pixel and a half is the drawing's.
        var moments = new List<string>();
        foreach (var (tick, picture) in shots.OrderBy(s => s.Key)) {
            Assert.True(picture is not null, $"the window's pixels at tick {tick}");
            var middle = picture!.Shape;
            Assert.True(middle is not null, $"the shape is in the picture taken at tick {tick} ({picture.Width}x{picture.Height})");
            var (x, y) = middle!.Value;
            var best = (from at in tick == Trace.Ticks ? [(double)tick] : Enumerable.Range(-80, 113).Select(k => tick + (k / 8.0))
                let low = Math.Min((int)at, Trace.Ticks - 1)
                let drawn = Picture.Drawn(path[low].X + ((path[low + 1].X - path[low].X) * (at - low)), path[low].Y + ((path[low + 1].Y - path[low].Y) * (at - low)), picture.Width, picture.Height)
                where drawn is not null
                select (At: at, Off: Math.Max(Math.Abs(drawn.Value.X - x), Math.Abs(drawn.Value.Y - y)), drawn.Value.X, drawn.Value.Y)).MinBy(m => m.Off);
            Assert.True(best.Off <= 1.5, $"at tick {tick} the screen shows the shape at pixel {x:F1} {y:F1}, where the model draws it at {best.X:F1} {best.Y:F1} ({best.Off:F1} pixels off) at tick {best.At:F2}");
            moments.Add($"tick {tick} shows {best.At:F2} at pixel {x:F1} {y:F1}, {best.Off:F2} off");
        }
        Console.WriteLine($"replay: the screen, {shots[Trace.Ticks]!.Width}x{shots[Trace.Ticks]!.Height}: {string.Join("; ", moments)}; switched at {Trace.SwitchAt}");
        if (device.Contains("llvmpipe", StringComparison.Ordinal)) {
            throw new LawFailure($"not run: {device} is a CPU implementation and nothing paces its frames; the {ticks.Count} ticks are the model's");
        }
        // The desktop may be any: the pacer's target is its rate, and on Linux that must be RandR's mode, so a pacer that believes
        // another rate does not judge itself. With neither the driver paces, and no frame may stall.
        var said = lines.Where(l => FrameReport().IsMatch(l)).ToList();
        Assert.True(said.All(l => PaceTarget().IsMatch(l)), $"each frame report says the pacer's target where this law reads it: {said.FirstOrDefault(l => !PaceTarget().IsMatch(l))}");
        var targets = said.Select(l => int.Parse(PaceTarget().Match(l).Groups[1].Value, CultureInfo.InvariantCulture)).Where(t => t > 0).ToList();
        if (!windows) {
            OfTheDisplay(targets);
        }
        if (targets.Count == 0) {
            Console.WriteLine("replay: the display says nothing, so the pacer had no target; the frames are judged by their own rate");
            Assert.True(reports.All(r => r.MeanUs is > 1_000 and < 50_000 && r.LongestUs < 150_000), $"frames keep coming while it replays: means {string.Join(" ", reports.Select(r => r.MeanUs))} us, longest {string.Join(" ", reports.Select(r => r.LongestUs))} us");
        } else {
            var rate = targets[0];
            Assert.True(reports.All(r => r.MeanUs > rate * 0.9 && r.MeanUs < rate * 1.11), $"frames come at the display's rate, {rate} us, while it replays: means {string.Join(" ", reports.Select(r => r.MeanUs))} us");
        }
        Assert.Equal(InstallRecord.Sealed(install), File.ReadAllText(Path.Combine(store.Path, "install")), "a replay writes nothing in the install record");
    }

    /// <summary>step4/replay on a gpu that says nothing of the display, as Intel's Windows driver: Os's cycle is the target, and no clock.</summary>
    [Law("step4/replay-silent", Slow = true, Most = 96)]   // two nodes, the stub and the slice compiled, and the model of every tick
    public static void ReplaySilent() => Replayed(WinDeskLaws.Silent(), "step4/replay-silent");

    /// <summary>step4/replay nested in gamescope, through its WSI layer, as SteamOS's Gaming Mode runs a game.</summary>
    [Law("step4/gamescope-replay", Slow = true)]
    public static void ReplayGamescope() => Nested("step4/replay", "replay:");
}
