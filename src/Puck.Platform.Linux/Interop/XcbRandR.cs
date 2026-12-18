using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

// RandR 1.3 reads the current modes without probing the connectors. Present only on X11 desktops.
internal static partial class XcbRandR {
    private const string Library = "libxcb-randr.so.0";

    [StructLayout(LayoutKind.Sequential)]
    public struct Cookie {
        public uint Sequence;
    }

    [LibraryImport(Library)]
    public static partial Xcb.VoidCookie xcb_randr_select_input(nint connection, uint window, ushort mask);
    [LibraryImport(Library)]
    public static partial Cookie xcb_randr_get_screen_resources_current(nint connection, uint window);
    [LibraryImport(Library)]
    public static partial nint xcb_randr_get_screen_resources_current_reply(nint connection, Cookie cookie, nint error);
    [LibraryImport(Library)]
    public static partial Cookie xcb_randr_get_crtc_info(nint connection, uint crtc, uint timestamp);
    [LibraryImport(Library)]
    public static partial nint xcb_randr_get_crtc_info_reply(nint connection, Cookie cookie, nint error);
}
