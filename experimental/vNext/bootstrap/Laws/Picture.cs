using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// What a program's window shows on the screen, read from outside it: composed by DWM on Windows (PrintWindow), the window's
/// pixels on an X server. The slice's shape in it is an orange triangle on a dark ground (worlds/slice).
/// </summary>
public sealed unsafe partial record Picture(int Width, int Height, uint[] Rgb) {
    /// <summary>The middle of the shape's pixels, or null when there are none.</summary>
    public (double X, double Y)? Shape {
        get {
            double x = 0, y = 0;
            var n = 0;
            for (var i = 0; i < Rgb.Length; i++) {
                var (r, g, b) = (Rgb[i] >> 16 & 255, Rgb[i] >> 8 & 255, Rgb[i] & 255);
                if (r > 180 && g is > 120 and < 230 && b < 150 && r > b + 60) {
                    (x, y, n) = (x + (i % Width) + 0.5, y + (i / Width) + 0.5, n + 1);
                }
            }
            return n == 0 ? null : (x / n, y / n);
        }
    }

    /// <summary>The middle of the pixels the slice draws with its shape at a position: size 0.1, corners (-0.5, -0.5), (0, 0.5), (0.5, -0.5) of it.</summary>
    public static (double X, double Y)? Drawn(double atX, double atY, int width, int height) {
        double x = 0, y = 0;
        var n = 0;
        int Column(double ndc) => Math.Clamp((int)((ndc + 1) / 2 * width), 0, width);
        int Row(double ndc) => Math.Clamp((int)((ndc + 1) / 2 * height), 0, height);
        for (var row = Row(atY - 0.05); row < Math.Min(Row(atY + 0.05) + 1, height); row++) {
            // the triangle's width falls from its base at -0.05 to its point at +0.05
            var up = (((row + 0.5) / height * 2) - 1 - (atY - 0.05)) / 0.1;
            if (up is < 0 or > 1) {
                continue;
            }
            var half = 0.05 * (1 - up);
            for (var column = Column(atX - 0.05); column < Math.Min(Column(atX + 0.05) + 1, width); column++) {
                if (Math.Abs(((column + 0.5) / width * 2) - 1 - atX) <= half) {
                    (x, y, n) = (x + column + 0.5, y + row + 0.5, n + 1);
                }
            }
        }
        return n == 0 ? null : (x / n, y / n);
    }

    /// <summary>The client of a window on this desktop, in its own pixels.</summary>
    public static Picture? OfWindow(nint window) {
        _ = SetThreadDpiAwarenessContext(-4);
        _ = DwmFlush();
        var rect = stackalloc int[4];
        if (window == 0 || GetClientRect(window, rect) == 0 || rect[2] <= 0 || rect[3] <= 0) {
            return null;
        }
        var (width, height) = (rect[2], rect[3]);
        var screen = GetDC(window);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, width, height);
        var before = SelectObject(dc, bitmap);
        try {
            var info = stackalloc int[11];
            new Span<int>(info, 11).Clear();
            (info[0], info[1], info[2], info[3]) = (40, width, -height, 1 | 32 << 16);
            var pixels = new uint[width * height];
            fixed (uint* p = pixels) {
                return PrintWindow(window, dc, 3) != 0 && GetDIBits(dc, bitmap, 0, (uint)height, p, info, 0) == height ? new(width, height, pixels) : null;
            }
        } finally {
            _ = SelectObject(dc, before);
            _ = DeleteObject(bitmap);
            _ = DeleteDC(dc);
            _ = ReleaseDC(window, screen);
        }
    }

    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("dwmapi.dll")] static extern int DwmFlush();
    [DllImport("user32.dll")] static extern int GetClientRect(nint window, int* rect);
    [DllImport("user32.dll")] static extern nint GetDC(nint window);
    [DllImport("user32.dll")] static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll")] static extern int PrintWindow(nint window, nint dc, uint flags);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint what);
    [DllImport("gdi32.dll")] static extern int GetDIBits(nint dc, nint bitmap, uint first, uint lines, uint* bits, int* info, uint usage);
    [DllImport("gdi32.dll")] static extern int DeleteObject(nint what);
    [DllImport("gdi32.dll")] static extern int DeleteDC(nint dc);

    /// <summary>The window on the X server whose _NET_WM_PID is the process (os.linux sets it), in 24-bit true colour.</summary>
    public static Picture? OfProcess(int pid) {
        var c = xcb_connect(0, 0);
        try {
            var root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(c)).Data;
            var name = Encoding("_NET_WM_PID");
            uint atom;
            fixed (byte* n = name) {
                var reply = xcb_intern_atom_reply(c, xcb_intern_atom(c, 1, (ushort)name.Length, n), 0);
                atom = reply == 0 ? 0 : *(uint*)(reply + 8);
                Release(reply);
            }
            return atom != 0 && Find(c, root, atom, (uint)pid, 0) is { } window ? Read(c, window) : null;
        } finally {
            xcb_disconnect(c);
        }
    }

    static byte[] Encoding(string name) => System.Text.Encoding.ASCII.GetBytes(name);

    // A window manager may put the window inside a frame of its own.
    static uint? Find(nint c, uint at, uint atom, uint pid, int depth) {
        var property = xcb_get_property_reply(c, xcb_get_property(c, 0, at, atom, 6, 0, 1), 0);
        var found = property != 0 && *(uint*)(property + 16) == 1 && *(uint*)(property + 32) == pid;
        Release(property);
        if (found || depth > 4) {
            return found ? at : null;
        }
        var tree = xcb_query_tree_reply(c, xcb_query_tree(c, at), 0);
        if (tree == 0) {
            return null;
        }
        uint? window = null;
        for (var i = 0; i < *(ushort*)(tree + 16) && window is null; i++) {
            window = Find(c, ((uint*)(tree + 32))[i], atom, pid, depth + 1);
        }
        Release(tree);
        return window;
    }

    static Picture? Read(nint c, uint window) {
        var geometry = xcb_get_geometry_reply(c, xcb_get_geometry(c, window), 0);
        if (geometry == 0) {
            return null;
        }
        var (width, height) = (*(ushort*)(geometry + 16), *(ushort*)(geometry + 18));
        Release(geometry);
        var image = xcb_get_image_reply(c, xcb_get_image(c, 2, window, 0, 0, width, height, uint.MaxValue), 0);
        if (image == 0) {
            return null;
        }
        var whole = *(uint*)(image + 4) * 4 == (uint)width * height * 4;
        var pixels = whole ? new Span<uint>((void*)(image + 32), width * height).ToArray() : null;
        Release(image);
        return pixels is null ? null : new(width, height, pixels);
    }

    static void Release(nint reply) {
        if (reply != 0) {
            free(reply);
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RootIterator { public nint Data; public int Rem; public int Index; }
    [DllImport("libxcb.so.1")] static extern nint xcb_connect(nint display, nint screen);
    [DllImport("libxcb.so.1")] static extern void xcb_disconnect(nint c);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_setup(nint c);
    [DllImport("libxcb.so.1")] static extern RootIterator xcb_setup_roots_iterator(nint setup);
    [DllImport("libxcb.so.1")] static extern uint xcb_intern_atom(nint c, byte onlyIfExists, ushort length, byte* name);
    [DllImport("libxcb.so.1")] static extern nint xcb_intern_atom_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_property_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern uint xcb_query_tree(nint c, uint window);
    [DllImport("libxcb.so.1")] static extern nint xcb_query_tree_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern uint xcb_get_geometry(nint c, uint drawable);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_geometry_reply(nint c, uint cookie, nint e);
    [DllImport("libxcb.so.1")] static extern uint xcb_get_image(nint c, byte format, uint drawable, short x, short y, ushort width, ushort height, uint planes);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_image_reply(nint c, uint cookie, nint e);
    [DllImport("libc")] static extern void free(nint p);
}
