using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Options;
using Puck.Commands;
using Puck.Input;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

/// <summary>A Wayland toplevel window backed by libwayland-client and xdg-shell, the native window of every Wayland
/// session (a desktop compositor such as KDE Plasma's, or Gamescope on the Steam Deck). It drives the surface role, the
/// xdg-shell configure and close handshake and resizes, and reads the first <c>wl_seat</c>'s devices as they come and
/// go: the keyboard, through the compositor's xkb keymap, as named keys, letters, typed text and focus; the pointer as
/// position, relative motion, buttons and wheel, with pointer lock and cursor hiding; and touch contacts. Vulkan WSI
/// owns the buffers.</summary>
/// <remarks>
/// <para>Every event lands in the shared <see cref="WindowInputQueue"/> in the shapes the X11 and Win32 windows use,
/// under <see cref="EvdevInput"/>'s collapsed keyboard and mouse ids. Key codes are evdev codes, named by
/// <see cref="EvdevInput"/>, except that a key whose layout gives a Latin letter is that letter. A held key repeats at
/// the compositor's <c>repeat_info</c> rate, synthesized here as Wayland asks of its clients, each repeat another down
/// and its text. Keyboard <c>enter</c> and <c>leave</c> are <see cref="WindowInputKind.FocusGained"/> and
/// <see cref="WindowInputKind.FocusLost"/>; a leave also cancels touch contacts and held pointer buttons and ends a
/// pointer lock, so no key or button stays held past it.</para>
/// <para>Pointer events gather into the <c>wl_pointer.frame</c> that ends them. Motion arrives as
/// unaccelerated relative motion from <c>zwp_relative_pointer_v1</c>, or as the difference of positions where the
/// compositor lacks it; the wheel arrives in notches from <c>axis_value120</c>. <see cref="LocksPointer"/> takes a
/// <c>zwp_pointer_constraints_v1</c> lock, and needs both extensions: without them the lock stays off and the pointer
/// keeps reporting its position, as an X11 window, which has no lock, does.</para>
/// <para>Touch follows the core protocol's <c>wl_touch</c>: <c>down</c>, <c>up</c>, <c>motion</c>, <c>frame</c>,
/// <c>cancel</c>, then <c>shape</c> and <c>orientation</c> since version 6, with surface-local <c>wl_fixed</c> (24.8)
/// coordinates in the logical space the toplevel's configured size is in; a <c>cancel</c> ends every live contact.</para>
/// </remarks>
internal sealed unsafe partial class WaylandNativeWindow : INativeWindow, INativeWindowCursor, IWindowInputSource {
    private const uint WlCompositorMaxVersion = 4;
    // Version 8 brings wl_pointer.axis_value120; version 9 would add axis_relative_direction and version 10 the
    // keyboard's repeated key state, neither of which this window's listeners take.
    private const uint WlSeatMaxVersion = 8;
    private const uint WlSeatCapabilityPointer = 1;
    private const uint WlSeatCapabilityKeyboard = 2;
    private const uint WlSeatCapabilityTouch = 4;
    private const uint ExtensionMaxVersion = 1;

    private static readonly Lock ListenerLock = new();

    private static bool ListenersBuilt;
    private static nint KeyboardListener;
    private static nint LockedPointerListener;
    private static nint PointerListener;
    private static nint RegistryListener;
    private static nint RelativePointerListener;
    private static nint SeatListener;
    private static nint ToplevelListener;
    private static nint TouchListener;
    private static nint WmBaseListener;
    private static nint XdgSurfaceListener;

    private readonly NativeWindowOptions m_options;
    private readonly WindowInputQueue m_pendingInput = new();

    private nint m_seat;
    private uint m_seatName;
    private nint m_touch;
    private InputDeviceId m_touchDevice;

    private nint m_compositor;
    private nint m_display;
    private bool m_disposed;
    private bool m_hasPainted;
    private bool m_isOpen = true;
    private bool m_isVisible;
    private bool m_suspended;
    private bool m_pendingSuspended;
    private nint m_registry;
    private GCHandle m_selfHandle;
    private nint m_surface;
    private nint m_toplevel;
    private nint m_wmBase;
    private nint m_xdgSurface;

    public WaylandNativeWindow(IOptions<NativeWindowOptions> options) {
        ArgumentNullException.ThrowIfNull(options);

        m_options = options.Value;
        Width = m_options.Width;
        Height = m_options.Height;
        m_selfHandle = GCHandle.Alloc(value: this);

        EnsureListenersBuilt();

        m_display = WaylandClient.wl_display_connect(name: null);

        if (m_display == 0) {
            FreeSelfHandle();
            throw new InvalidOperationException(message: "wl_display_connect failed to connect to a Wayland compositor.");
        }

        m_registry = WaylandClient.GetRegistry(display: m_display);
        AddListener(listener: RegistryListener, proxy: m_registry);

        // Round-trips run the registry callbacks, which bind the compositor, xdg_wm_base, the seat and the extensions.
        _ = WaylandClient.wl_display_roundtrip(display: m_display);

        if (
            (m_compositor == 0) ||
            (m_wmBase == 0)
        ) {
            DisposeInternal();
            throw new InvalidOperationException(message: "The Wayland compositor does not expose wl_compositor and xdg_wm_base.");
        }

        AddListener(listener: WmBaseListener, proxy: m_wmBase);

        m_surface = WaylandClient.CreateSurface(compositor: m_compositor);
        m_xdgSurface = WaylandClient.GetXdgSurface(
            surface: m_surface,
            wmBase: m_wmBase
        );
        AddListener(listener: XdgSurfaceListener, proxy: m_xdgSurface);

        m_toplevel = WaylandClient.GetToplevel(xdgSurface: m_xdgSurface);
        AddListener(listener: ToplevelListener, proxy: m_toplevel);

        ApplyTitleAndAppId();
        if (m_options.StartFullscreen || LinuxWindowExtent.InGamescope(environment: Environment.GetEnvironmentVariable)) {
            WaylandClient.Fullscreen(toplevel: m_toplevel);
        } else if (m_options.StartMaximized) {
            WaylandClient.Maximize(toplevel: m_toplevel);
        }

        WaylandClient.Commit(surface: m_surface);
        _ = WaylandClient.wl_display_roundtrip(display: m_display);
    }

    public NativeDisplayKind DisplayKind => NativeDisplayKind.Wayland;
    public bool HasPainted => m_hasPainted;
    public uint Height { get; private set; }
    public bool IsOpen => (!m_disposed && m_isOpen);
    public bool IsVisible => (m_isVisible && !m_suspended);
    public ulong ResizeCount { get; private set; }
    public string Title => m_options.Title;
    public uint Width { get; private set; }

    // wl_fixed_t is a signed 24.8 fixed-point number.
    private static float FromFixed(int value) => (value / 256f);

    private void AddListener(nint proxy, nint listener) => _ = WaylandClient.wl_proxy_add_listener(
        data: GCHandle.ToIntPtr(value: m_selfHandle),
        implementation: listener,
        proxy: proxy
    );
    private void ApplyTitleAndAppId() {
        var titlePointer = Marshal.StringToCoTaskMemUTF8(s: m_options.Title);
        var appIdPointer = Marshal.StringToCoTaskMemUTF8(s: m_options.Title);

        try {
            WaylandClient.SetToplevelTitle(
                titleUtf8: titlePointer,
                toplevel: m_toplevel
            );
            WaylandClient.SetToplevelAppId(
                appIdUtf8: appIdPointer,
                toplevel: m_toplevel
            );
        } finally {
            Marshal.FreeCoTaskMem(ptr: titlePointer);
            Marshal.FreeCoTaskMem(ptr: appIdPointer);
        }
    }
    private static nint BuildListener(ReadOnlySpan<nint> functionPointers) {
        var block = Marshal.AllocHGlobal(cb: (IntPtr.Size * functionPointers.Length));

        for (var index = 0; (index < functionPointers.Length); index++) {
            Marshal.WriteIntPtr(
                ofs: (index * IntPtr.Size),
                ptr: block,
                val: functionPointers[index]
            );
        }

        return block;
    }
    private void DisposeInternal() {
        // Each device goes as its capability would: the pointer's lock and extension objects with it, the keyboard's
        // keymap with it.
        ApplyCapabilities(capabilities: 0);
        ReleaseExtensions();
        ReleaseKeyboardContext();

        if (m_seat != 0) {
            WaylandClient.ReleaseSeat(seat: m_seat);
            m_seat = 0;
        }

        if (m_toplevel != 0) {
            WaylandClient.DestroyToplevel(toplevel: m_toplevel);
            m_toplevel = 0;
        }

        if (m_xdgSurface != 0) {
            WaylandClient.DestroyXdgSurface(xdgSurface: m_xdgSurface);
            m_xdgSurface = 0;
        }

        if (m_surface != 0) {
            WaylandClient.DestroySurface(surface: m_surface);
            m_surface = 0;
        }

        if (m_wmBase != 0) {
            WaylandClient.DestroyWmBase(wmBase: m_wmBase);
            m_wmBase = 0;
        }

        if (m_registry != 0) {
            WaylandClient.wl_proxy_destroy(proxy: m_registry);
            m_registry = 0;
        }

        if (m_display != 0) {
            WaylandClient.wl_display_disconnect(display: m_display);
            m_display = 0;
        }

        FreeSelfHandle();
        m_isOpen = false;
        m_isVisible = false;
    }
    // Each listener lists one function per event its interface declares at the version bound, in the protocol XML's
    // order: libwayland calls the entry whose index is the event's opcode.
    private static void EnsureListenersBuilt() {
        lock (ListenerLock) {
            if (ListenersBuilt) {
                return;
            }

            RegistryListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, uint, void>)&RegistryGlobal)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&RegistryGlobalRemove))
            ]);
            WmBaseListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&WmBasePing))
            ]);
            XdgSurfaceListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&XdgSurfaceConfigure))
            ]);
            ToplevelListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, int, int, nint, void>)&ToplevelConfigure)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&ToplevelClose)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, int, int, void>)&ToplevelBounds)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&ToplevelCapabilities))
            ]);
            SeatListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&SeatCapabilities)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, nint, void>)&SeatName))
            ]);
            TouchListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, nint, int, int, int, void>)&TouchDown)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, int, void>)&TouchUp)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, int, void>)&TouchMotion)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&TouchFrame)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&TouchCancel)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, int, int, int, void>)&TouchShape)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, int, int, void>)&TouchOrientation))
            ]);
            // wl_pointer through version 8: enter, leave, motion, button, axis, frame, axis_source, axis_stop,
            // axis_discrete, axis_value120.
            PointerListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, int, int, void>)&PointerEnter)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, void>)&PointerLeave)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, int, int, void>)&PointerMotion)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, void>)&PointerButton)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, int, void>)&PointerAxis)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&PointerFrame)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, void>)&PointerAxisSource)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, void>)&PointerAxisStop)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, int, void>)&PointerAxisDiscrete)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, int, void>)&PointerAxisValue120))
            ]);
            // wl_keyboard through version 8: keymap, enter, leave, key, modifiers, repeat_info.
            KeyboardListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, int, uint, void>)&KeyboardKeymap)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, nint, void>)&KeyboardEnter)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, nint, void>)&KeyboardLeave)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, void>)&KeyboardKey)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, uint, uint, uint, void>)&KeyboardModifiers)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, int, int, void>)&KeyboardRepeatInfo))
            ]);
            // zwp_relative_pointer_v1: relative_motion.
            RelativePointerListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, uint, uint, int, int, int, int, void>)&RelativeMotion))
            ]);
            // zwp_locked_pointer_v1: locked, unlocked.
            LockedPointerListener = BuildListener(functionPointers: [
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&PointerLocked)),
                ((nint)((delegate* unmanaged[Cdecl]<nint, nint, void>)&PointerUnlocked))
            ]);
            ListenersBuilt = true;
        }
    }
    private void FreeSelfHandle() {
        if (m_selfHandle.IsAllocated) {
            m_selfHandle.Free();
        }
    }
    private static WaylandNativeWindow? FromData(nint data) {
        if (data == 0) {
            return null;
        }

        return (GCHandle.FromIntPtr(value: data).Target as WaylandNativeWindow);
    }
    private nint BindGlobal(uint name, nint interfacePointer, uint offered, uint supported) => WaylandClient.Bind(
        interfacePointer: interfacePointer,
        name: name,
        registry: m_registry,
        version: Math.Min(
            val1: offered,
            val2: supported
        )
    );
    private void OnRegistryGlobal(uint name, nint interfaceName, uint version) {
        var interfaceText = Marshal.PtrToStringUTF8(ptr: interfaceName);

        switch (interfaceText) {
            case "wl_compositor":
                m_compositor = BindGlobal(interfacePointer: WaylandClient.CompositorInterface, name: name, offered: version, supported: WlCompositorMaxVersion);
                return;
            case "xdg_wm_base":
                m_wmBase = BindGlobal(interfacePointer: WaylandClient.XdgWmBaseInterface, name: name, offered: version, supported: WaylandClient.XdgVersion);
                return;
            // The first seat is the one whose devices the window reads; a second seat's devices are not this window's.
            case "wl_seat" when (m_seat == 0):
                m_seat = BindGlobal(interfacePointer: WaylandClient.SeatInterface, name: name, offered: version, supported: WlSeatMaxVersion);
                m_seatName = name;
                AddListener(listener: SeatListener, proxy: m_seat);
                return;
            case "zwp_relative_pointer_manager_v1" when (m_relativePointerManager == 0):
                m_relativePointerManager = BindGlobal(interfacePointer: WaylandClient.RelativePointerManagerInterface, name: name, offered: version, supported: ExtensionMaxVersion);
                AttachPointerExtensions();
                return;
            case "zwp_pointer_constraints_v1" when (m_pointerConstraints == 0):
                m_pointerConstraints = BindGlobal(interfacePointer: WaylandClient.PointerConstraintsInterface, name: name, offered: version, supported: ExtensionMaxVersion);
                return;
            case "wp_cursor_shape_manager_v1" when (m_cursorShapeManager == 0):
                m_cursorShapeManager = BindGlobal(interfacePointer: WaylandClient.CursorShapeManagerInterface, name: name, offered: version, supported: ExtensionMaxVersion);
                AttachPointerExtensions();
                return;
            default:
                return;
        }
    }
    private void OnRegistryGlobalRemove(uint name) {
        if ((m_seat == 0) || (name != m_seatName)) {
            return;
        }

        // The seat went away with its devices: each ends as its capability would.
        ApplyCapabilities(capabilities: 0);
        WaylandClient.ReleaseSeat(seat: m_seat);
        m_seat = 0;
    }
    // A capability appearing takes its device; one disappearing releases it, ending whatever it held.
    private void ApplyCapabilities(uint capabilities) {
        ApplyPointerCapability(present: ((capabilities & WlSeatCapabilityPointer) != 0));
        ApplyKeyboardCapability(present: ((capabilities & WlSeatCapabilityKeyboard) != 0));
        ApplyTouchCapability(present: ((capabilities & WlSeatCapabilityTouch) != 0));
    }
    private void ApplyTouchCapability(bool present) {
        if (present && (m_touch == 0) && (m_seat != 0)) {
            m_touch = WaylandClient.GetTouch(seat: m_seat);
            m_touchDevice = InputDeviceId.FromConnectionKey(key: $"wayland-touch-{m_seatName}");
            AddListener(listener: TouchListener, proxy: m_touch);
        } else if (!present && (m_touch != 0)) {
            // The touchscreen went away: every contact it held ends.
            _ = m_pendingInput.CancelContacts();
            WaylandClient.ReleaseTouch(touch: m_touch);
            m_touch = 0;
        }
    }
    private void OnTouchUp(int id) => _ = m_pendingInput.EnqueueContact(
        device: ContactDevice.Touch,
        deviceId: m_touchDevice,
        osId: unchecked((uint)id),
        phase: CommandPhase.Completed,
        position: null,
        pressure: float.NaN
    );
    private void OnTouch(int id, CommandPhase phase, int x, int y) => _ = m_pendingInput.EnqueueContact(
        device: ContactDevice.Touch,
        deviceId: m_touchDevice,
        osId: unchecked((uint)id),
        phase: phase,
        position: new System.Numerics.Vector2(x: FromFixed(value: x), y: FromFixed(value: y)),
        pressure: float.NaN
    );
    private void OnToplevelClose() {
        m_isOpen = false;
        m_isVisible = false;
    }
    internal static bool Suspended(ReadOnlySpan<uint> states) => states.Contains(value: 9U); // xdg_toplevel.state.suspended, v6

    private void OnToplevelConfigure(int width, int height, nint states) {
        // wl_array is { size_t size, size_t alloc, void *data }. Read the state even for a 0x0
        // configure, which leaves the size to the client. The following surface configure commits it.
        var bytes = Marshal.ReadIntPtr(ptr: states);
        var data = Marshal.ReadIntPtr(ptr: states, ofs: (2 * IntPtr.Size));
        m_pendingSuspended = Suspended(states: new ReadOnlySpan<uint>(pointer: (void*)data, length: (int)(bytes / sizeof(uint))));
        if (
            (width <= 0) ||
            (height <= 0)
        ) {
            return;
        }

        if (
            (((uint)width) != Width) ||
            (((uint)height) != Height)
        ) {
            Width = ((uint)width);
            Height = ((uint)height);
            ResizeCount++;
        }
    }
    private void OnWmBasePing(uint serial) {
        WaylandClient.Pong(
            serial: serial,
            wmBase: m_wmBase
        );
    }
    private void OnXdgSurfaceConfigure(uint serial) {
        WaylandClient.AckConfigure(
            serial: serial,
            xdgSurface: m_xdgSurface
        );
        m_hasPainted = true;
        m_suspended = m_pendingSuspended;
        WaylandClient.Commit(surface: m_surface);
    }
    // Reads whatever the compositor has sent without blocking and dispatches it. Another thread's Vulkan WSI may read
    // the same socket for its own queue; libwayland's prepare_read/read_events protocol lets both read safely, routing
    // each event to its proxy's queue.
    private bool ReadAndDispatch() {
        while (WaylandClient.wl_display_prepare_read(display: m_display) != 0) {
            if (WaylandClient.wl_display_dispatch_pending(display: m_display) < 0) {
                return false;
            }
        }

        _ = WaylandClient.wl_display_flush(display: m_display);

        var descriptor = new Libc.PollDescriptor {
            Descriptor = WaylandClient.wl_display_get_fd(display: m_display),
            Events = Libc.PollIn,
        };

        if (
            (Libc.Poll(count: 1, descriptors: &descriptor, timeoutMilliseconds: 0) > 0) &&
            ((descriptor.ReturnedEvents & Libc.PollIn) != 0)
        ) {
            if (WaylandClient.wl_display_read_events(display: m_display) < 0) {
                return false;
            }
        } else {
            WaylandClient.wl_display_cancel_read(display: m_display);
        }

        if (WaylandClient.wl_display_dispatch_pending(display: m_display) < 0) {
            return false;
        }

        _ = WaylandClient.wl_display_flush(display: m_display);
        return true;
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RegistryGlobal(nint data, nint registry, uint name, nint interfaceName, uint version) {
        FromData(data: data)?.OnRegistryGlobal(
            interfaceName: interfaceName,
            name: name,
            version: version
        );
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RegistryGlobalRemove(nint data, nint registry, uint name) {
        FromData(data: data)?.OnRegistryGlobalRemove(name: name);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SeatCapabilities(nint data, nint seat, uint capabilities) {
        FromData(data: data)?.ApplyCapabilities(capabilities: capabilities);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void SeatName(nint data, nint seat, nint name) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchDown(nint data, nint touch, uint serial, uint time, nint surface, int id, int x, int y) {
        FromData(data: data)?.OnTouch(id: id, phase: CommandPhase.Started, x: x, y: y);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchUp(nint data, nint touch, uint serial, uint time, int id) {
        // A lift carries no point; the contact lifts where it last moved to.
        FromData(data: data)?.OnTouchUp(id: id);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchMotion(nint data, nint touch, uint time, int id, int x, int y) {
        FromData(data: data)?.OnTouch(id: id, phase: CommandPhase.Active, x: x, y: y);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchFrame(nint data, nint touch) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchCancel(nint data, nint touch) {
        _ = FromData(data: data)?.m_pendingInput.CancelContacts();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchShape(nint data, nint touch, int id, int major, int minor) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void TouchOrientation(nint data, nint touch, int id, int orientation) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelClose(nint data, nint toplevel) {
        FromData(data: data)?.OnToplevelClose();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelBounds(nint data, nint toplevel, int width, int height) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelCapabilities(nint data, nint toplevel, nint capabilities) { }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ToplevelConfigure(nint data, nint toplevel, int width, int height, nint states) {
        FromData(data: data)?.OnToplevelConfigure(
            states: states,
            height: height,
            width: width
        );
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void WmBasePing(nint data, nint wmBase, uint serial) {
        FromData(data: data)?.OnWmBasePing(serial: serial);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void XdgSurfaceConfigure(nint data, nint xdgSurface, uint serial) {
        FromData(data: data)?.OnXdgSurfaceConfigure(serial: serial);
    }

    public void Close() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        m_isOpen = false;
        m_isVisible = false;
    }
    public NativeSurfaceBinding CreateSurfaceBinding() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        return new NativeSurfaceBinding(
            DisplayKind: DisplayKind,
            Wayland: new WaylandNativeSurfaceBinding(
                DisplayHandle: m_display,
                SurfaceHandle: m_surface
            )
        );
    }
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        DisposeInternal();
        m_disposed = true;
    }
    public void PollEvents() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if (m_display == 0) {
            return;
        }

        // A connection error ends the window: the compositor has dropped it and sends nothing more.
        if (!ReadAndDispatch()) {
            OnToplevelClose();
            return;
        }

        RepeatHeldKey();
    }
    public void Show(Puck.Abstractions.Presentation.Surface opening = default) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        m_isVisible = true;
        WaylandClient.Commit(surface: m_surface);
        _ = WaylandClient.wl_display_flush(display: m_display);
    }
    public bool TryDequeueInput(out WindowInputEvent inputEvent) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        return m_pendingInput.TryDequeue(inputEvent: out inputEvent);
    }
}
