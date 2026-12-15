using Puck.Abstractions.Presentation;
using Puck.Hosting;

namespace Puck.Shaders;

/// <summary>Prepares what one frame of a <see cref="RenderGraphRuntimeNode"/> shows, before the runtime schedules it: the
/// host sets <see cref="RenderGraphRuntimeNode.Roots"/> and <see cref="RenderGraphRuntimeNode.Footprints"/> and each
/// shown instance's frame values.</summary>
/// <param name="context">The host's frame context.</param>
public delegate void RenderGraphFramePreparer(in FrameContext context);

/// <summary>A host's render root over a <see cref="RenderGraphRuntime"/>: each produced frame describes one display, whose
/// extent the host may change between frames (<see cref="Resize"/>), showing the runtime's root over the whole
/// display, beside the other roots and the reads the host shows
/// that frame, and returns the root's latest completed image. It owns the runtime. A frame whose schedule and extents
/// repeat an earlier one allocates nothing.</summary>
public sealed class RenderGraphRuntimeNode : IRenderRoot, ICaptureRequestTarget {
    private int m_displayHeight;
    private int m_displayWidth;

    private readonly List<RenderGraphRoot> m_roots = [];

    private long m_frame;
    // The presentation clock a floor refresh is held by: every produced frame's presented interval, summed.
    private ulong m_presentedTicks;
    private bool m_disposed;

    /// <summary>Initializes a new instance of the <see cref="RenderGraphRuntimeNode"/> class.</summary>
    /// <param name="runtime">The runtime, which the node owns and disposes.</param>
    /// <param name="width">The display's width, in pixels, the extent the root renders at.</param>
    /// <param name="height">The display's height, in pixels.</param>
    /// <param name="footprints">The reads the display shows inside its rendering instances, until the host sets
    /// <see cref="Footprints"/>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="runtime"/> or <paramref name="footprints"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is
    /// zero.</exception>
    public RenderGraphRuntimeNode(RenderGraphRuntime runtime, uint width, uint height, IReadOnlyList<RenderGraphFootprint> footprints) {
        ArgumentNullException.ThrowIfNull(argument: runtime);
        ArgumentNullException.ThrowIfNull(argument: footprints);
        ArgumentOutOfRangeException.ThrowIfZero(value: width);
        ArgumentOutOfRangeException.ThrowIfZero(value: height);

        Runtime = runtime;
        m_displayHeight = ((int)height);
        m_displayWidth = ((int)width);
        Footprints = [.. footprints];
        m_seal = SealRoots;
    }

    // The frame's seal, made once so a produced frame allocates no delegate.
    private readonly Action m_seal;

    /// <summary>Gets or sets the reads the display shows inside its rendering instances this frame.</summary>
    public IReadOnlyList<RenderGraphFootprint> Footprints { get; set; }
    /// <summary>Gets how many frames the node has produced, the next frame's <see cref="RenderGraphFrame.Index"/>.</summary>
    public long FramesProduced => m_frame;
    /// <summary>Gets or sets the callback invoked after a successful runtime frame production, before its root frame
    /// is returned. It runs for standing rendered frames too, after graph preparation and scheduling have published
    /// their state. A refused or not-yet-renderable frame does not invoke it; GPU completion still requires the
    /// submission's fence.</summary>
    public Action? FrameProduced { get; init; }
    /// <summary>Gets the services the host ties to the root's teardown, disposed in order after the runtime. A host
    /// disposes its root while the device is still alive, so a service holding GPU objects that its container would
    /// dispose only after the device context is released here instead; its later disposal by the container is a
    /// no-op. Repeated root disposal releases neither the runtime nor these holdings again.</summary>
    public IReadOnlyList<IDisposable> Holdings { get; init; } = [];
    /// <inheritdoc/>
    public string? PendingCapturePath => Runtime.PendingCapturePath;
    /// <summary>Gets or sets the instances the host names whether or not the display shows them this frame
    /// (<see cref="RenderGraphFrame.Named"/>), or <see langword="null"/>, which names every instance, so the runtime
    /// releases none.</summary>
    public IReadOnlyList<string>? Named { get; set; }
    /// <summary>Gets or sets the callback that prepares each frame before the runtime schedules it, or
    /// <see langword="null"/> for a display whose roots and footprints never change.</summary>
    public RenderGraphFramePreparer? Prepare { get; set; }
    /// <summary>Publishes the cameras and screen reads discovered by the host capture
    /// and each subsequent round of reader captures, before the roots are copied.</summary>
    public Action? SealCapture { get; init; }
    /// <summary>Gets or sets the instances the display shows this frame beside the runtime's root, which it always shows
    /// over its whole extent.</summary>
    public IReadOnlyList<RenderGraphRoot> Roots { get; set; } = [];
    /// <summary>Gets the runtime the node produces frames from.</summary>
    public RenderGraphRuntime Runtime { get; }

    /// <inheritdoc/>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        Runtime.Dispose();

        foreach (var holding in Holdings) {
            holding.Dispose();
        }
    }
    /// <inheritdoc/>
    public void OnDeviceLost() => Runtime.OnDeviceLost();
    /// <inheritdoc/>
    /// <remarks>The frame's completion is the runtime's (<see cref="RenderGraphRuntime.Render"/>): rendered only when
    /// the root's image shows this frame.</remarks>
    public RootFrame ProduceFrame(in FrameContext context) {
        var latch = (context.Latch.IsLatched ? context.Latch : DeliveryLatch.Capture());
        var latched = (context.Latch.IsLatched ? context : (context with { Latch = latch }));

        Runtime.BeginLatchedFrame(latch: latch);
        try {
            using (HostFrameWork.Measure(HostFrameWorkPart.Pump)) { Prepare?.Invoke(context: in latched); }
            m_presentedTicks += latched.FrameDeltaTicks;

            var rendered = (latched with { PresentedTicks = m_presentedTicks });
            var surface = Runtime.ProduceFrame(
                context: in rendered,
                frame: new RenderGraphFrame(
                    DisplayHeight: m_displayHeight,
                    DisplayHertz: rendered.DisplayHertz,
                    DisplayWidth: m_displayWidth,
                    Footprints: Footprints,
                    Index: m_frame++,
                    Named: Named,
                    Roots: m_roots,
                    Tick: rendered.Tick
                ) {
                    FrameTicks = rendered.FrameDeltaTicks,
                    GridHertz = rendered.GridHertz,
                    PresentedTicks = m_presentedTicks,
                    Seal = m_seal,
                    Steps = rendered.Steps,
                    StepsNext = rendered.StepsNext,
                    UnboundedPresentation = rendered.UnboundedPresentation,
                }
            );

            if (Runtime.Render.IsRendered) { FrameProduced?.Invoke(); }

            return new RootFrame(
                Context: rendered,
                Render: Runtime.Render,
                Surface: surface
            );
        } finally {
            Runtime.EndLatchedFrame();
        }
    }
    // Rewrites the frame's roots from the host's as they stand: the runtime's root over the whole display, then every
    // other root the host names. The host rewrites its roots in the captures the frame starts (a filming camera's), so
    // the runtime seals the list after them (RenderGraphFrame.Seal) rather than reading the one composed before them.
    private void SealRoots() {
        SealCapture?.Invoke();
        m_roots.Clear();
        m_roots.Add(item: new RenderGraphRoot(
            Height: 1.0,
            Instance: Runtime.Root,
            Width: 1.0
        ));

        var roots = Roots;

        for (var index = 0; (index < roots.Count); index++) {
            if (!string.Equals(
                a: roots[index].Instance,
                b: Runtime.Root,
                comparisonType: StringComparison.Ordinal
            )) {
                m_roots.Add(item: roots[index]);
            }
        }
    }
    /// <inheritdoc/>
    public void RequestCapture(FrameCaptureRequest request) => Runtime.RequestCapture(request: request);
    /// <summary>Changes the display extent from the next produced frame on: the runtime schedules every instance's
    /// footprint against it, so the root and every view it places render at the new extent. The root, shown at its own
    /// extent, presents its last image until its graph installs the new one
    /// (<see cref="ShaderPipelineRenderNode.ShownAtItsExtent"/>), and a capture waits for that frame.</summary>
    /// <param name="width">The display's width, in pixels.</param>
    /// <param name="height">The display's height, in pixels.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> or <paramref name="height"/> is zero or
    /// past <see cref="int.MaxValue"/>.</exception>
    public void Resize(uint width, uint height) {
        ArgumentOutOfRangeException.ThrowIfZero(value: width);
        ArgumentOutOfRangeException.ThrowIfZero(value: height);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            other: ((uint)int.MaxValue),
            value: width
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            other: ((uint)int.MaxValue),
            value: height
        );

        m_displayWidth = ((int)width);
        m_displayHeight = ((int)height);
    }
}
