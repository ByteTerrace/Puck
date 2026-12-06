using Puck.Abstractions.Presentation;
using Puck.Hosting;
using Puck.SdfVm;

namespace Puck.World.Client;

public sealed partial class WorldFramePresenter {
    // The world's presentation time this frame, in seconds: where the frame's poses stand
    // (WorldSessionMirror.PresentationSecondsAt), the one clock a session view of this world reads too. Everything of
    // the world that moves over time moves on it, so it all stops while the world is paused.
    private double m_worldSeconds;
    // How far m_worldSeconds advanced this frame, in seconds: the step of whatever eases between things the world
    // places, so it keeps time with the poses it blends.
    private float m_worldFrameSeconds;
    private WorldPresentationStep m_worldStep;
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
        // It times what stands outside the world (the window's layout transitions, the seat camera's response to the
        // player's look, the HUD) and the FPS witness; what belongs to the world moves on the world's clock below.
        var converging = (m_convergence is { Completion.IsCompleted: false });

        if (PinsPresentation) { interpolationAlpha = 1f; }

        // Stepped on a held frame too, so the world time a converging capture holds through is dropped, not caught up.
        var worldSeconds = WorldSessionMirror.PresentationSecondsAt(alpha: interpolationAlpha, engineTick: m_client.EngineTick, intervalTicks: m_client.StepTicks);
        var worldDeltaSeconds = m_worldStep.Advance(seconds: worldSeconds);

        if (converging) {
            if (m_convergedFrame is { } frozen) {
                PlaceComposedFrame();
                return m_convergedWriter.CopyFrom(content: (frozen.Content with { ProgramChanged = false }), source: frozen);
            }
        } else {
            m_convergedFrame = null;
        }

        m_worldSeconds = worldSeconds;
        m_worldFrameSeconds = (converging ? 0f : worldDeltaSeconds);
        if (converging) {
            deltaSeconds = 0f;
            worldDeltaSeconds = 0f;
        } else if (TickLocked) {
            // A lockstep frame advances presentation by the world time completed since the last frame captured, so a
            // frame the render graph did not ask for drops no time and every run animates the same ticks the same.
            deltaSeconds = worldDeltaSeconds;
        }
        m_displaySeconds += deltaSeconds;
        m_surfaceTexts.Advance(seconds: m_worldSeconds);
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
        m_client.UpdateRenderPoses(alpha: interpolationAlpha);
        // Bound state presents at this frame's position between the last two ticks before anything reads it: the
        // program build, the transform pack (look lanes, drivers, poses, effectors, body scale), and the cameras,
        // markers and HUD the dress resolves.
        m_client.StateMirror.Apply(fraction: interpolationAlpha);

        // Advance the animated-placement replay cursors on the world's clock (hold-style — transforms move; the
        // program itself never rebuilds for a timeline step), and latch the same delta for the scene's own
        // catalog-avatar root followers (WorldSceneEmitter.PackDynamicTransforms consumes it once).
        m_animator.Tick(deltaSeconds: worldDeltaSeconds);
        m_emitter.Tick(deltaSeconds: worldDeltaSeconds);

        // A no-op after PrepareGraph reconciled this frame's delivery; a capture no graph prepares reconciles here.
        ReconcileDelivery();

        m_continuum.BeginFrame();
        try {
            m_stamper.Follow();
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
            m_binder.PresentFrame(transforms: m_transforms);
            PlaceComposedFrame();

            PresentationProbe?.Observer?.Record(tick: m_client.Tick, frame: frame, deltaSeconds: deltaSeconds,
                interpolationAlpha: interpolationAlpha, scope: m_client.Authority, documentId: m_client.Definition.DocumentId,
                width: width, height: height, viewports: m_viewports, roster: m_roster);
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

    /// <inheritdoc/>
    /// <remarks>Places the retained composition's views and panes for the frame, which the graph host cleared when the
    /// frame began, so the world stays scheduled while its residency renders a held frame.</remarks>
    public void PresentHeldFrame() => PlaceComposedFrame();

    private FrameContext FrozenContext(in FrameContext context) =>
        ((m_convergence is { Completion.IsCompleted: false })
            ? (context with { FrameDeltaTicks = 0 })
            : context);
}
