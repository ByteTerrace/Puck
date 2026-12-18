namespace Puck.Abstractions.Windowing;

/// <summary>
/// The window-creation preferences a host registers (via the options pattern) for <see cref="INativeWindowFactory"/>
/// to consume: mode, display kind, extent, title, and the best-effort presentation flags. Values are validated at
/// startup — the title must be non-blank, the extent non-zero and at most <see cref="int.MaxValue"/>, and the mode
/// supported for the resolved display kind.
/// </summary>
public sealed class NativeWindowOptions {
    /// <summary>Client width of a restored window with no requested size.</summary>
    public const int DefaultWidth = 800;
    /// <summary>Client height of a restored window with no requested size.</summary>
    public const int DefaultHeight = 600;
    /// <summary>Whether the window manager sizes the visible window to the display's work area on show.
    /// Fullscreen takes precedence.</summary>
    public bool StartMaximized { get; set; }
    /// <summary>The requested windowing system. Defaults to <see cref="NativeDisplayKind.Auto"/>, which resolves to
    /// the platform's detected kind; set a concrete kind to pin it (required for <see cref="NativeDisplayKind.Vi"/>,
    /// which is never auto-detected).</summary>
    public NativeDisplayKind DisplayKind { get; set; } = NativeDisplayKind.Auto;
    /// <summary>The initial window height, in pixels. Defaults to 600.</summary>
    public uint Height { get; set; } = DefaultHeight;
    /// <summary>Whether a real platform window or a headless stand-in is created. Defaults to
    /// <see cref="NativeWindowMode.Headless"/>.</summary>
    public NativeWindowMode Mode { get; set; } = NativeWindowMode.Headless;
    /// <summary>The window title. Must be non-blank. Defaults to <c>"Puck"</c>.</summary>
    public string Title { get; set; } = "Puck";
    /// <summary>The initial window width, in pixels. Defaults to 800.</summary>
    public uint Width { get; set; } = DefaultWidth;

    /// <summary>Whether to hide the mouse cursor while it is over the window, except where the host asks for the system
    /// arrow (<see cref="INativeWindowCursor.ShowsSystemCursor"/>). Best-effort: the Win32 and Wayland backends honor it.
    /// Defaults to <see langword="false"/>.</summary>
    public bool HideMouseCursor { get; set; }
    /// <summary>The icon file the window and its taskbar button wear — absolute, or relative to the application base
    /// directory. A host authoring its own branding roots the path itself before it reaches here. When
    /// <see langword="null"/>, or when the file is missing or unreadable, the window wears the host executable's own
    /// icon resource. Best-effort: only the Win32 backend honors it today. Defaults to
    /// <see langword="null"/>.</summary>
    public string? IconPath { get; set; }
    /// <summary>Whether the window enters borderless fullscreen when first shown. Best-effort: the Win32 backend honors it
    /// (Alt+Enter toggles it thereafter), and Linux asks for fullscreen. X11 opens at its screen's size and asks its window manager for
    /// fullscreen, as it does under Gamescope whatever this reads. Defaults to <see langword="false"/>.</summary>
    public bool StartFullscreen { get; set; }
}
