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

        public Loaded() {
            var root = Path.Combine(Paths.Root, "src", "os");
            Compiled = new Session().Compile([new Source("os.puck", File.ReadAllText(Path.Combine(root, "os.puck"))), new Source("linux.puck", File.ReadAllText(Path.Combine(root, "linux", "linux.puck")))], false);
            Assert.True(Compiled.Succeeded, $"os.linux compiles:\n{string.Join("\n", Compiled.Diagnostics)}");
            var linux = Compiled.Modules["Linux"];
            Assert.Equal("Os", linux.Implements, "os.linux implements the Os interface");
            Image = linux.Code!;
            var plan = Plans.Slice with { Code = new CodeEntry[] { new(linux.Image, Image.Imports.Select(i => i.Kind == ImportKind.DataCell ? CodeSlot.DataCell : throw new LawFailure($"os.linux imports {i.Kind}")).ToArray()) } };
            code = new ProductLaws.Mapping(plan, ProductLaws.Objects(Compiled));
            host = Native.Load(HostPir, ["log", "now_ns", "sym", "call0", "call1", "call2", "call3", "call4", "call5", "call6"], new Dictionary<string, nint> {
                ["host_log"] = (nint)(delegate* unmanaged<nint, ulong, void>)&Log,
                ["host_now"] = (nint)(delegate* unmanaged<ulong>)&Now,
                ["host_sym"] = (nint)(delegate* unmanaged<nint, nint, nint>)&Sym,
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
            *(uint*)Ring = RingCapacity;
        }

        /// <summary>The export of the Os interface by its name, called with the Puck ABI.</summary>
        public long Call(string export, params long[] args) {
            var ordinal = Compiled.Modules["Linux"].Interface.Exports.Select((e, i) => (e, i)).Single(x => x.e.Name == export).i;
            var at = code.Export(0, (uint)ordinal);
            return host.Call($"call{args.Length}", [(long)at, .. args]);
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
        }
    }

    static string Conv => Native.Platform == Convention.Win64 ? "win64" : "sysv";

    static string HostPir => $$"""
        module host

        extern @host_log {{Conv}} "test" "host_log" (ptr, u64) -> () effect node
        extern @host_now {{Conv}} "test" "host_now" () -> (u64) effect node
        extern @host_sym {{Conv}} "test" "host_sym" (ptr, ptr) -> (ptr) effect node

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
        """;

    public static readonly List<string> Lines = [];

    [UnmanagedCallersOnly] static void Log(nint p, ulong n) {
        lock (Lines) {
            Lines.Add(Encoding.UTF8.GetString((byte*)p, (int)n));
        }
    }

    [UnmanagedCallersOnly] static ulong Now() => (ulong)(System.Diagnostics.Stopwatch.GetTimestamp() * (1_000_000_000.0 / System.Diagnostics.Stopwatch.Frequency));

    static readonly Dictionary<string, nint> Libraries = [];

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
            Assert.True(*(uint*)(os.Os + 12) != 0, "WM_DELETE_WINDOW interned, so the close button closes");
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
    sealed class Pad : IDisposable {
        readonly int fd;
        public string Name { get; }

        public Pad(string name, ushort vendor, ushort product, int min, int max) {
            Name = name;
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
            ioctl(fd, 0x5502, 0);              // UI_DEV_DESTROY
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

    static int Await(string name) {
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
        try {
            Assert.Equal(0L, os.Call("open", os.Table, os.Os, 320, 180, title, n), "open");
            Assert.True(*(int*)(os.Os + 28) >= 0, "a pad was opened");
            Assert.Equal((uint)si, *(uint*)(os.Os + 96), $"the pad read is Steam's virtual pad (event{si}), not the generic one (event{gi})");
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
            os.Call("close", os.Table, os.Os);
            Native.Memory.Free(title, 4096);
        }
    }
}
