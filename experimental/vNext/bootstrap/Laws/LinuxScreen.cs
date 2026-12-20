using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Puck.Laws;

/// <summary>Linux implementation of <see cref="Screen"/> using X11, a Steam Input or uinput gamepad, and DRM vblank counts.</summary>
internal sealed unsafe class LinuxScreen : Screen {
    readonly nint x;
    readonly uint root;
    readonly int pad, card, least = -32768, most = 32767;
    readonly uint pipe;
    readonly bool made;
    int node;
    uint window;

    public LinuxScreen() {
        x = xcb_connect(Environment.GetEnvironmentVariable("DISPLAY"), 0);
        if (xcb_connection_has_error(x) != 0) {
            throw new LawFailure("not run: no X server");
        }
        root = *(uint*)xcb_setup_roots_iterator(xcb_get_setup(x)).Data;
        // Select the first pipe on cards 0..=3 whose two vblank readings differ. An error reads as zero.
        for (pipe = 0, card = -1; ; pipe++) {
            if (pipe == 16) {
                throw new LawFailure("not run: no display whose refreshes this user may count (/dev/dri/card*)");
            }
            card = pipe % 4 == 0 ? Open($"/dev/dri/card{pipe / 4}", 0x80002) : card;
            var from = Refreshes();
            Thread.Sleep(from == 0 ? 0 : 120);
            if (Refreshes() != from) {
                break;
            }
        }
        // Prefer an existing 28de:11ff event device. The Linux node gives Steam Input pads priority over physical pads.
        var steam = Regex.Match(File.ReadAllText("/proc/bus/input/devices"), @"Vendor=28de Product=11ff(?:.+\n)+?H: Handlers=.*\bevent(\d+)");
        if (steam.Success) {
            pad = Open($"/dev/input/event{steam.Groups[1].Value}", 0x802);
            var range = stackalloc int[6];
            Asked(pad, 0x80184540, (nint)range);            // EVIOCGABS(ABS_X)
            (least, most) = (range[1], range[2]);
            return;
        }
        (pad, made) = (Open("/dev/uinput", 0x801), true);
        foreach (var (request, value) in new (uint, int)[] { (0x40045564, 1), (0x40045564, 3), (0x40045565, 0x130), (0x40045565, 0x131), (0x40045565, 0x133), (0x40045565, 0x134) }) {      // EV_KEY, EV_ABS and SOUTH/EAST/NORTH/WEST let udev recognize a joystick and grant seat access
            Asked(pad, request, value);
        }
        var axis = stackalloc int[7];
        foreach (var i in new[] { 0, 1, 3, 4 }) {
            new Span<int>(axis, 7).Clear();
            (axis[0], axis[2], axis[3]) = (i, least, most);
            Asked(pad, 0x40045567, i);                      // UI_SET_ABSBIT
            Asked(pad, 0x401C5504, (nint)axis);             // UI_ABS_SETUP
        }
        var setup = stackalloc byte[92];
        new Span<byte>(setup, 92).Clear();
        (*(ushort*)setup, *(ushort*)(setup + 2), *(ushort*)(setup + 4)) = (3, 0x28DE, 0x11FF);
        "puck law pad"u8.CopyTo(new Span<byte>(setup + 8, 79));
        Asked(pad, 0x405C5503, (nint)setup);                // UI_DEV_SETUP
        Asked(pad, 0x5501, 0);                              // UI_DEV_CREATE
        Thread.Sleep(500);                                  // wait for udev to create and grant permissions on the device node
    }

    static int Open(string path, int flags) => open(path, flags);
    static void Asked(int fd, uint request, nint argument) {
        if (ioctl(fd, request, argument) < 0) {
            throw new LawFailure($"not run: no pad can be pushed here (ioctl {request:x}, errno {Marshal.GetLastPInvokeError()})");
        }
    }

    /// <summary>Requests zero relative vblanks with <c>DRM_IOCTL_WAIT_VBLANK</c> for the current count. Returns 0 on error.</summary>
    public override uint Refreshes() {
        var b = stackalloc ulong[3];
        (b[0], b[1], b[2]) = (1 | ((pipe % 4) << 1), 0, 0);
        return ioctl(card, 0xC018643A, (nint)b) == 0 ? (uint)(b[0] >> 32) : 0;
    }

    public override void Stick(double right, double down) {
        var e = stackalloc byte[72];
        new Span<byte>(e, 72).Clear();
        foreach (var (axis, part) in new[] { (0, right), (1, down) }) {
            (*(ushort*)(e + (24 * axis) + 16), *(ushort*)(e + (24 * axis) + 18), *(int*)(e + (24 * axis) + 20)) = (3, (ushort)axis, (int)Math.Round(least + ((most - (double)least) * (part + 1) / 2)));
        }
        Assert.True(write(pad, (nint)e, 72) == 72, "failed to write all 72 bytes of the two axis events and sync event to pad device");
    }

    public override bool Find(Process started) {
        node = started.Id;
        return (window = Under(root, Atom("_NET_WM_PID"), 0)) != 0;
    }

    // Recurse because window managers may reparent the client window inside a decorator frame.
    uint Under(uint at, uint pid, int depth) {
        var property = xcb_get_property_reply(x, xcb_get_property(x, 0, at, pid, 6, 0, 1), 0);
        var found = property != 0 && *(uint*)(property + 16) == 1 && *(uint*)(property + 32) == node ? at : 0;
        free(property);
        var tree = found != 0 || depth > 4 ? 0 : xcb_query_tree_reply(x, xcb_query_tree(x, at), 0);
        for (var i = 0; tree != 0 && i < *(ushort*)(tree + 16) && found == 0; i++) {
            found = Under(((uint*)(tree + 32))[i], pid, depth + 1);
        }
        free(tree);
        return found;
    }

    uint Atom(string name) {
        var reply = xcb_intern_atom_reply(x, xcb_intern_atom(x, 0, (ushort)name.Length, name), 0);
        var atom = *(uint*)(reply + 8);
        free(reply);
        return atom;
    }

    public override void Close() {
        var message = stackalloc uint[8];
        new Span<uint>(message, 8).Clear();
        (message[0], message[1], message[2], message[3]) = (33 | 32 << 8, window, Atom("WM_PROTOCOLS"), Atom("WM_DELETE_WINDOW"));
        _ = xcb_send_event(x, 0, window, 0, message);
        _ = xcb_flush(x);
    }

    /// <summary>
    /// Copies window pixels into a fresh pixmap with a random sentinel row, omitted from the returned picture.
    /// </summary>
    /// <remarks>
    /// Direct <c>GetImage</c> on the window can return stale frames: on Xwayland 24.1.14 over RADV (Steam Deck, 2026-12-19),
    /// roughly half of reads 0.4 s apart did. The sentinel can expose a stale pixmap read even with a stationary shape.
    /// </remarks>
    public override Picture? Look() {
        var geometry = xcb_get_geometry_reply(x, xcb_get_geometry(x, window), 0);
        if (geometry == 0) {
            return null;
        }
        var (depth, width, height) = (*(byte*)(geometry + 1), *(ushort*)(geometry + 16), *(ushort*)(geometry + 18));
        free(geometry);
        var (copy, gc, rows, mark) = (xcb_generate_id(x), xcb_generate_id(x), (ushort)(height + 1), (uint)Random.Shared.Next(1, 1 << 24));
        _ = xcb_create_pixmap(x, depth, copy, window, width, rows);
        var settings = stackalloc uint[] { mark, 1, 0 };          // foreground, IncludeInferiors, no graphics exposures
        _ = xcb_create_gc(x, gc, copy, 0x4 | 0x8000 | 0x10000, settings);
        _ = xcb_copy_area(x, window, copy, gc, 0, 0, 0, 0, width, height);
        var below = stackalloc ushort[] { 0, height, width, 1 };
        _ = xcb_poly_fill_rectangle(x, copy, gc, 1, below);
        var image = xcb_get_image_reply(x, xcb_get_image(x, 2, copy, 0, 0, width, rows, uint.MaxValue), 0);
        _ = xcb_free_gc(x, gc);
        _ = xcb_free_pixmap(x, copy);
        var pixels = image != 0 && *(uint*)(image + 4) == (uint)width * rows ? new Span<uint>((void*)(image + 32), width * rows).ToArray() : null;
        free(image);
        Assert.True(pixels is null || pixels.AsSpan(width * height).IndexOfAnyExcept(mark, mark | 0xFF000000) < 0, "captured pixmap's bottom row differs from the sentinel color");
        return pixels is null ? null : new(width, height, pixels[..(width * height)]);
    }

    public override void Dispose() {
        if (made) {
            _ = ioctl(pad, 0x5502, 0);          // UI_DEV_DESTROY
        } else {
            Stick(0, 0);                        // keep Steam's pad, reset stick to center
        }
        _ = close(pad);
        _ = close(card);
        xcb_disconnect(x);
        base.Dispose();
    }

    [DllImport("libc", SetLastError = true)] static extern int open(string path, int flags);
    [DllImport("libc", SetLastError = true)] static extern int ioctl(int fd, nuint request, nint argument);
    [DllImport("libc")] static extern nint write(int fd, nint bytes, nint count);
    [DllImport("libc")] static extern int close(int fd);
    [DllImport("libc")] static extern void free(nint p);
    [StructLayout(LayoutKind.Sequential)] struct Roots { public nint Data; public int Rem, Index; }
    const string Xcb = "libxcb.so.1";
    [DllImport(Xcb)] static extern nint xcb_connect(string? display, nint screen);
    [DllImport(Xcb)] static extern int xcb_connection_has_error(nint c);
    [DllImport(Xcb)] static extern void xcb_disconnect(nint c);
    [DllImport(Xcb)] static extern int xcb_flush(nint c);
    [DllImport(Xcb)] static extern nint xcb_get_setup(nint c);
    [DllImport(Xcb)] static extern Roots xcb_setup_roots_iterator(nint setup);
    [DllImport(Xcb)] static extern uint xcb_generate_id(nint c);
    [DllImport(Xcb)] static extern uint xcb_intern_atom(nint c, byte onlyIfExists, ushort length, string name);
    [DllImport(Xcb)] static extern nint xcb_intern_atom_reply(nint c, uint cookie, nint e);
    [DllImport(Xcb)] static extern uint xcb_get_property(nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
    [DllImport(Xcb)] static extern nint xcb_get_property_reply(nint c, uint cookie, nint e);
    [DllImport(Xcb)] static extern uint xcb_query_tree(nint c, uint window);
    [DllImport(Xcb)] static extern nint xcb_query_tree_reply(nint c, uint cookie, nint e);
    [DllImport(Xcb)] static extern uint xcb_send_event(nint c, byte propagate, uint destination, uint mask, uint* e);
    [DllImport(Xcb)] static extern uint xcb_get_geometry(nint c, uint drawable);
    [DllImport(Xcb)] static extern nint xcb_get_geometry_reply(nint c, uint cookie, nint e);
    [DllImport(Xcb)] static extern uint xcb_create_pixmap(nint c, byte depth, uint pixmap, uint screenOf, ushort width, ushort height);
    [DllImport(Xcb)] static extern uint xcb_free_pixmap(nint c, uint pixmap);
    [DllImport(Xcb)] static extern uint xcb_create_gc(nint c, uint gc, uint drawable, uint mask, uint* values);
    [DllImport(Xcb)] static extern uint xcb_free_gc(nint c, uint gc);
    [DllImport(Xcb)] static extern uint xcb_copy_area(nint c, uint from, uint to, uint gc, short fromX, short fromY, short toX, short toY, ushort width, ushort height);
    [DllImport(Xcb)] static extern uint xcb_poly_fill_rectangle(nint c, uint drawable, uint gc, uint count, ushort* rectangles);
    [DllImport(Xcb)] static extern uint xcb_get_image(nint c, byte format, uint drawable, short x, short y, ushort width, ushort height, uint planes);
    [DllImport(Xcb)] static extern nint xcb_get_image_reply(nint c, uint cookie, nint e);
}
