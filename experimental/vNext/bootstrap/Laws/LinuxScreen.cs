using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>A node's window on an X server, KWin's or gamescope's, a pad as Steam Input makes one, and the kernel's count of the display's refreshes.</summary>
internal sealed unsafe class LinuxScreen : Screen {
    const string Name = "puck";
    readonly Pad pad = Pad.Steam("puck law Steam Virtual Gamepad");
    readonly int card = -1;
    readonly uint pipe;
    int pid;

    public LinuxScreen() {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: no X server (DISPLAY is not set)");
        }
        // the first display that refreshes, of those this user may count
        for (pipe = 0; pipe < 16; pipe++) {
            card = pipe % 4 == 0 ? open($"/dev/dri/card{pipe / 4}", 0x80002) : card;
            var from = Last();
            Thread.Sleep(from is null ? 0 : 120);
            if (from is not null && Last()?.Count > from.Value.Count) {
                return;
            }
            _ = pipe % 4 == 3 && card >= 0 ? closefd(card) : 0;
        }
        pad.Dispose();
        throw new LawFailure("not run: no display whose refreshes this user may count (/dev/dri/card*)");
    }

    /// <summary>DRM_IOCTL_WAIT_VBLANK, relative to now by 0.</summary>
    (uint Count, ulong At)? Last() {
        var b = stackalloc ulong[3];
        (b[0], b[1], b[2]) = (1 | ((pipe % 4) << 1), 0, 0);
        return card >= 0 && ioctl(card, 0xC018643A, (nint)b) == 0 ? ((uint)(b[0] >> 32), (b[1] * 1_000_000_000) + (b[2] * 1000)) : null;
    }

    public override (uint Count, ulong At) Refreshes() => Last() ?? throw new LawFailure("the kernel no longer counts the display's refreshes");
    public override void Open(Process node) {
        pid = node.Id;
        Assert.True(X.Here(Name), "the node's window, named puck, is on the X server within 20 s");
    }
    public override Picture? Look() => Picture.OfProcess(pid);
    public override void Resize(int width, int height) => Assert.True(X.Resize(Name, (uint)width, (uint)height), "the node's window is there to be resized");
    public override void Close() => Assert.True(X.Ends(null, Name, X.End.Ask), "the node's window is there to be closed");
    public override void Stick(double right, double down) {
        pad.Push(0, right);
        pad.Push(1, down);
    }
    public override void Dispose() {
        pad.Dispose();
        _ = closefd(card);
    }

    /// <summary>A played run again, nested in gamescope (the compositor of SteamOS's Gaming Mode), whose WSI layer then presents.</summary>
    [Law("played/gamescope", Alone = true, Slow = true, Within = 120)]
    public static void Gamescope() {
        if (!OperatingSystem.IsLinux() || !File.Exists("/usr/bin/gamescope") || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))) {
            throw new LawFailure("not run: gamescope is not installed, or is what the laws run under");
        }
        string rate;
        using (var screen = new LinuxScreen()) {        // this display's: on a 90 Hz one a nested 60 Hz gives 45
            var from = screen.Refreshes();
            Thread.Sleep(500);
            var to = screen.Refreshes();
            rate = Math.Round((to.Count - from.Count) * 1e9 / (to.At - from.At)).ToString(CultureInfo.InvariantCulture);
        }
        var child = ChildRun.Of(ChildRun.Only("played/run"), under: ["/usr/bin/gamescope", "-w", "1280", "-h", "720", "-W", "1280", "-H", "720", "-r", rate, "--"]);
        foreach (var l in child.Lines.Where(l => Regex.IsMatch(l, "^(the (live|resumed) run|the replay|played|pace)\\b|stretches clean|^FAIL |laws hold"))) {
            Console.WriteLine("gamescope: " + l);
        }
        Assert.True(child.Held(1), $"under gamescope played/run holds: {child.Summary} {string.Join(" | ", child.Failures)}");
    }

    /// <summary>
    /// Every end of the window is the node's: it keeps the world's checkpoint and exits 0, nothing of it is left on the server, and the next
    /// start resumes after that tick. The window is asked to close, or taken, of which one line says why: another client destroys it, or the
    /// connection goes (the server ends this one client's, or is killed itself), while frames present and before the GPU is open on the
    /// window. The server is an Xwayland of the law's own.
    /// </summary>
    [Law("step4/x-ends", Alone = true, Slow = true, Within = 120)]
    public static void XEnds() {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) || !File.Exists("/usr/bin/Xwayland")) {
            throw new LawFailure("not run: an X server of the law's own needs Xwayland and a Wayland session");
        }
        var node = MappedModules.Node.Value;
        Assert.True(node.Succeeded, string.Join("\n", node.Diagnostics));
        using var store = new StoreDirectory();
        store.Put(node.Products.Concat(Slices.First.Products));
        StubLaws.Install(store.Path, node.Worlds.Single(w => w.World == "Linux").Plan, Slices.First.Worlds.Single().Plan);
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
                Assert.True(!presenting || Wait(l => PlayedLaws.Reported().IsMatch(l), 30_000), $"{what}: frames present on the law's server first: {Log()}");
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

    /// <summary>Another client of the X server, as a person dragging the window's frame is: it finds the node's window by its
    /// name and asks for a size.</summary>
    static class X {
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
        public static bool Ends(string? display, string name, End how) {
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

        /// <summary>Whether a window of that name comes within 20 s.</summary>
        public static bool Here(string name) {
            var c = xcb_connect(null, 0);
            var root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data;
            var there = SpinWait.SpinUntil(() => Find(c, root, name) != 0, 20_000);
            xcb_disconnect(c);
            return there;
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

    // ---- a virtual pad through uinput, as Steam Input makes one

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] static extern int open(string path, int flags);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] static extern int ioctl(int fd, ulong request, nint arg);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] static extern int ioctl(int fd, ulong request, int arg);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)] static extern nint write(int fd, nint buffer, nint count);
    [DllImport("libc", EntryPoint = "close")] static extern int closefd(int fd);

    /// <summary>A uinput gamepad: two sticks (ABS_X, ABS_Y, ABS_RX, ABS_RY over min..max) and the face buttons.</summary>
    sealed class Pad : IDisposable {
        readonly int fd;
        readonly bool own = true;
        public string Name { get; }
        /// <summary>An axis pushed full left or up, and full right or down.</summary>
        int Least { get; }
        int Full { get; }

        /// <summary>
        /// The pad a node on this machine reads: Steam's virtual pad where Steam has made one, which comes before any a law makes
        /// (os.linux takes the first), written to through its own event device, else one made as Steam makes it.
        /// </summary>
        public static Pad Steam(string name) {
            var theirs = File.ReadAllText("/proc/bus/input/devices").Split("\n\n")
                .Where(b => b.Contains("Vendor=28de Product=11ff", StringComparison.Ordinal))
                .Select(b => System.Text.RegularExpressions.Regex.Match(b, @"H: Handlers=.*\bevent(\d+)")).Where(m => m.Success)
                .Select(m => int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).Order().ToArray();
            if (theirs.Length > 0) {
                return new Pad(theirs[0]);
            }
            var made = new Pad(name, 0x28DE, 0x11FF, -32768, 32767);
            Await(name);
            return made;
        }

        Pad(int index) {
            own = false;
            Name = $"/dev/input/event{index}";
            fd = open(Name, 0x802);             // O_RDWR | O_NONBLOCK
            if (fd < 0) {
                throw new LawFailure($"not run: Steam's virtual pad {Name} cannot be opened for writing (errno {Marshal.GetLastPInvokeError()})");
            }
            var info = stackalloc int[6];
            Check(ioctl(fd, 0x80184540, (nint)info), "EVIOCGABS(ABS_X)");
            (Least, Full) = (info[1], info[2]);
        }

        public Pad(string name, ushort vendor, ushort product, int min, int max) {
            (Name, Least, Full) = (name, min, max);
            fd = open("/dev/uinput", 0x801);    // O_WRONLY | O_NONBLOCK
            if (fd < 0) {
                throw new LawFailure($"not run: /dev/uinput cannot be opened for writing (errno {Marshal.GetLastPInvokeError()})");
            }
            Check(ioctl(fd, 0x40045564, 1), "UI_SET_EVBIT EV_KEY");
            Check(ioctl(fd, 0x40045564, 3), "UI_SET_EVBIT EV_ABS");
            foreach (var key in new[] { 0x130, 0x131, 0x133, 0x134, 0x13B }) {     // BTN_SOUTH, EAST, NORTH, WEST, START
                Check(ioctl(fd, 0x40045565, key), "UI_SET_KEYBIT");
            }
            var abs = stackalloc byte[28];
            foreach (var axis in new[] { 0, 1, 3, 4 }) {
                Check(ioctl(fd, 0x40045567, axis), "UI_SET_ABSBIT");
                new Span<byte>(abs, 28).Clear();
                *(ushort*)abs = (ushort)axis;
                *(int*)(abs + 8) = min;
                *(int*)(abs + 12) = max;
                Check(ioctl(fd, 0x401C5504, (nint)abs), "UI_ABS_SETUP");
            }
            var setup = stackalloc byte[92];
            new Span<byte>(setup, 92).Clear();
            *(ushort*)setup = 3;               // BUS_USB
            *(ushort*)(setup + 2) = vendor;
            *(ushort*)(setup + 4) = product;
            *(ushort*)(setup + 6) = 1;
            Encoding.ASCII.GetBytes(name).CopyTo(new Span<byte>(setup + 8, 79));
            Check(ioctl(fd, 0x405C5503, (nint)setup), "UI_DEV_SETUP");
            Check(ioctl(fd, 0x5501, 0), "UI_DEV_CREATE");
        }

        void Check(int r, string what) {
            if (r < 0) {
                var e = Marshal.GetLastPInvokeError();
                closefd(fd);
                throw new LawFailure($"uinput {what} failed (errno {e})");
            }
        }

        public void Emit(ushort type, ushort code, int value) {
            var ev = stackalloc byte[48];
            new Span<byte>(ev, 48).Clear();
            *(ushort*)(ev + 16) = type;
            *(ushort*)(ev + 18) = code;
            *(int*)(ev + 20) = value;
            // then SYN_REPORT
            if (write(fd, (nint)ev, 48) != 48) {
                throw new LawFailure($"uinput write failed (errno {Marshal.GetLastPInvokeError()})");
            }
        }

        /// <summary>An axis pushed so far, -1 to 1 of its range.</summary>
        public void Push(ushort axis, double part) => Emit(3, axis, (int)Math.Round(Least + ((Full - Least) * (part + 1) / 2)));

        public void Dispose() {
            if (own) {
                ioctl(fd, 0x5502, 0);          // UI_DEV_DESTROY
            } else {
                Push(0, 0);                    // Steam's stays, its stick let go
                Push(1, 0);
            }
            closefd(fd);
        }
    }

    /// <summary>The evdev node a uinput pad got, by its name in /proc/bus/input/devices; -1 while udev has not made it.</summary>
    static int EventIndex(string name) {
        var block = File.ReadAllText("/proc/bus/input/devices").Split("\n\n").FirstOrDefault(b => b.Contains($"N: Name=\"{name}\"", StringComparison.Ordinal));
        var handlers = block?.Split('\n').FirstOrDefault(l => l.StartsWith("H: ", StringComparison.Ordinal));
        var ev = handlers?.Replace("H: Handlers=", " ", StringComparison.Ordinal).Split(' ').FirstOrDefault(h => h.StartsWith("event", StringComparison.Ordinal));
        return ev is null ? -1 : int.Parse(ev[5..], System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static int Await(string name) {
        var until = Environment.TickCount64 + 3000;
        while (Environment.TickCount64 < until) {
            var i = EventIndex(name);
            if (i >= 0 && File.Exists($"/dev/input/event{i}")) {
                Thread.Sleep(300);             // udev's ACL for the seat's user
                return i;
            }
            Thread.Sleep(20);
        }
        throw new LawFailure($"uinput pad '{name}' got no evdev node in 3 s; devices: {string.Join(" | ", File.ReadAllText("/proc/bus/input/devices").Split("\n\n").Where(b => b.Contains("puck", StringComparison.Ordinal)).Select(b => b.Replace("\n", "; ", StringComparison.Ordinal)))}");
    }
}
