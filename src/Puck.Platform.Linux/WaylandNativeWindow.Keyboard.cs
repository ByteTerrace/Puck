using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Input;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

// The seat's wl_keyboard: the compositor's xkb keymap, named keys and letters, typed text through the keymap and the
// locale's Compose table, the repeat Wayland leaves to its clients, and keyboard focus.
internal sealed unsafe partial class WaylandNativeWindow {
    private const uint WlKeyboardKeymapFormatXkbV1 = 1;
    private const uint WlKeyboardKeyPressed = 1;
    private const uint NoRepeatKey = uint.MaxValue;
    // A repeat that falls this many intervals behind (a stalled pump) resumes from now rather than bursting.
    private const int MaximumRepeatsPerPoll = 4;
    // xkb's keysyms for the Latin letters a to z are their ASCII codes; 0x20 to 0x7E are the printable ASCII keysyms.
    private const uint KeysymLowerA = 0x61;
    private const uint KeysymLowerZ = 0x7A;
    private const uint KeysymPrintableFirst = 0x20;
    private const uint KeysymPrintableLast = 0x7E;

    // The text of each printable ASCII character, so a keystroke's text allocates nothing.
    private static readonly string[] AsciiText = BuildAsciiText();

    private nint m_keyboard;
    private bool m_keyboardFocused;
    private nint m_xkbContext;
    private nint m_xkbKeymap;
    private nint m_xkbState;
    private nint m_composeTable;
    private nint m_composeState;
    private uint m_modControl = Xkb.ModInvalid;
    private uint m_modShift = Xkb.ModInvalid;
    private uint m_modAlt = Xkb.ModInvalid;
    private uint m_modSuper = Xkb.ModInvalid;
    // wl_keyboard.repeat_info: characters per second (0 turns repeat off) and the delay before the first repeat, in
    // milliseconds. The defaults stand until the compositor sends its own.
    private int m_repeatRate = 25;
    private int m_repeatDelay = 600;
    private uint m_repeatKey = NoRepeatKey;
    private long m_repeatDeadline;

    private static string[] BuildAsciiText() {
        var text = new string[KeysymPrintableLast + 1];

        for (var character = KeysymPrintableFirst; (character <= KeysymPrintableLast); character++) {
            text[character] = ((char)character).ToString();
        }

        return text;
    }

    private void ApplyKeyboardCapability(bool present) {
        if (present && (m_keyboard == 0) && (m_seat != 0)) {
            m_keyboard = WaylandClient.GetKeyboard(seat: m_seat);
            AddListener(listener: KeyboardListener, proxy: m_keyboard);
        } else if (!present && (m_keyboard != 0)) {
            // The keyboard went away: a key it held never reports its release, so the window loses focus as at a leave.
            if (m_keyboardFocused) {
                LeaveKeyboard();
            }

            WaylandClient.ReleaseKeyboard(keyboard: m_keyboard);
            m_keyboard = 0;
            ReleaseKeymap();
        }
    }
    // The time between repeats, in Stopwatch ticks.
    private long KeyRepeatInterval => (Stopwatch.Frequency / m_repeatRate);

    // Emits a key's transition and, for a press, its text; a repeat is a press again.
    private void EmitKey(uint code, bool isDown) {
        if (TryKeyOf(code: code, key: out var key, letter: out var letter)) {
            m_pendingInput.Enqueue(item: EvdevInput.KeyEvent(
                isDown: isDown,
                key: key,
                letter: letter,
                modifiers: (isDown ? CurrentModifiers() : WindowInputModifiers.None)
            ));
        }

        if (isDown) {
            EmitText(code: code);
        }
    }
    private void EmitText(uint code) {
        if (m_xkbState == 0) {
            return;
        }

        var xkbKey = (code + EvdevInput.X11KeycodeOffset);
        const int Capacity = 64;
        var buffer = stackalloc byte[Capacity];
        int written;

        if (m_composeState != 0) {
            var keysym = Xkb.xkb_state_key_get_one_sym(key: xkbKey, state: m_xkbState);

            _ = Xkb.xkb_compose_state_feed(keysym: keysym, state: m_composeState);

            switch (Xkb.xkb_compose_state_get_status(state: m_composeState)) {
                case Xkb.ComposeComposing:
                    return;
                case Xkb.ComposeCancelled:
                    Xkb.xkb_compose_state_reset(state: m_composeState);
                    return;
                case Xkb.ComposeComposed:
                    written = Xkb.xkb_compose_state_get_utf8(buffer: buffer, size: Capacity, state: m_composeState);
                    Xkb.xkb_compose_state_reset(state: m_composeState);
                    EnqueueText(utf8: new ReadOnlySpan<byte>(pointer: buffer, length: Math.Clamp(value: written, min: 0, max: (Capacity - 1))));
                    return;
                default:
                    break;
            }
        }

        // Like snprintf, the result is the full length, which a truncated write exceeds.
        written = Xkb.xkb_state_key_get_utf8(buffer: buffer, key: xkbKey, size: Capacity, state: m_xkbState);
        EnqueueText(utf8: new ReadOnlySpan<byte>(pointer: buffer, length: Math.Clamp(value: written, min: 0, max: (Capacity - 1))));
    }
    // Enqueues printable text; a control character (Escape, Backspace, a Control chord's code) is a key, not text, as
    // Win32's typed text filters it.
    private void EnqueueText(ReadOnlySpan<byte> utf8) {
        if (utf8.IsEmpty) {
            return;
        }

        string text;

        if ((utf8.Length == 1) && (utf8[0] < AsciiText.Length)) {
            if (AsciiText[utf8[0]] is not { } ascii) {
                return;
            }

            text = ascii;
        } else {
            text = Encoding.UTF8.GetString(bytes: utf8);

            if (char.IsControl(c: text[0])) {
                return;
            }
        }

        m_pendingInput.Enqueue(item: WindowInputEvent.TypedText(deviceId: EvdevInput.CollapsedKeyboardDevice, text: text));
    }
    private WindowInputModifiers CurrentModifiers() {
        if (m_xkbState == 0) {
            return WindowInputModifiers.None;
        }

        var modifiers = WindowInputModifiers.None;

        if (IsModifierActive(index: m_modControl)) {
            modifiers |= WindowInputModifiers.Control;
        }
        if (IsModifierActive(index: m_modShift)) {
            modifiers |= WindowInputModifiers.Shift;
        }
        if (IsModifierActive(index: m_modAlt)) {
            modifiers |= WindowInputModifiers.Alt;
        }
        if (IsModifierActive(index: m_modSuper)) {
            modifiers |= WindowInputModifiers.Super;
        }

        return modifiers;
    }
    private bool IsModifierActive(uint index) =>
        ((index != Xkb.ModInvalid) && (Xkb.xkb_state_mod_index_is_active(index: index, state: m_xkbState, type: Xkb.StateModsEffective) > 0));
    // The key an evdev code names, with its letter taken from the keymap's layout as Win32's virtual keys take theirs: a
    // key whose unshifted symbol is a Latin letter is that letter, one whose symbol is ASCII punctuation is no letter, and
    // a key of a non-Latin layout keeps its US-layout letter, as a Windows virtual key does.
    private bool TryKeyOf(uint code, out KeyCode key, out char letter) {
        var named = EvdevInput.TryKeyOf(code: code, key: out key, letter: out letter);

        if (m_xkbKeymap == 0) {
            return named;
        }

        var xkbKey = (code + EvdevInput.X11KeycodeOffset);
        uint* symbols;
        var layout = Xkb.xkb_state_key_get_layout(key: xkbKey, state: m_xkbState);

        if (Xkb.xkb_keymap_key_get_syms_by_level(key: xkbKey, keymap: m_xkbKeymap, layout: layout, level: 0, syms: &symbols) != 1) {
            return named;
        }

        var symbol = symbols[0];

        if (symbol is >= KeysymLowerA and <= KeysymLowerZ) {
            key = KeyCode.Letter;
            letter = (char)symbol;
            return true;
        }

        if ((key == KeyCode.Letter) && (symbol is >= KeysymPrintableFirst and <= KeysymPrintableLast)) {
            key = KeyCode.None;
            letter = '\0';
            return false;
        }

        return named;
    }
    private void LeaveKeyboard() {
        m_keyboardFocused = false;
        m_repeatKey = NoRepeatKey;

        if (m_composeState != 0) {
            Xkb.xkb_compose_state_reset(state: m_composeState);
        }

        // The X11 and Win32 windows' focus loss: a key, button or contact held now may release where this window never
        // hears it, so each ends here and FocusLost releases every held command.
        EndPointerLock();
        CancelPointerButtons();
        _ = m_pendingInput.CancelContacts();
        m_pendingInput.Enqueue(item: WindowInputEvent.FocusLost());
    }
    private void OnKeyboardKey(uint code, uint state) {
        if (state == WlKeyboardKeyPressed) {
            EmitKey(code: code, isDown: true);

            var repeats = (m_xkbKeymap != 0) && (Xkb.xkb_keymap_key_repeats(key: (code + EvdevInput.X11KeycodeOffset), keymap: m_xkbKeymap) != 0);

            if (repeats && (m_repeatRate > 0)) {
                m_repeatKey = code;
                m_repeatDeadline = (Stopwatch.GetTimestamp() + ((Stopwatch.Frequency * m_repeatDelay) / 1000));
            }

            return;
        }

        if (code == m_repeatKey) {
            m_repeatKey = NoRepeatKey;
        }

        EmitKey(code: code, isDown: false);
    }
    // Loads the compositor's keymap: an xkb_v1 keymap, a NUL-terminated string of size bytes read through the file
    // descriptor, which this window owns and closes.
    private void OnKeyboardKeymap(uint format, int descriptor, uint size) {
        try {
            if ((format != WlKeyboardKeymapFormatXkbV1) || (size == 0)) {
                return;
            }

            var mapping = Libc.mmap(address: 0, descriptor: descriptor, flags: Libc.MapPrivate, length: size, offset: 0, protection: Libc.ProtectRead);

            if (mapping == Libc.MapFailed) {
                return;
            }

            try {
                EnsureKeyboardContext();

                var keymap = (m_xkbContext == 0)
                    ? 0
                    : Xkb.xkb_keymap_new_from_string(context: m_xkbContext, flags: 0, format: Xkb.KeymapFormatTextV1, text: (byte*)mapping);

                if (keymap == 0) {
                    return;
                }

                ReleaseKeymap();
                m_xkbKeymap = keymap;
                m_xkbState = Xkb.xkb_state_new(keymap: keymap);
                m_modControl = Xkb.xkb_keymap_mod_get_index(keymap: keymap, name: "Control");
                m_modShift = Xkb.xkb_keymap_mod_get_index(keymap: keymap, name: "Shift");
                m_modAlt = Xkb.xkb_keymap_mod_get_index(keymap: keymap, name: "Mod1");
                m_modSuper = Xkb.xkb_keymap_mod_get_index(keymap: keymap, name: "Mod4");
            } finally {
                _ = Libc.munmap(address: mapping, length: size);
            }
        } finally {
            _ = Libc.Close(descriptor: descriptor);
        }
    }
    private void OnKeyboardModifiers(uint depressed, uint latched, uint locked, uint group) {
        if (m_xkbState != 0) {
            _ = Xkb.xkb_state_update_mask(depressedLayout: 0, depressedMods: depressed, latchedLayout: 0, latchedMods: latched, lockedLayout: group, lockedMods: locked, state: m_xkbState);
        }
    }
    private void OnKeyboardRepeatInfo(int rate, int delay) {
        m_repeatRate = Math.Max(val1: rate, val2: 0);
        m_repeatDelay = Math.Max(val1: delay, val2: 0);

        if (m_repeatRate == 0) {
            m_repeatKey = NoRepeatKey;
        }
    }
    // The xkb context and the locale's Compose table live as long as the window; a keymap is replaced as the compositor
    // sends a new one.
    private void EnsureKeyboardContext() {
        if (m_xkbContext != 0) {
            return;
        }

        m_xkbContext = Xkb.xkb_context_new(flags: 0);

        if (m_xkbContext == 0) {
            return;
        }

        // The Compose sequences (dead keys among them) of the process's culture, which .NET reads from the session's
        // locale, named as a POSIX locale (en-US is en_US.UTF-8). The invariant culture takes the C locale, which
        // libxkbcommon resolves to en_US.UTF-8's table.
        var culture = CultureInfo.CurrentCulture.Name;
        var locale = (culture.Length == 0)
            ? "C"
            : $"{culture.Replace(oldChar: '-', newChar: '_')}.UTF-8";

        m_composeTable = Xkb.xkb_compose_table_new_from_locale(context: m_xkbContext, flags: 0, locale: locale);

        if (m_composeTable != 0) {
            m_composeState = Xkb.xkb_compose_state_new(flags: 0, table: m_composeTable);
        }
    }
    private void ReleaseKeymap() {
        m_repeatKey = NoRepeatKey;

        if (m_xkbState != 0) {
            Xkb.xkb_state_unref(state: m_xkbState);
            m_xkbState = 0;
        }

        if (m_xkbKeymap != 0) {
            Xkb.xkb_keymap_unref(keymap: m_xkbKeymap);
            m_xkbKeymap = 0;
        }
    }
    private void ReleaseKeyboardContext() {
        ReleaseKeymap();

        if (m_composeState != 0) {
            Xkb.xkb_compose_state_unref(state: m_composeState);
            m_composeState = 0;
        }

        if (m_composeTable != 0) {
            Xkb.xkb_compose_table_unref(table: m_composeTable);
            m_composeTable = 0;
        }

        if (m_xkbContext != 0) {
            Xkb.xkb_context_unref(context: m_xkbContext);
            m_xkbContext = 0;
        }
    }
    // Synthesizes the held key's repeats that have come due: each is another press with its text, as an X11 or Win32
    // window receives the OS's repeats.
    private void RepeatHeldKey() {
        if ((m_repeatKey == NoRepeatKey) || (m_repeatRate <= 0)) {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var interval = KeyRepeatInterval;

        for (var count = 0; (m_repeatDeadline <= now); count++) {
            if (count == MaximumRepeatsPerPoll) {
                m_repeatDeadline = (now + interval);
                return;
            }

            EmitKey(code: m_repeatKey, isDown: true);
            m_repeatDeadline += interval;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardKeymap(nint data, nint keyboard, uint format, int descriptor, uint size) {
        if (FromData(data: data) is { } window) {
            window.OnKeyboardKeymap(descriptor: descriptor, format: format, size: size);
        } else {
            _ = Libc.Close(descriptor: descriptor);
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardEnter(nint data, nint keyboard, uint serial, nint surface, nint keys) {
        // The keys already down at enter went down elsewhere, so none is reported as pressed here, as on X11 and Win32.
        if (FromData(data: data) is { } window) {
            window.m_keyboardFocused = true;
            window.m_pendingInput.Enqueue(item: WindowInputEvent.FocusGained());
        }
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardLeave(nint data, nint keyboard, uint serial, nint surface) {
        FromData(data: data)?.LeaveKeyboard();
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardKey(nint data, nint keyboard, uint serial, uint time, uint key, uint state) {
        FromData(data: data)?.OnKeyboardKey(code: key, state: state);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardModifiers(nint data, nint keyboard, uint serial, uint depressed, uint latched, uint locked, uint group) {
        FromData(data: data)?.OnKeyboardModifiers(depressed: depressed, group: group, latched: latched, locked: locked);
    }
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void KeyboardRepeatInfo(nint data, nint keyboard, int rate, int delay) {
        FromData(data: data)?.OnKeyboardRepeatInfo(delay: delay, rate: rate);
    }
}
