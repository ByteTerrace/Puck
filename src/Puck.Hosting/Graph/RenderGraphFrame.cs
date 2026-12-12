using Puck.Abstractions.Sources;

namespace Puck.Hosting;

/// <summary>An instance the display shows directly, such as the main camera or a pane.</summary>
/// <param name="Instance">The instance name.</param>
/// <param name="Width">The fraction of the display's width it covers.</param>
/// <param name="Height">The fraction of the display's height it covers.</param>
public readonly record struct RenderGraphRoot(string Instance, double Width, double Height) {
    /// <summary>Gets how often the root asks for the instance, every frame unless set: an instance only roots show
    /// renders no more often than the most frequent of its roots' refreshes, nor than its own.</summary>
    public RenderGraphRefresh Refresh { get; init; } = RenderGraphRefresh.EveryFrame;
}
/// <summary>How much of one rendering instance's image another instance's output covers this frame, such as a screen
/// showing a game camera. A footprint of zero on either axis, or no footprint at all, means the consumer does not show
/// the producer this frame.</summary>
/// <param name="Consumer">The instance that shows the producer.</param>
/// <param name="Producer">The instance shown; the consumer must declare a read of it.</param>
/// <param name="Width">The fraction of the consumer's width the producer covers.</param>
/// <param name="Height">The fraction of the consumer's height the producer covers.</param>
public readonly record struct RenderGraphFootprint(string Consumer, string Producer, double Width, double Height) {
    /// <summary>Gets how often the consumer asks for the producer through this footprint, every frame unless set: a
    /// producer only footprints and roots demand renders no more often than the most frequent of their refreshes, as a
    /// window covering a few pixels of its consumer asks for fewer renders than one filling it.</summary>
    public RenderGraphRefresh Refresh { get; init; } = RenderGraphRefresh.EveryFrame;
}
/// <summary>What a source instance's producer declares for one frame: the cadence its image follows and the extent it
/// negotiated, read from its descriptor (<c>ImageSourceDescriptor</c>). A source renders at this extent, never at a
/// footprint's, and a source whose producer has negotiated no extent (either axis zero) or declares nothing this frame is
/// not rendered.</summary>
/// <param name="Instance">The source instance's name.</param>
/// <param name="Cadence">When the producer writes a new image: a <see cref="ImageRefresh.Static"/> source renders once, a
/// <see cref="ImageRefresh.Tick"/> source at most once per completed simulation tick, and a
/// <see cref="ImageRefresh.Rate"/> source at most <see cref="ImageSourceCadence.RateHz"/> times a second of presented
/// frames.</param>
/// <param name="Width">The negotiated width, in pixels, or zero while none is negotiated.</param>
/// <param name="Height">The negotiated height, in pixels, or zero while none is negotiated.</param>
public readonly record struct RenderGraphSourceState(string Instance, ImageSourceCadence Cadence, int Width, int Height) {
    /// <summary>Gets whether the producer has an image newer than the one it last rendered, when it knows that itself
    /// (<c>IRenderGraphSourceUpload.HasNewImage</c>): the source is then due exactly when it does, whatever its cadence
    /// counts, and a rate cadence needs no known display rate. <see langword="null"/>, the default, leaves the decision
    /// to the cadence.</summary>
    public bool? HasNewImage { get; init; }
}
/// <summary>Everything the scheduler reads about one presented frame: what is visible and how large it appears, the
/// simulation tick it presents, and what each source's producer declares. It is a value, so a host describing each frame
/// over the same root, footprint and source lists allocates nothing.</summary>
/// <param name="Index">The presented frame's index, non-negative and increasing from frame to frame.</param>
/// <param name="DisplayWidth">The display's width, in pixels.</param>
/// <param name="DisplayHeight">The display's height, in pixels.</param>
/// <param name="DisplayHertz">The display's presented frames a second, or zero when unknown, where a floor refresh holds
/// nothing.</param>
/// <param name="Roots">The instances the display shows directly.</param>
/// <param name="Footprints">The reads visible inside rendering instances.</param>
/// <param name="PassPixelBudget">The scheduling policy's price ceiling: the pass-pixels (passes times pixels) the
/// instances the display does not show directly may spend this frame, or zero for no ceiling. Roots always render.</param>
/// <param name="Tick">The completed simulation tick the frame presents, which paces a
/// <see cref="ImageRefresh.Tick"/> source: it renders again only on a frame whose tick differs from the one it last
/// rendered at.</param>
/// <param name="Sources">What each source instance's producer declares this frame, at most one entry per source, or
/// <see langword="null"/> for none. A source with no entry is not rendered.</param>
/// <param name="Rerender">The instances the frame renders again whatever their refresh and the pass-pixel budget,
/// whenever it demands them, or <see langword="null"/> for none: a capture frame's tainted instances, whose latest output
/// read external content the capture gate did not fill, so no capture reads an image a slower instance rendered from it,
/// and an instance whose latest output stood for an image its producer no longer keeps, so it renders over the
/// producer's stand-in rather than showing nothing.
/// A source is never named, since it renders at its producer's cadence and its consumers resolve its image as they
/// bind it.</param>
/// <param name="Unchanged">The instances whose host declares that nothing they render from has changed since their
/// latest completed render, so that render stands for this frame, or <see langword="null"/> for none: an SDF view whose
/// inputs are byte-identical to its last rendered frame's. Such an instance is not due by its refresh; it renders only
/// when it never has, when <paramref name="Rerender"/> names it, or when its cadence is due and the demanded extent
/// moves. A source is never named, since its producer declares its own cadence.</param>
/// <param name="Named">The instances the host still names, whether or not it shows them this frame, or
/// <see langword="null"/>, which names every instance: a view a screen or a HUD frame is bound to, parked or not. The
/// roots, and whatever a named instance shows or reads at any extent, are named with them. An instance the display does
/// not reach this frame but something names is <see cref="RenderGraphInstanceStatus.Unread"/> and keeps what it has; one
/// nothing names is <see cref="RenderGraphInstanceStatus.Unnamed"/>.</param>
public readonly record struct RenderGraphFrame(
    long Index,
    int DisplayWidth,
    int DisplayHeight,
    int DisplayHertz,
    IReadOnlyList<RenderGraphRoot> Roots,
    IReadOnlyList<RenderGraphFootprint> Footprints,
    long PassPixelBudget = 0,
    long Tick = 0,
    IReadOnlyList<RenderGraphSourceState>? Sources = null,
    IReadOnlyList<string>? Rerender = null,
    IReadOnlyList<string>? Unchanged = null,
    IReadOnlyList<string>? Named = null
) {
    /// <summary>Optional current-grid pass pricing, independent of the output extent used by consumers.</summary>
    public IRenderGraphPassCosts? Costs { get; init; }
    /// <summary>Gets what rewrites <see cref="Roots"/> and <see cref="Footprints"/> in place from the host's composition
    /// as it stands, or <see langword="null"/> for lists that already do. A host whose captures place the cameras and
    /// windows its roots and footprints name (a main world's capture, a routed scene's) composes them while the frame is
    /// produced, so the runtime calls it after the captures it starts and before it reads either list, and again after
    /// each round of captures the frame's readers start, so the scheduler reads the lists as the frame's last capture
    /// left them.</summary>
    public Action? Seal { get; init; }
    /// <summary>Gets the frame's presentation time, in engine ticks: the presented intervals
    /// (<see cref="FrameContext.FrameDeltaTicks"/>) summed since the host's first frame, never decreasing from frame to
    /// frame. A floor refresh (<see cref="RenderGraphRefresh.AtLeast"/>) measures the time since an instance's latest
    /// render on it.</summary>
    public ulong PresentedTicks { get; init; }
    /// <summary>Gets the latest frame's span, in engine ticks, the estimate a floor refresh takes for the next.</summary>
    public ulong FrameTicks { get; init; }
    /// <summary>Gets the rate presented frames land on a whole number of steps of (<see cref="FrameContext.GridHertz"/>),
    /// or zero when they land at any time.</summary>
    public double GridHertz { get; init; }
    /// <summary>Gets the instances whose latest render did not show the frame it was asked for (waiting or refused), or
    /// <see langword="null"/> for none: a floor refresh never holds one, since it has no current update to hold, so a
    /// bake or build it waits on keeps advancing on frames that present no new time, as lockstep's held ticks do.</summary>
    public IReadOnlyList<string>? Stale { get; init; }
    /// <summary>Gets whether the frame's host iteration ran a simulation step (<see cref="FrameContext.Steps"/>).</summary>
    public bool Steps { get; init; }
    /// <summary>Gets whether the host expects its next iteration to run a simulation step
    /// (<see cref="FrameContext.StepsNext"/>).</summary>
    public bool StepsNext { get; init; }
    /// <summary>Gets whether to rate by presentation time alone (<see cref="FrameContext.UnboundedPresentation"/>).</summary>
    public bool UnboundedPresentation { get; init; }
    /// <summary>Gets the frame's presentation rate: its display rate and grid, and whether it and the next frame run a
    /// simulation step, which a floor keeps its updates off (<see cref="PresentationRate.Holds"/>).</summary>
    public PresentationRate Rate => new(
        DisplayHertz: DisplayHertz,
        GridHertz: GridHertz,
        Steps: Steps,
        StepsNext: StepsNext
    ) { Unbounded = UnboundedPresentation };
}
