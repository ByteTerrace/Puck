using Puck.SdfVm;

namespace Puck.World.Client;

/// <summary>
/// A session view's frame source, on the destination's clock: the destination is independently scheduled, so the view
/// hands its composition no interpolation fraction, and its scene animates on the destination's presentation time
/// (<see cref="WorldSessionMirror.PresentationSeconds"/>, read by <see cref="WorldSessionSceneEmitter"/>), never the host's
/// frame interval, so it stops while the destination is paused as the destination's own view does. Before each capture
/// it has the world capture its own frame (the <c>captureHostFirst</c> action), so a window session fits against the
/// seat camera of the frame it renders in (<see cref="WorldWindowFrustumFit.FitFrom(Func{Puck.Abstractions.Cameras.CameraSnapshot?}, Func{WorldDefinition?}, Func{WorldDefinition}, Func{WorldScreen?}, string?)"/>), whatever order the frame's
/// residencies prepare in.
/// </summary>
/// <param name="inner">The session's composition, whose dresser is its <see cref="WorldSessionSceneEmitter"/>.</param>
/// <param name="captureHostFirst">Captures the world's frame for the frame being prepared when it has not been captured
/// yet; a no-op otherwise.</param>
/// <param name="resolution">The session's authored pixel extent, including the caller's resolved default, or null to
/// use the requested capture extent. It fixes the camera aspect from the first capture, independently of a residency's
/// largest previously requested extent.</param>
/// <param name="resolveResolution">Dresses the session view's saved quality and live pin, or null for unchanged views.</param>
public sealed class WorldSessionFrameSource(SdfCompositionFrameSource inner, Action captureHostFirst, WorldScreenResolution? resolution = null,
    Func<SdfViewSnapshot, uint, uint, SdfViewSnapshot>? resolveResolution = null) : ISdfFrameSource {
    private readonly List<SdfViewSnapshot> m_views = [];

    /// <inheritdoc/>
    public float FarDistance => ((ISdfFrameSource)inner).FarDistance;
    /// <inheritdoc/>
    public void ObserveBuilds(Action<Puck.SignedDistance.SdfProgram, IReadOnlyList<Puck.SignedDistance.DynamicTransform>> built) => inner.ObserveBuilds(built: built);
    /// <inheritdoc/>
    public SdfGlyphAtlas? GlyphAtlas => ((ISdfFrameSource)inner).GlyphAtlas;
    /// <inheritdoc/>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals => ((ISdfFrameSource)inner).ScreenDecals;
    /// <inheritdoc/>
    public Func<int, SdfSurfaceTextFrame?>? SurfaceTexts => ((ISdfFrameSource)inner).SurfaceTexts;
    /// <inheritdoc/>
    public IReadOnlyDictionary<int, Func<SdfScreenSurfaceTransform?>>? ScreenSurfaceTransforms => ((ISdfFrameSource)inner).ScreenSurfaceTransforms;

    /// <inheritdoc/>
    /// <remarks>The composition's (<see cref="SdfCompositionFrameSource.Waiting"/>).</remarks>
    public string? Waiting => inner.Waiting;

    /// <inheritdoc/>
    public SdfFrame? CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        captureHostFirst();

        var frame = inner.CaptureFrame(
            deltaSeconds: deltaSeconds,
            height: ((uint)(resolution?.Height ?? ((int)height))),
            interpolationAlpha: 0f,
            width: ((uint)(resolution?.Width ?? ((int)width)))
        );

        if ((frame is null) || (resolveResolution is null)) {
            return frame;
        }
        m_views.Clear();
        for (var index = 0; (index < frame.Views.Count); index++) {
            // Only the session's own snapshot is dressed here: the views after it are cameras the binder filmed, each
            // already dressed under its own name.
            m_views.Add(item: ((index == 0) ? resolveResolution(frame.Views[index], ((uint)(resolution?.Width ?? ((int)width))), ((uint)(resolution?.Height ?? ((int)height)))) : frame.Views[index]));
        }
        // The composition's frame is borrowed until its next capture; this source answers with its own copy.
        return m_frameWriter.CopyFrom(content: (frame.Content with { Views = m_views }), source: frame);
    }

    private readonly SdfFrame.Writer m_frameWriter = new();

    /// <inheritdoc/>
    /// <remarks>The residency built over this source is its one reader, so its frame's claim goes with it.</remarks>
    public void ReleaseFrames() => m_frameWriter.Release();
    /// <inheritdoc/>
    public void NotifyDeviceLost() => ((ISdfFrameSource)inner).NotifyDeviceLost();
}
