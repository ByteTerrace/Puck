using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Commands;
using Puck.Input;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

// The seat's wl_pointer: position, relative motion, buttons and wheel gathered per wl_pointer.frame, and the cursor and
// pointer lock of INativeWindowCursor.
internal sealed unsafe partial class WaylandNativeWindow {
    // wl_pointer.frame arrives since version 5; an older pointer's events each stand alone.
    private const uint WlPointerFrameSince = 5;
    private const uint WlPointerButtonPressed = 1;
    private const uint WlPointerAxisVerticalScroll = 0;
    // wp_cursor_shape_device_v1.shape's default: the platform's arrow.
    private const uint CursorShapeDefault = 1;
    // axis_value120 counts a wheel notch as 120, the WHEEL_DELTA Win32's wheel messages use.
    private const float Value120PerNotch = 120f;
    // A continuous axis value (a touchpad's scroll, a wheel with no discrete steps) is a surface distance. libinput
    // reports a wheel notch as 15 degrees, which compositors forward as an axis value of 15, so a distance of 15 is
    // taken as one notch.
    private const float AxisValuePerNotch = 15f;

    private nint m_pointer;
    private bool m_pointerHasFrames;
    private bool m_pointerInside;
    private uint m_pointerEnterSerial;
    private uint m_pointerButtons;
    private Vector2? m_pointerPosition;
    private bool m_pointerPositionDirty;
    private Vector2 m_frameDelta;
    private Vector2 m_frameAxis;
    private Vector2 m_frameAxis120;
    private bool m_frameHasAxis120X;
    private bool m_frameHasAxis120Y;

    private nint m_relativePointerManager;
    private nint m_relativePointer;
    private nint m_pointerConstraints;
    private nint m_lockedPointer;
    private bool m_locksPointer;
    private nint m_cursorShapeManager;
    private nint m_cursorShapeDevice;
    private bool m_showsSystemCursor;

    /// <inheritdoc/>
    /// <remarks>A lock takes a <c>zwp_pointer_constraints_v1</c> lock on the surface, read through
    /// <c>zwp_relative_pointer_v1</c>'s unaccelerated motion. It begins only while the pointer is over the surface and the
    /// compositor offers both extensions, and stays off otherwise. The compositor holds the cursor where the lock began,
    /// so clearing the lock frees it there.</remarks>
    public bool LocksPointer {
        get => m_locksPointer;
        set {
            if (value) {
                BeginPointerLock();
            } else {
                EndPointerLock();
            }
        }
    }
    /// <inheritdoc/>
    /// <remarks>Showing the arrow after hiding it needs <c>wp_cursor_shape_manager_v1</c>; without it the cursor stays
    /// as the compositor last drew it.</remarks>
    public bool ShowsSystemCursor {
        get => m_showsSystemCursor;
        set {
            if (value == m_showsSystemCursor) {
                return;
            }

            m_showsSystemCursor = value;
            ApplyCursor();
        }
    }

    /// <inheritdoc/>
    /// <remarks>Wayland gives a client no way to move the cursor, so this never moves it.</remarks>
    public bool WarpPointer(int x, int y) => false;

    private bool HidesCursor => (m_locksPointer || (m_options.HideMouseCursor && !m_showsSystemCursor));

    private void ApplyPointerCapability(bool present) {
        if (present && (m_pointer == 0) && (m_seat != 0)) {
            m_pointer = WaylandClient.GetPointer(seat: m_seat);
            m_pointerHasFrames = (WaylandClient.wl_proxy_get_version(proxy: m_pointer) >= WlPointerFrameSince);
            AddListener(listener: PointerListener, proxy: m_pointer);
            AttachPointerExtensions();
        } else if (!present && (m_pointer != 0)) {
            LeavePointer();
            DestroyExtension(proxy: ref m_relativePointer);
            DestroyExtension(proxy: ref m_cursorShapeDevice);
            WaylandClient.ReleasePointer(pointer: m_pointer);
            m_pointer = 0;
        }
    }
    // Gives the pointer the extension objects its managers offer, whichever of the pointer and a manager arrives last.
    private void AttachPointerExtensions() {
        if (m_pointer == 0) {
            return;
        }

        if ((m_relativePointerManager != 0) && (m_relativePointer == 0)) {
            m_relativePointer = WaylandClient.GetRelativePointer(manager: m_relativePointerManager, pointer: m_pointer);
            AddListener(listener: RelativePointerListener, proxy: m_relativePointer);
        }

        if ((m_cursorShapeManager != 0) && (m_cursorShapeDevice == 0)) {
            m_cursorShapeDevice = WaylandClient.GetCursorShapeDevice(manager: m_cursorShapeManager, pointer: m_pointer);
        }
    }
    private void ReleaseExtensions() {
        DestroyExtension(proxy: ref m_relativePointerManager);
        DestroyExtension(proxy: ref m_pointerConstraints);
        DestroyExtension(proxy: ref m_cursorShapeManager);
    }
    private static void DestroyExtension(ref nint proxy) {
        if (proxy != 0) {
            WaylandClient.DestroyExtension(proxy: proxy);
            proxy = 0;
        }
    }
    // The cursor the surface wears: none while a lock holds the pointer or the options hide it and the host asks for no
    // arrow, else the arrow, set against the enter serial the protocol requires.
    private void ApplyCursor() {
        if (!m_pointerInside || (m_pointer == 0)) {
            return;
        }

        if (HidesCursor) {
            WaylandClient.HideCursor(pointer: m_pointer, serial: m_pointerEnterSerial);
        } else if (m_cursorShapeDevice != 0) {
            WaylandClient.SetCursorShape(device: m_cursorShapeDevice, serial: m_pointerEnterSerial, shape: CursorShapeDefault);
        }
    }
    private void BeginPointerLock() {
        if (
            m_locksPointer ||
            !m_pointerInside ||
            (m_pointerConstraints == 0) ||
            (m_relativePointer == 0)
        ) {
            return;
        }

        FlushPointerFrame();
        m_lockedPointer = WaylandClient.LockPointer(constraints: m_pointerConstraints, pointer: m_pointer, surface: m_surface);
        AddListener(listener: LockedPointerListener, proxy: m_lockedPointer);
        m_locksPointer = true;
        ApplyCursor();
    }
    private void EndPointerLock() {
        if (!m_locksPointer) {
            return;
        }

        DestroyExtension(proxy: ref m_lockedPointer);
        m_locksPointer = false;
        ApplyCursor();
    }
    // Releases every held button, as Win32's CancelPointerButtons does, for a press whose release may now go elsewhere.
    private void CancelPointerButtons() {
        var held = m_pointerButtons;

        m_pointerButtons = 0;

        for (var button = 0; (held != 0); button++, held >>= 1) {
            if ((held & 1) != 0) {
                m_pendingInput.Enqueue(item: WindowInputEvent.PointerButton(button: button, deviceId: EvdevInput.CollapsedMouseDevice, phase: CommandPhase.Completed));
            }
        }
    }
    // Emits what the frame gathered: relative motion, then the position, then the wheel.
    private void FlushPointerFrame() {
        if (m_frameDelta != Vector2.Zero) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerDelta(delta: m_frameDelta, deviceId: EvdevInput.CollapsedMouseDevice));
            m_frameDelta = Vector2.Zero;
        }

        if (m_pointerPositionDirty && (m_pointerPosition is { } position)) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerAbsolute(deviceId: EvdevInput.CollapsedMouseDevice, position: position));
        }

        m_pointerPositionDirty = false;

        // A wheel reports value120 (or, before version 8, axis_discrete) beside its axis distance in the same frame; the
        // notch count wins. Wayland's vertical axis grows toward the user, Puck's away from them.
        var notches = new Vector2(
            x: (m_frameHasAxis120X ? (m_frameAxis120.X / Value120PerNotch) : (m_frameAxis.X / AxisValuePerNotch)),
            y: -(m_frameHasAxis120Y ? (m_frameAxis120.Y / Value120PerNotch) : (m_frameAxis.Y / AxisValuePerNotch))
        );

        if (notches != Vector2.Zero) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerWheel(deviceId: EvdevInput.CollapsedMouseDevice, notches: notches));
        }

        m_frameAxis = Vector2.Zero;
        m_frameAxis120 = Vector2.Zero;
        m_frameHasAxis120X = false;
        m_frameHasAxis120Y = false;
    }
    // A pointer older than version 5 sends no frame, so each of its events is a frame of its own.
    private void EndPointerEvent() {
        if (!m_pointerHasFrames) {
            FlushPointerFrame();
        }
    }
    private void LeavePointer() {
        EndPointerLock();
        FlushPointerFrame();
        CancelPointerButtons();

        if (m_pointerPosition is not null) {
            m_pendingInput.Enqueue(item: WindowInputEvent.PointerLeft());
        }

        m_pointerInside = false;
        m_pointerPosition = null;
    }
    private void OnPointerAxis(uint axis, float value, bool notches) {
        var vertical = (axis == WlPointerAxisVerticalScroll);

        if (notches) {
            m_frameAxis120 += (vertical ? new Vector2(x: 0f, y: value) : new Vector2(x: value, y: 0f));
            m_frameHasAxis120X |= !vertical;
            m_frameHasAxis120Y |= vertical;
        } else {
            m_frameAxis += (vertical ? new Vector2(x: 0f, y: value) : new Vector2(x: value, y: 0f));
        }

        EndPointerEvent();
    }
    private void OnPointerButton(uint code, uint state) {
        if (!EvdevInput.TryButtonOf(button: out var button, code: code)) {
            return;
        }

        var bit = (1u << button);
        var pressed = (state == WlPointerButtonPressed);

        // A release whose press was cancelled (at a focus loss) has already been reported.
        if (!pressed && ((m_pointerButtons & bit) == 0)) {
            return;
        }

        // The motion that led here goes first, so the press lands where the pointer is.
        FlushPointerFrame();
        m_pointerButtons = (pressed ? (m_pointerButtons | bit) : (m_pointerButtons & ~bit));
        m_pendingInput.Enqueue(item: WindowInputEvent.PointerButton(
            button: button,
            deviceId: EvdevInput.CollapsedMouseDevice,
            phase: (pressed ? CommandPhase.Started : CommandPhase.Completed)
        ));
    }
    private void OnPointerEnter(uint serial, int x, int y) {
        m_pointerInside = true;
        m_pointerEnterSerial = serial;
        m_pointerPosition = new Vector2(x: FromFixed(value: x), y: FromFixed(value: y));
        m_pointerPositionDirty = true;
        ApplyCursor();
        EndPointerEvent();
    }
    private void OnPointerMotion(int x, int y) {
        // A locked pointer keeps the position it had when the lock began; only its relative motion is reported.
        if (m_locksPointer) {
            return;
        }

        var position = new Vector2(x: FromFixed(value: x), y: FromFixed(value: y));

        // Without the relative-pointer extension, motion is the difference of positions, as on X11.
        if ((m_relativePointer == 0) && (m_pointerPosition is { } previous)) {
            m_frameDelta += (position - previous);
        }

        m_pointerPosition = position;
        m_pointerPositionDirty = true;
        EndPointerEvent();
    }
    private void OnRelativeMotion(int dxUnaccelerated, int dyUnaccelerated) {
        m_frameDelta += new Vector2(x: FromFixed(value: dxUnaccelerated), y: FromFixed(value: dyUnaccelerated));
        EndPointerEvent();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerEnter(nint data, nint pointer, uint serial, nint surface, int x, int y) {
        FromData(data: data)?.OnPointerEnter(serial: serial, x: x, y: y);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerLeave(nint data, nint pointer, uint serial, nint surface) {
        FromData(data: data)?.LeavePointer();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerMotion(nint data, nint pointer, uint time, int x, int y) {
        FromData(data: data)?.OnPointerMotion(x: x, y: y);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerButton(nint data, nint pointer, uint serial, uint time, uint button, uint state) {
        FromData(data: data)?.OnPointerButton(code: button, state: state);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxis(nint data, nint pointer, uint time, uint axis, int value) {
        FromData(data: data)?.OnPointerAxis(axis: axis, notches: false, value: FromFixed(value: value));
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerFrame(nint data, nint pointer) {
        FromData(data: data)?.FlushPointerFrame();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisSource(nint data, nint pointer, uint source) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisStop(nint data, nint pointer, uint time, uint axis) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisDiscrete(nint data, nint pointer, uint axis, int discrete) {
        // Versions 5 to 7 count whole notches; scaled to value120 so one accumulator serves both.
        FromData(data: data)?.OnPointerAxis(axis: axis, notches: true, value: (discrete * Value120PerNotch));
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerAxisValue120(nint data, nint pointer, uint axis, int value120) {
        FromData(data: data)?.OnPointerAxis(axis: axis, notches: true, value: value120);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RelativeMotion(nint data, nint relativePointer, uint timeHigh, uint timeLow, int dx, int dy, int dxUnaccelerated, int dyUnaccelerated) {
        FromData(data: data)?.OnRelativeMotion(dxUnaccelerated: dxUnaccelerated, dyUnaccelerated: dyUnaccelerated);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerLocked(nint data, nint lockedPointer) {
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void PointerUnlocked(nint data, nint lockedPointer) {
        // A oneshot lock the compositor ended (a focus change, its own shortcut) is dead, so the lock is over.
        FromData(data: data)?.EndPointerLock();
    }
}
