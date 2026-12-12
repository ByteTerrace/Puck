namespace Puck.Launcher;

/// <summary>How a window's frames are paced, as a reading states it.</summary>
public enum PresentationPacing {
    /// <summary>Frames wait for the display's clock or the present timer, so an idle queue is possible between them.</summary>
    Paced,
    /// <summary>Frames present with no timer and no refresh wait, so the queue never idles while the CPU keeps ahead.</summary>
    Unbounded,
    /// <summary>The pacing changed within the span the reading covers, so its numbers mix two modes.</summary>
    Changed,
}

/// <summary>
/// The LIVE present-rate control the window pump's display-aware pacer reads — a small mutable holder so a console verb can
/// retarget the present cadence mid-session without a restart. This is PRESENTATION pacing ONLY: the fixed-step
/// simulation runs at its own rate and is never touched, so retargeting the present rate never affects determinism.
/// The stored value is a target present rate in Hz, with 0 meaning automatic display pacing: a verified VRR range is
/// used when available, otherwise the active signal rate is used. A monotonically increasing <see cref="Version"/> lets the pump re-resolve its render
/// period only when the target actually changed — exactly as it re-resolves on a display-configuration change — rather
/// than recomputing every frame. Seeded from <see cref="LauncherOptions.TargetRenderRate"/> at composition; the demo's
/// enumerated present-rate tier feeds that seed, and the <c>present-rate</c> verb writes here.
/// </summary>
public sealed class PresentPacingControl {
    private double m_targetHertz;
    private uint m_version;
    private bool m_convergesLighting = true;
    private int m_unbounded;
    private int m_modeHeld;
    private long m_modeChangedAt;

    /// <summary>Initializes the control with the boot target rate.</summary>
    /// <param name="initialTargetHertz">The seed target rate in Hz, or <see langword="null"/> for automatic display pacing.</param>
    /// <param name="unboundedCapable">Whether the window boots able to present unbounded (<see cref="UnboundedCapable"/>); a
    /// control that is begins unbounded.</param>
    public PresentPacingControl(double? initialTargetHertz, bool unboundedCapable = false) {
        var targetHertz = (initialTargetHertz ?? 0.0);

        ArgumentOutOfRangeException.ThrowIfNegative(targetHertz);

        if (!double.IsFinite(d: targetHertz)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(initialTargetHertz),
                actualValue: initialTargetHertz,
                message: "The target present rate must be finite."
            );
        }

        m_targetHertz = targetHertz;
        m_unbounded = (unboundedCapable ? 1 : 0);
        UnboundedCapable = unboundedCapable;
    }

    /// <summary>Gets whether the window was booted able to present unbounded: its swap chain presents immediately, so
    /// <see cref="SetUnbounded"/> can remove the present timer and the refresh wait without recreating anything.</summary>
    public bool UnboundedCapable { get; }
    /// <summary>Gets whether the window presents unbounded: no present timer and no refresh wait, so a frame starts the moment
    /// the previous one is queued. A control that is <see cref="UnboundedCapable"/> begins so; lockstep frames
    /// (<see cref="TickLocked"/>) are paced by ticks whatever this reads.</summary>
    public bool Unbounded => (Volatile.Read(location: ref m_unbounded) != 0);
    /// <summary>Gets whether a benchmark play holds the presentation mode, which <see cref="SetUnbounded"/> then refuses to
    /// change.</summary>
    public bool ModeHeld => (Volatile.Read(location: ref m_modeHeld) != 0);
    /// <summary>Gets the pacing frames presented now: unbounded unless the window is not <see cref="Unbounded"/> or presents in
    /// lockstep.</summary>
    public PresentationPacing Pacing => ((Unbounded && !TickLocked) ? PresentationPacing.Unbounded : PresentationPacing.Paced);

    /// <summary>Returns the pacing frames presented over a span ending now, so a reading of the span says which mode its
    /// numbers were taken in.</summary>
    /// <param name="fromTimestamp">The span's first <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/> tick.</param>
    /// <returns>The span's pacing, or <see cref="PresentationPacing.Changed"/> when the unbounded switch or lockstep moved
    /// within it.</returns>
    public PresentationPacing PacingSince(long fromTimestamp) => ((Volatile.Read(location: ref m_modeChangedAt) > fromTimestamp) ? PresentationPacing.Changed : Pacing);
    /// <summary>Returns the words a reading uses for a pacing.</summary>
    /// <param name="pacing">The pacing.</param>
    /// <returns><c>unbounded</c>, <c>paced</c> or <c>changed-within-window</c>.</returns>
    public static string Token(PresentationPacing pacing) => pacing switch {
        PresentationPacing.Unbounded => "unbounded",
        PresentationPacing.Changed => "changed-within-window",
        _ => "paced",
    };
    /// <summary>Turns unbounded presentation on or off, the one switch the window pump, the frame context and the render graph
    /// read. A no-op, with no version bump, when it is already so.</summary>
    /// <param name="unbounded">Whether presentation is unbounded.</param>
    /// <returns>Why the change was refused, or <see langword="null"/> when it holds: the window was not booted
    /// <see cref="UnboundedCapable"/>, or a benchmark play holds the mode.</returns>
    public string? SetUnbounded(bool unbounded) {
        if (!UnboundedCapable) {
            return "this window was not booted able to present unbounded; start the World windowed with --unbounded-presentation (puck_world_start's unbounded)";
        }
        if (ModeHeld) {
            return "a benchmark play decides the presentation mode while it plays";
        }
        if (Interlocked.Exchange(location1: ref m_unbounded, value: (unbounded ? 1 : 0)) != (unbounded ? 1 : 0)) {
            NoteModeChanged();
        }

        return null;
    }
    /// <summary>Holds the presentation mode as it stands, or lets it go: a benchmark play decides its own pacing, so the
    /// operator's switch refuses while it plays.</summary>
    /// <param name="held">Whether the mode is held.</param>
    public void HoldMode(bool held) => Volatile.Write(location: ref m_modeHeld, value: (held ? 1 : 0));

    // Bumps the version, so the pump re-resolves its render period, and stamps the change a reading's span is judged against.
    private void NoteModeChanged() {
        Volatile.Write(location: ref m_modeChangedAt, value: System.Diagnostics.Stopwatch.GetTimestamp());
        Volatile.Write(
            location: ref m_version,
            value: (Volatile.Read(location: ref m_version) + 1U)
        );
    }

    /// <summary>The current target present rate in Hz; 0 means automatic display pacing.</summary>
    public double TargetHertz => Volatile.Read(location: ref m_targetHertz);
    /// <summary>A monotonically increasing counter bumped whenever <see cref="SetTargetHertz"/> changes the target, so the
    /// pump re-resolves its render period only on an actual change.</summary>
    public uint Version => Volatile.Read(location: ref m_version);
    /// <summary>Gets whether the window pump runs presentation in lockstep with the simulation: at most one fixed step
    /// a presented frame, independent of its wall interval, holding a tick until its frame renders. Each frame's
    /// presentation interval is exactly the simulation time it advanced (a step, or nothing) with no interpolation
    /// between ticks, as the offscreen host runs. The World's frame source also presents
    /// the completed tick, advances its animation by the ticks completed and marks its frames
    /// (<c>SdfFrame.TickLocked</c>) so the renderer adapts exposure by them too. Lighting waits are selected separately by
    /// <see cref="ConvergesLighting"/>. With convergence enabled, a capture of the same tick is independent of
    /// the display's rate or the machine's load. A frame that cannot keep up with
    /// the simulation rate slows the simulation rather than skipping ticks; the simulation's own state never depends on
    /// it.</summary>
    public bool TickLocked => HostPacing.StepsOneTickPerFrame;
    /// <summary>Gets whether tick-locked frames hold their tick until indirect lighting converges. Clock pinning alone can
    /// retain normal budgeted lighting; ordinary display-paced frames never request convergence here.</summary>
    public bool ConvergesLighting => (TickLocked && Volatile.Read(ref m_convergesLighting));
    /// <summary>Selects whether tick-locked frames converge lighting; the default is true for settled stills.</summary>
    /// <param name="enabled">Whether to finish lighting before each tick-locked frame.</param>
    public void SetLightingConvergence(bool enabled) => Volatile.Write(ref m_convergesLighting, enabled);
    /// <summary>The live policy shared by the window loop and authority replay stepping.</summary>
    public Puck.Hosting.HostPacing HostPacing { get; } = new();

    /// <summary>Turns the lockstep presentation of <see cref="TickLocked"/> on or off.</summary>
    /// <param name="locked">Whether presentation runs in lockstep with the simulation.</param>
    public void SetTickLocked(bool locked) {
        if (TickLocked != locked) {
            Volatile.Write(location: ref m_modeChangedAt, value: System.Diagnostics.Stopwatch.GetTimestamp());
        }

        HostPacing.SetTickLocked(locked: locked);
    }
    /// <summary>Returns the interval a frame's presentation spans: under lockstep the simulation time the frame stepped
    /// (a step, or nothing), and the sampled wall interval otherwise or when no simulation steps.</summary>
    /// <param name="tickLocked">Whether the frame presents in lockstep.</param>
    /// <param name="simulates">Whether the host steps a simulation.</param>
    /// <param name="steppedTicks">The engine ticks the frame stepped.</param>
    /// <param name="wallTicks">The sampled wall interval, in engine ticks.</param>
    /// <returns>The frame context's presentation interval.</returns>
    public static ulong FrameDeltaOf(bool tickLocked, bool simulates, ulong steppedTicks, ulong wallTicks) => ((tickLocked && simulates)
        ? steppedTicks
        : wallTicks);
    /// <summary>Returns the rate a frame's presentation time lands on a whole number of steps of: under lockstep the
    /// simulation's tick rate, since a frame spans whole steps, and the display's grid otherwise.</summary>
    /// <param name="tickLocked">Whether the frame presents in lockstep.</param>
    /// <param name="simulates">Whether the host steps a simulation.</param>
    /// <param name="stepTicks">The fixed step, in engine ticks.</param>
    /// <param name="displayGridHertz">The display's grid (<see cref="PresentPacingPolicy.GridHertz"/>), or zero for
    /// none.</param>
    /// <returns>The frame context's grid, in hertz, or zero for none.</returns>
    public static double GridOf(bool tickLocked, bool simulates, ulong stepTicks, double displayGridHertz) => ((tickLocked && simulates && (stepTicks > 0UL))
        ? (((double)Puck.Maths.FixedTickConversion.TicksPerSecond) / stepTicks)
        : displayGridHertz);
    /// <summary>Retargets the present rate. A no-op (no version bump) when the value is unchanged.</summary>
    /// <param name="targetHertz">The new target in Hz, or 0 for automatic display pacing.</param>
    public void SetTargetHertz(double targetHertz) {
        ArgumentOutOfRangeException.ThrowIfNegative(targetHertz);

        if (!double.IsFinite(d: targetHertz)) {
            throw new ArgumentOutOfRangeException(
                paramName: nameof(targetHertz),
                actualValue: targetHertz,
                message: "The target present rate must be finite."
            );
        }

        if (Volatile.Read(location: ref m_targetHertz) == targetHertz) {
            return;
        }

        Volatile.Write(
            location: ref m_targetHertz,
            value: targetHertz
        );
        Volatile.Write(
            location: ref m_version,
            value: (Volatile.Read(location: ref m_version) + 1U)
        );
    }
}
