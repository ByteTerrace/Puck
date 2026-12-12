namespace Puck.Launcher;

/// <summary>Startup options parsed from the command line that steer the terminal itself (as opposed to the
/// window surface, which <see cref="Puck.Abstractions.Windowing.NativeWindowOptions"/> carries).</summary>
public sealed class LauncherOptions {
    /// <summary>Gets the wall-clock duration after which the terminal auto-exits (for headless or scripted
    /// runs), or <see langword="null"/> to run until closed.</summary>
    public TimeSpan? ExitAfter { get; init; }
    /// <summary>Gets a value indicating whether the genlock phase-aligner is enabled. Defaults to enabled.</summary>
    public bool GenlockEnabled { get; init; } = true;
    /// <summary>Gets a value indicating whether to periodically log the measured present interval / genlock phase
    /// error. Off by default so a shipped run is not noisy.</summary>
    public bool LogPresentTiming { get; init; }
    /// <summary>Gets a value indicating whether the headless host advances one fixed simulation step per loop
    /// without waiting for wall clock. Intended for authored schedules and other offline runs whose inputs are
    /// already pinned to simulation ticks.</summary>
    public bool Unpaced { get; init; }
    /// <summary>Gets whether the window boots able to present unbounded, with no present timer and no refresh wait
    /// (<see cref="PresentPacingControl.UnboundedCapable"/>); it begins paced, and <see cref="PresentPacingControl.SetUnbounded"/>
    /// turns unbounded presentation on and off.</summary>
    public bool UnboundedCapable { get; init; }
    /// <summary>Gets the target render rate in Hz, or <see langword="null"/> for automatic display-aware pacing. Defaults to 60.</summary>
    public double? TargetRenderRate { get; init; } = 60.0;
}
