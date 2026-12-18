using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

/// <summary>libwayland-client bindings plus the protocol glue the Wayland window needs: an xdg-shell toplevel for a
/// Vulkan surface, the seat's pointer, keyboard and touch, and the pointer extensions for relative motion, pointer
/// lock and cursor shapes.</summary>
/// <remarks>The core <c>wl_*</c> protocol marshalling tables (<c>wl_registry_interface</c>,
/// <c>wl_compositor_interface</c>, <c>wl_pointer_interface</c> and the rest) are exported data symbols of
/// libwayland-client and are resolved with <see cref="NativeLibrary"/>, so they are correct by construction. The
/// tables of protocols libwayland does not ship (xdg-shell, <c>zwp_relative_pointer_v1</c>,
/// <c>zwp_pointer_constraints_v1</c> and <c>wp_cursor_shape_v1</c>) are hand-built here at xdg-shell version 6 and extension version 1, each listing
/// every event its protocol XML declares at that version and its requests up to the last one sent, in the XML's order.
/// Requests are issued through <c>wl_proxy_marshal_array_flags</c>; the parent proxy's own interface drives argument
/// serialization. This code only runs on Linux; the declarations compile everywhere.</remarks>
internal static unsafe partial class WaylandClient {
    public const int XdgVersion = 6;
    public const uint WlMarshalFlagDestroy = 1;

    // wl_display / wl_registry core opcodes.
    private const uint WlDisplayGetRegistryOpcode = 1;
    private const uint WlCompositorCreateSurfaceOpcode = 0;
    private const uint WlRegistryBindOpcode = 0;
    private const uint WlSurfaceCommitOpcode = 6;
    private const uint WlSurfaceDestroyOpcode = 0;
    // wl_seat requests: get_pointer 0, get_keyboard 1, get_touch 2, release 3 (since 5); wl_pointer requests:
    // set_cursor 0, release 1 (since 3); wl_keyboard and wl_touch requests: release 0 (since 3). Order from the core
    // protocol's wayland.xml.
    private const uint WlSeatGetPointerOpcode = 0;
    private const uint WlSeatGetKeyboardOpcode = 1;
    private const uint WlSeatGetTouchOpcode = 2;
    private const uint WlSeatReleaseOpcode = 3;
    private const uint WlPointerSetCursorOpcode = 0;
    private const uint WlPointerReleaseOpcode = 1;
    private const uint WlKeyboardReleaseOpcode = 0;
    private const uint WlTouchReleaseOpcode = 0;
    // Every interface below has its destructor at opcode 0. zwp_relative_pointer_manager_v1: get_relative_pointer 1
    // (unstable/relative-pointer/relative-pointer-unstable-v1.xml); zwp_pointer_constraints_v1: lock_pointer 1,
    // confine_pointer 2 (unstable/pointer-constraints/pointer-constraints-unstable-v1.xml); wp_cursor_shape_manager_v1:
    // get_pointer 1, get_tablet_tool_v2 2; wp_cursor_shape_device_v1: set_shape 1 (staging/cursor-shape/cursor-shape-v1.xml),
    // all in the wayland-protocols repository (gitlab.freedesktop.org/wayland/wayland-protocols).
    private const uint DestructorOpcode = 0;
    private const uint RelativePointerManagerGetRelativePointerOpcode = 1;
    private const uint PointerConstraintsLockPointerOpcode = 1;
    private const uint CursorShapeManagerGetPointerOpcode = 1;
    private const uint CursorShapeDeviceSetShapeOpcode = 1;
    // zwp_pointer_constraints_v1.lifetime's oneshot: a lock the compositor ends is dead and never reactivates.
    private const uint PointerConstraintsLifetimeOneshot = 1;
    // xdg-shell opcodes (stable v1).
    private const uint XdgWmBaseDestroyOpcode = 0;
    private const uint XdgSurfaceAckConfigureOpcode = 4;
    private const uint XdgSurfaceDestroyOpcode = 0;
    private const uint XdgSurfaceGetToplevelOpcode = 1;
    private const uint XdgToplevelDestroyOpcode = 0;
    private const uint XdgToplevelSetAppIdOpcode = 3;
    private const uint XdgToplevelSetTitleOpcode = 2;
    private const uint XdgWmBaseGetXdgSurfaceOpcode = 2;
    private const uint XdgWmBasePongOpcode = 3;

    private static readonly Lock SyncRoot = new();

    private static nint LibraryHandle;
    private static nint RegistryInterfaceHandle;
    private static nint CompositorInterfaceHandle;
    private static nint SurfaceInterfaceHandle;
    private static nint SeatInterfaceHandle;
    private static nint PointerInterfaceHandle;
    private static nint KeyboardInterfaceHandle;
    private static nint TouchInterfaceHandle;
    private static nint RegionInterfaceHandle;
    private static nint RelativePointerManagerInterfaceHandle;
    private static nint RelativePointerInterfaceHandle;
    private static nint PointerConstraintsInterfaceHandle;
    private static nint LockedPointerInterfaceHandle;
    private static nint CursorShapeManagerInterfaceHandle;
    private static nint CursorShapeDeviceInterfaceHandle;
    private static nint XdgWmBaseInterfaceHandle;
    private static nint XdgSurfaceInterfaceHandle;
    private static nint XdgToplevelInterfaceHandle;
    private static bool Initialized;

    [LibraryImport("libwayland-client.so.0", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint wl_display_connect(string? name);
    [LibraryImport("libwayland-client.so.0")]
    public static partial void wl_display_disconnect(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_dispatch_pending(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_roundtrip(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_flush(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_get_fd(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_prepare_read(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_display_read_events(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial void wl_display_cancel_read(nint display);
    [LibraryImport("libwayland-client.so.0")]
    public static partial uint wl_proxy_get_version(nint proxy);
    [LibraryImport("libwayland-client.so.0")]
    public static partial void wl_proxy_destroy(nint proxy);
    [LibraryImport("libwayland-client.so.0")]
    public static partial int wl_proxy_add_listener(nint proxy, nint implementation, nint data);

    // The array form of the request marshaller (libwayland >= 1.19.91). The variadic wl_proxy_marshal_flags only packs
    // its arguments into this array and calls it (wayland src/wayland-client.c), and .NET supports variadic P/Invoke
    // only on Windows, so every request goes through the array form.
    [LibraryImport("libwayland-client.so.0")]
    private static partial nint wl_proxy_marshal_array_flags(nint proxy, uint opcode, nint @interface, uint version, uint flags, nint* args);

    // Sends one request with its arguments in protocol order. Each argument fills one union wl_argument
    // (wayland-util.h), which is pointer-sized on the 64-bit targets Puck runs: a pointer (string, object) fills the
    // slot, and a uint or new_id fills its low four bytes, which a zero-extended nint gives on a little-endian host.
    private static nint Send(nint proxy, uint opcode, nint @interface, uint version, uint flags, params ReadOnlySpan<nint> arguments) {
        var slots = stackalloc nint[Math.Max(val1: arguments.Length, val2: 1)];

        arguments.CopyTo(destination: new Span<nint>(pointer: slots, length: arguments.Length));

        return wl_proxy_marshal_array_flags(proxy: proxy, opcode: opcode, @interface: @interface, version: version, flags: flags, args: slots);
    }

    // A request whose first argument is the new object it creates (get_registry, get_touch, lock_pointer and the
    // rest), followed by the request's other arguments: the new proxy, at its parent's version.
    private static nint Create(nint parent, uint opcode, nint @interface, params ReadOnlySpan<nint> arguments) {
        var slots = stackalloc nint[1 + arguments.Length];

        slots[0] = 0;
        arguments.CopyTo(destination: new Span<nint>(pointer: (slots + 1), length: arguments.Length));

        return wl_proxy_marshal_array_flags(proxy: parent, opcode: opcode, @interface: @interface, version: wl_proxy_get_version(proxy: parent), flags: 0, args: slots);
    }
    public static nint GetRegistry(nint display) => Create(@interface: RegistryInterface, opcode: WlDisplayGetRegistryOpcode, parent: display);
    public static nint Bind(nint registry, uint name, nint interfacePointer, uint version) {
        var interfaceName = Marshal.ReadIntPtr(
            ofs: 0,
            ptr: interfacePointer
        );

        // wl_registry.bind's new_id has no fixed interface, so its signature (usun) carries the interface's name and
        // version before the id.
        return Send(
            proxy: registry,
            opcode: WlRegistryBindOpcode,
            @interface: interfacePointer,
            version: version,
            flags: 0,
            (nint)name,
            interfaceName,
            (nint)version,
            0
        );
    }
    public static nint CreateSurface(nint compositor) => Create(@interface: SurfaceInterface, opcode: WlCompositorCreateSurfaceOpcode, parent: compositor);
    public static nint GetXdgSurface(nint wmBase, nint surface) => Create(parent: wmBase, opcode: XdgWmBaseGetXdgSurfaceOpcode, @interface: XdgSurfaceInterface, surface);
    public static nint GetToplevel(nint xdgSurface) => Create(@interface: XdgToplevelInterface, opcode: XdgSurfaceGetToplevelOpcode, parent: xdgSurface);
    public static void Maximize(nint toplevel) => Request(proxy: toplevel, opcode: 9);
    public static void Fullscreen(nint toplevel) => Request(proxy: toplevel, opcode: 11, 0);
    public static void SetToplevelTitle(nint toplevel, nint titleUtf8) => Request(proxy: toplevel, opcode: XdgToplevelSetTitleOpcode, titleUtf8);
    public static void SetToplevelAppId(nint toplevel, nint appIdUtf8) => Request(proxy: toplevel, opcode: XdgToplevelSetAppIdOpcode, appIdUtf8);
    public static void AckConfigure(nint xdgSurface, uint serial) => Request(proxy: xdgSurface, opcode: XdgSurfaceAckConfigureOpcode, (nint)serial);
    public static void Pong(nint wmBase, uint serial) => Request(proxy: wmBase, opcode: XdgWmBasePongOpcode, (nint)serial);
    public static void Commit(nint surface) => Request(proxy: surface, opcode: WlSurfaceCommitOpcode);

    // A request that creates no object, at the proxy's own version.
    private static void Request(nint proxy, uint opcode, params ReadOnlySpan<nint> arguments) => _ = Send(
        proxy: proxy,
        opcode: opcode,
        @interface: 0,
        version: wl_proxy_get_version(proxy: proxy),
        flags: 0,
        arguments: arguments
    );
    public static void DestroyToplevel(nint toplevel) {
        Destroy(
            opcode: XdgToplevelDestroyOpcode,
            proxy: toplevel
        );
    }
    public static void DestroyXdgSurface(nint xdgSurface) {
        Destroy(
            opcode: XdgSurfaceDestroyOpcode,
            proxy: xdgSurface
        );
    }
    public static void DestroyWmBase(nint wmBase) {
        Destroy(
            opcode: XdgWmBaseDestroyOpcode,
            proxy: wmBase
        );
    }
    public static void DestroySurface(nint surface) {
        Destroy(
            opcode: WlSurfaceDestroyOpcode,
            proxy: surface
        );
    }

    private static void Destroy(nint proxy, uint opcode) {
        _ = Send(
            proxy: proxy,
            opcode: opcode,
            @interface: 0,
            version: wl_proxy_get_version(proxy: proxy),
            flags: WlMarshalFlagDestroy
        );
    }

    public static nint CompositorInterface {
        get {
            EnsureInitialized();
            return CompositorInterfaceHandle;
        }
    }
    public static nint RegistryInterface {
        get {
            EnsureInitialized();
            return RegistryInterfaceHandle;
        }
    }
    public static nint SurfaceInterface {
        get {
            EnsureInitialized();
            return SurfaceInterfaceHandle;
        }
    }
    public static nint SeatInterface {
        get {
            EnsureInitialized();
            return SeatInterfaceHandle;
        }
    }
    public static nint TouchInterface {
        get {
            EnsureInitialized();
            return TouchInterfaceHandle;
        }
    }
    public static nint PointerInterface {
        get {
            EnsureInitialized();
            return PointerInterfaceHandle;
        }
    }
    public static nint KeyboardInterface {
        get {
            EnsureInitialized();
            return KeyboardInterfaceHandle;
        }
    }
    public static nint RelativePointerManagerInterface {
        get {
            EnsureInitialized();
            return RelativePointerManagerInterfaceHandle;
        }
    }
    public static nint RelativePointerInterface {
        get {
            EnsureInitialized();
            return RelativePointerInterfaceHandle;
        }
    }
    public static nint PointerConstraintsInterface {
        get {
            EnsureInitialized();
            return PointerConstraintsInterfaceHandle;
        }
    }
    public static nint LockedPointerInterface {
        get {
            EnsureInitialized();
            return LockedPointerInterfaceHandle;
        }
    }
    public static nint CursorShapeManagerInterface {
        get {
            EnsureInitialized();
            return CursorShapeManagerInterfaceHandle;
        }
    }
    public static nint CursorShapeDeviceInterface {
        get {
            EnsureInitialized();
            return CursorShapeDeviceInterfaceHandle;
        }
    }
    // wl_seat.get_touch: the seat's touch device, a new wl_touch proxy.
    public static nint GetTouch(nint seat) => Create(@interface: TouchInterface, opcode: WlSeatGetTouchOpcode, parent: seat);
    // wl_touch.release, a destructor since version 3.
    public static void ReleaseTouch(nint touch) => Release(opcode: WlTouchReleaseOpcode, proxy: touch, since: 3);
    // wl_seat.release, a destructor since version 5.
    public static void ReleaseSeat(nint seat) => Release(opcode: WlSeatReleaseOpcode, proxy: seat, since: 5);
    // wl_seat.get_pointer and get_keyboard: the seat's pointer and keyboard, new proxies at the seat's version.
    public static nint GetPointer(nint seat) => Create(@interface: PointerInterface, opcode: WlSeatGetPointerOpcode, parent: seat);
    public static nint GetKeyboard(nint seat) => Create(@interface: KeyboardInterface, opcode: WlSeatGetKeyboardOpcode, parent: seat);
    // wl_pointer.release and wl_keyboard.release, destructors since version 3.
    public static void ReleasePointer(nint pointer) => Release(opcode: WlPointerReleaseOpcode, proxy: pointer, since: 3);
    public static void ReleaseKeyboard(nint keyboard) => Release(opcode: WlKeyboardReleaseOpcode, proxy: keyboard, since: 3);
    // wl_pointer.set_cursor (u?oii): the cursor surface for the enter whose serial it names, or none (a null surface)
    // to hide the cursor.
    public static void HideCursor(nint pointer, uint serial) => Request(proxy: pointer, opcode: WlPointerSetCursorOpcode, (nint)serial, 0, 0, 0);
    // zwp_relative_pointer_manager_v1.get_relative_pointer (no): the relative motion of a wl_pointer.
    public static nint GetRelativePointer(nint manager, nint pointer) => Create(parent: manager, opcode: RelativePointerManagerGetRelativePointerOpcode, @interface: RelativePointerInterface, pointer);
    // zwp_pointer_constraints_v1.lock_pointer (noo?ou): a oneshot lock of the pointer on the surface, over the whole
    // surface (a null region).
    public static nint LockPointer(nint constraints, nint surface, nint pointer) => Create(
        parent: constraints,
        opcode: PointerConstraintsLockPointerOpcode,
        @interface: LockedPointerInterface,
        surface,
        pointer,
        0,
        (nint)PointerConstraintsLifetimeOneshot
    );
    // wp_cursor_shape_manager_v1.get_pointer (no): the shape device of a wl_pointer.
    public static nint GetCursorShapeDevice(nint manager, nint pointer) => Create(parent: manager, opcode: CursorShapeManagerGetPointerOpcode, @interface: CursorShapeDeviceInterface, pointer);
    // wp_cursor_shape_device_v1.set_shape (uu): the cursor shape for the enter whose serial it names.
    public static void SetCursorShape(nint device, uint serial, uint shape) => Request(proxy: device, opcode: CursorShapeDeviceSetShapeOpcode, (nint)serial, (nint)shape);
    // The destructor request, opcode 0, of the extension interfaces this file builds (each one's first request).
    public static void DestroyExtension(nint proxy) => Destroy(opcode: DestructorOpcode, proxy: proxy);

    // A release request that became a destructor at a protocol version: sent to a proxy bound at or above it, while an
    // older proxy, whose interface has no such request, is only destroyed client-side.
    private static void Release(nint proxy, uint opcode, uint since) {
        if (wl_proxy_get_version(proxy: proxy) >= since) {
            Destroy(
                opcode: opcode,
                proxy: proxy
            );
        } else {
            wl_proxy_destroy(proxy: proxy);
        }
    }
    public static nint XdgSurfaceInterface {
        get {
            EnsureInitialized();
            return XdgSurfaceInterfaceHandle;
        }
    }
    public static nint XdgToplevelInterface {
        get {
            EnsureInitialized();
            return XdgToplevelInterfaceHandle;
        }
    }
    public static nint XdgWmBaseInterface {
        get {
            EnsureInitialized();
            return XdgWmBaseInterfaceHandle;
        }
    }

    private static void EnsureInitialized() {
        lock (SyncRoot) {
            if (Initialized) {
                return;
            }

            LibraryHandle = NativeLibrary.Load(libraryPath: "libwayland-client.so.0");
            RegistryInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_registry_interface"
            );
            CompositorInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_compositor_interface"
            );
            SurfaceInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_surface_interface"
            );
            SeatInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_seat_interface"
            );
            TouchInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_touch_interface"
            );
            PointerInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_pointer_interface"
            );
            KeyboardInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_keyboard_interface"
            );
            RegionInterfaceHandle = NativeLibrary.GetExport(
                handle: LibraryHandle,
                name: "wl_region_interface"
            );

            // The version-1 pointer extensions. A types entry stands for every argument, null for one that names no
            // interface, since libwayland indexes it by argument when it checks an object or creates a new one.
            RelativePointerInterfaceHandle = BuildInterface(
                eventCount: 1,
                events: BuildMessages(messages: [
                    ("relative_motion", "uuffff", null)
                ]),
                methodCount: 1,
                methods: BuildMessages(messages: [
                    ("destroy", "", null)
                ]),
                name: "zwp_relative_pointer_v1",
                version: 1
            );
            RelativePointerManagerInterfaceHandle = BuildInterface(
                eventCount: 0,
                events: 0,
                methodCount: 2,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("get_relative_pointer", "no", [RelativePointerInterfaceHandle, PointerInterfaceHandle])
                ]),
                name: "zwp_relative_pointer_manager_v1",
                version: 1
            );
            LockedPointerInterfaceHandle = BuildInterface(
                eventCount: 2,
                events: BuildMessages(messages: [
                    ("locked", "", null),
                    ("unlocked", "", null)
                ]),
                methodCount: 3,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("set_cursor_position_hint", "ff", null),
                    ("set_region", "?o", [RegionInterfaceHandle])
                ]),
                name: "zwp_locked_pointer_v1",
                version: 1
            );
            // confine_pointer is never sent, so its new object's interface (zwp_confined_pointer_v1) is not built.
            PointerConstraintsInterfaceHandle = BuildInterface(
                eventCount: 0,
                events: 0,
                methodCount: 3,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("lock_pointer", "noo?ou", [LockedPointerInterfaceHandle, SurfaceInterfaceHandle, PointerInterfaceHandle, RegionInterfaceHandle, 0]),
                    ("confine_pointer", "noo?ou", [0, SurfaceInterfaceHandle, PointerInterfaceHandle, RegionInterfaceHandle, 0])
                ]),
                name: "zwp_pointer_constraints_v1",
                version: 1
            );
            CursorShapeDeviceInterfaceHandle = BuildInterface(
                eventCount: 0,
                events: 0,
                methodCount: 2,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("set_shape", "uu", null)
                ]),
                name: "wp_cursor_shape_device_v1",
                version: 1
            );
            // get_tablet_tool_v2 is never sent, so its tablet tool interface (zwp_tablet_tool_v2) is not built.
            CursorShapeManagerInterfaceHandle = BuildInterface(
                eventCount: 0,
                events: 0,
                methodCount: 3,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("get_pointer", "no", [CursorShapeDeviceInterfaceHandle, PointerInterfaceHandle]),
                    ("get_tablet_tool_v2", "no", [CursorShapeDeviceInterfaceHandle, 0])
                ]),
                name: "wp_cursor_shape_manager_v1",
                version: 1
            );

            // Build order respects cross-references: toplevel <- surface <- wm_base.
            XdgToplevelInterfaceHandle = BuildInterface(
                eventCount: 4,
                events: BuildMessages(messages: [
                    ("configure", "iia", null),
                    ("close", "", null),
                    ("configure_bounds", "4ii", null),
                    ("wm_capabilities", "5a", null)
                ]),
                methodCount: 12,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("set_parent", "?o", null),
                    ("set_title", "s", null),
                    ("set_app_id", "s", null),
                    ("show_window_menu", "ouii", null),
                    ("move", "ou", null),
                    ("resize", "ouu", null),
                    ("set_max_size", "ii", null),
                    ("set_min_size", "ii", null),
                    ("set_maximized", "", null),
                    ("unset_maximized", "", null),
                    ("set_fullscreen", "?o", null)
                ]),
                name: "xdg_toplevel",
                version: XdgVersion
            );
            XdgSurfaceInterfaceHandle = BuildInterface(
                eventCount: 1,
                events: BuildMessages(messages: [
                    ("configure", "u", null)
                ]),
                methodCount: 5,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("get_toplevel", "n", [XdgToplevelInterfaceHandle]),
                    ("get_popup", "n?oo", null),
                    ("set_window_geometry", "iiii", null),
                    ("ack_configure", "u", null)
                ]),
                name: "xdg_surface",
                version: XdgVersion
            );
            XdgWmBaseInterfaceHandle = BuildInterface(
                eventCount: 1,
                events: BuildMessages(messages: [
                    ("ping", "u", null)
                ]),
                methodCount: 4,
                methods: BuildMessages(messages: [
                    ("destroy", "", null),
                    ("create_positioner", "n", null),
                    ("get_xdg_surface", "no", [XdgSurfaceInterfaceHandle, SurfaceInterfaceHandle]),
                    ("pong", "u", null)
                ]),
                name: "xdg_wm_base",
                version: XdgVersion
            );
            Initialized = true;
        }
    }
    private static nint BuildMessages((string Name, string Signature, nint[]? Types)[] messages) {
        const int MessageSize = 24;
        var block = Marshal.AllocHGlobal(cb: (MessageSize * messages.Length));

        for (var index = 0; (index < messages.Length); index++) {
            var (name, signature, types) = messages[index];
            var record = (block + (index * MessageSize));

            Marshal.WriteIntPtr(
                ofs: 0,
                ptr: record,
                val: Marshal.StringToCoTaskMemUTF8(s: name)
            );
            Marshal.WriteIntPtr(
                ofs: 8,
                ptr: record,
                val: Marshal.StringToCoTaskMemUTF8(s: signature)
            );
            Marshal.WriteIntPtr(
                ofs: 16,
                ptr: record,
                val: BuildTypes(types: types)
            );
        }

        return block;
    }
    private static nint BuildTypes(nint[]? types) {
        if (
            (types is null) ||
            (types.Length == 0)
        ) {
            return 0;
        }

        var block = Marshal.AllocHGlobal(cb: (IntPtr.Size * types.Length));

        for (var index = 0; (index < types.Length); index++) {
            Marshal.WriteIntPtr(
                ofs: (index * IntPtr.Size),
                ptr: block,
                val: types[index]
            );
        }

        return block;
    }
    private static nint BuildInterface(
        string name,
        int version,
        nint methods,
        int methodCount,
        nint events,
        int eventCount
    ) {
        // struct wl_interface { const char* name; int version; int method_count;
        //   const wl_message* methods; int event_count; const wl_message* events; }
        var block = Marshal.AllocHGlobal(cb: 40);

        Marshal.WriteIntPtr(
            ofs: 0,
            ptr: block,
            val: Marshal.StringToCoTaskMemUTF8(s: name)
        );
        Marshal.WriteInt32(
            ofs: 8,
            ptr: block,
            val: version
        );
        Marshal.WriteInt32(
            ofs: 12,
            ptr: block,
            val: methodCount
        );
        Marshal.WriteIntPtr(
            ofs: 16,
            ptr: block,
            val: methods
        );
        Marshal.WriteInt32(
            ofs: 24,
            ptr: block,
            val: eventCount
        );
        Marshal.WriteIntPtr(
            ofs: 32,
            ptr: block,
            val: events
        );
        return block;
    }
}
