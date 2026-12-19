using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// os.linux (src/os/linux) as the node runs it: compiled from its source beside the Os interface, mapped by the two phases
/// of spec/image.md §5, and given a HostTable whose entries are Puck functions (spec/abi.md §5) reaching this process's
/// log, clock and dlopen/dlsym; every other entry is null and traps. Where there is no X server or no Linux, the laws say
/// "not run".
/// </summary>
public static unsafe class OsLinuxLaws {
    /// <summary>The os module and its HostTable, mapped once for the laws that use it.</summary>
    public sealed class Loaded : IDisposable {
        public Compiled Compiled { get; }
        public Pkm Image { get; }
        readonly ProductLaws.Mapping code;
        readonly Native host;
        public nint Table { get; }
        public nint Os { get; }
        public nint Ring { get; }
        public const int RingCapacity = 256;

        /// <summary>The os module, with <paramref name="gpu"/> the gpu module bound to it through the Os interface, and with
        /// <paramref name="frames"/> the node's Frames over both.</summary>
        public Loaded(bool gpu = false, bool frames = false) {
            gpu |= frames;
            var root = Path.Combine(Paths.Root, "src");
            var sources = new List<Source> { new("os.puck", File.ReadAllText(Path.Combine(root, "os", "os.puck"))), new("linux.puck", File.ReadAllText(Path.Combine(root, "os", "linux", "linux.puck"))) };
            if (gpu) {
                sources.AddRange(GpuCallLaws.Sources());
            }
            if (frames) {
                sources.Add(new("frames.puck", File.ReadAllText(Path.Combine(root, "node", "frames.puck"))));
            }
            Compiled = new Session().Compile([.. sources], false);
            Assert.True(Compiled.Succeeded, $"os.linux and gpu compile:\n{string.Join("\n", Compiled.Diagnostics)}");
            var linux = Compiled.Modules["Linux"];
            Assert.Equal("Os", linux.Implements, "os.linux implements the Os interface");
            Image = linux.Code!;
            order = GpuStandIn.Order(m => Compiled.Modules[m], "Linux", ["Linux", .. gpu ? new[] { "Gpu" } : [], .. frames ? new[] { "Frames" } : []]);
            if (gpu) {
                Assert.True(Compiled.Modules["Device"].Code!.Imports.Any(i => i.Kind == ImportKind.Function && i.Interface == linux.Interface.Hash), "the device's imports name the Os interface's hash, which os.linux carries");
            }
            var entries = order.Select(m => new CodeEntry(Compiled.Modules[m].Image, Compiled.Modules[m].Code!.Imports.Select(Slot).ToArray())).ToList();
            var plan = Plans.Slice with { Code = entries.ToArray() };
            code = new ProductLaws.Mapping(plan, ProductLaws.Objects(Compiled));
            host = Native.Load(StandIn.HostPir, StandIn.Doors, new Dictionary<string, nint> {
                ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
                ["host_now_ns"] = (nint)(delegate* unmanaged<ulong>)&Now,
                ["host_sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Sym,
                ["host_object"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Object,
                ["host_wait"] = (nint)(delegate* unmanaged<nint, uint, ulong, uint>)&Wait,
                ["host_wake"] = (nint)(delegate* unmanaged<nint, uint, void>)&Wake,
            });
            Table = Native.Memory.Allocate(4096);
            Os = Native.Memory.Allocate(4096);
            Ring = Native.Memory.Allocate(4096 + 64);
            HostTable.InterfaceHash.Bytes.CopyTo(new Span<byte>((void*)Table, 32));
            *(uint*)(Table + 32) = 1;
            *(uint*)(Table + 36) = 2;
            *(uint*)(Table + 40) = 1;
            *(uint*)(Table + 44) = 4096;
            *(uint*)(Table + 52) = (uint)HostTable.Entries.Count;
            *(nint*)(Table + HostTable.Offset(0)) = host.Body("log");
            *(nint*)(Table + HostTable.Offset(1)) = host.Body("now_ns");
            *(nint*)(Table + HostTable.Offset(2)) = host.Body("sym");
            foreach (var (name, i) in new[] { ("object", 3), ("release", 6), ("wait", 15), ("wake", 16), ("quiescent", 17) }) {
                Assert.Equal(name, HostTable.Entries[i].Name, $"HostTable entry {i}");
                *(nint*)(Table + HostTable.Offset(i)) = host.Body(name);
            }
            *(uint*)Ring = RingCapacity;
            turn = Desktop.Turn();
        }

        /// <summary>What loads os.linux opens a window, so it has the desktop as long as it stands.</summary>
        readonly IDisposable turn;
        readonly string[] order;

        CodeSlot Slot(PkmImport i) => i.Kind switch {
            ImportKind.DataCell => CodeSlot.DataCell,
            ImportKind.Platform => CodeSlot.PlatformThunk,
            _ => new CodeSlot((uint)Array.FindIndex(order, m => Compiled.Modules[m].Interface.Hash == i.Interface), i.Ordinal),
        };

        /// <summary>The export of the Os interface by its name, called with the Puck ABI.</summary>
        public long Call(string export, params long[] args) => In("Linux", export, args);

        /// <summary>A member's offset in os.linux's block, as the compiler places struct OsBlock.</summary>
        public int Field(string member) => Compiled.Modules["Linux"].Symbol!.Placement("OsBlock").Offsets[member];

        /// <summary>The export of a GPU module, or of the node's Frames, by its name.</summary>
        public long In(string module, string export, params long[] args) => CallIn(module, (uint)Array.IndexOf(order, module), export, args);
        public long Frames(string export, params long[] args) => In("Frames", export, args);

        long CallIn(string module, uint entry, string export, long[] args) {
            var ordinal = Compiled.Modules[module].Interface.Exports.Select((e, i) => (e, i)).Single(x => x.e.Name == export).i;
            var at = code.Export(entry, (uint)ordinal);
            Enter.Fits($"{module}.{export}", Compiled.Modules[module].Interface.Exports[ordinal].Signature.Args.Count, args.Length);
            return host.Call($"call{args.Length}", [(long)at, .. args]);
        }

        /// <summary>The products host.object serves, by digest: views that live as long as the process (never released).</summary>
        public static void Serve(byte[] bytes) {
            var d = Digest.Of(bytes);
            lock (Objects) {
                if (!Objects.ContainsKey(d)) {
                    var p = (nint)NativeMemory.Alloc((nuint)bytes.Length);
                    bytes.CopyTo(new Span<byte>((void*)p, bytes.Length));
                    Objects[d] = (p, bytes.Length);
                }
            }
        }

        /// <summary>The events in the ring since the last read, consumed as the node would consume them.</summary>
        public List<(ushort Kind, ushort Code, uint Device, int Value, uint Ms)> Drain() {
            var list = new List<(ushort, ushort, uint, int, uint)>();
            var written = Volatile.Read(ref *(ulong*)(Ring + 8));
            var read = *(ulong*)(Ring + 16);
            for (; read < written; read++) {
                var at = Ring + 64 + (nint)((read & (RingCapacity - 1)) * 16);
                list.Add((*(ushort*)at, *(ushort*)(at + 2), *(uint*)(at + 4), *(int*)(at + 8), *(uint*)(at + 12)));
            }
            Volatile.Write(ref *(ulong*)(Ring + 16), read);
            return list;
        }

        public void Dispose() {
            code.Dispose();
            host.Dispose();
            Native.Memory.Free(Table, 4096);
            Native.Memory.Free(Os, 4096);
            Native.Memory.Free(Ring, 4096 + 64);
            turn.Dispose();
        }
    }

    public static readonly List<string> Lines = [];

    [UnmanagedCallersOnly] static void Log(nint p, ulong n) {
        lock (Lines) {
            Lines.Add(Encoding.UTF8.GetString((byte*)p, (int)n));
            if (Environment.GetEnvironmentVariable("PUCK_LOG") == "1") { Console.Error.WriteLine("log: " + Lines[^1]); }
        }
    }

    [UnmanagedCallersOnly] static ulong Now() => (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency));

    static readonly Dictionary<string, nint> Libraries = [];
    static readonly Dictionary<Digest, (nint At, long Length)> Objects = [];

    [UnmanagedCallersOnly] static nint Object(nint digest, nint length) {
        var d = new Digest(new ReadOnlySpan<byte>((void*)digest, 32).ToArray());
        lock (Objects) {
            if (!Objects.TryGetValue(d, out var o)) {
                return 0;
            }
            *(long*)length = o.Length;
            return o.At;
        }
    }

    [DllImport("libc", EntryPoint = "syscall", SetLastError = true)] static extern long futex(long number, nint address, int op, uint value, nint timeout);

    /// <summary>host.wait (spec/abi.md §5): 0 woken, 1 the value differed, 2 timed out; a futex on Linux.</summary>
    [UnmanagedCallersOnly] static uint Wait(nint address, uint expected, ulong ns) {
        var ts = stackalloc long[2];
        ts[0] = (long)(ns / 1_000_000_000);
        ts[1] = (long)(ns % 1_000_000_000);
        var r = futex(202, address, 128, expected, (nint)ts);     // FUTEX_WAIT_PRIVATE
        if (r == 0) {
            return 0;
        }
        var e = Marshal.GetLastPInvokeError();
        return e == 11 ? 1u : e == 110 ? 2u : 0u;                 // EAGAIN, ETIMEDOUT; EINTR counts as woken
    }

    [UnmanagedCallersOnly] static void Wake(nint address, uint count) => futex(202, address, 129, count, 0);   // FUTEX_WAKE_PRIVATE

    [UnmanagedCallersOnly] static nint Sym(nint library, nint symbol) {
        var l = Marshal.PtrToStringUTF8(library)!;
        var s = Marshal.PtrToStringUTF8(symbol)!;
        lock (Libraries) {
            if (!Libraries.TryGetValue(l, out var h)) {
                h = NativeLibrary.TryLoad(l, out var loaded) ? loaded : 0;
                Libraries[l] = h;
            }
            return h != 0 && NativeLibrary.TryGetExport(h, s, out var a) ? a : 0;
        }
    }

    // ---- a virtual pad through uinput, as Steam Input makes one

    [DllImport("libc", EntryPoint = "open", SetLastError = true)] static extern int open(string path, int flags);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] static extern int ioctl(int fd, ulong request, nint arg);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] static extern int ioctl(int fd, ulong request, int arg);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)] static extern nint write(int fd, nint buffer, nint count);
    [DllImport("libc", EntryPoint = "close")] static extern int closefd(int fd);

    /// <summary>A uinput gamepad: two sticks (ABS_X, ABS_Y, ABS_RX, ABS_RY over min..max) and the face buttons.</summary>
    internal sealed class Pad : IDisposable {
        readonly int fd;
        readonly bool own = true;
        public string Name { get; }
        /// <summary>The value of an axis pushed full right or down.</summary>
        public int Full { get; }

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
            var made = new Pad(name, 0x28DE, 0x11FF, 0, 255);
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
            Full = info[2];
        }

        public Pad(string name, ushort vendor, ushort product, int min, int max) {
            (Name, Full) = (name, max);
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

        public void Dispose() {
            if (own) {
                ioctl(fd, 0x5502, 0);          // UI_DEV_DESTROY
            } else {
                Emit(3, 0, 0);                 // Steam's stays, its stick let go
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

    // ---- the window's properties, read back as gamescope reads them

    [DllImport("libc", EntryPoint = "setenv")] static extern int setenv(string name, string value, int overwrite);
    [DllImport("libc", EntryPoint = "unsetenv")] static extern int unsetenv(string name);
    [DllImport("libxcb.so.1")] static extern nint xcb_connect(nint display, nint screen);
    [DllImport("libxcb.so.1")] static extern void xcb_disconnect(nint c);
    [DllImport("libxcb.so.1")] static extern uint xcb_intern_atom(nint c, byte onlyIfExists, ushort length, string name);
    [DllImport("libxcb.so.1")] static extern nint xcb_intern_atom_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_property_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_property_value(nint reply);
    [DllImport("libxcb.so.1")] static extern int xcb_get_property_value_length(nint reply);
    [DllImport("libc", EntryPoint = "free")] static extern void cfree(nint p);

    [DllImport("libxcb.so.1")] static extern nint xcb_get_setup(nint c);
    [DllImport("libxcb.so.1")] static extern RootIterator xcb_setup_roots_iterator(nint setup);
    [StructLayout(LayoutKind.Sequential)] struct RootIterator { public nint Data; public int Rem; public int Index; }

    /// <summary>The root window's 32-bit CARDINAL property by its name (gamescope's STEAM_GAMESCOPE_* say what it can do).</summary>
    public static uint? RootCardinal(string name) {
        var c = xcb_connect(0, 0);
        uint root;
        try {
            root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data;
        } finally {
            xcb_disconnect(c);
        }
        return Cardinal(root, name);
    }

    /// <summary>A window's 32-bit CARDINAL property by its name, or null when it is not set.</summary>
    static uint? Cardinal(uint window, string name) {
        var c = xcb_connect(0, 0);
        try {
            var a = xcb_intern_atom_reply(c, xcb_intern_atom(c, 1, (ushort)name.Length, name), 0);
            if (a == 0) {
                return null;
            }
            var atom = *(uint*)(a + 8);
            cfree(a);
            if (atom == 0) {
                return null;
            }
            var reply = xcb_get_property_reply(c, xcb_get_property(c, 0, window, atom, 6, 0, 1), 0);
            if (reply == 0) {
                return null;
            }
            var value = xcb_get_property_value_length(reply) == 4 ? *(uint*)xcb_get_property_value(reply) : (uint?)null;
            cfree(reply);
            return value;
        } finally {
            xcb_disconnect(c);
        }
    }

    const int Capacity = 8;

    /// <summary>
    /// os.linux over a made-up machine (<see cref="XStandIn"/>) beside a model of what it owes the node, through random lives: a window opened and
    /// asked for, sized, closed, destroyed or lost, displays and pads that come in every kind, a ring that is often full, and time. After every
    /// pump the ring holds what the model says and no more; what the display is, and what the server and the files were left with, are the model's
    /// too, and after the end nothing that was handed out is still held. The rules are spec/input.md §7's and os.puck's.
    /// </summary>
    [Law("os-linux/asked")]
    public static void Asked() {
        var layout = new Layouts(StandIn.Compiled, "Linux", "OsBlock");
        Assert.True(layout.Size <= new Layouts(StandIn.Compiled, "Frames", "Area").SizeOf("os"), $"OsBlock's {layout.Size} bytes fit what the node gives it");
        const int Lives = 400;
        var seen = new SortedDictionary<string, int>(StringComparer.Ordinal);
        for (var life = 0; life < Lives; life++) {
            var steps = new List<string>();
            try {
                Live(new Random(life), layout.Size, steps);
            } catch (LawFailure e) {
                throw new LawFailure($"life {life}, after {string.Join(", ", steps.TakeLast(12))}: {e.Message}");
            }
            foreach (var step in steps.Select(step => step.Split(' ')[0])) {
                seen[step] = seen.GetValueOrDefault(step) + 1;
            }
        }
        Console.WriteLine($"asked: {Lives} lives; {string.Join(", ", seen.Select(x => $"{x.Key} {x.Value}"))}");
    }

    static void Live(Random r, int blockSize, List<string> steps) {
        bool One(int of) => r.Next(of) == 0;
        var id = r.NextInt64() & (One(2) ? 0xFFFFFF : long.MaxValue);
        var game = One(3) ? null : (One(3) ? id & ~0xFF000000L | 0x02000000 : id).ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var x = new XStandIn { Variable = game, Refused = One(20), HasRandr = !One(10), HasRandrLibrary = !One(10), SurfaceResult = One(8) ? -1 : 0 };
        var (os, ring) = (x.Room(blockSize + 64), x.Room(64 + (16 * Capacity) + 64));
        new Span<byte>((void*)(os + blockSize), 64).Fill(0xA5);
        new Span<byte>((void*)(ring + 64 + (16 * Capacity)), 64).Fill(0xA5);
        *(uint*)ring = Capacity;
        long Os(string export, params long[] args) => x.Call("Linux", export, args);

        // The cards of the kernel's and what is plugged into them stay; which display is lit, by which mode, and where it stands in the root, change.
        static string Plug(int card, int crtc) => $"{(crtc == 1 ? "HDMI-A" : "DP")}-{(3 * card) + crtc + 1}";      // numbered over all cards, as the kernel does
        foreach (var card in Enumerable.Range(0, 4).Where(_ => One(2))) {
            x.Cards.Add(new() { Index = card, Crtcs = [.. Enumerable.Range(0, r.Next(1, 4)).Select(i => new XStandIn.Crtc { Id = 50u + (uint)i, Plug = Plug(card, i), Phase = (ulong)r.Next(1_000_000) })] });
        }
        void Displays() {
            var lit = One(3) ? 1 : r.Next(0, 5);
            foreach (var c in x.Cards.SelectMany(c => c.Crtcs).OrderBy(_ => r.Next())) {
                c.Lit = lit-- > 0;
                (c.Khz, c.Across, c.Down, c.Scans, c.Flags) = (One(12) ? 0 : (uint)r.Next(25_000, 1_200_000), (ushort)r.Next(700, 5000), (ushort)r.Next(500, 3000), (ushort)r.Next(3), (One(4) ? 0x10u : 0) | (One(4) ? 0x20u : 0) | 5);
                c.Varies = One(3) ? null : One(2);
            }
            var names = x.Cards.SelectMany(c => c.Crtcs).Where(c => c.Lit && !One(6)).Select(c => c.Plug).Append("gamescope").OrderBy(_ => r.Next());
            x.Monitors = [.. names.Take(r.Next(0, 5)).Select((name, i) => new XStandIn.Monitor(name, (short)(i * 1000), (short)r.Next(-300, 300), (ushort)r.Next(500, 1500), (ushort)r.Next(400, 1500), r.Next(3))).OrderBy(_ => r.Next())];
        }
        Displays();
        foreach (var index in Enumerable.Range(0, 64).OrderBy(_ => r.Next()).Take(r.Next(4)).Order()) {
            var steam = One(3);
            (int, int) Range() => r.Next(4) switch { 0 => (0, 255), 1 => (-32768, 32767), 2 => (0, 0), _ => (int.MinValue, int.MaxValue) };
            x.Pads.Add(new() { Index = index, Types = One(8) ? 3u : 0xB, Axes = One(8) ? 1u : 0x1B, South = !One(8), Vendor = (ushort)(steam ? 0x28DE : 0x45E), Product = (ushort)(steam && !One(4) ? 0x11FF : 0x28E), Ranges = [Range(), Range(), Range(), Range()] });
        }

        // ---- the window is opened
        Assert.Equal("VK_KHR_xcb_surface", Marshal.PtrToStringUTF8((nint)Os("surface_extension")), "the surface's extension");
        var (width, height) = (r.Next(1, 20000), r.Next(1, 20000));
        var title = Encoding.UTF8.GetBytes("puck")[..r.Next(1, 5)];
        x.Clock = (ulong)r.NextInt64(1_000_000_000, 1L << 50);
        var opened = Os("open", x.Table, os, width, height, x.Room(title), title.Length);
        steps.Add($"open {width}x{height}");
        if (x.Refused) {
            Assert.Equal((true, 0), (opened != 0, x.Held), "with no server, a refusal that holds nothing");
            return;
        }
        Assert.Equal(0L, opened, "the window opens");
        var started = x.Clock;
        var (window, w) = x.Windows.Single();
        Assert.Equal((Math.Min(width, 16384), Math.Min(height, 16384), 0, 1, XStandIn.Visual, 0x0A0A0Au), w.Made, "the window as it was made: its size, the root's depth, for input and output, the root's visual, black");
        static string Hex(params uint[] words) => Convert.ToHexStringLower(XStandIn.Words(words));
        var properties = new SortedDictionary<string, string>(StringComparer.Ordinal) {
            ["WM_NAME"] = $"STRING/8:{Convert.ToHexStringLower(title)}", ["WM_PROTOCOLS"] = $"ATOM/32:{Hex(x.Atom("WM_DELETE_WINDOW"))}", ["_NET_WM_PID"] = $"CARDINAL/32:{Hex(XStandIn.Pid)}",
        };
        if (game is not null) {       // the low 24 bits are a Steam app's id; type 2, in the next 8, is a shortcut, whose id is the high half
            var number = ulong.Parse(game, System.Globalization.CultureInfo.InvariantCulture);
            properties["STEAM_GAME"] = $"CARDINAL/32:{Hex((number >> 24 & 0xFF) == 2 ? (uint)(number >> 32) : (uint)number & 0xFFFFFF)}";
        }
        Assert.Equal(string.Join(' ', properties), string.Join(' ', w.Properties.OrderBy(p => p.Key, StringComparer.Ordinal)), "what the window says of itself");
        Assert.True(w.Mapped, "the window is shown");
        var mine = x.Pads.FirstOrDefault(p => p.Is && p.Steam) ?? x.Pads.FirstOrDefault(p => p.Is);
        Assert.Equal((mine is null ? 1 : 2) + x.Cards.Count, x.Held, "the connection is held, the cards, and one pad's file where there is a pad");
        Assert.Equal(x.SurfaceResult == 0 ? XStandIn.Surface : 0, (ulong)Os("surface", x.Table, os, 0x77, Os("vulkan", x.Table)), "a surface, or 0 where there is none");

        // ---- the model: what the node is owed
        var (written, read) = (0UL, 0UL);
        var owed = new Queue<(ushort Kind, ushort Code, uint Device, int Value)>();      // in the ring, unread
        var pending = new List<(int Width, int Height)>();                               // sizes the server has told
        var (asking, going) = (false, false);                                            // that it was asked to close, or is destroyed
        var (asked, destroyed, told, logs) = (false, false, false, 0);
        var sayings = new List<string>();
        var display = Lit();                                                             // the one it is on, its cycle then, and whether it varied
        var (cycle, varied, pumps) = (display?.Cycle ?? 0, display?.Varies ?? false, 0);
        var changed = false;                                                             // and that the display may have changed

        bool Put(ushort kind, ushort code, uint device, int value) {
            if (owed.Count == Capacity) {
                return false;
            }
            owed.Enqueue((kind, code, device, value));
            written++;
            return true;
        }

        void Pump() {
            var before = written;
            foreach (var (wide, high) in pending) {
                if ((wide, high) != (width, height)) {
                    (width, height) = (wide, high);
                    Put(7, 1, 0, (wide & 0x7FFF) << 16 | high);
                }
            }
            pending.Clear();
            (asked, destroyed) = (asked || asking, destroyed || going);
            var moving = changed;
            (changed, asking, going) = (false, false, false);
            if (!told && (asked || destroyed || x.Broken) && Put(7, 2, 0, 0)) {
                if (destroyed || !asked) {
                    sayings.Add(destroyed ? "another client destroyed the window" : "the X server's connection is gone");
                    told = true;
                }
                asked = false;
            }
            foreach (var e in mine?.Events.Take(32).ToArray() ?? []) {
                var (type, code, value) = (BitConverter.ToUInt16(e, 16), BitConverter.ToUInt16(e, 18), BitConverter.ToInt32(e, 20));
                if (type == 3 && code is 0 or 1 or 3 or 4) {
                    var (low, high) = mine!.Ranges[code - (code > 2 ? 1 : 0)];
                    Put(1, code, (uint)mine.Index, high <= low ? 0 : (int)((Math.Clamp(value, (long)low, high) - low) * 65534 / ((long)high - low) - 32767));
                } else if (type == 1 && code is >= 0x130 and < 0x140) {
                    Put(2, code, (uint)mine!.Index, value);
                }
            }
            var moved = Os("pump", x.Table, os, ring);
            if (moving) {
                display = Lit();
                (cycle, varied) = (display?.Cycle ?? 0, display?.Varies ?? false);
            }
            pumps++;
            Assert.True(written == before || moved != 0, "what came is said, so that the node is woken");
            Assert.Equal((written, read), (*(ulong*)(ring + 8), *(ulong*)(ring + 16)), "events written and read");
            for (var n = before; n < written; n++) {
                var (at, e) = (ring + 64 + (16 * (nint)(n % Capacity)), owed.ElementAt((int)(n - read)));
                Assert.Equal((e, (uint)((x.Clock - started) / 1_000_000)), ((*(ushort*)at, *(ushort*)(at + 2), *(uint*)(at + 4), *(int*)(at + 8)), *(uint*)(at + 12)), $"event {n}: kind, code, device and value, and the milliseconds since the window opened");
            }
            for (; logs < x.Lines.Count; logs++) {
                Assert.True(logs < sayings.Count && x.Lines[logs].StartsWith("log " + sayings[logs], StringComparison.Ordinal), $"what is said once and no more: {x.Lines[logs]}");
            }
            Assert.Equal(sayings.Count, logs, "why the window is gone is said");
        }

        // The display the window is on: the one the monitor under its centre is named after, or the first monitor; else the only one that is lit.
        XStandIn.Crtc? Lit() {
            var at = x.Windows.TryGetValue(window, out var stands) ? (stands.X, stands.Y) : (0, 0);
            var (cx, cy) = (at.Item1 + (width / 2), at.Item2 + (height / 2));
            var on = !x.HasRandr || !x.HasRandrLibrary || x.Broken ? null : x.Monitors.FirstOrDefault(m => cx >= m.X && cx < m.X + m.Width && cy >= m.Y && cy < m.Y + m.Height) ?? x.Monitors.FirstOrDefault();
            var lit = x.Cards.SelectMany(c => c.Crtcs).Where(c => c.Cycle > 0).ToList();
            return lit.FirstOrDefault(c => c.Plug == on?.Name) ?? (lit.Count == 1 ? lit[0] : null);
        }

        void Display() {
            var said = (ulong*)x.Room(32);
            new Span<ulong>(said, 4).Fill(7);
            var known = display is { Cycle: > 0 };        // and is still lit: what is not told yet, the kernel says
            Assert.Equal(known, (Os("last_refresh", x.Table, os, (nint)said) & 0xFF) != 0, "whether the last refresh is known");
            if (!known) {
                Assert.Equal((7UL, 7UL, 7UL), (said[0], said[1], said[2]), "nothing is written where it is not");
                return;
            }
            Assert.Equal(display!.Last(x.Clock), said[0], "when the display the window is on last refreshed");
            Assert.True(Math.Abs(said[1] - cycle) < 100, $"its cycle: {said[1]} ns, and its mode's {cycle:F0}");
            Assert.True(said[2] == (display.Varies == true ? 1UL : 0) || (pumps < 256 && said[2] == (varied ? 1UL : 0)), $"whether it varies, {display.Varies}, no later than 256 pumps after it changed: {said[2]}");
            Assert.Equal(7UL, said[3], "and no more is written");
        }

        // ---- its life
        for (var step = r.Next(10, 60); step > 0; step--) {
            var standing = x.Windows.ContainsKey(window) && !x.Broken;
            switch (r.Next(16)) {
                case 0 or 1 when standing: {
                    var (wide, high) = One(3) ? (x.Windows[window].Width, x.Windows[window].Height) : (r.Next(1, 16385), r.Next(1, 16385));
                    steps.Add($"size {wide}x{high}");
                    if (One(2)) {
                        Os("request_size", x.Table, os, wide, high);
                        Assert.Equal((wide, high), (x.Windows[window].Width, x.Windows[window].Height), "the size asked for reaches the server");
                    } else {
                        x.Configure(window, wide, high, r.Next(-200, 3500) - (wide / 2), r.Next(-300, 1500) - (high / 2));      // its centre on any of the displays, or on none
                    }
                    pending.Add((wide, high));
                    changed = true;
                    break;
                }
                case 2 when standing: {
                    var close = One(2);
                    steps.Add(close ? "ask-to-close" : "ping");
                    x.Event(true, 33 | 0x80 | (32 << 8), window, x.Atom("WM_PROTOCOLS"), x.Atom(close ? "WM_DELETE_WINDOW" : "_NET_WM_PING"));
                    asking |= close;
                    break;
                }
                case 3 when standing && One(6):
                    steps.Add("destroy");
                    x.Destroy(window);
                    going = true;
                    break;
                case 4 when One(6):
                    steps.Add("lose");
                    (x.Broken, changed, asking, going) = (true, false, false, false);
                    pending.Clear();          // what it had not read is lost with it
                    break;
                case 5 when !x.Broken:
                    steps.Add("redisplay");
                    (varied, pumps) = (pumps < 256 ? varied : display?.Varies == true, 0);
                    Displays();
                    x.Redisplay(One(2));
                    changed |= x.HasRandr && x.HasRandrLibrary;
                    break;
                case 6 when !x.Broken: {
                    steps.Add("other");
                    x.Event(true, x.Windows.ContainsKey(window) ? 12u : 0, window);       // an exposure, or an error
                    break;
                }
                case 7 or 8 or 9 when x.Pads.Count > 0:
                    steps.Add("pad");
                    for (var n = One(6) ? 40 : r.Next(1, 4); n > 0; n--) {
                        var type = r.Next(5) switch { 0 => 0, 1 or 2 => 1, _ => 3 };
                        var code = type == 1 ? r.Next(0x12E, 0x142) : r.Next(0, 7);
                        var e = new byte[24];
                        BitConverter.TryWriteBytes(e.AsSpan(16), (ushort)type);
                        BitConverter.TryWriteBytes(e.AsSpan(18), (ushort)code);
                        BitConverter.TryWriteBytes(e.AsSpan(20), One(4) ? r.Next() : type == 1 ? r.Next(2) : r.Next(-40000, 40000));
                        x.Pads[r.Next(x.Pads.Count)].Events.Enqueue(e);
                    }
                    break;
                case 10:
                    steps.Add("wait");
                    x.Clock += (ulong)r.NextInt64(One(5) ? 5_000_000_000_000_000 : 100_000_000);
                    break;
                case 11 or 12 when owed.Count > 0: {
                    var n = r.Next(1, owed.Count + 1);
                    steps.Add($"read {n}");
                    for (read += (ulong)n; n > 0; n--) {
                        owed.Dequeue();
                    }
                    *(ulong*)(ring + 16) = read;
                    break;
                }
                case 13:
                    steps.Add("display");
                    Display();
                    break;
                case 14 when display is not null: {
                    (varied, display.Varies, pumps) = (pumps < 256 ? varied : display.Varies == true, One(2), 0);
                    var many = One(4);
                    steps.Add(many ? "vary-long" : "vary");
                    for (var n = many ? 256 : 0; n > 0; n--) {
                        Pump();
                    }
                    Display();
                    break;
                }
                default:
                    steps.Add("pump");
                    Pump();
                    Assert.Equal(((ulong)width << 32) | (uint)height, (ulong)Os("size", os), "the size it was last told");
                    break;
            }
        }

        // ---- and its end
        var room = r.Next(0, 24);
        var value = x.Room(room + 8);
        new Span<byte>((void*)value, room + 8).Fill(0xA5);
        var length = Os("environment", x.Table, x.Room("SteamGameId\0"u8), value, room);
        var kept = game?[..Math.Min(game.Length, Math.Max(room - 1, 0))];
        Assert.Equal(room == 0 || kept is null ? 0xFFFFFFFFL : kept.Length, length, "the length of the environment's value, or that it has none");
        Assert.Equal(room == 0 || kept is null ? new string('¥', room + 8) : kept + "\0" + new string('¥', room + 7 - kept.Length), Encoding.Latin1.GetString((byte*)value, room + 8), "the value, ended, and nothing past it");
        steps.Add("end");
        foreach (var again in new[] { 1, 2 }) {
            Assert.Equal(0L, Os("close", x.Table, os), "closed");
            Assert.Equal((0, 0), (x.Held, x.Windows.Count), "replies, events, files, the connection and the window that are left");
        }
        Assert.Equal(0L, Os("last_refresh", x.Table, os, x.Room(32)) & 0xFF, "nothing is known of a display then");
        Assert.True(new ReadOnlySpan<byte>((void*)(os + blockSize), 64).IndexOfAnyExcept((byte)0xA5) < 0 && new ReadOnlySpan<byte>((void*)(ring + 64 + (16 * Capacity)), 64).IndexOfAnyExcept((byte)0xA5) < 0, "nothing is written past the block or the ring");
    }

    static void RequireX() {
        if (!OperatingSystem.IsLinux()) {
            throw new LawFailure("not run: os.linux runs on Linux");
        }
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) {
            throw new LawFailure("not run: no X server (DISPLAY is not set)");
        }
    }

    static long Text(string s, out nint at) {
        var bytes = Encoding.UTF8.GetBytes(s + "\0");
        at = Native.Memory.Allocate(4096);
        bytes.CopyTo(new Span<byte>((void*)at, bytes.Length));
        return bytes.Length - 1;
    }

    /// <summary>
    /// Os.last_refresh beside the kernel's own count of the display's refreshes, read by the law: each time it gives is the last one's, its
    /// cycle is the time between them, measured over a second, to a thousandth, and both hold after the window is resized.
    /// </summary>
    [Law("os-linux/display", Alone = true, Slow = true)]
    public static void Display() {
        RequireX();
        using var display = new GpuLinuxLaws.Refreshes();
        using var os = new Loaded();
        var n = Text("puck display", out var title);
        try {
            Assert.Equal(0L, os.Call("open", os.Table, os.Os, 640, 360, title, n), "open");
            var said = stackalloc ulong[3];
            var first = display.Read()!.Value;
            for (var i = 0; i < 100; i++) {
                if (i == 50) {
                    os.Call("request_size", os.Table, os.Os, 800, 450);
                }
                os.Call("pump", os.Table, os.Os, os.Ring);
                var before = display.Read()!.Value;
                Assert.Equal(1L, os.Call("last_refresh", os.Table, os.Os, (long)said) & 1, "Os says when the display last refreshed");
                var after = display.Read()!.Value;
                Assert.True(said[0] >= before.At && said[0] <= after.At, $"ask {i}: the last refresh was at {said[0]}, and the kernel's from {before.At} to {after.At}");
                Thread.Sleep(10);
            }
            var last = display.Read()!.Value;
            var cycle = (last.At - first.At) / (double)(last.Count - first.Count);
            Console.WriteLine($"display: {said[1]} ns a refresh, measured {cycle:F0} over {last.Count - first.Count}; {(said[2] == 0 ? "fixed" : "variable")}");
            Assert.True(said[2] != 0 || Math.Abs(said[1] - cycle) < cycle / 1000, $"the cycle is the time between refreshes: {said[1]} ns, and {cycle:F0} measured");
        } finally {
            os.Call("close", os.Table, os.Os);
            Native.Memory.Free(title, 4096);
        }
    }

    /// <summary>RandR's current mode as xrandr reads it, in Hz (its dot clock over htotal x vtotal); null where there is none or no xrandr.</summary>
    internal static double? Mode() {
        var lines = Run("xrandr", "--verbose")?.Split('\n') ?? [];
        var at = Array.FindIndex(lines, l => l.Contains("*current", StringComparison.Ordinal));
        if (at < 0 || at + 2 >= lines.Length) {
            return null;
        }
        double Number(string line, string pattern) => double.Parse(System.Text.RegularExpressions.Regex.Match(line, pattern).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return Number(lines[at], @"([0-9.]+)MHz") * 1e6 / (Number(lines[at + 1], @"total\s+(\d+)") * Number(lines[at + 2], @"total\s+(\d+)"));
    }

    /// <summary>The rate a nested gamescope is asked for: this display's, since on a 90 Hz one a nested 60 Hz gives 45 (2026-12-19, the
    /// Deck: frames 22.2 ms apart); 60 where it is not known.</summary>
    internal static string NestedRate() => Math.Round(Mode() ?? 60).ToString(System.Globalization.CultureInfo.InvariantCulture);

    static string? Run(string tool, params string[] args) {
        try {
            var start = new System.Diagnostics.ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var a in args) {
                start.ArgumentList.Add(a);
            }
            using var p = System.Diagnostics.Process.Start(start)!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) {
                p.Kill(true);
                return null;
            }
            return p.ExitCode == 0 ? output.Result : null;
        } catch (System.ComponentModel.Win32Exception) {
            return null;
        }
    }
}
