namespace Puck.Platform.Linux;

/// <summary>
/// The size a Linux window opens at, which its display decides beside the size the host asks for. Under Gamescope (a
/// Steam Deck's Gaming Mode, or any session it composes) the compositor shows one game across the screen Steam chose its
/// resolution for, and scales a window of any other size to fit inside it with bars beside it, so the window takes the
/// screen's size and asks to be fullscreen: a world that asks for 1280x900, a desktop window, fills the Deck's 1280x800.
/// A window asked to start fullscreen does the same anywhere; any other keeps the size asked for, within its screen.
/// </summary>
public static class LinuxWindowExtent {
    /// <summary>Returns whether the environment names a Gamescope session: <c>XDG_CURRENT_DESKTOP</c> lists
    /// <c>gamescope</c>, or <c>GAMESCOPE_WAYLAND_DISPLAY</c> is set, as Gamescope sets both for what it runs.</summary>
    /// <param name="environment">Reads an environment variable, <see langword="null"/> when unset.</param>
    /// <returns><see langword="true"/> under Gamescope.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> is <see langword="null"/>.</exception>
    public static bool InGamescope(Func<string, string?> environment) {
        ArgumentNullException.ThrowIfNull(argument: environment);

        return (
            !string.IsNullOrEmpty(value: environment(arg: "GAMESCOPE_WAYLAND_DISPLAY")) ||
            (environment(arg: "XDG_CURRENT_DESKTOP") ?? string.Empty).Split(separator: ':').Contains(value: "gamescope", comparer: StringComparer.OrdinalIgnoreCase)
        );
    }
    /// <summary>Returns the size a window opens at on a screen: the screen's when it fills it, else the size asked for,
    /// each side no larger than the screen's. A screen that reports no size leaves the size asked for.</summary>
    /// <param name="width">The width asked for, in pixels.</param>
    /// <param name="height">The height asked for, in pixels.</param>
    /// <param name="screenWidth">The screen's width, in pixels, or zero when unknown.</param>
    /// <param name="screenHeight">The screen's height, in pixels, or zero when unknown.</param>
    /// <param name="fills">Whether the window fills its screen: it starts fullscreen, or Gamescope composes it.</param>
    /// <returns>The size.</returns>
    public static (uint Width, uint Height) Fit(uint width, uint height, uint screenWidth, uint screenHeight, bool fills) {
        if ((screenWidth == 0U) || (screenHeight == 0U)) {
            return (width, height);
        }

        return (fills
            ? (screenWidth, screenHeight)
            : (Math.Min(val1: width, val2: screenWidth), Math.Min(val1: height, val2: screenHeight)));
    }
}
