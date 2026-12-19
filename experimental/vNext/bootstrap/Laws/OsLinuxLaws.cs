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
                sources.Add(new("gpu.puck", File.ReadAllText(Path.Combine(root, "gpu", "gpu.puck"))));
            }
            if (frames) {
                sources.Add(new("bytes.puck", File.ReadAllText(Path.Combine(root, "std", "bytes.puck"))));
                sources.Add(new("frames.puck", File.ReadAllText(Path.Combine(root, "node", "frames.puck"))));
            }
            Compiled = new Session().Compile([.. sources], false);
            Assert.True(Compiled.Succeeded, $"os.linux and gpu compile:\n{string.Join("\n", Compiled.Diagnostics)}");
            var linux = Compiled.Modules["Linux"];
            Assert.Equal("Os", linux.Implements, "os.linux implements the Os interface");
            Image = linux.Code!;
            order = ["Linux", .. gpu ? new[] { "Gpu" } : [], .. frames ? new[] { "Bytes", "Frames" } : []];
            if (gpu) {
                var g = Compiled.Modules["Gpu"].Code!;
                Assert.True(g.Imports.Where(i => i.Kind == ImportKind.Function).All(i => i.Interface == linux.Interface.Hash), "gpu's imports name the Os interface's hash, which os.linux carries");
            }
            var entries = order.Select(m => new CodeEntry(Compiled.Modules[m].Image, Compiled.Modules[m].Code!.Imports.Select(Slot).ToArray())).ToList();
            var plan = Plans.Slice with { Code = entries.ToArray() };
            code = new ProductLaws.Mapping(plan, ProductLaws.Objects(Compiled));
            host = Native.Load(HostPir, ["log", "now_ns", "sym", "object", "wait", "wake", "quiescent", "call0", "call1", "call2", "call3", "call4", "call5", "call6", "call7", "call8", "call9"], new Dictionary<string, nint> {
                ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
                ["host_now"] = (nint)(delegate* unmanaged<ulong>)&Now,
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
            foreach (var (name, i) in new[] { ("object", 3), ("wait", 15), ("wake", 16), ("quiescent", 17) }) {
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
        public long Call(string export, params long[] args) => CallIn("Linux", 0, export, args);

        /// <summary>A member's offset in os.linux's block, as the compiler places struct OsBlock.</summary>
        public int Field(string member) => Compiled.Modules["Linux"].Symbol!.Placement("OsBlock").Offsets[member];

        /// <summary>The gpu module's export by its name.</summary>
        public long Gpu(string export, params long[] args) => CallIn("Gpu", (uint)Array.IndexOf(order, "Gpu"), export, args);

        /// <summary>The node's Frames' export by its name.</summary>
        public long Frames(string export, params long[] args) => CallIn("Frames", (uint)Array.IndexOf(order, "Frames"), export, args);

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

    static string Conv => Native.Platform == Convention.Win64 ? "win64" : "sysv";

    internal static string HostPir => $$"""
        module host

        extern @host_log {{Conv}} "test" "host_log" (ptr, u64) -> () effect node
        extern @host_now {{Conv}} "test" "host_now" () -> (u64) effect node
        extern @host_sym {{Conv}} "test" "host_sym" (ptr, ptr) -> (ptr) effect node
        extern @host_object {{Conv}} "test" "host_object" (ptr, ptr) -> (ptr) effect node
        extern @host_wait {{Conv}} "test" "host_wait" (ptr, u32, u64) -> (u32) effect node
        extern @host_wake {{Conv}} "test" "host_wake" (ptr, u32) -> () effect node

        fn @log(%p: ptr, %n: u64) -> () effect node {
          call @host_log(%p, %n) -> ()
          return
        }

        fn @now_ns() -> (u64) effect node {
          %t = call @host_now() -> (u64)
          return %t
        }

        fn @sym(%l: ptr, %s: ptr) -> (ptr) effect node {
          %a = call @host_sym(%l, %s) -> (ptr)
          return %a
        }

        fn @object(%d: ptr, %n: ptr) -> (ptr) effect node {
          %a = call @host_object(%d, %n) -> (ptr)
          return %a
        }

        fn @wait(%a: ptr, %e: u32, %t: u64) -> (u32) effect node {
          %r = call @host_wait(%a, %e, %t) -> (u32)
          return %r
        }

        fn @wake(%a: ptr, %n: u32) -> () effect node {
          call @host_wake(%a, %n) -> ()
          return
        }

        fn @quiescent() -> () effect node {
          return
        }

        fn @call0(%f: ptr) -> (u64) effect node {
          %r = callptr puck %f() -> (u64)
          return %r
        }

        fn @call1(%f: ptr, %a: u64) -> (u64) effect node {
          %r = callptr puck %f(%a) -> (u64)
          return %r
        }

        fn @call2(%f: ptr, %a: u64, %b: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b) -> (u64)
          return %r
        }

        fn @call3(%f: ptr, %a: u64, %b: u64, %c: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c) -> (u64)
          return %r
        }

        fn @call4(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d) -> (u64)
          return %r
        }

        fn @call5(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d, %e) -> (u64)
          return %r
        }

        fn @call6(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d, %e, %g) -> (u64)
          return %r
        }

        fn @call7(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64, %h: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d, %e, %g, %h) -> (u64)
          return %r
        }

        fn @call8(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64, %h: u64, %i: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d, %e, %g, %h, %i) -> (u64)
          return %r
        }

        fn @call9(%f: ptr, %a: u64, %b: u64, %c: u64, %d: u64, %e: u64, %g: u64, %h: u64, %i: u64, %j: u64) -> (u64) effect node {
          %r = callptr puck %f(%a, %b, %c, %d, %e, %g, %h, %i, %j) -> (u64)
          return %r
        }
        """;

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
            if (l == "libc.so.6" && s == "open" && OnlyPads is not null) {
                return (nint)(delegate* unmanaged<nint, int, uint, int>)&OpenOwnPads;
            }
            return h != 0 && NativeLibrary.TryGetExport(h, s, out var a) ? a : 0;
        }
    }

    /// <summary>The event devices os.linux may open, while a law names any: a machine under Steam has pads of its own, and Steam's
    /// comes before a law's (the Deck's is always there).</summary>
    static int[]? OnlyPads;

    [UnmanagedCallersOnly] static int OpenOwnPads(nint path, int flags, uint mode) {
        var p = Marshal.PtrToStringUTF8(path)!;
        return OnlyPads is { } own && p.StartsWith("/dev/input/event", StringComparison.Ordinal) && !own.Contains(int.Parse(p[16..], System.Globalization.CultureInfo.InvariantCulture)) ? -1 : open(p, flags);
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

    /// <summary>Pumps the platform's events until the condition holds or the time runs out.</summary>
    static bool Pump(Loaded os, Func<bool> done, int ms) {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until) {
            os.Call("pump", os.Table, os.Os, os.Ring);
            if (done()) {
                return true;
            }
            Thread.Sleep(5);
        }
        return false;
    }

    /// <summary>
    /// The window, end to end through the HostTable: libxcb found by sym, a window opened and mapped, a resize asked of the
    /// X server and seen as a size event in the ring and in size(), the close button's protocol registered, and the window
    /// closed. The extension the gpu module needs for its surface is the xcb one.
    /// </summary>
    [Law("os-linux/window", Slow = true)]
    public static void Window() {
        RequireX();
        using var os = new Loaded();
        Assert.Equal("VK_KHR_xcb_surface", Marshal.PtrToStringUTF8((nint)os.Call("surface_extension")), "the surface extension");
        Assert.True(os.Call("vulkan", os.Table) != 0, "vkGetInstanceProcAddr through host.sym");
        var n = Text("puck os.linux", out var title);
        try {
            Assert.Equal(0L, os.Call("open", os.Table, os.Os, 640, 360, title, n), "open: 0 when the window opened");
            var size = (ulong)os.Call("size", os.Os);
            Assert.True(size >> 32 > 0 && (size & 0xFFFFFFFF) > 0, $"a size after open ({size >> 32} x {size & 0xFFFFFFFF})");
            Pump(os, () => false, 200);
            os.Drain();
            Assert.Equal(0L, os.Call("request_size", os.Table, os.Os, 800, 450), "request_size");
            var events = new List<(ushort Kind, ushort Code, uint Device, int Value, uint Ms)>();
            var seen = Pump(os, () => {
                events.AddRange(os.Drain());
                return events.Any(e => e.Kind == 7 && e.Code == 1);
            }, 3000);
            Assert.True(seen, $"a size event in the ring after request_size; ring: {string.Join(", ", events)}");
            var last = events.Last(e => e.Kind == 7 && e.Code == 1);
            var after = (ulong)os.Call("size", os.Os);
            Assert.Equal(((ulong)last.Value >> 16 & 0x7FFF, (ulong)last.Value & 0xFFFF), (after >> 32, after & 0xFFFFFFFF), "the event's size and size()");
            Console.WriteLine($"window: opened 640 x 360 as {size >> 32} x {size & 0xFFFFFFFF}, asked 800 x 450, got {after >> 32} x {after & 0xFFFFFFFF}");
            Assert.True(*(uint*)(os.Os + os.Field("delete_atom")) != 0, "WM_DELETE_WINDOW interned, so the close button closes");
        } finally {
            os.Call("close", os.Table, os.Os);
            Native.Memory.Free(title, 4096);
        }
        Assert.True(*(nint*)os.Os == 0, "close disconnects");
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

    /// <summary>
    /// The gamepad by capability, one path: with a generic pad and Steam Input's virtual pad (28de:11ff) both present,
    /// os.linux reads Steam's, as it would with Steam running and owning the physical pad; its sticks reach the ring
    /// normalized over the device's own range (-32767..32767), its buttons as presses and releases, and the other pad's
    /// events do not reach it at all.
    /// </summary>
    [Law("os-linux/input", Slow = true)]
    public static void Input() {
        RequireX();
        using var generic = new Pad("puck law generic pad", 0x045E, 0x028E, -32768, 32767);
        using var steam = new Pad("puck law Steam Virtual Gamepad", 0x28DE, 0x11FF, 0, 255);
        var (gi, si) = (Await(generic.Name), Await(steam.Name));
        using var os = new Loaded();
        var n = Text("puck os.linux input", out var title);
        OnlyPads = [gi, si];
        try {
            Assert.Equal(0L, os.Call("open", os.Table, os.Os, 320, 180, title, n), "open");
            Assert.True(*(int*)(os.Os + os.Field("pad_fd")) >= 0, "a pad was opened");
            Assert.Equal((uint)si, *(uint*)(os.Os + os.Field("pad_device")), $"the pad read is Steam's virtual pad (event{si}), not the generic one (event{gi})");
            os.Call("pump", os.Table, os.Os, os.Ring);
            os.Drain();
            generic.Emit(3, 0, 32767);
            generic.Emit(0, 0, 0);
            steam.Emit(3, 0, 255);              // left stick: full right
            steam.Emit(3, 1, 64);               // a quarter down from the top (evdev drops a write of the value it holds)
            steam.Emit(3, 3, 128);              // right stick x: just past the middle of 0..255
            steam.Emit(1, 0x130, 1);            // south down
            steam.Emit(0, 0, 0);
            steam.Emit(1, 0x130, 0);            // south up
            steam.Emit(0, 0, 0);
            var events = new List<(ushort Kind, ushort Code, uint Device, int Value, uint Ms)>();
            Pump(os, () => {
                events.AddRange(os.Drain());
                return events.Count(e => e.Kind == 2) >= 2;
            }, 2000);
            var pad = events.Where(e => e.Kind is 1 or 2).ToList();
            Assert.True(pad.All(e => e.Device == (uint)si), $"every pad event is from Steam's pad: {string.Join(", ", pad)}");
            Assert.Equal("1:0=32767 1:1=-16320 1:3=128 2:304=1 2:304=0", string.Join(" ", pad.Select(e => $"{e.Kind}:{e.Code}={e.Value}")), "the pad's events in the ring, in order");
            Console.WriteLine($"input: Steam's virtual pad event{si} read over the generic event{gi}; {pad.Count} events, {pad[^1].Ms - pad[0].Ms} ms apart end to end");
        } finally {
            OnlyPads = null;
            os.Call("close", os.Table, os.Os);
            Native.Memory.Free(title, 4096);
        }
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

    static (uint? Game, uint? Pid, long Read, string Value) OpenWith(string? steamGameId) {
        if (steamGameId is null) {
            unsetenv("SteamGameId");
        } else {
            setenv("SteamGameId", steamGameId, 1);
        }
        try {
            using var os = new Loaded();
            var buffer = Native.Memory.Allocate(4096);
            var name = Native.Memory.Allocate(4096);
            System.Text.Encoding.ASCII.GetBytes("SteamGameId\0").CopyTo(new Span<byte>((void*)name, 12));
            var read = os.Call("environment", os.Table, name, buffer, 64);
            var value = read == 0xFFFFFFFF ? "" : Marshal.PtrToStringUTF8(buffer)!;
            var n = Text("puck steam game", out var title);
            try {
                Assert.Equal(0L, os.Call("open", os.Table, os.Os, 320, 180, title, n), "open");
                var window = *(uint*)(os.Os + os.Field("window"));
                return (Cardinal(window, "STEAM_GAME"), Cardinal(window, "_NET_WM_PID"), read, value);
            } finally {
                os.Call("close", os.Table, os.Os);
                Native.Memory.Free(title, 4096);
                Native.Memory.Free(buffer, 4096);
                Native.Memory.Free(name, 4096);
            }
        } finally {
            unsetenv("SteamGameId");
        }
    }

    /// <summary>
    /// Under Steam the window says which game it is: STEAM_GAME (CARDINAL), the 32-bit app id Steam launched it as, which
    /// gamescope picks the game's window by and which Steam's overlay sets only for windows made through Xlib; and
    /// _NET_WM_PID always. SteamGameId is a 64-bit game id (app id in bits 0-23, type in 24-31, and for a non-Steam
    /// shortcut, type 2, the shortcut's app id in bits 32-63): a Steam app's STEAM_GAME is its app id, a shortcut's the
    /// high half, never the low half's constant 0x02000000. With no SteamGameId the window has no STEAM_GAME, and
    /// Os.environment says the name is not set.
    /// </summary>
    [Law("os-linux/steam-game", Slow = true)]
    public static void SteamGame() {
        RequireX();
        var pid = (uint)Environment.ProcessId;
        var without = OpenWith(null);
        Assert.Equal(0xFFFFFFFFL, without.Read, "environment: SteamGameId is not set");
        Assert.True(without.Game is null, $"no SteamGameId: no STEAM_GAME (got {without.Game})");
        Assert.Equal((uint?)pid, without.Pid, "_NET_WM_PID is this process");
        // A Steam app's id, and a non-Steam shortcut's game id: (0x80001234 << 32) | 0x02000000, launched by Steam as
        // `SteamLaunch AppId=2147488308`, the id gamescope reads from the reaper and Steam's focus list carries.
        foreach (var (id, want) in new[] { ("1145360", 1145360u), ("9223392051435929600", 0x80001234u) }) {
            var with = OpenWith(id);
            Assert.Equal(((long)id.Length, id), (with.Read, with.Value), "environment reads SteamGameId through libc");
            Assert.Equal((uint?)want, with.Game, $"SteamGameId {id}: STEAM_GAME");
            Assert.Equal((uint?)pid, with.Pid, "_NET_WM_PID");
            Console.WriteLine($"steam-game: SteamGameId {id} gives STEAM_GAME {with.Game}, _NET_WM_PID {with.Pid}");
        }
    }
    /// <summary>
    /// os.linux's block is declared, not hand-placed: struct OsBlock, which the compiler lays out by the state rule
    /// (spec/layout.md §2). It fits the 4096 bytes the node gives (Frames' os block), every member has its own aligned
    /// place, and the laws read members by name through that placement.
    /// </summary>
    [Law("os-linux/block")]
    public static void Block() {
        var root = Path.Combine(Paths.Root, "src");
        var compiled = new Session().Compile([new("os.puck", File.ReadAllText(Path.Combine(root, "os", "os.puck"))), new("linux.puck", File.ReadAllText(Path.Combine(root, "os", "linux", "linux.puck")))], false);
        Assert.True(compiled.Succeeded, string.Join("\n", compiled.Diagnostics));
        var symbol = compiled.Modules["Linux"].Symbol!;
        Assert.True(symbol.Structs.ContainsKey("OsBlock"), "os.linux declares struct OsBlock");
        var (size, offsets) = symbol.Placement("OsBlock");
        var members = symbol.Structs["OsBlock"].Members;
        Console.WriteLine($"block: OsBlock is {size} bytes of 4096; {string.Join(", ", members.Select(m => $"{m.Name} {offsets[m.Name]}"))}");
        Assert.True(size <= 4096, $"OsBlock fits the node's 4096-byte os block ({size} bytes)");
        Assert.Equal(members.Count, offsets.Count, "every member is placed");
        var spans = members.Select(m => (m.Name, At: offsets[m.Name], Size: Measure.Of(m.Type.InMemory(), LayoutRule.State).Size)).OrderBy(x => x.At).ToList();
        Assert.True(spans.Zip(spans.Skip(1)).All(x => x.First.At + x.First.Size <= x.Second.At), $"no two members overlap: {string.Join(", ", spans.Select(s => $"{s.Name} {s.At}+{s.Size}"))}");
        foreach (var name in new[] { "conn", "fn_poll", "fn_destroy", "started" }) {
            Assert.Equal(0, offsets[name] % 8, $"{name} is 8-aligned");
        }
    }
    /// <summary>
    /// Os.display_refresh on Linux is RandR's mode for the window's monitor, as a reduced rational, the same that
    /// 'xrandr --verbose' reads as the current mode (its dot clock over htotal x vtotal); under KWin's XWayland that mode is
    /// XWayland's for its wl_output and within 0.2% of KDE's for the output. display_variable is 0 (not known) where no
    /// gamescope sets STEAM_GAMESCOPE_VRR_ENABLED. Both stay what they were after the window is resized (a ConfigureNotify
    /// makes them read again) and the second ask is the cached answer.
    /// </summary>
    [Law("os-linux/display", Slow = true)]
    public static void Display() {
        RequireX();
        using var os = new Loaded();
        var n = Text("puck display", out var title);
        try {
            Assert.Equal(0L, os.Call("open", os.Table, os.Os, 640, 360, title, n), "open");
            var rate = (ulong)os.Call("display_refresh", os.Table, os.Os);
            var variable = os.Call("display_variable", os.Table, os.Os);
            Assert.True(rate != 0, "RandR gives the window's monitor's mode");
            var (num, den) = (rate >> 32, rate & 0xFFFFFFFF);
            var hz = (double)num / den;
            var cycle = (den * 1_000_000_000UL + num / 2) / num;
            Assert.Equal(1UL, System.Numerics.BigInteger.GreatestCommonDivisor(num, den) == 1 ? 1UL : 0UL, $"the rational is reduced ({num}/{den})");
            Assert.Equal(rate, (ulong)os.Call("display_refresh", os.Table, os.Os), "a second ask gives the same");
            os.Call("request_size", os.Table, os.Os, 800, 450);
            for (var i = 0; i < 50; i++) {
                os.Call("pump", os.Table, os.Os, os.Ring);
                Thread.Sleep(10);
            }
            Assert.Equal(rate, (ulong)os.Call("display_refresh", os.Table, os.Os), "read again after the resize, the same mode");
            Assert.Equal(1u, *(uint*)(os.Os + os.Field("display_dirty")) == 0 ? 1u : 0u, "and cached again");
            var said = $"display: {num}/{den} = {hz:F4} Hz, {cycle} ns a refresh; variable {variable}";
            if (Mode() is { } xr) {
                said += $"; xrandr's current mode {xr:F4} Hz";
                Assert.True(Math.Abs(xr - hz) < 0.0005, $"display_refresh is RandR's current mode: {hz:F4} Hz against xrandr's {xr:F4}");
            }
            var nested = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"));
            var kscreen = nested ? null : Run("kscreen-doctor", "-o");      // KDE's report is of KWin's outputs, not gamescope's
            if (kscreen is { } k && System.Text.RegularExpressions.Regex.Match(System.Text.RegularExpressions.Regex.Replace(k, @"\x1b\[[0-9;]*m", ""), @"@([0-9.]+)\*") is { Success: true } star) {
                var kde = double.Parse(star.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                said += $"; KDE's mode {kde:F2} Hz ({(hz - kde) / kde * 100:+0.000;-0.000}%)";
                Assert.True(Math.Abs(hz - kde) / kde < 0.002, $"within 0.2% of KDE's mode for the output: {hz:F4} Hz against {kde:F2}");
            }
            Assert.True(variable is 0 or 1 or 2, $"display_variable is 0, 1 or 2 ({variable})");
            if (!nested) {
                Assert.Equal(0L, variable, "no gamescope here: variable refresh is not known");
            }
            Console.WriteLine(said);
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
