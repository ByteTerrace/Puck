using System.Numerics;
using Puck.Abstractions.Cameras;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>The inputs whose changes discard a view instance's accumulated history without reallocating it.</summary>
/// <param name="Binding">The resolved view's binding revision, including a follow in place.</param>
/// <param name="Cut">The camera's cut revision.</param>
/// <param name="Width">The output width.</param>
/// <param name="Height">The output height.</param>
/// <param name="Ceiling">The render-scale ceiling.</param>
/// <param name="Enabled">Whether temporal sampling is enabled: the view resolves temporally or a capture converges.</param>
/// <param name="Debug">The debug view mode.</param>
/// <param name="Temporal">Whether the view resolves temporally (<c>SdfWorldPackage.TemporalFragment</c>), whose
/// output converges over one period and then stands.</param>
/// <param name="Unread">The frames the instance's render graph has left it unread and absent from displayed outputs,
/// including held consumer outputs: a view shown again after it was parked renders in a new epoch.</param>
/// <param name="ViewsRate">The policy of a view that holds tiles (<c>SdfViewsRate.Interval</c> above 1), or
/// <see langword="null"/>. Changing it restarts the color history.</param>
/// <param name="LightScale">The scale the view's stored light carries (<c>SdfViewExposures.LightScaleOf</c>): the history
/// holds light at the scale it was stored at, so another scale restarts it.</param>
public readonly record struct SdfTemporalEpoch(long Binding, long Cut, uint Width, uint Height, float Ceiling, bool Enabled, int Debug, bool Temporal = false, long Unread = 0, Puck.SignedDistance.SdfViewsRate? ViewsRate = null, float LightScale = 1f);
/// <summary>A rendered camera and its sample grid, retained for motion reconstruction.</summary>
/// <param name="Camera">The camera whose basis and off-axis lens projected the sample.</param>
/// <param name="Jitter">The ray offset in render pixels.</param>
/// <param name="Width">The render width.</param>
/// <param name="Height">The render height.</param>
public readonly record struct SdfReprojectionView(CameraSnapshot Camera, Vector2 Jitter, uint Width, uint Height) {
    /// <summary>Gets the flow phase of the frame that rendered this view.</summary>
    public float FlowClock { get; init; }
    /// <summary>Gets the render lanes of the frame that rendered this view.</summary>
    public Vector4 FlowLanes { get; init; }
}
/// <summary>A view instance's accumulation epoch and scale-dependent Halton ray sequence. This state is presentation only.
/// <para>
/// History continues from one render of the instance to the next while its epoch holds and the residency's previous
/// transform tables hold, for the draws the instance's view can show, the poses the instance last rendered
/// (<see cref="SdfMotionScope.Poses"/>, of the instance's own scope): frames the instance stood through, or in which
/// only draws its view cannot show moved, break nothing.
/// </para>
/// <para>
/// A frame held for a capture renders again with the temporal inputs of its latest completed render while the view
/// shows motion, so a capture of the <c>motion</c> view reads the motion the held frame was presented with.
/// </para>
/// </summary>
public sealed class SdfTemporalHistory {
    private SdfTemporalEpoch m_epoch;
    private bool m_prepared;
    // The pose revisions the latest prepared render reads: its current tables' and its previous tables'. A prepared
    // render whose submission fails commits nothing, so history continues only from the current poses of the latest
    // render that completed (Rendered), whatever the tables uploaded for the failed one.
    private long m_poses;
    private long m_previousPoses;
    private long m_renderedPoses;
    // Whether a counted sample source drives the index, and that source's count at the epoch's first sample.
    private bool m_counted;
    private bool m_rebase = true;
    private int m_countBase;
    private SdfReprojectionView m_currentView;
    // The temporal inputs the latest completed render fed its passes, which its output stands for.
    private bool m_rendered;
    private Inputs m_standing;
    // The renders since the inputs the instance's view is rendered from last changed (Changed), and the renders it takes
    // from that change to stand: a period, or after a change of the draws its view shows alone, MovedRenders, whichever
    // an earlier change still owes more of, with a floor for trails and reused samples.
    private uint m_settled;
    private uint m_settling = SdfWorldPackage.NativeTemporalPeriod;
    // Whether the renders m_settling counts are a moved change's (MovedRenders) and no other change still owes more.
    private bool m_settlingMoved;

    /// <summary>Gets whether the view settles from a change that moved only draws it shows, the shadow layers it reads or the
    /// lights (<see cref="Changed"/>): it has rendered fewer than
    /// <see cref="MovedRenders"/> since, and no earlier change still owes renders. Its resolve then restarts a still
    /// pixel whose phase changed (<c>SdfWorldPackage.TemporalMoved</c>).</summary>
    public bool Moving => (m_settlingMoved && (m_settled < m_settling));

    /// <summary>The renders a temporally resolved view takes to stand after its inputs changed only by draws its view shows
    /// moving (<see cref="Changed"/>): the render that reprojects their pixels' history, which carries each pixel's
    /// gathered weight across the move, and one more, since the screen-space reflections read the preceding render's
    /// resolved light. Other changes take a <see cref="SdfWorldPackage.TemporalPeriod"/>. Trails and reused
    /// samples can extend either interval.</summary>
    public const uint MovedRenders = 2;
    /// <summary>The seconds within which a second moved change makes the motion recurring, and for which a temporally
    /// resolved view then renders every frame after the latest such change: longer than a body's held-rate step
    /// (<see cref="Recurring"/>). Standing is for stillness, not for the gaps between the steps of a motion: a view that
    /// stood through each gap would leave the device idle most of the time, its clock would fall, and each step's renders
    /// would then miss their refreshes. Counted in the display's frames (<see cref="RecurringFramesAt"/>).</summary>
    public const double RecurringSeconds = 1.0;
    /// <summary>The frames <see cref="RecurringSeconds"/> spans where the display's rate is unknown or unbounded: a second
    /// at 60 Hz.</summary>
    public const long RecurringFrames = 60;

    /// <summary>Returns the frames <see cref="RecurringSeconds"/> spans on a display paced at a rate: the nearest whole
    /// number of its refreshes, at least <see cref="MovedRenders"/> and one, or <see cref="RecurringFrames"/> at an unknown
    /// rate.</summary>
    /// <param name="displayHertz">The presented frames a second the host paces the display at, or zero when it is
    /// unknown or unbounded.</param>
    /// <returns>The frames.</returns>
    public static long RecurringFramesAt(int displayHertz) =>
        ((displayHertz > 0) ? Math.Max(val1: (MovedRenders + 1L), val2: (long)Math.Round(value: (RecurringSeconds * displayHertz), mode: MidpointRounding.AwayFromZero)) : RecurringFrames);
    // The frame of the latest change that moved only draws the view shows, and the last frame a recurring motion keeps the
    // view rendering through.
    private long m_movedFrame = (long.MinValue / 2);
    private long m_recurringUntil = long.MinValue;
    private SdfReprojectionView m_previousView;
    private bool m_hasPreviousView;
    // Whether the prepared render renders a held frame again with the temporal inputs of its latest completed render.
    private bool m_holding;

    /// <summary>Gets the camera and sample grid of this instance's preceding completed render, or, while a held frame
    /// renders again under the motion view, those its latest completed render read.</summary>
    public SdfReprojectionView PreviousView => (m_holding ? m_standing.PreviousView : m_previousView);
    /// <summary>Gets whether the preceding render belongs to this epoch, independently of whether jitter is enabled;
    /// while a held frame renders again under the motion view, whether its latest completed render had one.</summary>
    public bool HasPreviousView => (m_holding ? m_standing.HasPreviousView : m_hasPreviousView);

    // The presentation times of the prepared render and of the latest completed one, which a trail fades between.
    private float m_time;
    private float m_renderedTime;

    /// <summary>Returns a view's trail for the prepared render (<see cref="SdfViewTrail.ForRender"/>): faded for the time
    /// since the instance's latest completed render, or not at all before its first.</summary>
    /// <param name="trail">The view's trail.</param>
    /// <returns>The pass-block value, zero for a view that keeps none.</returns>
    public Vector2 TrailOf(SdfViewTrail trail) => trail.ForRender(seconds: (m_rendered ? (m_time - m_renderedTime) : 0f));
    /// <summary>Gets the epoch the latest render was prepared in.</summary>
    public SdfTemporalEpoch Epoch => m_epoch;
    /// <summary>Gets the number of preceding samples in the current epoch.</summary>
    public uint Frames { get; private set; }
    /// <summary>Gets the current grid's jitter cycle and the weight a moving receiver gathers.</summary>
    public uint Period { get; private set; } = SdfWorldPackage.NativeTemporalPeriod;
    /// <summary>Gets the current offset in render pixels, positive Y down; the first sample is the pixel center.</summary>
    public Vector2 Jitter => JitterAt(epoch: m_epoch, frames: Frames);

    /// <summary>Returns a centered Halton (2, 3) sample, with the first position replaced by the pixel center.</summary>
    /// <param name="index">The accumulated sample index, wrapped to the period.</param>
    /// <param name="period">The grid's cycle length.</param>
    /// <returns>The render-pixel ray offset.</returns>
    public static Vector2 Sample(uint index, uint period = SdfWorldPackage.NativeTemporalPeriod) {
        ArgumentOutOfRangeException.ThrowIfZero(period);
        index %= period;
        return ((index == 0) ? Vector2.Zero : new Vector2(x: (((float)LowDiscrepancy.RadicalInverse(index: index, radix: 2)) - 0.5f), y: (((float)LowDiscrepancy.RadicalInverse(index: index, radix: 3)) - 0.5f)));
    }
    /// <summary>Returns whether a pass in an epoch reads the previous view and the previous transform tables: the
    /// <c>motion</c> debug view does.</summary>
    /// <param name="epoch">The epoch.</param>
    /// <returns><see langword="true"/> when the previous view and poses feed the pass's pixels.</returns>
    public static bool ReadsMotion(SdfTemporalEpoch epoch) => (epoch.Debug == DebugViewModes.Motion);
    /// <summary>Prepares a render, resetting when its epoch changes or the residency's previous transform tables do not
    /// hold the poses of this instance's preceding render. A sample grid other than the preceding render's restarts the
    /// settling period (<see cref="Changed"/>), whether a dip, a recovery or a replacement graph moved it.</summary>
    /// <param name="epoch">The current reset inputs.</param>
    /// <param name="camera">The camera being rendered.</param>
    /// <param name="previousPoses">The pose revision the residency's previous transform tables hold for this render, as
    /// the instance's scope reads it (<see cref="SdfMotionScope.PreviousPoses"/>).</param>
    /// <param name="currentPoses">The pose revision its current tables hold (<see cref="SdfMotionScope.Poses"/>).</param>
    /// <param name="renderWidth">The current sample-grid width, or zero for the output width.</param>
    /// <param name="renderHeight">The current sample-grid height, or zero for the output height.</param>
    /// <param name="counted">The samples a converging capture has counted (<c>RenderGraphConvergence.Samples</c>),
    /// which then drive the index from the epoch's first render, or <see langword="null"/> when each completed render
    /// advances it.</param>
    /// <param name="held">Whether the render renders a frame held for a capture (<see cref="SdfWorldResidency.HoldsFrame"/>).
    /// Under the motion view, while the tables still hold the poses its latest completed render read
    /// (<see cref="SdfWorldTables.HoldsFrame"/>), the render reads that render's previous view and commits nothing, so
    /// every render of the held frame shows the motion it was presented with.</param>
    /// <param name="time">The presentation time of the frame the render draws, in seconds (<see cref="SdfFrame.Time"/>),
    /// which times a trail's fade from the instance's preceding render (<see cref="TrailOf"/>).</param>
    /// <param name="flowClock">The rendered frame's flow phase.</param>
    /// <param name="flowLanes">The rendered frame's world render lanes.</param>
    public void Prepare(SdfTemporalEpoch epoch, CameraSnapshot camera, long previousPoses, long currentPoses, uint renderWidth = 0, uint renderHeight = 0,
        int? counted = null, bool held = false, float time = 0f, float flowClock = 0f, Vector4 flowLanes = default) {
        var width = ((renderWidth == 0) ? epoch.Width : renderWidth);
        var height = ((renderHeight == 0) ? epoch.Height : renderHeight);

        m_time = time;
        var scale = epoch.Temporal && epoch.Width > 0 && epoch.Height > 0
            ? Math.Sqrt((double)width * height / ((double)epoch.Width * epoch.Height)) : 1d;
        var period = SdfWorldPackage.TemporalPeriod(scale);
        if (period != Period) {
            // A grid change keeps the reprojected receiver. Its stationary cycle starts anew at this phase.
            if (m_settling <= Period) { m_settling = period; }
            Period = period;
        }
        if ((m_currentView.Width != width) || (m_currentView.Height != height)) {
            Changed();
        }

        m_holding = (
            held &&
            ReadsMotion(epoch: epoch) &&
            m_rendered &&
            Continues(epoch: epoch, previousPoses: currentPoses) &&
            (m_standing.PreviousPoses == previousPoses)
        );

        if (m_holding) {
            return;
        }
        if (!Continues(epoch: epoch, previousPoses: previousPoses)) {
            Reset();
        }
        m_epoch = epoch;
        m_prepared = true;
        m_poses = currentPoses;
        m_previousPoses = previousPoses;
        m_counted = counted.HasValue;
        if (counted is { } samples) {
            if (m_rebase) {
                m_countBase = samples;
                m_rebase = false;
            }
            Frames = (Sampling(epoch: epoch) ? ((uint)(samples - m_countBase)) : 0U);
        }
        m_currentView = new SdfReprojectionView(Camera: camera, Jitter: Jitter, Width: width, Height: height) { FlowClock = flowClock, FlowLanes = flowLanes };
    }
    /// <summary>Discards history while retaining its storage: the next render starts the epoch at the pixel center with
    /// no previous view.</summary>
    public void Reset() {
        Frames = 0;
        m_hasPreviousView = false;
        m_holding = false;
        m_prepared = false;
        m_rebase = true;
    }
    /// <summary>Records that the view's rendered inputs changed this frame (a moved pose, camera or frame value): a
    /// temporally resolved view renders one more period of samples before it stands again, or, when only draws its view
    /// shows moved, the shadow layers it reads changed or a light moved or changed its output, <see cref="MovedRenders"/>.
    /// The resolve keeps the rest honest per pixel: a moved pixel carries its reprojected history, a disoccluded one
    /// restarts from its samples, and a still pixel whose phase changed restarts its window, so no pixel shows the draw,
    /// or the light's pool, where it stood.</summary>
    /// <param name="moved">Whether the change was of draws the view shows, the shadow layers it reads or the lights table,
    /// alone: the camera, the frame's values, the rest of the lighting and the grid all stood.</param>
    /// <param name="frame">The frame the change was found in, counted by the view's owner, which a moved change measures
    /// how recently the last one came by (<see cref="RecurringSeconds"/>).</param>
    /// <param name="displayHertz">The presented frames a second the host paces the display at, or zero when it is unknown
    /// or unbounded, which counts <see cref="RecurringSeconds"/> in frames (<see cref="RecurringFramesAt"/>).</param>
    /// <param name="lingers">The minimum renders needed to finish a trail (<see cref="SdfViewTrail.Renders"/>)
    /// or replace every reused phase that can still show the old light.</param>
    public void Changed(bool moved = false, long frame = 0L, int displayHertz = 0, uint lingers = 0U) {
        var owed = ((m_settled < m_settling) ? (m_settling - m_settled) : 0U);
        var needs = Math.Max(val1: (moved ? MovedRenders : Period), val2: lingers);

        m_settlingMoved = (moved && ((owed == 0U) || m_settlingMoved) && (owed <= needs));
        m_settling = Math.Max(val1: owed, val2: needs);
        m_settled = 0;
        if (moved) {
            var gap = (frame - m_movedFrame);
            var window = RecurringFramesAt(displayHertz: displayHertz);

            // Changes in the frames one settle spans are one motion's (a body's rows, then its transforms a frame later);
            // one that came after a gap the view could have stood through, but within the window, is the motion recurring.
            if ((gap > MovedRenders) && (gap <= window)) {
                m_recurringUntil = (frame + window);
            }
            m_movedFrame = frame;
        }
    }
    /// <summary>Returns whether the draws the view shows move recurringly at a frame: a moved change came more than
    /// <see cref="MovedRenders"/> frames but at most <see cref="RecurringSeconds"/> after the one before it, and no more
    /// than <see cref="RecurringSeconds"/> have passed since, each counted in the display's frames when the change was
    /// found (<see cref="RecurringFramesAt"/>). A temporally resolved view renders every such frame
    /// (<see cref="Stands"/>).</summary>
    /// <param name="frame">The frame, counted as <see cref="Changed"/> counts it.</param>
    /// <returns><see langword="true"/> while the motion recurs.</returns>
    public bool Recurring(long frame) => (frame <= m_recurringUntil);
    /// <summary>Accounts for one rendered frame. A held frame rendered again under the motion view commits no
    /// temporal inputs (<see cref="Prepare"/>).</summary>
    public void Rendered() {
        if (m_settled < uint.MaxValue) {
            m_settled++;
        }
        if (m_holding) {
            return;
        }
        m_standing = new Inputs(
            HasPreviousView: HasPreviousView,
            Jitter: Jitter,
            PreviousPoses: m_previousPoses,
            PreviousView: PreviousView
        );
        m_rendered = true;
        m_renderedTime = m_time;
        m_renderedPoses = m_poses;
        m_previousView = m_currentView;
        m_hasPreviousView = true;
        if (!m_counted && Sampling(epoch: m_epoch) && (Frames < uint.MaxValue)) {
            Frames++;
        }
    }
    /// <summary>Returns whether a render taken now would feed the instance's passes the temporal inputs its latest
    /// completed render fed them, so that render's output may stand: the same jitter, and, where the pass reads motion
    /// (<see cref="ReadsMotion"/>), the same previous view and previous poses. A temporally resolved view instead stands
    /// once its history holds <see cref="SdfWorldPackage.ConvergedRenders"/> samples and it has rendered what its latest
    /// change takes since (<see cref="Changed"/>): its converged output stands, whatever jitter would come next.</summary>
    /// <param name="epoch">The epoch a render taken now would be prepared in.</param>
    /// <param name="previousPoses">The pose revision the residency's previous transform tables would hold for that
    /// render: its current tables' revision before the frame's upload.</param>
    /// <param name="frame">The frame a render would be taken in, counted as <see cref="Changed"/> counts it: a temporally
    /// resolved view whose draws move recurringly there (<see cref="Recurring"/>) does not stand.</param>
    /// <returns><see langword="true"/> when the latest render's temporal inputs are the ones a render now would use.</returns>
    public bool Stands(SdfTemporalEpoch epoch, long previousPoses, long frame) {
        if (!m_rendered) {
            return false;
        }

        var continues = Continues(epoch: epoch, previousPoses: previousPoses);

        if (epoch.Temporal && Sampling(epoch: epoch)) {
            return (continues && (Frames > Period) && (m_settled >= m_settling) && !Recurring(frame: frame));
        }
        if (JitterAt(epoch: epoch, frames: (continues ? Frames : 0U)) != m_standing.Jitter) {
            return false;
        }

        return (
            !ReadsMotion(epoch: epoch) ||
            (
                (m_standing.HasPreviousView == continues) &&
                (
                    !continues ||
                    (
                        (m_standing.PreviousView == m_previousView) &&
                        (m_standing.PreviousPoses == previousPoses)
                    )
                )
            )
        );
    }

    private bool Continues(SdfTemporalEpoch epoch, long previousPoses) => (
        m_prepared &&
        (epoch == m_epoch) &&
        (previousPoses == m_renderedPoses)
    );
    private static bool Sampling(SdfTemporalEpoch epoch) => (epoch.Enabled && (epoch.Debug == 0));
    private Vector2 JitterAt(SdfTemporalEpoch epoch, uint frames) => (Sampling(epoch: epoch) ? Sample(index: frames, period: Period) : Vector2.Zero);

    private readonly record struct Inputs(Vector2 Jitter, bool HasPreviousView, SdfReprojectionView PreviousView, long PreviousPoses);
}
