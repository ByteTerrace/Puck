using Puck.Abstractions.Presentation;
using Puck.Maths;

namespace Puck.Hosting;

/// <summary>
/// Everything a node needs to render one frame: the host capability seam — through which it resolves the shared
/// device chain it renders offscreen on (every node in an in-process tree composites on one device) and any service
/// its host publishes — the deterministic timing, and the pixel extent its parent is asking it to fill. A node
/// rebuilds its render targets when <see cref="TargetWidth"/>/<see cref="TargetHeight"/> change. Timing is carried
/// in integer engine ticks (<see cref="FixedTickConversion"/>) rather than floating point so the running total accumulates
/// exactly and never drifts; the host advances the simulation in whole fixed steps, and a node converts to whatever
/// real-number unit it needs at the point of use.
/// </summary>
/// <param name="Host">The host capability seam exposed to the node, through which it resolves the device context and any host-published service.</param>
/// <param name="ElapsedTicks">The fixed-step simulation clock: engine ticks consumed by whole update steps since the host
/// loop started. A root whose client delivers snapshots (the World's) replaces it with the engine tick of the image its
/// interpolation starts from, so <see cref="RenderTicks"/> is where the interpolated poses stand.</param>
/// <param name="DeltaTicks">The engine ticks the simulation advances this frame — always a whole multiple of <see cref="StepTicks"/>.</param>
/// <param name="FrameDeltaTicks">The interval this frame's presentation spans, for presentation animation and frame-rate
/// observation only: the clamped wall interval between presented frames on a host paced to a display, and the
/// simulation time the frame advanced (<paramref name="DeltaTicks"/>) on the offscreen host, whose time is its tick count.
/// Authoritative simulation must use <paramref name="DeltaTicks"/> / fixed steps.</param>
/// <param name="AccumulatorTicks">The presentation offset through the last delivered step; the render interpolation
/// numerator. The pump reports time earned since its last collected step, including an outstanding step.
/// The presentation root maps that instant to the world's delivered interval.</param>
/// <param name="Tick">The simulation tick this frame shows, the host's own count; a root whose client delivers snapshots (the
/// World's) replaces it with the delivered snapshot's tick.</param>
/// <param name="PresentedTicks">The presentation time the root has presented through this frame, the sum of every
/// <paramref name="FrameDeltaTicks"/> so far; the render graph root fills it. It never moves back and keeps moving while
/// the simulation is paused, so presentation animation (a toast's fade) ages on it.</param>
/// <param name="StepTicks">The fixed update period in engine ticks; the render interpolation denominator.</param>
/// <param name="TargetWidth">The pixel width the parent is asking this node to fill.</param>
/// <param name="TargetHeight">The pixel height the parent is asking this node to fill.</param>
/// <param name="DisplayHertz">The display target used to budget presentation, or zero if unknown or offscreen.
/// An unbounded benchmark keeps that budget and measures cadence by elapsed time.</param>
/// <param name="GridHertz">The rate presented frames land on a whole number of steps of, which a rated update's period
/// rounds to (<see cref="PresentationRate"/>): a fixed display signal's refresh rate, or the simulation's tick rate under
/// lockstep; zero when frames land at any time, as on a variable-refresh display, or when the display is unknown.</param>
/// <param name="StepsNext">Whether the host expects its next iteration to run a simulation step: the step's period has
/// come due once the accumulated time and one more interval like this one pass it. Presentation only: a rated update keeps
/// off the frame a step weighs on (<see cref="PresentationRate.Holds"/>); nothing simulated reads it.</param>
public readonly record struct FrameContext(
    IHostContext Host,
    ulong ElapsedTicks,
    ulong DeltaTicks,
    ulong FrameDeltaTicks,
    ulong AccumulatorTicks,
    ulong StepTicks,
    uint TargetWidth,
    uint TargetHeight,
    int DisplayHertz = 0,
    double GridHertz = 0d,
    long Tick = 0L,
    ulong PresentedTicks = 0UL,
    bool StepsNext = false
) {
    /// <summary>Gets the frame's delivery latch, which every provenance read in the frame decides against.</summary>
    public DeliveryLatch Latch { get; init; }
    /// <summary>Gets whether a throughput measurement runs the window without a timer or refresh wait.</summary>
    public bool UnboundedPresentation { get; init; }
    /// <summary>Gets whether the frame's host iteration ran a simulation step: <see cref="DeltaTicks"/> above zero.</summary>
    public bool Steps => (DeltaTicks > 0UL);
    /// <summary>Gets the seconds the simulation advances this frame (<see cref="DeltaTicks"/> as seconds).</summary>
    public double DeltaSeconds =>
        FixedTickConversion.ToSeconds(ticks: DeltaTicks);
    /// <summary>Gets the fixed-step simulation clock in seconds (<see cref="ElapsedTicks"/> as seconds).</summary>
    public double ElapsedSeconds =>
        FixedTickConversion.ToSeconds(ticks: ElapsedTicks);
    /// <summary>Gets <see cref="FrameDeltaTicks"/> in seconds: the interval this frame's presentation spans. Presentation-only; never simulation time.</summary>
    public double FrameDeltaSeconds =>
        FixedTickConversion.ToSeconds(ticks: FrameDeltaTicks);
    /// <summary>Gets how far this frame sits through its update interval, including a step being completed beside the frame, for interpolating render state.</summary>
    public double InterpolationAlpha =>
        ((StepTicks == 0UL)
            ? 0.0
            : (((double)AccumulatorTicks) / StepTicks)
        );
    /// <summary>Gets the continuous render-time clock in seconds (<see cref="RenderTicks"/> as seconds).</summary>
    public double RenderSeconds =>
        FixedTickConversion.ToSeconds(ticks: RenderTicks);
    /// <summary>Gets the continuous render-time clock in engine ticks (the delivered <see cref="ElapsedTicks"/> plus its presentation offset).</summary>
    public ulong RenderTicks =>
        (ElapsedTicks + AccumulatorTicks);
}
