using System.Numerics;

using Puck.Commands;

namespace Puck.Input;

/// <summary>
/// Specifies the shape of a <see cref="WindowInputEvent"/>.
/// </summary>
public enum WindowInputKind {
    /// <summary>A key transition (<see cref="WindowInputEvent.Key"/>, optional <see cref="WindowInputEvent.Character"/>), with the edge in <see cref="WindowInputEvent.Phase"/>.</summary>
    Key = 0,

    /// <summary>Typed text (<see cref="WindowInputEvent.Text"/>) — keystrokes or pasted text.</summary>
    Text,

    /// <summary>A relative pointer delta for the frame (<see cref="WindowInputEvent.Vector"/>).</summary>
    PointerMove,

    /// <summary>An absolute pointer position in client space (<see cref="WindowInputEvent.Vector"/>).</summary>
    PointerPosition,

    /// <summary>A pointer button transition (zero-based index in <see cref="WindowInputEvent.ButtonIndex"/>), with
    /// the edge in <see cref="WindowInputEvent.Phase"/>.</summary>
    PointerButton,

    /// <summary>Pointer wheel rotation in notches (<see cref="WindowInputEvent.Vector"/>; X horizontal, Y vertical).
    /// Fractional values from free-spin and precision wheels remain unquantized.</summary>
    PointerWheel,

    /// <summary>The window lost OS keyboard focus (Alt-Tab away, click-away) — carries no other data. Win32 raises it
    /// at <c>WM_KILLFOCUS</c>, X11 at a keyboard <c>FocusOut</c> and Wayland at <c>wl_keyboard.leave</c>. Never reaches
    /// <see cref="WindowInputMapper"/>: the pump intercepts it before mapping.</summary>
    FocusLost,

    /// <summary>The window gained OS keyboard focus — carries no other data. Win32 raises it at <c>WM_SETFOCUS</c>,
    /// X11 at a keyboard <c>FocusIn</c> and Wayland at <c>wl_keyboard.enter</c>. It reaches only the window input
    /// observer, never <see cref="WindowInputMapper"/>.</summary>
    FocusGained,

    /// <summary>The pointer left the window's client area, so the window reports no absolute position until the next
    /// <see cref="PointerPosition"/> — carries no other data. A platform without an equivalent event never emits this
    /// kind. Never reaches <see cref="WindowInputMapper"/>: the pump intercepts it before mapping.</summary>
    PointerLeft,

    /// <summary>A touch or pen contact (<see cref="WindowInputEvent.Contact"/>, numbered by
    /// <see cref="WindowInputEvent.ContactId"/>) at an absolute client position (<see cref="WindowInputEvent.Vector"/>),
    /// with its phase in <see cref="WindowInputEvent.Phase"/>: <see cref="CommandPhase.Started"/> when it touches,
    /// <see cref="CommandPhase.Active"/> when it moves, <see cref="CommandPhase.Completed"/> when it lifts and
    /// <see cref="CommandPhase.Canceled"/> when the platform takes it away. A window enqueues it only through
    /// <c>WindowInputQueue.EnqueueContact</c>, which numbers each contact for its life and drops what no live contact
    /// explains.</summary>
    Contact,
}
/// <summary>
/// Specifies the modifier keys held alongside a <see cref="WindowInputEvent"/> (bitwise-combinable).
/// </summary>
[Flags]
public enum WindowInputModifiers {
    /// <summary>No modifier held.</summary>
    None = 0,

    /// <summary>Either Control key held.</summary>
    Control = 1,

    /// <summary>Either Shift key held.</summary>
    Shift = 2,

    /// <summary>Either Alt key held.</summary>
    Alt = 4,

    /// <summary>Either Super (Windows / Command) key held.</summary>
    Super = 8,
}
/// <summary>
/// A provider-neutral window input event: what a native window emits after translating raw OS keys and pointer
/// motion, <em>before</em> the <see cref="InputSources"/> vocabulary and command bindings are applied. The
/// mapping to an <see cref="InputSignal"/> lives in <see cref="WindowInputMapper"/>, so the platform layer
/// never names a control — the keyboard/mouse mirror of how the gamepad transport hands up a neutral state.
/// </summary>
/// <param name="Kind">Which shape this event is.</param>
/// <param name="Key">The neutral key for a <see cref="WindowInputKind.Key"/> event; <see cref="KeyCode.None"/> otherwise.</param>
/// <param name="Character">The letter for a <see cref="KeyCode.Letter"/> event; <c>'\0'</c> otherwise.</param>
/// <param name="Text">The typed or pasted text for a <see cref="WindowInputKind.Text"/> event; <see langword="null"/> otherwise.</param>
/// <param name="Vector">The relative delta (<see cref="WindowInputKind.PointerMove"/>), absolute position (<see cref="WindowInputKind.PointerPosition"/>), or two-axis wheel notches (<see cref="WindowInputKind.PointerWheel"/>); <see cref="Vector2.Zero"/> otherwise.</param>
/// <param name="Phase">The transition the event represents: <see cref="CommandPhase.Started"/> for a key-down or pointer button-down, <see cref="CommandPhase.Completed"/> for a key-up or pointer button-up, <see cref="CommandPhase.Active"/> for a pointer move/position/wheel.</param>
/// <param name="Modifiers">The modifier keys held when the event fired; <see cref="WindowInputModifiers.None"/> unless a platform stamps it (today only the letter-key path — see <see cref="LetterDown"/>).</param>
/// <param name="DeviceId">The physical input device when the platform identifies it. The default value denotes
/// an aggregate source, including the shared Windows cursor; raw keyboard and relative mouse reports carry distinct ids.</param>
/// <param name="ButtonIndex">The zero-based button index for <see cref="WindowInputKind.PointerButton"/>, or -1
/// otherwise. The range is intentionally not capped at the conventional five buttons.</param>
/// <param name="Contact">The device kind of a <see cref="WindowInputKind.Contact"/>; the default value otherwise.</param>
/// <param name="ContactId">The contact's number for a <see cref="WindowInputKind.Contact"/>, from 1 to
/// <see cref="SurfaceContact.MaximumContacts"/> and stable while the contact is down; 0 otherwise.</param>
/// <param name="Pressure">The contact's pressure, 0 to 1, or <see cref="float.NaN"/> when the device reports none.</param>
/// <param name="Timestamp">When the window decoded a <see cref="WindowInputKind.Contact"/>, in
/// <see cref="System.Diagnostics.Stopwatch"/> ticks; 0 otherwise.</param>
public readonly record struct WindowInputEvent(
    WindowInputKind Kind,
    KeyCode Key = KeyCode.None,
    char Character = '\0',
    string? Text = null,
    Vector2 Vector = default,
    CommandPhase Phase = CommandPhase.Started,
    WindowInputModifiers Modifiers = WindowInputModifiers.None,
    InputDeviceId DeviceId = default,
    int ButtonIndex = -1,
    ContactDevice Contact = default,
    byte ContactId = 0,
    float Pressure = float.NaN,
    long Timestamp = 0L
) {
    /// <summary>A neutral touch or pen contact transition, numbered for its life.</summary>
    /// <param name="device">The device kind; <see cref="ContactDevice.Touch"/> or <see cref="ContactDevice.Pen"/>.</param>
    /// <param name="contactId">The contact's number, from 1 to <see cref="SurfaceContact.MaximumContacts"/>.</param>
    /// <param name="phase">The phase, as <see cref="WindowInputKind.Contact"/> describes.</param>
    /// <param name="position">The absolute client position, in pixels.</param>
    /// <param name="pressure">The pressure, 0 to 1, or <see cref="float.NaN"/> for none.</param>
    /// <param name="timestamp">The decode time, in <see cref="System.Diagnostics.Stopwatch"/> ticks.</param>
    /// <param name="deviceId">The digitizer's identity.</param>
    /// <returns>The event.</returns>
    public static WindowInputEvent ContactEvent(ContactDevice device, byte contactId, CommandPhase phase, Vector2 position, float pressure, long timestamp, InputDeviceId deviceId) {
        return new WindowInputEvent(
            Kind: WindowInputKind.Contact,
            Vector: position,
            Phase: phase,
            DeviceId: deviceId,
            Contact: device,
            ContactId: contactId,
            Pressure: pressure,
            Timestamp: timestamp
        );
    }
    /// <summary>A neutral OS-focus-lost notification.</summary>
    public static WindowInputEvent FocusLost() {
        return new WindowInputEvent(Kind: WindowInputKind.FocusLost);
    }
    /// <summary>A neutral OS-focus-gained notification.</summary>
    public static WindowInputEvent FocusGained() {
        return new WindowInputEvent(Kind: WindowInputKind.FocusGained);
    }
    /// <summary>A neutral pointer-left-the-client-area notification.</summary>
    public static WindowInputEvent PointerLeft() {
        return new WindowInputEvent(Kind: WindowInputKind.PointerLeft);
    }
    /// <summary>A neutral named-key press (<see cref="CommandPhase.Started"/>).</summary>
    public static WindowInputEvent KeyDown(KeyCode key, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.Key,
            Key: key,
            Phase: CommandPhase.Started,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral named-key release (<see cref="CommandPhase.Completed"/>).</summary>
    public static WindowInputEvent KeyUp(KeyCode key, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.Key,
            Key: key,
            Phase: CommandPhase.Completed,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral letter-key press.</summary>
    public static WindowInputEvent LetterDown(char character, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.Key,
            Key: KeyCode.Letter,
            Character: character,
            Phase: CommandPhase.Started,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral letter-key release.</summary>
    public static WindowInputEvent LetterUp(char character, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.Key,
            Key: KeyCode.Letter,
            Character: character,
            Phase: CommandPhase.Completed,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral absolute pointer position. Use the default device id for an aggregate system cursor.</summary>
    public static WindowInputEvent PointerAbsolute(Vector2 position, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.PointerPosition,
            Vector: position,
            Phase: CommandPhase.Active,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral pointer-button transition (0=left, 1=right, 2=middle, larger values are extra buttons), with the edge in <paramref name="phase"/>
    /// (<see cref="CommandPhase.Started"/> for down, <see cref="CommandPhase.Completed"/> for up — the same convention
    /// as <see cref="KeyDown"/>/<see cref="KeyUp"/>).</summary>
    public static WindowInputEvent PointerButton(int button, CommandPhase phase, InputDeviceId deviceId = default) {
        ArgumentOutOfRangeException.ThrowIfNegative(button);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            value: button,
            other: ushort.MaxValue
        );

        return new WindowInputEvent(
            Kind: WindowInputKind.PointerButton,
            Phase: phase,
            DeviceId: deviceId,
            ButtonIndex: button
        );
    }
    /// <summary>A neutral relative pointer delta (the frame's summed motion), attributed to the physical pointer
    /// device that produced it.</summary>
    public static WindowInputEvent PointerDelta(Vector2 delta, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.PointerMove,
            Vector: delta,
            Phase: CommandPhase.Active,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral pointer wheel rotation, in notches (positive away from the user).</summary>
    public static WindowInputEvent PointerWheel(float notches, InputDeviceId deviceId = default) {
        return PointerWheel(
            notches: new Vector2(
                x: 0f,
                y: notches
            ),
            deviceId: deviceId
        );
    }
    /// <summary>A neutral two-axis pointer wheel rotation, in notches (positive X is right; positive Y is away).</summary>
    public static WindowInputEvent PointerWheel(Vector2 notches, InputDeviceId deviceId = default) {
        return new WindowInputEvent(
            Kind: WindowInputKind.PointerWheel,
            Vector: notches,
            Phase: CommandPhase.Active,
            DeviceId: deviceId
        );
    }
    /// <summary>A neutral typed-text event.</summary>
    public static WindowInputEvent TypedText(string text, InputDeviceId deviceId = default) {
        ArgumentNullException.ThrowIfNull(text);

        return new WindowInputEvent(
            Kind: WindowInputKind.Text,
            Text: text,
            DeviceId: deviceId
        );
    }
}
