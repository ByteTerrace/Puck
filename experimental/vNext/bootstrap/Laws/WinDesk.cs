using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Formats;

namespace Puck.Laws;

/// <summary>
/// The person at a Windows desk: a program of the stub's with one window, the mouse and keyboard through SendInput, and a
/// pad through ViGEmBus, which Windows drives as it does a real Xbox 360 controller (xusb22.sys, XInput). Input is only
/// sent while the window is topmost and has the foreground, so nothing reaches another program. The cursor goes back to
/// where it was.
/// </summary>
public sealed unsafe partial class WinDesk : IDisposable {
    public sealed record Event(int Kind, int Code, uint Device, int Value, uint Ms) {
        public override string ToString() => $"{Kind}:{Code}@{Device}={Value}";
    }

    readonly IDisposable turn = Desktop.Turn();
    readonly Process process;
    readonly ConcurrentQueue<string> lines = new();
    readonly Point cursor;
    StoreDirectory? store;

    public nint Window { get; private set; }
    public string[] Log => [.. lines];
    public bool Exited => process.HasExited;
    public int Exit => process.ExitCode;
    /// <summary>The bytes the process has asked Windows to write, to files and to its log.</summary>
    public ulong Written => GetProcessIoCounters(process.SafeHandle, out var c) ? c.Bytes : 0;

    struct IoCounters { public ulong Reads, Writes, Others, BytesRead, Bytes, OtherBytes; }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetProcessIoCounters(Microsoft.Win32.SafeHandles.SafeProcessHandle process, out IoCounters counters);

    public TimeSpan Cpu { get { process.Refresh(); return process.TotalProcessorTime; } }
    public Event[] Events => [.. lines.Where(l => l.StartsWith("event ", StringComparison.Ordinal)).Select(l => {
        var f = l.Split(' ').Skip(1).Select(uint.Parse).ToArray();
        return new Event((int)f[0], (int)f[1], f[2], (int)f[3], f[4]);
    })];

    WinDesk(params string[] args) {
        _ = SetThreadDpiAwarenessContext(-4);     // per monitor, v2: this thread sees the pixels the window sees
        _ = GetCursorPos(out cursor);
        process = StubLaws.Start(args);
        process.OutputDataReceived += (_, e) => {
            if (e.Data is { } l) {
                lines.Enqueue(l);
            }
        };
        process.BeginOutputReadLine();
        try {
            Assert.True(Wait(() => { process.Refresh(); return (Window = process.MainWindowHandle) != 0; }, 20_000), $"a window opens; the log: {string.Join(" | ", lines)}");
            Assert.True(SetWindowPos(Window, -1, 120, 120, 0, 0, 0x41) != 0, "the window is topmost while the law uses it");
        } catch {
            Dispose();
            throw;
        }
        Thread.Sleep(200);
    }

    /// <summary>Win/Watch.puck: Win alone, which says each event.</summary>
    public static WinDesk Watch() {
        Needs();
        var node = StubLaws.Build([.. new[] {
            Path.Combine(StubLaws.Src, "os", "os.puck"), Path.Combine(StubLaws.Src, "os", "win", "win.puck"), Path.Combine(StubLaws.Src, "std", "bytes.puck"),
            Path.Combine(Paths.Root, "bootstrap", "Laws", "Win", "Watch.puck") }.Select(StubLaws.SourceFile)], true);
        var store = new StoreDirectory();
        store.Put(node.Products);
        return new("plan", store.Path, node.Worlds.Single().Plan.Hash.ToString()) { store = store };
    }

    /// <summary>The installed slice, as a player starts it: the Scheduler ticks it and gpu presents it.</summary>
    public static WinDesk Slice(Compiled? other = null, Compiled? through = null, params string[] more) {
        Needs();
        var node = through ?? MappedModules.Node.Value;
        var plan = node.Worlds.Single(w => w.World == "Windows").Plan;
        var slice = other ?? Slices.First;
        var world = slice.Worlds.Single().Plan;
        var store = new StoreDirectory();
        store.Put(node.Products.Concat(slice.Products));
        var release = new Manifest("test", 1, default, new[] { new Role("linux", default, 0), new Role("win", default, 0) },
            new[] { new Role("win", plan.Hash, (ulong)plan.Encode().Length) },
            new[] { new Role("slice", world.Hash, (ulong)world.Encode().Length) }, Seq<Product>.Empty, default, P384Signature.PlaceholderHex);
        var id = store.Put(Encoding.ASCII.GetBytes(release.Text));
        File.WriteAllText(Path.Combine(store.Path, "install"),
            new InstallRecord("test", Digest.Of("active"u8), default, default, 0, id, 1, Seq<InstalledWorld>.Empty).Text);
        return new(["run", store.Path, .. more]) { store = store };
    }

    static void Needs() {
        if (!OperatingSystem.IsWindows()) {
            throw new LawFailure("not run: Win32 desktop required");
        }
    }

    public bool Wait(Func<bool> done, int ms) {
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until && !process.HasExited) {
            if (done()) {
                return true;
            }
            Thread.Sleep(5);
        }
        return done();
    }

    /// <summary>The middle of the client, on the screen.</summary>
    public (int X, int Y) Middle {
        get {
            _ = GetClientRect(Window, out var r);
            var p = new Point { X = r.Right / 2, Y = r.Bottom / 2 };
            _ = ClientToScreen(Window, ref p);
            return (p.X, p.Y);
        }
    }

    /// <summary>The middle of the title bar, on the screen.</summary>
    public (int X, int Y) Caption {
        get {
            _ = GetWindowRect(Window, out var r);
            var p = default(Point);
            _ = ClientToScreen(Window, ref p);
            return ((r.Left + r.Right) / 2, (r.Top + p.Y) / 2 + 2);
        }
    }

    /// <summary>Just inside the bottom right corner of the frame, which resizes the window.</summary>
    public (int X, int Y) Corner {
        get {
            _ = GetWindowRect(Window, out var r);
            var client = default(Rect);
            _ = GetClientRect(Window, out client);
            var p = new Point { X = client.Right, Y = client.Bottom };
            _ = ClientToScreen(Window, ref p);
            return ((p.X + r.Right) / 2, (p.Y + r.Bottom) / 2);
        }
    }

    public (int Width, int Height) Client {
        get {
            _ = GetClientRect(Window, out var r);
            return (r.Right, r.Bottom);
        }
    }

    public bool Foreground => GetForegroundWindow() == Window;

    /// <summary>The title of the window that has the foreground.</summary>
    public static string Foremost => Title(GetForegroundWindow());

    /// <summary>Keeps another program's window over the others, where it is and without giving it the keyboard.</summary>
    public static void Raise(nint window) => _ = SetWindowPos(window, -1, 0, 0, 0, 0, 0x13);

    /// <summary>The title of what lies over the middle of a program's window, or null when nothing does.</summary>
    public static string? Cover(nint window) {
        if (window == 0 || GetClientRect(window, out var r) == 0) {
            return null;
        }
        var middle = new Point { X = r.Right / 2, Y = r.Bottom / 2 };
        _ = ClientToScreen(window, ref middle);
        var there = GetAncestor(WindowFromPoint(middle), 2);
        return there == window ? null : Title(there);
    }

    /// <summary>Clicks the window, which gives it the keyboard, and lets its events pass.</summary>
    public void Activate() {
        Click(Middle);
        if (!Wait(() => Foreground, 2000)) {
            throw new LawFailure($"not run: a click did not give the window the foreground, which is {Title(GetForegroundWindow())}");
        }
        Thread.Sleep(100);
    }

    public void Click((int X, int Y) at) {
        Move(at);
        if (WindowFromPoint(new Point { X = at.X, Y = at.Y }) is var there && there != Window) {
            throw new LawFailure($"not run: window covered by {Title(GetAncestor(there, 2))}");
        }
        Mouse(2);
        Mouse(4);
    }

    public void Move((int X, int Y) at) {
        Assert.True(SetCursorPos(at.X, at.Y) != 0, "the cursor moves");
        Mouse(1);       // a move of zero: the input queue then says where the cursor is
        Thread.Sleep(20);
    }

    /// <summary>MOUSEEVENTF flags: 1 move, 2 and 4 left down and up, 8 and 16 right.</summary>
    public static void Mouse(uint flags, int dx = 0, int dy = 0, uint data = 0) {
        var input = new Input { Type = 0, Mouse = new MouseInput { Dx = dx, Dy = dy, Data = data, Flags = flags } };
        Assert.Equal(1u, SendInput(1, &input, sizeof(Input)), "mouse input sent");
    }

    // Keys go to the law's window and to no other program.
    void Keyboard() {
        if (!Foreground) {
            throw new LawFailure($"not run: the foreground went to {Title(GetForegroundWindow())}");
        }
    }

    public void Key(ushort key, bool down) {
        if (down) {
            Keyboard();
        }
        var input = new Input { Type = 1, Key = new KeyInput { Key = key, Scan = (ushort)MapVirtualKeyW(key, 0), Flags = down ? 0u : 2u } };
        Assert.Equal(1u, SendInput(1, &input, sizeof(Input)), "key input sent");
    }

    /// <summary>Text as an IME or the emoji panel types it: each UTF-16 unit through VK_PACKET.</summary>
    public void Type(string text) {
        Keyboard();
        foreach (var c in text) {
            foreach (var flags in new[] { 4u, 6u }) {
                var input = new Input { Type = 1, Key = new KeyInput { Scan = c, Flags = flags } };
                Assert.Equal(1u, SendInput(1, &input, sizeof(Input)), "text input sent");
            }
        }
    }

    public void Resize(int width, int height) => Assert.True(SetWindowPos(Window, 0, 0, 0, width, height, 0x16) != 0, "the window is resized");
    public void Place(int x, int y) => Assert.True(SetWindowPos(Window, -1, x, y, 0, 0, 0x11) != 0, "the window is moved");
    public void Show(int how) => _ = ShowWindow(Window, how);

    /// <summary>The other top-level windows of this window's thread, which Windows made for it: the IME's.</summary>
    public (nint Window, string Class)[] Companions {
        get {
            var found = new List<(nint, string)>();
            var thread = GetWindowThreadProcessId(Window, null);
            var name = stackalloc char[64];
            for (nint at = 0; (at = FindWindowExW(0, at, null, null)) != 0;) {
                if (at != Window && GetWindowThreadProcessId(at, null) == thread) {
                    found.Add((at, new string(name, 0, GetClassNameW(at, name, 64))));
                }
            }
            return [.. found];
        }
    }

    public static int Monitors => GetSystemMetrics(80);     // SM_CMONITORS

    /// <summary>How often DWM composes the desktop, in ms (DWM_TIMING_INFO's rateRefresh).</summary>
    public static double Composition() {
        var info = stackalloc uint[73];
        info[0] = 292;
        Assert.Equal(0, DwmGetCompositionTimingInfo(0, info), "DWM composition timing");
        return 1000.0 * info[2] / info[1];
    }

    public static bool Post(nint window, uint message) => PostMessageW(window, message, 0, 0) != 0;

    /// <summary>Whether the window's thread answers a message within half a second.</summary>
    public bool Answers => SendMessageTimeoutW(Window, 0, 0, 0, 2, 500, out _) != 0;

    /// <summary>The store the program runs from, until this is disposed.</summary>
    public StoreDirectory Store => store!;

    public void Close() {
        Assert.True(process.CloseMainWindow() && process.WaitForExit(5000), $"a close ends the program; its log: {string.Join(" | ", lines.TakeLast(5))}");
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode, "the exit code");
    }

    public void Dispose() {
        // whatever the law left down is let go, for the owner's next program
        foreach (var key in new ushort[] { 0x10, 0x11, 0x12, 0x57 }) {
            if ((GetAsyncKeyState(key) & 0x8000) != 0) {
                Key(key, false);
            }
        }
        if ((GetAsyncKeyState(1) & 0x8000) != 0) {
            Mouse(4);
        }
        if (!process.HasExited) {
            process.Kill(true);
            process.WaitForExit(10_000);
        }
        process.Dispose();
        store?.Dispose();
        _ = SetCursorPos(cursor.X, cursor.Y);
        turn.Dispose();
    }

    static string Title(nint window) {
        var text = stackalloc char[128];
        var n = GetWindowTextW(window, text, 128);
        return n > 0 ? new string(text, 0, n) : "one with no title";
    }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(nint window, uint* timing);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, uint* process);
    [DllImport("user32.dll")] static extern nint FindWindowExW(nint parent, nint after, char* kind, char* title);
    [DllImport("user32.dll")] static extern int GetClassNameW(nint window, char* text, int capacity);
    [DllImport("user32.dll")] static extern int PostMessageW(nint window, uint message, nuint w, nint l);
    [DllImport("user32.dll")] static extern int GetWindowTextW(nint window, char* text, int capacity);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint window, uint which);
    [StructLayout(LayoutKind.Sequential)] struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MouseInput { public int Dx, Dy; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)] struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Explicit)] struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public MouseInput Mouse; [FieldOffset(8)] public KeyInput Key; }

    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] static extern uint SendInput(uint count, Input* inputs, int size);
    [DllImport("user32.dll")] static extern int SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern int GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern int GetClientRect(nint window, out Rect r);
    [DllImport("user32.dll")] static extern int GetWindowRect(nint window, out Rect r);
    [DllImport("user32.dll")] static extern int ClientToScreen(nint window, ref Point p);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyW(uint code, uint kind);
    [DllImport("user32.dll")] static extern int ShowWindow(nint window, int how);
    [DllImport("user32.dll")] static extern int SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern nint SendMessageTimeoutW(nint window, uint message, nuint w, nint l, uint flags, uint ms, out nuint result);

    /// <summary>
    /// An Xbox 360 controller on ViGEmBus (its driver's public interface, ViGEmBus/sdk/include/ViGEm/km/BusShared.h), plugged
    /// in until it is disposed. A machine without the bus cannot run the laws that plug one in.
    /// </summary>
    public sealed class Pad : IDisposable {
        static readonly Guid Bus = new("96E42B22-F5E9-42F8-B043-ED0F932F014F");
        readonly nint bus;
        readonly uint serial;

        public Pad() {
            Needs();
            var id = Bus;
            var set = SetupDiGetClassDevsW(&id, 0, 0, 0x12);
            var of = new DeviceInterface { Size = (uint)sizeof(DeviceInterface) };
            if (set == -1 || SetupDiEnumDeviceInterfaces(set, 0, &id, 0, &of) == 0) {
                throw new LawFailure("not run: ViGEmBus is not installed, so no pad can be plugged in");
            }
            var detail = stackalloc byte[1024];
            *(uint*)detail = 8;
            Assert.True(SetupDiGetDeviceInterfaceDetailW(set, &of, detail, 1024, null, 0) != 0, "the bus has a path");
            _ = SetupDiDestroyDeviceInfoList(set);
            bus = CreateFileW((char*)(detail + 4), 0xC0000000, 3, 0, 3, 0x80, 0);
            Assert.True(bus != -1, "the bus opens");
            Assert.True(Send(Code(2), 8, 1), "the bus speaks version 1");
            var plug = stackalloc uint[4] { 16, 0, 0, 0x028E045E };     // an Xbox 360 controller, 045e:028e
            for (serial = 1; serial < 64; serial++) {
                plug[1] = serial;
                if (Send(Code(0), plug, 16)) {
                    break;
                }
            }
            Assert.True(serial < 64, "a pad is plugged in");
            Assert.True(Send(Code(3), 8, serial), "the pad's driver is ready");
        }

        // CTL_CODE(FILE_DEVICE_BUS_EXTENDER, 0x801 + n, METHOD_BUFFERED, FILE_WRITE_DATA)
        static uint Code(uint n) => 0x2A << 16 | 2 << 14 | (0x801 + n) << 2;

        bool Send(uint code, uint size, uint value) {
            var body = stackalloc uint[2] { size, value };
            return Send(code, body, 8);
        }

        bool Send(uint code, void* body, uint size) {
            uint got;
            return DeviceIoControl(bus, code, body, size, body, size, &got, 0) != 0;
        }

        /// <summary>XINPUT_GAMEPAD's fields.</summary>
        public void Set(ushort buttons = 0, byte left = 0, byte right = 0, short lx = 0, short ly = 0, short rx = 0, short ry = 0) {
            var report = stackalloc byte[20];
            *(uint*)report = 20;
            *(uint*)(report + 4) = serial;
            *(ushort*)(report + 8) = buttons;
            report[10] = left;
            report[11] = right;
            *(short*)(report + 12) = lx;
            *(short*)(report + 14) = ly;
            *(short*)(report + 16) = rx;
            *(short*)(report + 18) = ry;
            // Windows still enumerates the pad's USB interface for a moment after the bus calls it ready.
            var until = Environment.TickCount64 + 3000;
            while (!Send(Code(0x201), report, 20)) {
                Assert.True(Environment.TickCount64 < until, $"the pad reports (error {Marshal.GetLastPInvokeError()})");
                Thread.Sleep(5);
            }
        }

        public void Dispose() {
            _ = Send(Code(1), 8, serial);
            _ = CloseHandle(bus);
        }

        [StructLayout(LayoutKind.Sequential)] struct DeviceInterface { public uint Size; public Guid Class; public uint Flags; public nuint Reserved; }
        [DllImport("setupapi.dll")] static extern nint SetupDiGetClassDevsW(Guid* id, nint enumerator, nint parent, uint flags);
        [DllImport("setupapi.dll")] static extern int SetupDiEnumDeviceInterfaces(nint set, nint info, Guid* id, uint index, DeviceInterface* found);
        [DllImport("setupapi.dll")] static extern int SetupDiGetDeviceInterfaceDetailW(nint set, DeviceInterface* of, byte* detail, uint size, uint* needed, nint info);
        [DllImport("setupapi.dll")] static extern int SetupDiDestroyDeviceInfoList(nint set);
        [DllImport("kernel32.dll")] static extern nint CreateFileW(char* path, uint access, uint share, nint security, uint how, uint flags, nint template);
        [DllImport("kernel32.dll", SetLastError = true)] static extern int DeviceIoControl(nint device, uint code, void* input, uint inputBytes, void* output, uint outputBytes, uint* got, nint overlapped);
        [DllImport("kernel32.dll")] static extern int CloseHandle(nint handle);
    }
}
