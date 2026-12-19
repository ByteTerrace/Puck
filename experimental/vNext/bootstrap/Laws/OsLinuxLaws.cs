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
}
