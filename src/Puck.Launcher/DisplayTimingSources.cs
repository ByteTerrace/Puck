using Puck.Abstractions.Pacing;

namespace Puck.Launcher;

/// <summary>
/// The display timing a window's pacing reads, from the two places that can know it: the window, which can read
/// its monitor's signal (Windows and X11 desktops) and variable-refresh range (Windows), and the presenter, which reads the cadence its presentation engine
/// shows frames at (Gamescope's refresh cycle on a Steam Deck, where the window protocols carry no rate). The window's
/// signal is taken when it knows one, else the presenter's; the window's variable-refresh facts stand either way, since a
/// presenter's cadence says nothing of them. Either source may be absent.
/// </summary>
/// <param name="window">The window's own timing, or <see langword="null"/>.</param>
/// <param name="presenter">The presenter's, or <see langword="null"/>.</param>
public sealed class DisplayTimingSources(IDisplayTimingInfo? window, IDisplayTimingInfo? presenter) : IDisplayTimingInfo {
    /// <summary>Returns the timing a window and a presenter offer together, or <see langword="null"/> when neither
    /// offers any.</summary>
    /// <param name="window">The window, read when it reports display timing.</param>
    /// <param name="presenter">The presenter, read when it reports display timing.</param>
    /// <returns>The sources, or <see langword="null"/>.</returns>
    public static IDisplayTimingInfo? Of(object? window, object? presenter) => (((window as IDisplayTimingInfo) is null) && ((presenter as IDisplayTimingInfo) is null))
        ? null
        : new DisplayTimingSources(presenter: (presenter as IDisplayTimingInfo), window: (window as IDisplayTimingInfo));

    /// <inheritdoc/>
    /// <remarks>Moves whenever either source's does: each only grows, so their sum does.</remarks>
    public ulong DisplayConfigurationVersion => unchecked((window?.DisplayConfigurationVersion ?? 0UL) + (presenter?.DisplayConfigurationVersion ?? 0UL));

    /// <inheritdoc/>
    public DisplayTimingSnapshot QueryDisplayTiming() {
        var own = (window?.QueryDisplayTiming() ?? DisplayTimingSnapshot.Unknown);

        if (own.Signal.IsKnown || (presenter is null)) {
            return own;
        }

        return (own with { Signal = presenter.QueryDisplayTiming().Signal });
    }
}
