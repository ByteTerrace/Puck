using Puck.Commands;
using Puck.Input;

namespace Puck.Platform.Linux;

/// <summary>The one table between Linux evdev input codes (<c>linux/input-event-codes.h</c>) and Puck's neutral keys and
/// pointer buttons, read by both Linux windows: a Wayland <c>wl_keyboard</c> and <c>wl_pointer</c> report evdev codes
/// directly, and an X11 keycode is the evdev code plus <see cref="X11KeycodeOffset"/>. It also holds the device ids the
/// two windows report keyboard and mouse input under.</summary>
internal static class EvdevInput {
    /// <summary>The offset of an X11 keycode from the evdev code of the same key: the X server's evdev driver adds it, so
    /// the lowest evdev code lands on X11's lowest legal keycode.</summary>
    public const uint X11KeycodeOffset = 8;

    /// <summary>The keyboard device id. Neither window can tell one physical keyboard from another (X11 events carry no
    /// device, and a Wayland seat merges its keyboards into one <c>wl_keyboard</c>), so every keyboard collapses onto
    /// it.</summary>
    public static readonly InputDeviceId CollapsedKeyboardDevice = InputDeviceId.FromKey(key: "keyboard");
    /// <summary>The mouse device id, collapsed for the same reason as <see cref="CollapsedKeyboardDevice"/>.</summary>
    public static readonly InputDeviceId CollapsedMouseDevice = InputDeviceId.FromKey(key: "mouse");

    // Indexed by evdev code, KEY_ESC (1) through KEY_RIGHTMETA (126). A letter key's entry is KeyCode.Letter, with its
    // US-layout letter at the same index of LetterByCode; KeyCode.None marks a code no named key or letter owns.
    private static readonly KeyCode[] KeyByCode = BuildKeys(letters: out LetterByCode);
    private static readonly char[] LetterByCode;

    /// <summary>Reads the named key or letter an evdev key code names, at its US-layout position. A window with a live
    /// keymap reads the letter from the layout instead (see <see cref="WaylandNativeWindow"/>), so a letter's identity
    /// here is the fallback for a code whose layout gives no Latin letter.</summary>
    /// <param name="code">The evdev key code.</param>
    /// <param name="key">The key when this returns <see langword="true"/>: <see cref="KeyCode.Letter"/> for a letter key,
    /// or the named key; <see cref="KeyCode.None"/> otherwise.</param>
    /// <param name="letter">The lowercase letter, <c>a</c> to <c>z</c>, when <paramref name="key"/> is
    /// <see cref="KeyCode.Letter"/>; <c>'\0'</c> otherwise.</param>
    /// <returns><see langword="true"/> when the code names a key or a letter.</returns>
    public static bool TryKeyOf(uint code, out KeyCode key, out char letter) {
        if (code >= (uint)KeyByCode.Length) {
            key = KeyCode.None;
            letter = '\0';
            return false;
        }

        key = KeyByCode[code];
        letter = LetterByCode[code];

        return (key != KeyCode.None);
    }
    /// <summary>Creates the window event of a key transition: a letter event for <see cref="KeyCode.Letter"/>, stamped
    /// with the modifiers held when it goes down as Win32's letters are, or a named key's event otherwise.</summary>
    /// <param name="key">The key, as <see cref="TryKeyOf"/> reads it.</param>
    /// <param name="letter">The letter of a <see cref="KeyCode.Letter"/> key.</param>
    /// <param name="isDown">Whether the key went down; a repeat is another down.</param>
    /// <param name="modifiers">The modifiers held, stamped on a letter's down only.</param>
    /// <returns>The event.</returns>
    public static WindowInputEvent KeyEvent(KeyCode key, char letter, bool isDown, WindowInputModifiers modifiers) {
        if (key == KeyCode.Letter) {
            return isDown
                ? (WindowInputEvent.LetterDown(character: letter, deviceId: CollapsedKeyboardDevice) with { Modifiers = modifiers })
                : WindowInputEvent.LetterUp(character: letter, deviceId: CollapsedKeyboardDevice);
        }

        return isDown
            ? WindowInputEvent.KeyDown(deviceId: CollapsedKeyboardDevice, key: key)
            : WindowInputEvent.KeyUp(deviceId: CollapsedKeyboardDevice, key: key);
    }
    /// <summary>Reads the neutral pointer button an evdev button code names: <c>BTN_LEFT</c>, <c>BTN_RIGHT</c> and
    /// <c>BTN_MIDDLE</c> are 0, 1 and 2, and <c>BTN_SIDE</c> (back), <c>BTN_EXTRA</c> (forward) and the codes after
    /// them continue from 3, matching Win32's <c>XBUTTON1</c> and <c>XBUTTON2</c> and X11's buttons 8 and 9.</summary>
    /// <param name="code">The evdev button code.</param>
    /// <param name="button">The zero-based button index when this returns <see langword="true"/>; -1 otherwise.</param>
    /// <returns><see langword="true"/> when the code is a mouse button.</returns>
    public static bool TryButtonOf(uint code, out int button) {
        // BTN_LEFT (0x110) to BTN_TASK (0x117), contiguous in the order the neutral indices take.
        const uint ButtonLeft = 0x110;
        const uint ButtonTask = 0x117;

        button = (code is >= ButtonLeft and <= ButtonTask)
            ? ((int)(code - ButtonLeft))
            : -1;

        return (button >= 0);
    }

    private static KeyCode[] BuildKeys(out char[] letters) {
        // Codes from linux/input-event-codes.h. The US-layout letter rows: KEY_Q (16) to KEY_P (25), KEY_A (30) to
        // KEY_L (38) and KEY_Z (44) to KEY_M (50).
        ReadOnlySpan<(int Code, KeyCode Key)> named = [
            (1, KeyCode.Escape),
            (2, KeyCode.Digit1), (3, KeyCode.Digit2), (4, KeyCode.Digit3), (5, KeyCode.Digit4), (6, KeyCode.Digit5),
            (7, KeyCode.Digit6), (8, KeyCode.Digit7), (9, KeyCode.Digit8), (10, KeyCode.Digit9), (11, KeyCode.Digit0),
            (12, KeyCode.Minus),
            (13, KeyCode.Equals),
            (14, KeyCode.Backspace),
            (15, KeyCode.Tab),
            (28, KeyCode.Enter),
            (29, KeyCode.ControlLeft),
            (41, KeyCode.Backtick),
            (42, KeyCode.ShiftLeft),
            (54, KeyCode.ShiftRight),
            (56, KeyCode.AltLeft),
            (57, KeyCode.Space),
            (59, KeyCode.F1), (60, KeyCode.F2), (61, KeyCode.F3), (62, KeyCode.F4), (63, KeyCode.F5),
            (64, KeyCode.F6), (65, KeyCode.F7), (66, KeyCode.F8), (67, KeyCode.F9), (68, KeyCode.F10),
            (71, KeyCode.Numpad7), (72, KeyCode.Numpad8), (73, KeyCode.Numpad9),
            (74, KeyCode.NumpadSubtract),
            (75, KeyCode.Numpad4), (76, KeyCode.Numpad5), (77, KeyCode.Numpad6),
            (78, KeyCode.NumpadAdd),
            (79, KeyCode.Numpad1), (80, KeyCode.Numpad2), (81, KeyCode.Numpad3), (82, KeyCode.Numpad0),
            (87, KeyCode.F11),
            (88, KeyCode.F12),
            (97, KeyCode.ControlRight),
            (100, KeyCode.AltRight),
            (103, KeyCode.ArrowUp),
            (105, KeyCode.ArrowLeft),
            (106, KeyCode.ArrowRight),
            (108, KeyCode.ArrowDown),
            (125, KeyCode.SuperLeft),
            (126, KeyCode.SuperRight),
        ];
        ReadOnlySpan<(int First, string Row)> letterRows = [
            (16, "qwertyuiop"),
            (30, "asdfghjkl"),
            (44, "zxcvbnm"),
        ];
        var keys = new KeyCode[127];

        letters = new char[keys.Length];

        foreach (var (code, key) in named) {
            keys[code] = key;
        }

        foreach (var (first, row) in letterRows) {
            for (var index = 0; (index < row.Length); index++) {
                keys[first + index] = KeyCode.Letter;
                letters[first + index] = row[index];
            }
        }

        return keys;
    }
}
