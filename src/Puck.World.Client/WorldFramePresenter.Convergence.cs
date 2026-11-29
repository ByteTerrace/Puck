using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SdfVm;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    private ulong m_capturedTick;
    private FrameCaptureRequest? m_convergence;
    private SdfFrame? m_convergedFrame;
    private readonly SdfFrame.Writer m_convergedWriter = new();

    private readonly List<(object Source, long Revision, long Cut)> m_viewCuts = [];
    private readonly object?[] m_seatCameraRigs = new object?[PlayerRoster.MaxSlots];

    private long ViewCut(int index, object source, long revision) {
        if (index == m_viewCuts.Count) {
            m_viewCuts.Add(item: (source, revision, 0));
            m_graphs?.InvalidateDisplayShares();
        }
        var previous = m_viewCuts[index];

        if (!ReferenceEquals(objA: previous.Source, objB: source) || (previous.Revision != revision)) {
            m_graphs?.InvalidateDisplayShares();
            previous = (source, revision, (previous.Cut + 1));
            m_viewCuts[index] = previous;
        }
        return previous.Cut;
    }

    /// <inheritdoc/>
    public void BeginConvergence(FrameCaptureRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);
        if (!ReferenceEquals(objA: m_convergence, objB: request)) {
            m_convergence = request;
            m_convergedFrame = null;
            m_composed.BeginConvergence(request: request);
        }
    }
    /// <inheritdoc/>
    /// <remarks>A frame the composition films nothing for (<see cref="SdfCompositionFrameSource.CaptureFrame"/>) places
    /// the retained composition's views, as a held frame does, and films nothing.</remarks>
    public SdfFrame? CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        // deltaSeconds is the launcher's clamped presentation interval, distinct from its whole-step simulation delta.
        // It may drive visual-only animation and the FPS witness, but never feeds authoritative world state.
        var tickedSeconds = TickedSeconds();

        if (m_convergence is { Completion.IsCompleted: false }) {
            if (m_convergedFrame is { } frozen) {
                PlaceComposedFrame();
                return m_convergedWriter.CopyFrom(content: (frozen.Content with { ProgramChanged = false }), source: frozen);
            }
            deltaSeconds = 0f;
        } else {
            m_convergedFrame = null;

            // A lockstep frame advances presentation by the ticks completed since the last frame captured, so a frame
            // the render graph did not ask for drops no time and every run animates the same ticks the same.
            if (TickLocked) {
                deltaSeconds = tickedSeconds;
            }
        }
        m_elapsedSeconds += deltaSeconds;
        m_surfaceTexts.Advance(seconds: m_elapsedSeconds);
        m_frameRate.Sample(deltaSeconds: deltaSeconds);

        if (m_displayExtentSupplied) {
            width = m_displayWidth;
            height = m_displayHeight;
        } else {
            m_displayWidth = width;
            m_displayHeight = height;
        }

        // Simulation has already advanced on the launcher's exact fixed ticks; the client view holds the two latest
        // snapshot poses. Each active entry's render pose is Lerp(previous tick → current, alpha) plus any eased
        // server-correction offset, so above the fixed-step rate the crowd glides instead of stepping; a frame that banked zero
        // sub-steps holds a stable lerp (previous == current), no snap-back. Presentation only: every body.where
        // still reads the authoritative sim pose server-side.
        if (PinsPresentation) { interpolationAlpha = 1f; }
        m_client.UpdateRenderPoses(alpha: interpolationAlpha);
        // Bound state presents at this frame's position between the last two ticks before anything reads it: the
        // program build, the transform pack (look lanes, drivers, poses, effectors, body scale), and the cameras,
        // markers and HUD the dress resolves.
        m_client.StateMirror.Apply(fraction: interpolationAlpha);

        // Advance the animated-placement replay cursors on the render clock (hold-style — transforms move; the
        // program itself never rebuilds for a timeline step), and latch the same delta for the scene's own
        // catalog-avatar root followers (WorldSceneEmitter.PackDynamicTransforms consumes it once).
        m_animator.Tick(deltaSeconds: deltaSeconds);
        m_emitter.Tick(deltaSeconds: deltaSeconds);

        // A no-op after PrepareGraph reconciled this frame's delivery; a capture no graph prepares reconciles here.
        ReconcileDelivery();

        m_continuum.BeginFrame();
        try {
            var frame = m_composed.CaptureFrame(
                deltaSeconds: deltaSeconds,
                height: height,
                interpolationAlpha: interpolationAlpha,
                width: width
            );

            if (frame is null) {
                PlaceComposedFrame();

                return null;
            }

            // The camera views film this frame, with the transforms and route choices its dress reads.
            m_binder.PresentFrame(
                authoritativeTick: m_client.Tick,
                transforms: m_transforms
            );
            PlaceComposedFrame();

            PresentationProbe?.Observer?.Record(tick: m_client.Tick, frame: frame, deltaSeconds: deltaSeconds,
                interpolationAlpha: interpolationAlpha, scope: m_client.Authority, documentId: m_client.Definition.DocumentId,
                width: width, height: height);
            // A frame that does not yet show what its content calls for is never the one a capture holds.
            if ((m_convergence is { Completion.IsCompleted: false }) && (Waiting is null)) {
                // The frame the presentation writes again next capture, so the hold keeps a copy of its own.
                m_convergedFrame = m_convergedWriter.CopyFrom(source: frame);
            }
            return frame;
        } finally {
            m_continuum.EndFrame();
        }
    }

    // The seconds of simulation completed since the previous captured frame, at the world's rate.
    private float TickedSeconds() {
        var tick = m_client.Tick;
        var advanced = ((tick > m_capturedTick) ? (tick - m_capturedTick) : 0UL);

        m_capturedTick = tick;

        return (advanced / ((float)Math.Max(val1: 1, val2: m_client.Definition.SimulationRateHz)));
    }

    /// <inheritdoc/>
    /// <remarks>Places the retained composition's views and panes for the frame, which the graph host cleared when the
    /// frame began, so the world stays scheduled while its residency renders a held frame.</remarks>
    public void PresentHeldFrame() => PlaceComposedFrame();

    private FrameContext FrozenContext(in FrameContext context) =>
        ((m_convergence is { Completion.IsCompleted: false })
            ? (context with { FrameDeltaTicks = 0 })
            : context);
}
