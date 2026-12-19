using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// What a program's window shows on the screen, read from outside it: composed by DWM on Windows (PrintWindow), the window's
/// pixels on an X server, gamescope's own picture under gamescope. The slice's shape in it is an orange triangle on a dark ground (worlds/slice).
/// </summary>
public sealed unsafe partial record Picture(int Width, int Height, uint[] Rgb) {
    /// <summary>The middle of the shape's pixels, or null when there are none; of its other colour with red and blue changed over.</summary>
    public (double X, double Y)? Shape(bool other = false) {
        double x = 0, y = 0;
        var n = 0;
        for (var i = 0; i < Rgb.Length; i++) {
            var (r, g, b) = (Rgb[i] >> (other ? 0 : 16) & 255, Rgb[i] >> 8 & 255, Rgb[i] >> (other ? 16 : 0) & 255);
            if (r > 180 && g is > 120 and < 230 && b < 150 && r > b + 60) {
                (x, y, n) = (x + (i % Width) + 0.5, y + (i / Width) + 0.5, n + 1);
            }
        }
        return n == 0 ? null : (x / n, y / n);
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

    /// <summary>
    /// What gamescope shows, its screenshot of the window it composes: its WSI layer presents past the X server, whose window never
    /// holds a frame. Each goes to a file of its own name, whole once its last chunk is there, so it cannot be an old one.
    /// </summary>
    static Picture? OfGamescope() {
        var file = Path.Combine(Scratch.Fresh("gamescope-picture"), $"{Guid.NewGuid():N}.png");
        using var ask = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("gamescopectl", ["screenshot", file]) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false })!;
        var until = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < until) {
            if (File.Exists(file) && File.ReadAllBytes(file) is var png && png.Length > 12 && png.AsSpan(png.Length - 8, 4).SequenceEqual("IEND"u8)) {
                return OfPng(png);
            }
            Thread.Sleep(5);
        }
        return null;
    }

    /// <summary>A PNG of 8-bit RGB or RGBA, not interlaced, as gamescope writes.</summary>
    static Picture OfPng(ReadOnlySpan<byte> png) {
        static int Big(ReadOnlySpan<byte> b) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(b);
        var (width, height) = (Big(png[16..]), Big(png[20..]));
        var bytes = png[25] switch { 2 => 3, 6 => 4, var kind => throw new LawFailure($"gamescope's PNG is RGB or RGBA: colour type {kind}") };
        Assert.True(png[24] == 8 && png[28] == 0, "gamescope's PNG has 8 bits a channel and is not interlaced");
        using var packed = new MemoryStream();
        for (var at = 8; at + 12 <= png.Length; at += 12 + Big(png[at..])) {
            if (png.Slice(at + 4, 4).SequenceEqual("IDAT"u8)) {
                packed.Write(png.Slice(at + 8, Big(png[at..])));
            }
        }
        packed.Position = 0;
        using var plain = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Decompress);
        var (row, above, pixels) = (new byte[width * bytes], new byte[width * bytes], new uint[width * height]);
        for (var y = 0; y < height; y++) {
            var filter = plain.ReadByte();
            plain.ReadExactly(row);
            for (var i = 0; i < row.Length; i++) {
                var (a, b, c) = (i < bytes ? 0 : row[i - bytes], (int)above[i], i < bytes ? 0 : above[i - bytes]);
                var (pa, pb, pc) = (Math.Abs(b - c), Math.Abs(a - c), Math.Abs(a + b - (2 * c)));
                row[i] += (byte)(filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c, _ => throw new LawFailure($"a PNG row's filter is 0 to 4: {filter}") });
            }
            for (var x = 0; x < width; x++) {
                pixels[(y * width) + x] = (uint)(row[x * bytes] << 16 | row[(x * bytes) + 1] << 8 | row[(x * bytes) + 2]);
            }
            (row, above) = (above, row);
        }
        return new(width, height, pixels);
    }

    /// <summary>The window on the X server whose _NET_WM_PID is the process (os.linux sets it), in 24-bit true colour.</summary>
    public static Picture? OfProcess(int pid) {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GAMESCOPE_WAYLAND_DISPLAY"))) {
            return OfGamescope();
        }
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

    /// <summary>
    /// The window's pixels now. GetImage of the window itself can return what the last GetImage of it returned, however long
    /// ago: on Xwayland 24.1.14 over RADV (the Deck, 2026-12-19) about half the reads 0.4 s apart did, while KWin's own pictures
    /// were right. So the window is copied into a pixmap made for this read, and a row below it is then filled with a colour
    /// drawn for this read. The server runs one client's requests in order, so a picture with that row holds this read's copy;
    /// one without it is refused.
    /// </summary>
    static Picture? Read(nint c, uint window) {
        var geometry = xcb_get_geometry_reply(c, xcb_get_geometry(c, window), 0);
        if (geometry == 0) {
            return null;
        }
        var (depth, width, height) = (*(byte*)(geometry + 1), *(ushort*)(geometry + 16), *(ushort*)(geometry + 18));
        Release(geometry);
        var (copy, gc) = (xcb_generate_id(c), xcb_generate_id(c));
        var rows = (ushort)(height + 1);
        var mark = (uint)Random.Shared.Next(1, 1 << 24);
        _ = xcb_create_pixmap(c, depth, copy, window, width, rows);
        var settings = stackalloc uint[] { mark, 1, 0 };          // foreground, IncludeInferiors, no exposure events
        _ = xcb_create_gc(c, gc, copy, 0x4 | 0x8000 | 0x10000, settings);
        _ = xcb_copy_area(c, window, copy, gc, 0, 0, 0, 0, width, height);
        var below = stackalloc ushort[] { 0, height, width, 1 };
        _ = xcb_poly_fill_rectangle(c, copy, gc, 1, below);
        var image = xcb_get_image_reply(c, xcb_get_image(c, 2, copy, 0, 0, width, rows, uint.MaxValue), 0);
        _ = xcb_free_gc(c, gc);
        _ = xcb_free_pixmap(c, copy);
        if (image == 0) {
            return null;
        }
        var whole = *(uint*)(image + 4) == (uint)width * rows;
        var pixels = whole ? new Span<uint>((void*)(image + 32), width * rows).ToArray() : null;
        Release(image);
        if (pixels is null) {
            return null;
        }
        Assert.True(pixels.AsSpan(width * height).IndexOfAnyExcept(mark, mark | 0xFF000000) < 0, $"the X server's picture has the mark 0x{mark:x6} drawn after this read's copy, so it is not an old one");
        return new(width, height, pixels[..(width * height)]);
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
    [DllImport("libxcb.so.1")] static extern uint xcb_generate_id(nint c);
    [DllImport("libxcb.so.1")] static extern uint xcb_create_pixmap(nint c, byte depth, uint pixmap, uint screenOf, ushort width, ushort height);
    [DllImport("libxcb.so.1")] static extern uint xcb_free_pixmap(nint c, uint pixmap);
    [DllImport("libxcb.so.1")] static extern uint xcb_create_gc(nint c, uint gc, uint drawable, uint mask, uint* values);
    [DllImport("libxcb.so.1")] static extern uint xcb_free_gc(nint c, uint gc);
    [DllImport("libxcb.so.1")] static extern uint xcb_copy_area(nint c, uint from, uint to, uint gc, short fromX, short fromY, short toX, short toY, ushort width, ushort height);
    [DllImport("libxcb.so.1")] static extern uint xcb_poly_fill_rectangle(nint c, uint drawable, uint gc, uint count, ushort* rectangles);
    [DllImport("libxcb.so.1")] static extern uint xcb_get_image(nint c, byte format, uint drawable, short x, short y, ushort width, ushort height, uint planes);
    [DllImport("libxcb.so.1")] static extern nint xcb_get_image_reply(nint c, uint cookie, nint e);
    [DllImport("libc")] static extern void free(nint p);
}
