using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Options;
using Puck.Abstractions;
using Puck.Commands;
using Puck.Input;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

/// <summary>An X11 (XCB) native window backed by libxcb. Drives the window lifecycle and
/// the events the engine loop needs (resize, close, first paint, focus, pointer motion and buttons, and the keys
/// <see cref="EvdevInput"/> names: letters at their US-layout positions, digits, the numpad, F1–F12, navigation keys
/// and the Control/Shift/Alt/Super modifiers, each side its own <see cref="KeyCode"/>). Typed text, a keymap's
/// layout and clipboard integration are out of scope; a Wayland session runs <see cref="WaylandNativeWindow"/>
/// instead, and this path serves X11 sessions and XWayland. No pointer
/// capture equivalent to Win32's <c>SetCapture</c> is implemented (XCB's is <c>xcb_grab_pointer</c>): a drag
/// that leaves the client area on this path stops receiving motion until the pointer re-enters.</summary>
internal sealed partial class XcbNativeWindow : INativeWindow, IWindowInputSource {
    // XCB reports no per-device identity for key or pointer events (unlike Win32 Raw Input's per-hDevice
    // resolution), so every physical keyboard and every physical mouse collapses onto EvdevInput's two fixed ids.
    private static readonly InputDeviceId CollapsedMouseDevice = EvdevInput.CollapsedMouseDevice;
    private readonly WindowInputQueue m_pendingInput = new();
    private bool m_isOpen = true;

    // xcb_key_press_event_t's 'state' modifier bits (X11 protocol X.h): ShiftMask, ControlMask, Mod1Mask (Alt) and
    // Mod4Mask (Super) on the standard modifier mapping.
    private const ushort XcbModShift = 1;
    private const ushort XcbModControl = 4;
    private const ushort XcbModAlt = 8;
    private const ushort XcbModSuper = 64;
    private const uint XcbAtomAtom = 4;
    private const uint XcbAtomString = 31;
    private const uint XcbAtomWmName = 39;
    private const byte XcbButtonPress = 4;
    private const byte XcbButtonRelease = 5;
    private const byte XcbClientMessage = 33;
    private const byte XcbConfigureNotify = 22;
    private const byte XcbCopyFromParent = 0;
    private const uint XcbCwBackPixel = 2;
    private const uint XcbCwEventMask = 2048;
    private const byte XcbDestroyNotify = 17;
    private const byte XcbUnmapNotify = 18;
    private const byte XcbMapNotify = 19;
    private const byte XcbPropertyNotify = 28;
    private const uint XcbEventMaskPropertyChange = (1U << 22);
    private const uint XcbEventMaskButtonPress = 4;
    private const uint XcbEventMaskButtonRelease = 8;
    private const uint XcbEventMaskExposure = 32768;
    private const uint XcbEventMaskFocusChange = 2097152;
    private const uint XcbEventMaskKeyPress = 1;
    private const uint XcbEventMaskKeyRelease = 2;
    private const uint XcbEventMaskPointerMotion = 64;
    private const uint XcbEventMaskStructureNotify = 131072;
    private const byte XcbExpose = 12;
    private const byte XcbFocusIn = 9;
    private const byte XcbFocusOut = 10;
    private const byte XcbKeyPress = 2;
    private const byte XcbKeyRelease = 3;
    private const byte XcbMotionNotify = 6;
    // xcb_focus_out_event_t's 'detail'/'mode' values (X11 protocol X.h) that do NOT mean this window lost keyboard
    // focus — see HandleFocusOut.
    private const byte XcbNotifyGrab = 1;
    private const byte XcbNotifyPointer = 5;
    private const byte XcbNotifyUngrab = 2;
    private const byte XcbNotifyVirtual = 1;
    private const byte XcbPropModeReplace = 0;
    private const byte XcbResponseTypeMask = 0x7F;
    private const ushort XcbWindowClassInputOutput = 1;

    private readonly nint m_connection;
    private readonly uint m_deleteWindowAtom;
    private readonly uint m_stateAtom;
    private readonly uint m_hiddenAtom;
    private bool m_hidden;
    private readonly NativeWindowOptions m_options;
    private readonly uint m_rootWindow;
    // The root screen's size (xcb_screen_t's width_in_pixels and height_in_pixels), the area TryCenter centres in.
    private readonly byte m_depth;
    private readonly int m_requestWords;
    private bool m_openingBackground;
    private readonly ushort m_screenHeight;
    private readonly ushort m_screenWidth;
    private readonly uint m_window;

    private bool m_disposed;
    private bool m_hasPainted;
    private bool m_isVisible;
    private int? m_lastPointerX;
    private int? m_lastPointerY;
    private byte? m_pendingReleaseKeycode;
    private uint m_pendingReleaseTime;

    public XcbNativeWindow(IOptions<NativeWindowOptions> options) {
        ArgumentNullException.ThrowIfNull(options);

        m_options = options.Value;

        m_connection = Xcb.xcb_connect(
            displayName: 0,
            screenNumber: out _
        );

        if (
            (m_connection == 0) ||
            (Xcb.xcb_connection_has_error(connection: m_connection) != 0)
        ) {
            throw new InvalidOperationException(message: "xcb_connect failed to open a connection to the X server.");
        }

        var setup = Xcb.xcb_get_setup(connection: m_connection);
        var screen = Xcb.xcb_setup_roots_iterator(setup: setup).Data;

        if (screen == 0) {
            Xcb.xcb_disconnect(connection: m_connection);
            throw new InvalidOperationException(message: "The X server reported no root screen.");
        }

        var rootWindow = ((uint)Marshal.ReadInt32(
            ofs: 0,
            ptr: screen
        ));
        m_rootWindow = rootWindow;
        m_depth = Marshal.ReadByte(ptr: screen, ofs: 38);
        m_requestWords = (ushort)Marshal.ReadInt16(ptr: setup, ofs: 26);
        m_screenWidth = ((ushort)Marshal.ReadInt16(
            ofs: 20,
            ptr: screen
        ));
        m_screenHeight = ((ushort)Marshal.ReadInt16(
            ofs: 22,
            ptr: screen
        ));
        var rootVisual = ((uint)Marshal.ReadInt32(
            ofs: 32,
            ptr: screen
        ));
        // The display decides beside the host: under Gamescope, or asked to start fullscreen, the window takes its screen
        // (LinuxWindowExtent).
        var gamescope = LinuxWindowExtent.InGamescope(environment: Environment.GetEnvironmentVariable);
        var fills = (m_options.StartFullscreen || gamescope);
        if (!gamescope) { WatchOutputs(); }
        (Width, Height) = LinuxWindowExtent.Fit(fills: fills, height: m_options.Height, screenHeight: m_screenHeight, screenWidth: m_screenWidth, width: m_options.Width);

        if (fills || (Width != m_options.Width) || (Height != m_options.Height)) {
            EngineDiagnostics.For(source: "Puck.Platform.Linux")?.WriteLine(value: $"[window] {Width}x{Height}, {(fills ? "filling" : "within")} its {m_screenWidth}x{m_screenHeight} screen{(fills && !m_options.StartFullscreen ? " under Gamescope" : string.Empty)}; the host asked for {m_options.Width}x{m_options.Height}");
        }

        m_window = Xcb.xcb_generate_id(connection: m_connection);
        _ = Xcb.xcb_create_window(
            borderWidth: 0,
            connection: m_connection,
            depth: XcbCopyFromParent,
            height: ((ushort)Height),
            parent: rootWindow,
            valueList: [0u, (XcbEventMaskExposure | XcbEventMaskKeyPress | XcbEventMaskKeyRelease | XcbEventMaskButtonPress | XcbEventMaskButtonRelease | XcbEventMaskPointerMotion | XcbEventMaskStructureNotify | XcbEventMaskPropertyChange | XcbEventMaskFocusChange)],
            valueMask: XcbCwBackPixel | XcbCwEventMask,
            visual: rootVisual,
            width: ((ushort)Width),
            windowClass: XcbWindowClassInputOutput,
            windowId: m_window,
            x: 0,
            y: 0
        );

        ApplyTitle();
        m_stateAtom = InternAtom(name: "_NET_WM_STATE");
        m_hiddenAtom = InternAtom(name: "_NET_WM_STATE_HIDDEN");
        if (fills) {
            RequestState(InternAtom(name: "_NET_WM_STATE_FULLSCREEN"));
        } else if (m_options.StartMaximized) {
            RequestState(InternAtom(name: "_NET_WM_STATE_MAXIMIZED_HORZ"), InternAtom(name: "_NET_WM_STATE_MAXIMIZED_VERT"));
        }
        m_deleteWindowAtom = RegisterDeleteWindowProtocol();
        SelectTouch();
        _ = Xcb.xcb_flush(connection: m_connection);
    }

    public NativeDisplayKind DisplayKind => NativeDisplayKind.Xcb;
    public bool HasPainted => m_hasPainted;
    public uint Height { get; private set; }
    public bool IsOpen => (!m_disposed && m_isOpen);
    public bool IsVisible => (m_isVisible && !m_hidden);
    public ulong ResizeCount { get; private set; }
    public string Title => m_options.Title;
    public uint Width { get; private set; }

    private void ApplyTitle() {
        var titleBytes = Encoding.UTF8.GetBytes(s: m_options.Title);

        _ = Xcb.xcb_change_property_bytes(
            connection: m_connection,
            data: titleBytes,
            dataLength: ((uint)titleBytes.Length),
            format: 8,
            mode: XcbPropModeReplace,
            property: XcbAtomWmName,
            type: XcbAtomString,
            windowId: m_window
        );
    }
    // An X11 keycode is the evdev code plus EvdevInput.X11KeycodeOffset; the shared evdev table names it. Letters are
    // read at their US-layout positions, since this window loads no keymap.
    private void EmitKey(byte keycode, bool isDown, ushort state) {
        if (
            (keycode < EvdevInput.X11KeycodeOffset) ||
            !EvdevInput.TryKeyOf(code: (keycode - EvdevInput.X11KeycodeOffset), key: out var key, letter: out var letter)
        ) {
            return;
        }

        var modifiers = WindowInputModifiers.None;

        if ((state & XcbModControl) != 0) {
            modifiers |= WindowInputModifiers.Control;
        }
        if ((state & XcbModShift) != 0) {
            modifiers |= WindowInputModifiers.Shift;
        }
        if ((state & XcbModAlt) != 0) {
            modifiers |= WindowInputModifiers.Alt;
        }
        if ((state & XcbModSuper) != 0) {
            modifiers |= WindowInputModifiers.Super;
        }

        m_pendingInput.Enqueue(item: EvdevInput.KeyEvent(isDown: isDown, key: key, letter: letter, modifiers: modifiers));
    }
    private void HandleButtonPress(nint eventPointer) {
        var detail = Marshal.ReadByte(
            ofs: 1,
            ptr: eventPointer
        );

        if (TryMapWheel(
            detail: detail,
            notches: out var notches
        )) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerWheel(
                deviceId: CollapsedMouseDevice,
                notches: notches
            ));
        } else if (TryMapButton(
            button: out var button,
            detail: detail
        )) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerButton(
                button: button,
                deviceId: CollapsedMouseDevice,
                phase: CommandPhase.Started
            ));
        }
    }
    private void HandleButtonRelease(nint eventPointer) {
        var detail = Marshal.ReadByte(
            ofs: 1,
            ptr: eventPointer
        );

        // X11 models wheel notches as button press/release pairs. The press is the impulse; its release is not a
        // second act and carries no held state to clear.
        if (
            !TryMapWheel(
            detail: detail,
            notches: out _
        ) &&
            TryMapButton(
            button: out var button,
            detail: detail
        )
        ) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerButton(
                button: button,
                deviceId: CollapsedMouseDevice,
                phase: CommandPhase.Completed
            ));
        }
    }
    private void HandleClientMessage(nint eventPointer) {
        if (m_deleteWindowAtom == 0) {
            return;
        }

        var messageData = ((uint)Marshal.ReadInt32(
            ofs: 12,
            ptr: eventPointer
        ));

        if (messageData == m_deleteWindowAtom) {
            m_isOpen = false;
            m_isVisible = false;
        }
    }
    private void HandleConfigureNotify(nint eventPointer) {
        var width = ((uint)((ushort)Marshal.ReadInt16(
            ofs: 20,
            ptr: eventPointer
        )));
        var height = ((uint)((ushort)Marshal.ReadInt16(
            ofs: 22,
            ptr: eventPointer
        )));

        if (
            (width == 0) ||
            (height == 0)
        ) {
            return;
        }

        if (
            (width != Width) ||
            (height != Height)
        ) {
            Width = width;
            Height = height;
            ResizeCount++;
        }
    }
    private void HandleEvent(nint eventPointer) {
        var responseType = ((byte)(Marshal.ReadByte(
            ofs: 0,
            ptr: eventPointer
        ) & XcbResponseTypeMask));

        ReconcilePendingRelease(
            eventPointer: eventPointer,
            responseType: responseType
        );

        if ((m_randrEvent != 0) && ((responseType == XcbConfigureNotify) || (responseType == m_randrEvent) || (responseType == (m_randrEvent + 1)))) {
            DisplayConfigurationVersion++;
        }

        if (TryHandleTouch(eventPointer: eventPointer, responseType: responseType)) {
            return;
        }

        switch (responseType) {
            case XcbUnmapNotify:
            case XcbMapNotify:
                m_isVisible = (responseType == XcbMapNotify);
                return;
            case XcbPropertyNotify:
                // KWin may leave a minimized client mapped to provide a live preview.
                if ((uint)Marshal.ReadInt32(ptr: eventPointer, ofs: 8) == m_stateAtom) {
                    m_hidden = ReadHidden();
                }
                return;
            case XcbExpose:
                if (m_openingBackground) {
                    // Mapping has painted the background. Never tile a stale image into a later resize.
                    uint none = 0;
                    _ = Xcb.xcb_change_window_attributes(m_connection, m_window, 1, in none);
                    _ = Xcb.xcb_flush(connection: m_connection);
                    m_openingBackground = false;
                }
                m_hasPainted = true;
                return;
            case XcbConfigureNotify:
                HandleConfigureNotify(eventPointer: eventPointer);
                return;
            case XcbClientMessage:
                HandleClientMessage(eventPointer: eventPointer);
                return;
            case XcbMotionNotify:
                HandleMotionNotify(eventPointer: eventPointer);
                return;
            case XcbButtonPress:
                HandleButtonPress(eventPointer: eventPointer);
                return;
            case XcbButtonRelease:
                HandleButtonRelease(eventPointer: eventPointer);
                return;
            case XcbKeyPress:
                HandleKeyPress(eventPointer: eventPointer);
                return;
            case XcbKeyRelease:
                // Defer the release by one event so an auto-repeat KeyPress can cancel it (see ReconcilePendingRelease).
                m_pendingReleaseKeycode = Marshal.ReadByte(
                    ofs: 1,
                    ptr: eventPointer
                );
                m_pendingReleaseTime = ((uint)Marshal.ReadInt32(
                    ofs: 4,
                    ptr: eventPointer
                ));
                return;
            case XcbFocusIn:
                if (IsKeyboardFocusChange(eventPointer: eventPointer)) {
                    m_pendingInput.Enqueue(item: WindowInputEvent.FocusGained());
                }

                return;
            case XcbFocusOut:
                HandleFocusOut(eventPointer: eventPointer);
                return;
            case XcbDestroyNotify:
                m_isOpen = false;
                m_isVisible = false;
                return;
            default:
                return;
        }
    }
    // xcb_focus_in_event_t and xcb_focus_out_event_t carry 'detail' at byte offset 1 and 'mode' at byte offset 8.
    // Many window managers grab the keyboard for their own global hotkeys, which delivers FocusOut with
    // mode = XcbNotifyGrab (and the matching FocusIn back with XcbNotifyUngrab) even though this window never
    // stopped being the keyboard focus — treating that as a real loss would cancel every held command on each
    // hotkey press. detail = XcbNotifyPointer (a pointer-relative notice) and XcbNotifyVirtual (an inferior-relative
    // notice) are likewise not changes of this top-level window's keyboard focus.
    private static bool IsKeyboardFocusChange(nint eventPointer) {
        var detail = Marshal.ReadByte(
            ofs: 1,
            ptr: eventPointer
        );
        var mode = Marshal.ReadByte(
            ofs: 8,
            ptr: eventPointer
        );

        return !(
            (mode == XcbNotifyGrab) ||
            (mode == XcbNotifyUngrab) ||
            (detail == XcbNotifyPointer) ||
            (detail == XcbNotifyVirtual)
        );
    }
    // The X11 twin of Win32's WM_KILLFOCUS: a modifier key's own release can go to whatever window the window manager
    // just handed focus to and never reach this process at all. See Win32NativeWindow's WmKillFocus case for the full
    // hazard.
    private void HandleFocusOut(nint eventPointer) {
        if (!IsKeyboardFocusChange(eventPointer: eventPointer)) {
            return;
        }

        _ = m_pendingInput.CancelContacts();
        m_pendingInput.Enqueue(item: WindowInputEvent.FocusLost());
    }
    // xcb_key_press_event_t carries the keycode in 'detail' at byte offset 1 and the modifier mask in 'state' at 28.
    private void HandleKeyPress(nint eventPointer) => EmitKey(
        isDown: true,
        keycode: Marshal.ReadByte(ofs: 1, ptr: eventPointer),
        state: ((ushort)Marshal.ReadInt16(ofs: 28, ptr: eventPointer))
    );
    private void HandleMotionNotify(nint eventPointer) {
        var pointerX = Marshal.ReadInt16(
            ofs: 24,
            ptr: eventPointer
        );
        var pointerY = Marshal.ReadInt16(
            ofs: 26,
            ptr: eventPointer
        );

        if (
            (m_lastPointerX is { } lastPointerX) &&
            (m_lastPointerY is { } lastPointerY)
        ) {
            var deltaX = (pointerX - lastPointerX);
            var deltaY = (pointerY - lastPointerY);

            if (
                (deltaX != 0) ||
                (deltaY != 0)
            ) {
                m_pendingInput.Enqueue(item: WindowInputEvent.PointerDelta(
                    deviceId: CollapsedMouseDevice,
                    delta: new Vector2(
                        x: deltaX,
                        y: deltaY
                    )
                ));
            }
        }

        m_lastPointerX = pointerX;
        m_lastPointerY = pointerY;
    }
    private uint InternAtom(string name) {
        var nameBytes = Encoding.ASCII.GetBytes(s: name);
        var cookie = Xcb.xcb_intern_atom(
            connection: m_connection,
            name: nameBytes,
            nameLength: ((ushort)nameBytes.Length),
            onlyIfExists: 0
        );
        var reply = Xcb.xcb_intern_atom_reply(
            connection: m_connection,
            cookie: cookie,
            error: 0
        );

        if (reply == 0) {
            return 0;
        }

        try {
            return ((uint)Marshal.ReadInt32(
                ofs: 8,
                ptr: reply
            ));
        } finally {
            Libc.free(pointer: reply);
        }
    }
    private void ReconcilePendingRelease(nint eventPointer, byte responseType) {
        if (m_pendingReleaseKeycode is not { } pendingKeycode) {
            return;
        }

        var keycode = Marshal.ReadByte(
            ofs: 1,
            ptr: eventPointer
        );
        var time = ((uint)Marshal.ReadInt32(
            ofs: 4,
            ptr: eventPointer
        ));

        m_pendingReleaseKeycode = null;

        // X11 auto-repeat: a held key arrives as KeyRelease immediately followed by a KeyPress with the same
        // keycode and timestamp. Such a press cancels the deferred release (no up/down churn); the repeat
        // KeyPress is then handled normally and emits another KeyDown, matching the Win32 repeat behavior.
        if (
            (responseType == XcbKeyPress) &&
            (keycode == pendingKeycode) &&
            (time == m_pendingReleaseTime)
        ) {
            return;
        }

        EmitKey(isDown: false, keycode: pendingKeycode, state: 0);
    }
    // Read the ATOM list only when it changes. xcb_get_property_reply_t has a 32-byte header,
    // format at byte 1 and value_len (items) at byte 16. A deleted property clears the state.
    private bool ReadHidden() {
        const uint Limit = 256;
        var cookie = Xcb.xcb_get_property(connection: m_connection, delete: 0, window: m_window, property: m_stateAtom,
            type: XcbAtomAtom, offset: 0, length: Limit);
        var reply = Xcb.xcb_get_property_reply(connection: m_connection, cookie: cookie, error: 0);

        if (reply == 0) { return false; }
        try {
            if (Marshal.ReadByte(ptr: reply, ofs: 1) != 32) { return false; }
            var words = Marshal.ReadInt32(ptr: reply, ofs: 4);
            var count = Marshal.ReadInt32(ptr: reply, ofs: 16);

            if ((count <= 0) || (count > words) || (count > Limit)) { return false; }
            for (var index = 0; index < count; index++) {
                if ((uint)Marshal.ReadInt32(ptr: reply, ofs: (32 + index * 4)) == m_hiddenAtom) { return true; }
            }
            return false;
        } finally {
            Libc.free(pointer: reply);
        }
    }
    // Before the window maps, ask the window manager for fullscreen or maximization on its chosen monitor.
    private void RequestState(params uint[] atoms) {
        if ((m_stateAtom == 0) || atoms.Contains(value: 0U)) {
            return;
        }

        _ = Xcb.xcb_change_property_atom(
            connection: m_connection,
            data: atoms,
            dataLength: (uint)atoms.Length,
            format: 32,
            mode: XcbPropModeReplace,
            property: m_stateAtom,
            type: XcbAtomAtom,
            windowId: m_window
        );
    }
    private uint RegisterDeleteWindowProtocol() {
        var protocolsAtom = InternAtom(name: "WM_PROTOCOLS");
        var deleteWindowAtom = InternAtom(name: "WM_DELETE_WINDOW");

        if (
            (protocolsAtom == 0) ||
            (deleteWindowAtom == 0)
        ) {
            return 0;
        }

        _ = Xcb.xcb_change_property_atom(
            connection: m_connection,
            data: [deleteWindowAtom],
            dataLength: 1,
            format: 32,
            mode: XcbPropModeReplace,
            property: protocolsAtom,
            type: XcbAtomAtom,
            windowId: m_window
        );
        return deleteWindowAtom;
    }
    // X11 button numbering (1=left, 2=middle, 3=right; 4..7 are wheel directions; 8+ are extra buttons) mapped to
    // the engine's neutral 0=left/1=right/2=middle/3+=extras convention without capping the extra-button range.
    private static bool TryMapButton(byte detail, out int button) {
        button = detail switch {
            1 => 0,
            2 => 2,
            3 => 1,
            >= 8 => (detail - 5),
            _ => -1,
        };

        return (button >= 0);
    }
    private static bool TryMapWheel(byte detail, out Vector2 notches) {
        notches = detail switch {
            4 => new Vector2(
            x: 0f,
            y: 1f
        ),
            5 => new Vector2(
            x: 0f,
            y: -1f
        ),
            6 => new Vector2(
            x: -1f,
            y: 0f
        ),
            7 => new Vector2(
            x: 1f,
            y: 0f
        ),
            _ => Vector2.Zero,
        };

        return (notches != Vector2.Zero);
    }

    public void Close() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        if (!m_isOpen) {
            return;
        }

        _ = Xcb.xcb_destroy_window(
            connection: m_connection,
            windowId: m_window
        );
        _ = Xcb.xcb_flush(connection: m_connection);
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
            Xcb: new XcbNativeSurfaceBinding(
                Connection: m_connection,
                Window: m_window
            )
        );
    }
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        if (m_connection != 0) {
            if (m_isOpen) {
                _ = Xcb.xcb_destroy_window(
                    connection: m_connection,
                    windowId: m_window
                );
                _ = Xcb.xcb_flush(connection: m_connection);
            }

            Xcb.xcb_disconnect(connection: m_connection);
        }

        m_isOpen = false;
        m_isVisible = false;
        m_disposed = true;
    }
    public void PollEvents() {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        while (m_isOpen) {
            var eventPointer = Xcb.xcb_poll_for_event(connection: m_connection);

            if (eventPointer == 0) {
                break;
            }

            try {
                HandleEvent(eventPointer: eventPointer);
            } finally {
                Libc.free(pointer: eventPointer);
            }
        }

        // A deferred release with no following repeat-press this batch was a real release; flush it. Auto-repeat
        // release/press pairs are delivered together, so a genuine release never lingers past its own batch.
        if (m_pendingReleaseKeycode is { } leftoverKeycode) {
            m_pendingReleaseKeycode = null;
            EmitKey(isDown: false, keycode: leftoverKeycode, state: 0);
        }
    }
    // X paints the window background before exposing the client. On the standard 24-bit XRGB desktop
    // supply the opening bitmap as that background. Use core protocol ZPixmap strips within the server's
    // request limit, so even a large window needs only one small conversion buffer. The window retains
    // the pixmap until its first exposure, even after we free its id.
    private void SetOpeningBackground(Puck.Abstractions.Presentation.Surface opening) {
        if (!opening.IsCpuPixels || (opening.Format != Puck.Abstractions.Gpu.GpuPixelFormat.R8G8B8A8Unorm) ||
            (m_depth != 24) || (opening.Width != Width) || (opening.Height != Height) || (Height > short.MaxValue)) { return; }

        var width = (int)Width;
        var height = (int)Height;
        var rows = Math.Min(val1: height, val2: ((m_requestWords - 6) / width));
        if (rows <= 0) { return; }

        var pixels = new uint[width * rows];
        var rgba = MemoryMarshal.Cast<byte, uint>(span: opening.Pixels.Span);
        var pixmap = Xcb.xcb_generate_id(connection: m_connection);
        var gc = Xcb.xcb_generate_id(connection: m_connection);

        _ = Xcb.xcb_create_pixmap(m_connection, m_depth, pixmap, m_window, (ushort)width, (ushort)height);
        _ = Xcb.xcb_create_gc(m_connection, gc, pixmap, 0, 0);
        for (var y = 0; (y < height); y += rows) {
            var count = Math.Min(val1: rows, val2: (height - y));
            var source = rgba.Slice(start: (y * width), length: (count * width));

            for (var i = 0; (i < source.Length); i++) {
                var pixel = source[i];
                pixels[i] = ((pixel & 0xff00U) | ((pixel & 0xffU) << 16) | ((pixel >> 16) & 0xffU));
            }
            _ = Xcb.xcb_put_image(m_connection, 2, pixmap, gc, (ushort)width, (ushort)count, 0, (short)y, 0, m_depth, (uint)(source.Length * sizeof(uint)), pixels);
        }
        _ = Xcb.xcb_change_window_attributes(m_connection, m_window, 1, in pixmap);
        _ = Xcb.xcb_free_gc(m_connection, gc);
        _ = Xcb.xcb_free_pixmap(m_connection, pixmap);
        m_openingBackground = true;
    }
    public void Show(Puck.Abstractions.Presentation.Surface opening = default) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        SetOpeningBackground(opening: opening);
        _ = Xcb.xcb_map_window(
            connection: m_connection,
            windowId: m_window
        );
        _ = Xcb.xcb_flush(connection: m_connection);
        m_isVisible = true;
    }
    public bool TryDequeueInput(out WindowInputEvent inputEvent) {
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );

        return m_pendingInput.TryDequeue(inputEvent: out inputEvent);
    }
}
