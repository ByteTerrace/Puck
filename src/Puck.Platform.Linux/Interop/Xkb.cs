using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

/// <summary>The libxkbcommon entry points the Wayland window uses to read a compositor's keymap: keymap and state
/// objects, typed text, key repeat, modifiers and Compose sequences.</summary>
/// <remarks>Declarations follow <c>xkbcommon/xkbcommon.h</c> and <c>xkbcommon/xkbcommon-compose.h</c>; keycodes are
/// XKB keycodes, an evdev code plus 8. This code only runs on Linux; the declarations compile everywhere.</remarks>
internal static unsafe partial class Xkb {
    private const string Library = "libxkbcommon.so.0";

    /// <summary>The <c>XKB_KEYMAP_FORMAT_TEXT_V1</c> keymap format, which <c>wl_keyboard</c>'s <c>xkb_v1</c> keymaps
    /// use.</summary>
    public const int KeymapFormatTextV1 = 1;
    /// <summary>The <c>XKB_STATE_MODS_EFFECTIVE</c> state component.</summary>
    public const int StateModsEffective = (1 << 3);
    /// <summary>The <c>XKB_MOD_INVALID</c> modifier index a keymap without the named modifier returns.</summary>
    public const uint ModInvalid = 0xFFFFFFFF;
    /// <summary>The <c>XKB_COMPOSE_COMPOSING</c> status: a sequence has started and is not finished.</summary>
    public const int ComposeComposing = 1;
    /// <summary>The <c>XKB_COMPOSE_COMPOSED</c> status: a sequence finished with a result.</summary>
    public const int ComposeComposed = 2;
    /// <summary>The <c>XKB_COMPOSE_CANCELLED</c> status: the last keysym broke a sequence.</summary>
    public const int ComposeCancelled = 3;

    [LibraryImport(Library)]
    public static partial nint xkb_context_new(int flags);
    [LibraryImport(Library)]
    public static partial void xkb_context_unref(nint context);
    [LibraryImport(Library)]
    public static partial nint xkb_keymap_new_from_string(nint context, byte* text, int format, int flags);
    [LibraryImport(Library)]
    public static partial void xkb_keymap_unref(nint keymap);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial uint xkb_keymap_mod_get_index(nint keymap, string name);
    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_repeats(nint keymap, uint key);
    [LibraryImport(Library)]
    public static partial int xkb_keymap_key_get_syms_by_level(nint keymap, uint key, uint layout, uint level, uint** syms);
    [LibraryImport(Library)]
    public static partial nint xkb_state_new(nint keymap);
    [LibraryImport(Library)]
    public static partial void xkb_state_unref(nint state);
    [LibraryImport(Library)]
    public static partial int xkb_state_update_mask(nint state, uint depressedMods, uint latchedMods, uint lockedMods, uint depressedLayout, uint latchedLayout, uint lockedLayout);
    [LibraryImport(Library)]
    public static partial int xkb_state_key_get_utf8(nint state, uint key, byte* buffer, nuint size);
    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_one_sym(nint state, uint key);
    [LibraryImport(Library)]
    public static partial uint xkb_state_key_get_layout(nint state, uint key);
    [LibraryImport(Library)]
    public static partial int xkb_state_mod_index_is_active(nint state, uint index, int type);
    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    public static partial nint xkb_compose_table_new_from_locale(nint context, string locale, int flags);
    [LibraryImport(Library)]
    public static partial void xkb_compose_table_unref(nint table);
    [LibraryImport(Library)]
    public static partial nint xkb_compose_state_new(nint table, int flags);
    [LibraryImport(Library)]
    public static partial void xkb_compose_state_unref(nint state);
    [LibraryImport(Library)]
    public static partial int xkb_compose_state_feed(nint state, uint keysym);
    [LibraryImport(Library)]
    public static partial void xkb_compose_state_reset(nint state);
    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_status(nint state);
    [LibraryImport(Library)]
    public static partial int xkb_compose_state_get_utf8(nint state, byte* buffer, nuint size);
}
