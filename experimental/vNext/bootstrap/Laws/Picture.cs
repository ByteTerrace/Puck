using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>Captured client-area pixels of a node window; <c>worlds/slice</c> draws an orange triangle on a dark background.</summary>
public sealed unsafe partial record Picture(int Width, int Height, uint[] Rgb) {
    /// <summary>Returns the centroid of orange shape pixels, or null if none are found.</summary>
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

    /// <summary>Returns the mean of covered pixel centers in pixels, or null if none are covered.
    /// In normalized device coordinates the vertices are (atX, atY) plus 0.1 times (-0.5, -0.5), (0, 0.5), (0.5, -0.5).</summary>
    public static (double X, double Y)? Drawn(double atX, double atY, int width, int height) {
        double x = 0, y = 0;
        var n = 0;
        int Column(double ndc) => Math.Clamp((int)((ndc + 1) / 2 * width), 0, width);
        int Row(double ndc) => Math.Clamp((int)((ndc + 1) / 2 * height), 0, height);
        for (var row = Row(atY - 0.05); row < Math.Min(Row(atY + 0.05) + 1, height); row++) {
            // Triangle width tapers linearly from base at atY - 0.05 to apex at atY + 0.05.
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

    /// <summary>Requests per-monitor DPI awareness, flushes DWM and captures client pixels with PrintWindow. Returns null if sizing or capture fails.</summary>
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
}
