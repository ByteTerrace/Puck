using System.Numerics;
using Puck.Maths;
using Puck.SdfVm.Views;

namespace Puck.World.Client;

/// <summary>
/// The complete live view state of one occupied seat. It is born and dies with <see cref="SeatController"/> and is
/// the sole owner of play-camera yaw/pitch, compiled live rig, and smoothing. Input adapters mutate it; movement,
/// local rendering, away rendering, and read-back all observe it.
/// </summary>
public sealed class WorldSeatViewState {
    private readonly Lock m_gate = new();
    private readonly SdfCameraBoomFollower m_boom = new();
    private readonly WorldCameraClearance m_clearance = new();
    private readonly WorldCameraViewTransition m_viewTransition = new();

    private Quaternion m_upAlignment = Quaternion.Identity;
    private Vector3 m_alignedUp = Vector3.UnitY;
    private readonly WorldCameraRigCompiler.Cache m_rigCache = new();

    /// <summary>Gets the seat's authored framings (<c>views.framings</c>): the row it holds and how far its camera has
    /// eased onto it. Read and advanced on the thread that presents frames.</summary>
    public WorldSeatFramings Framings { get; } = new();
    /// <summary>Gets the seat view's cut through the walls on its centre ray (a camera program's <c>cut</c> op).</summary>
    public WorldViewCut Cut { get; } = new();

    // Within this much of the antipode the world-derived alignment carries no usable twist and is not taken at all:
    // cos(10 degrees) from straight down.
    private const float AntipodeGuard = -0.985f;
    // How much of the world-derived alignment is taken back per update once it is trustworthy again. Small enough
    // that the carried frame is what the seat feels moment to moment, large enough that a lap's accumulated drift is
    // gone within a second of leaving the pole.
    private const float ReanchorFraction = 0.08f;

    // The rider camera the seat frames through, and the views it was last substituted into and gave.
    private string? m_riderCamera;
    private WorldViewDefaults? m_riderSource;
    private WorldViewDefaults? m_riderViews;

    /// <summary>Returns the views this seat frames through: the routed world's own, or, while the seat rides or drives a
    /// body whose kit authors a rider camera (<see cref="WorldMount.Camera"/>), the same section with that program in
    /// the seat rig's place (<see cref="WorldCameraPrograms.RiderViews"/>). Taking or leaving a rider camera drops the
    /// requested boom distance, which was a zoom of the other rig.</summary>
    /// <param name="views">The routed world's views section.</param>
    /// <param name="camera">The rider camera's program name, or <see langword="null"/> while the seat rides nothing
    /// that authors one.</param>
    /// <returns>The views every camera read of this seat's frame takes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="views"/> is <see langword="null"/>.</exception>
    public WorldViewDefaults Ride(WorldViewDefaults views, string? camera) {
        ArgumentNullException.ThrowIfNull(argument: views);

        lock (m_gate) {
            if (!string.Equals(a: camera, b: m_riderCamera, comparisonType: StringComparison.Ordinal)) {
                m_riderCamera = camera;
                m_riderSource = null;
                m_riderViews = null;
                m_distance = null;
            }

            // The views this seat already frames through pass unchanged, so a reader may hand either.
            if (ReferenceEquals(objA: m_riderViews, objB: views)) {
                return views;
            }

            if (!ReferenceEquals(objA: m_riderSource, objB: views)) {
                m_riderSource = views;
                m_riderViews = WorldCameraPrograms.RiderViews(views: views, camera: camera);
            }

            return m_riderViews!;
        }
    }
    /// <summary>Returns the views this seat frames through for the camera it last took (<see cref="Ride"/>): what a
    /// reader outside the frame (its input, a read-back) hands this seat's view in place of the world's own.</summary>
    /// <param name="views">The routed world's views section.</param>
    /// <returns>The views with the seat's rider camera in the seat rig's place, if it has one.</returns>
    public WorldViewDefaults Framing(WorldViewDefaults views) => Ride(views: views, camera: Volatile.Read(location: ref m_riderCamera));

    private float m_pitch;
    private float m_yaw;
    // Whether the seat frames a fixed view: its rig reaches no orbit op (WorldCameraPrograms.SeatOrbit), so no look
    // input, follow, crossing or jump turns its look. The live yaw is then the way the rig's own picture faces
    // (NotePresented), so the frame the seat's movement resolves in is the picture's. Read as the seat's framing is
    // resolved (ResolveChase).
    private bool m_fixed;
    private float? m_distance;
    // The authority claim, pose epoch, carry epoch, heading and yaw reference of the body the live yaw last observed
    // (ObserveBody).
    private float m_observedHeading;
    private int m_observedPose;
    private int m_observedCarry;
    private ulong m_observedRoute = ulong.MaxValue;
    private WorldSeatYawReference m_observedReference;

    /// <summary>Returns the requested boom distance, or the authored orbit distance before the first input.</summary>
    public float BoomDistance(WorldViewDefaults views) {
        views = Framing(views: views);

        lock (m_gate) {
            return (RequestedDistance(views: views) ?? AuthoredDistance(views: views));
        }
    }

    private float? RequestedDistance(WorldViewDefaults views) =>
        (((m_distance is { } distance) && (views.SeatControl.Boom is { } boom))
            ? Math.Clamp(distance, boom.Minimum, boom.Maximum) : null);
    private static float AuthoredDistance(WorldViewDefaults views) => (WorldCameraPrograms.SeatOrbit(views: views)?.Distance ?? 0f);

    /// <summary>Moves the requested distance within the world's bounds; the existing boom follower eases the eye.</summary>
    /// <param name="units">Positive input moves closer.</param>
    /// <param name="views">The routed world's camera structure.</param>
    public void MoveBoom(float units, WorldViewDefaults views) {
        views = Framing(views: views);

        if (!float.IsFinite(f: units) || (views.SeatControl.Boom is not { } boom)) { return; }
        lock (m_gate) {
            m_distance = Math.Clamp(((m_distance ?? AuthoredDistance(views: views)) - (units * boom.Step)), boom.Minimum, boom.Maximum);
        }
    }

    // What the last fixed tick's view advance moved the live look by, and where it started, so a frame between ticks
    // can present the look where the body it frames is drawn (see PresentedLook).
    // The step of a tick still executing beside the frame (CompleteTick's held form), taken back whole from the
    // presented look until the tick is collected (PresentHeldStep).
    private float m_heldPitchStep;
    private float m_heldYawStep;
    private bool m_holdsStep;
    private float m_tickPitchStep;
    private float m_tickStartPitch;
    private float m_tickStartYaw;
    private float m_tickYawStep;
    private long m_cutRevision;
    private long m_observedBoomCut;
    private long m_observedRigRevision;

    /// <summary>Gets the camera cut revision, including a replaced authored rig and an explicit recenter.</summary>
    public long CutRevision {
        get {
            lock (m_gate) {
                if ((m_observedBoomCut != m_boom.CutRevision) || (m_observedRigRevision != m_rigCache.Revision)) {
                    m_observedBoomCut = m_boom.CutRevision;
                    m_observedRigRevision = m_rigCache.Revision;
                    m_cutRevision++;
                }
                return m_cutRevision;
            }
        }
    }
    public float Pitch { get { lock (m_gate) { return m_pitch; } } }
    public float Yaw { get { lock (m_gate) { return m_yaw; } } }

    private float m_fieldOfView;
    private Vector3 m_presentedEye;
    private Vector3 m_presentedTarget;

    /// <summary>Gets the vertical field of view, in radians, of the seat camera the presenter last framed, or zero
    /// before any frame (a headless World frames none).</summary>
    public float FieldOfView { get { lock (m_gate) { return m_fieldOfView; } } }
    /// <summary>Gets the eye, in world metres, of the seat camera the presenter last framed: after every framing that
    /// follows the chase eye's clearance (a door, a screen, a tabletop, a framing row), so the camera the seat's view
    /// renders; zero before any frame.</summary>
    public Vector3 PresentedEye { get { lock (m_gate) { return m_presentedEye; } } }
    /// <summary>Gets the point, in world metres, the seat camera the presenter last framed looks at; zero before any
    /// frame.</summary>
    public Vector3 PresentedTarget { get { lock (m_gate) { return m_presentedTarget; } } }

    /// <summary>Records the seat camera the presenter framed this seat with, for the camera read-back.</summary>
    /// <param name="eye">The camera's eye, in world metres.</param>
    /// <param name="target">The point the camera looks at, in world metres.</param>
    /// <param name="fieldOfView">The camera's vertical field of view, in radians.</param>
    public void NotePresented(Vector3 eye, Vector3 target, float fieldOfView) {
        lock (m_gate) {
            m_presentedEye = eye;
            m_presentedTarget = target;
            m_fieldOfView = fieldOfView;

            var facing = (target - eye);

            // A fixed view looks the way its rig points; one looking straight down or up faces no way, and keeps the yaw
            // it has.
            if (m_fixed && (((facing.X * facing.X) + (facing.Z * facing.Z)) > FixedFacingFloor)) {
                var yaw = VectorFunctions.YawOf(facing: facing);

                if ((yaw != m_yaw) || (m_pitch != 0f)) {
                    (m_yaw, m_pitch, m_tickStartYaw, m_tickStartPitch) = (yaw, 0f, yaw, 0f);
                    CutTickStep();
                }
            }
        }
    }
    // The least squared level length, in square metres, of a fixed view's direction that still names a yaw.
    private const float FixedFacingFloor = 1e-8f;
    // Turns the live yaw: the one door every turn of the look goes through, which a fixed view refuses.
    private void TurnTo(float yaw) {
        if (!m_fixed) { m_yaw = yaw; }
    }

    /// <summary>Whether look rotates at the first-person eye and steers the upright body.</summary>
    public bool FirstPersonLook { get { lock (m_gate) { return m_viewTransition.LookFirstPerson; } } }
    /// <summary>Whether this seat requests first person.</summary>
    public bool FirstPerson { get { lock (m_gate) { return m_viewTransition.FirstPerson; } } }

    /// <summary>Sets an explicit view; null restores authored state and automatic preference.</summary>
    public void SetView(bool? first) { lock (m_gate) { m_viewTransition.SetView(first: first); } }
    /// <summary>Sets an explicit automatic preference; null restores the portable/author default.</summary>
    public void SetAutomaticFirstPerson(bool? enabled) { lock (m_gate) { m_viewTransition.SetAutomatic(enabled: enabled); } }
    /// <summary>Resolves the automatic preference.</summary>
    public bool AutomaticFirstPerson(WorldSeatViewControl control, WorldSeatCameraFeel feel) {
        lock (m_gate) { return m_viewTransition.Automatic(control: control, feel: feel); }
    }

    /// <summary>Gets the last frame's opacity for the body's stamp in this seat's own view: the lesser of what the chase
    /// eye's clearance and first-person transition left and what a held framing left (<see cref="WorldSeatFramings.Hide"/>).</summary>
    public float BodyOpacity { get { lock (m_gate) { return MathF.Min(x: m_clearance.BodyOpacity, y: Framings.BodyOpacity); } } }
    /// <summary>Gets the one body this seat's view fades at the last frame and its opacity: the body a held framing's eye
    /// is entering (<see cref="WorldSeatFramings.SubjectBody"/>) while it stands nearer hidden than the seat's own, else
    /// the seat's own body (an entity index of -1) at <see cref="BodyOpacity"/>. A view fades one body: a camera leaving
    /// its own head for another body's eye is near only one of them at a time.</summary>
    public (int Body, float Opacity) Fade {
        get {
            lock (m_gate) {
                var own = MathF.Min(x: m_clearance.BodyOpacity, y: Framings.BodyOpacity);

                return (((Framings.SubjectBody >= 0) && (Framings.SubjectOpacity < own))
                    ? (Framings.SubjectBody, Framings.SubjectOpacity)
                    : (-1, own));
            }
        }
    }

    // The rig's authored pitch, for the live-pitch clamp: a BOUND pitch has no single authored value, so the clamp
    // is taken about the rest angle.
    private static float AuthoredPitch(WorldViewDefaults views) => (WorldCameraPrograms.SeatOrbit(views: views)?.Pitch.Value.Literal ?? 0f);

    // Measure the change against the resolved chase, so a selected or state-bound orbit contributes its actual aim.
    internal bool AdoptFramingLook(Vector3 direction, Vector3 chaseDirection, WorldViewDefaults views, Quaternion bodyOrientation, IWorldCameraProgramRig chase) {
        if ((VectorFunctions.NormalizeOr(value: direction, fallback: Vector3.Zero) == Vector3.Zero) ||
            (VectorFunctions.NormalizeOr(value: chaseDirection, fallback: Vector3.Zero) == Vector3.Zero)) {
            return false;
        }

        var up = Vector3.Transform(value: Vector3.UnitY, rotation: bodyOrientation);
        var alignment = CarriedUpAlignment(up: up);
        var local = Vector3.Transform(value: direction, rotation: Quaternion.Conjugate(value: alignment));
        var look = chase.Look;
        var yawChange = (VectorFunctions.YawOf(facing: local) - VectorFunctions.YawOf(facing: chaseDirection));
        var pitchChange = (VectorFunctions.PitchOf(facing: chaseDirection) - VectorFunctions.PitchOf(facing: local));
        var referenceYaw = WorldSeatCameraResolver.Look(yawReference: views.SeatControl.YawReference, bodyOrientation: bodyOrientation, liveYaw: 0f, livePitch: 0f).Yaw;

        lock (m_gate) {
            if (m_fixed) { return false; }
            m_yaw = VectorFunctions.WrapAngle(radians: (look.Yaw + yawChange - referenceYaw));
            m_pitch = ClampLivePitch(authoredPitch: AuthoredPitch(views: views), control: views.SeatControl, livePitch: (look.Pitch + pitchChange));
            m_tickStartYaw = m_yaw;
            m_tickStartPitch = m_pitch;
            CutTickStep();
            m_boom.Reseed();
            chase.Look = look with { Yaw = (m_yaw + referenceYaw), Pitch = m_pitch };
        }

        return true;
    }

    // min/max pitch bound the TOTAL orbit pitch (the authored rig's pitch plus the live delta), so the live
    // delta is clamped against the bounds shifted by the authored pitch.
    private static float ClampLivePitch(float livePitch, float authoredPitch, WorldSeatViewControl control) => Math.Clamp(
        value: livePitch,
        min: (control.MinPitch - authoredPitch),
        max: (control.MaxPitch - authoredPitch)
    );

    /// <summary>The rotation carrying world up to the seat's own up, CARRIED across updates rather than rebuilt.
    /// Both the seat camera's boom and the movement composition ride this, so what the seat pushes and what it looks
    /// through are laid onto the surface by the same rotation.</summary>
    /// <remarks>
    /// <para>Rebuilding it from world up each update is what pins a seat at the bottom of a planetoid. The shortest
    /// arc from world up to a seat's up has no defined twist when the two are opposite, so approaching that point
    /// the twist swings further and further on smaller and smaller changes in up — the control frame spins, and the
    /// seat cannot hold a heading long enough to walk out. Transporting the held rotation by the tick's own (tiny)
    /// change in up has no such point anywhere: it is the same reason WorldBody carries its frame instead of
    /// rebuilding it.</para>
    /// <para>Transport alone would drift, because parallel transport around a closed loop on a curved surface comes
    /// back rotated. So the carried rotation is eased back toward the world-derived one wherever THAT is trustworthy,
    /// and left alone where it is not. The seat gets a frame with no singular point and no accumulating drift, and
    /// the easing is visible as the camera settling rather than as control changing under it.</para>
    /// <para>Idempotent within an update: the camera and the movement composition both ask, and the second ask sees
    /// an unchanged up and returns the same rotation rather than easing twice.</para>
    /// </remarks>
    /// <param name="up">The seat body's current unit up axis.</param>
    /// <returns>The carried alignment.</returns>
    public Quaternion CarriedUpAlignment(Vector3 up) {
        if (up.LengthSquared() <= 0f) {
            lock (m_gate) {
                return m_upAlignment;
            }
        }

        up = Vector3.Normalize(value: up);

        lock (m_gate) {
            // TRANSPORT only when the axis actually moved. An unchanged up carries the held rotation nowhere.
            if (up != m_alignedUp) {
                m_upAlignment = Quaternion.Normalize(value: (VectorFunctions.ShortestArc(
                    from: m_alignedUp,
                    to: up
                ) * m_upAlignment));
                m_alignedUp = up;
            }

            // RE-ANCHOR every time, even when the axis did not move — especially then.
            //
            // Transport accumulates: a lap of a planetoid comes back rotated by the surface's holonomy, and that
            // twist is a real rotation of the frame the seat pushes against. It is meant to be eased out against the
            // world-derived alignment. Skipping the ease whenever up is unchanged skips it exactly where it matters
            // most, because up stops changing the moment the seat is back on level ground: the twist earned out
            // exploring would freeze there permanently, silently turning "forward" for the rest of the session, and
            // the next thing to disturb up — a jump — would jerk it.
            if (up.Y > AntipodeGuard) {
                m_upAlignment = Quaternion.Normalize(value: Quaternion.Slerp(
                    amount: ReanchorFraction,
                    quaternion1: m_upAlignment,
                    quaternion2: VectorFunctions.ShortestArc(
                        from: Vector3.UnitY,
                        to: up
                    )
                ));
            }

            return m_upAlignment;
        }
    }
    /// <summary>The follow camera's step: eases the live facing yaw so it closes on
    /// <paramref name="targetYaw"/> (the body's heading — "behind the body") by the fraction
    /// <c>1 - exp(-rate · dt)</c>. Presentation-only; a World yaw reference is required by the validator. Camera
    /// program orbit offsets are deliberately excluded, so a state-bound look-behind angle never turns the body.</summary>
    /// <param name="targetYaw">The heading to close on, in radians.</param>
    /// <param name="rate">The exponential closing rate per second.</param>
    /// <param name="deltaSeconds">The step.</param>
    public void Follow(float targetYaw, float rate, float deltaSeconds) {
        var fraction = FirstOrderLag.Alpha(
            deltaSeconds: deltaSeconds,
            rate: rate
        );

        lock (m_gate) {
            var current = VectorFunctions.WrapAngle(radians: m_yaw);
            var delta = VectorFunctions.WrapAngle(radians: (targetYaw - current));

            TurnTo(yaw: VectorFunctions.WrapAngle(radians: (m_yaw + (delta * fraction))));
        }
    }
    /// <summary>Opens a fixed tick's view advance: the look as it stands now is where this tick's step starts. A step
    /// still held from the tick before is presented first.</summary>
    public void BeginTick() {
        lock (m_gate) {
            PresentHeld();
            m_tickStartYaw = m_yaw;
            m_tickStartPitch = m_pitch;
        }
    }
    /// <summary>Closes a fixed tick's view advance: whatever the tick moved the look by (stick and gyro nudges, a
    /// follow, a held recenter) is the step a frame between this tick and the next interpolates across.</summary>
    /// <param name="held">Whether the tick that carries this step is about to execute beside the frame. The step is
    /// then held: a frame keeps presenting the look across the previous tick's step, as the body it frames is still
    /// drawn between the previous tick's poses, until the tick is collected (<see cref="PresentHeldStep"/>).
    /// <see langword="false"/> presents the step at once, for a seat whose world takes no tick now (paused, not due,
    /// or clocked by another process).</param>
    public void CompleteTick(bool held = false) {
        lock (m_gate) {
            var yawStep = VectorFunctions.WrapAngle(radians: (m_yaw - m_tickStartYaw));
            var pitchStep = (m_pitch - m_tickStartPitch);

            if (held) {
                m_heldYawStep = yawStep;
                m_heldPitchStep = pitchStep;
                m_holdsStep = true;
            } else {
                m_tickYawStep = yawStep;
                m_tickPitchStep = pitchStep;
            }
        }
    }
    /// <summary>Presents the step <see cref="CompleteTick"/> held, once the tick that carried it has been collected
    /// and its poses delivered: from here a frame interpolates across it. A no-op when no step is held.</summary>
    public void PresentHeldStep() {
        lock (m_gate) {
            PresentHeld();
        }
    }

    private void PresentHeld() {
        if (!m_holdsStep) {
            return;
        }

        m_tickYawStep = m_heldYawStep;
        m_tickPitchStep = m_heldPitchStep;
        m_heldYawStep = 0f;
        m_heldPitchStep = 0f;
        m_holdsStep = false;
    }
    /// <summary>
    /// <para>Returns the live look a frame presents at <paramref name="interpolationAlpha"/> of the way from the
    /// previous fixed tick to the current one.</para>
    /// <para>Stick and gyro look integrate once per fixed tick, and that tick's yaw is the facing a steering seat
    /// turns its body to. The body is drawn interpolated between its last two tick poses, so a camera on the live
    /// yaw would sit a tick ahead of the body it frames and move in tick-sized steps. Taking back the part of the
    /// last tick's step the frame has not reached puts the camera on the interpolation the body is drawn with.
    /// Only the tick's own step is interpolated: a pointer nudge between ticks moves the live look and shows at
    /// once.</para>
    /// </summary>
    /// <param name="interpolationAlpha">How far the frame sits between the last two fixed ticks, in <c>[0, 1]</c>.</param>
    /// <returns>The presented live yaw and pitch, in radians.</returns>
    public (float Yaw, float Pitch) PresentedLook(float interpolationAlpha) {
        var lag = (1f - Math.Clamp(
            max: 1f,
            min: 0f,
            value: interpolationAlpha
        ));

        lock (m_gate) {
            return (VectorFunctions.WrapAngle(radians: ((m_yaw - m_heldYawStep) - (m_tickYawStep * lag))), ((m_pitch - m_heldPitchStep) - (m_tickPitchStep * lag)));
        }
    }

    // A cut has no tick step to interpolate across: the look lands where it was put.
    private void CutTickStep() {
        m_tickYawStep = 0f;
        m_tickPitchStep = 0f;
        m_heldYawStep = 0f;
        m_heldPitchStep = 0f;
        m_holdsStep = false;
    }

    /// <summary>The chase boom's second-order ease: eases <paramref name="eye"/> toward <paramref name="target"/> by
    /// <paramref name="dynamics"/> while this seat frames through its own chase rig.</summary>
    /// <param name="dynamics">The chase rig's reported response.</param>
    /// <param name="enabled">Whether the boom should ease this frame — <see langword="false"/> reseeds and passes
    /// the pose through untouched.</param>
    /// <param name="deltaSeconds">The frame step.</param>
    /// <param name="eye">The resolved eye, eased in place.</param>
    /// <param name="target">The resolved target, read but never moved.</param>
    public void Follow(in SdfCameraDynamics dynamics, bool enabled, float deltaSeconds, ref Vector3 eye, ref Vector3 target) {
        lock (m_gate) {
            if (enabled) {
                m_boom.Apply(
                    deltaSeconds: deltaSeconds,
                    dynamics: in dynamics,
                    eye: ref eye,
                    target: ref target
                );
            } else if (m_boom.Seeded) {
                m_boom.Reseed();
            }
        }
    }
    /// <summary>Places the chase eye clear of geometry and of the framed body on this seat's spring arm
    /// (<see cref="WorldCameraClearance.Resolve"/>) by the program's authored clearance, passes it through where the
    /// program authors none, or, when <paramref name="enabled"/> is <see langword="false"/>, drops the arm's eased
    /// state and passes the eye through.</summary>
    /// <param name="enabled">Whether the seat frames its own body through its chase rig in the world it is presented
    /// in this frame.</param>
    /// <param name="field">The static geometry the eye keeps out of, or <see langword="null"/> for none.</param>
    /// <param name="eye">The eye the eased boom resolved, in world units; placed in place.</param>
    /// <param name="target">The point the eye looks at, in world units.</param>
    /// <param name="subject">The body the eye frames and keeps out of.</param>
    /// <param name="up">The seat's up axis.</param>
    /// <param name="dynamics">The chase rig's boom dynamics, which the arm eases on.</param>
    /// <param name="deltaSeconds">The frame step, in seconds.</param>
    /// <returns>The near-plane distance, in world units, the eye's image begins at
    /// (<see cref="WorldCameraClearance.Near"/>); zero when <paramref name="enabled"/> is <see langword="false"/>.</returns>
    /// <param name="clearance">The resolved program's clearance, full-size, or <see langword="null"/> for none.</param>
    /// <param name="control">The world's seat-camera control, whose automatic first-person policy the view reads.</param>
    /// <param name="scale">The perceived body's live scale.</param>
    /// <param name="firstPerson">The resolved program's authored first-person destination.</param>
    /// <param name="feel">The portable automatic pull-in preference.</param>
    /// <param name="viewForward">The rig's look direction before boom smoothing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="control"/> is <see langword="null"/>.</exception>
    public float Clear(bool enabled, WorldQueryField? field, ref Vector3 eye, ref Vector3 target, in WorldChaseBody subject, Vector3 up, in SdfCameraDynamics dynamics, float deltaSeconds,
        SdfCameraClearance? clearance, WorldSeatViewControl control, float scale = 1f,
        SdfCameraFirstPerson? firstPerson = null, WorldSeatCameraFeel? feel = null, Vector3? viewForward = null) {
        ArgumentNullException.ThrowIfNull(argument: control);

        lock (m_gate) {
            if (!enabled) {
                m_clearance.Pass(
                    desiredEye: eye,
                    target: target
                );
                m_viewTransition.Reset();

                return 0f;
            }

            var forward = (viewForward ?? Vector3.Normalize(value: (target - eye)));
            var authoredLength = Vector3.Distance(value1: eye, value2: target);

            if (clearance is { } authored) {
                eye = m_clearance.Resolve(
                    clearance: in authored,
                    deltaSeconds: deltaSeconds,
                    desiredEye: eye,
                    dynamics: in dynamics,
                    field: field,
                    scale: scale,
                    subject: in subject,
                    target: target,
                    up: up
                );
            } else {
                m_clearance.Pass(desiredEye: eye, target: target);
            }
            if (firstPerson is { } destination) {
                var head = subject.Point(local: destination.EyePoint);
                var probe = clearance.GetValueOrDefault();
                var automatic = m_viewTransition.Automatic(control: control, feel: (feel ?? WorldSeatCameraFeel.Default));
                // The room is a sweep of the field that only the automatic pull-in reads.
                var room = (m_viewTransition.ReadsRoom(authored: in destination, automatic: control.AutoFirstPerson, enabled: automatic)
                    ? (m_clearance.AvailableRoom(backward: -forward, eyeRadius: probe.EyeRadius, field: field, head: head, length: authoredLength, retractionSkin: probe.RetractionSkin, scale: scale) / scale)
                    : float.NaN);

                m_viewTransition.Advance(destination, control.AutoFirstPerson, automatic, room, deltaSeconds);
                m_clearance.ApplyView(m_viewTransition, head, forward, (destination.HideRadius * scale));
                eye = m_clearance.Eye;
            } else {
                m_viewTransition.Reset();
            }
            target = m_clearance.Target;

            return m_clearance.Near;
        }
    }
    /// <summary>Returns the chase eye's latest placement (<see cref="WorldCameraClearance.Describe"/>).</summary>
    /// <returns>The read-back text.</returns>
    public string DescribeClearance() {
        lock (m_gate) {
            return $"{m_viewTransition.Describe()} {m_clearance.Describe()}";
        }
    }
    /// <summary>The total orbit pitch — the authored rig pitch plus the live delta — in radians.</summary>
    public float LogicalPitch(WorldViewDefaults views) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: views);

        lock (m_gate) {
            return (AuthoredPitch(views: views) + m_pitch);
        }
    }
    /// <summary>Returns the live look a steered camera application's first-person rig looks along: the presented yaw
    /// over the yaw reference and the whole presented pitch, the seat rig's authored pitch included, so the lens
    /// looks exactly where <see cref="LogicalYaw"/> and <see cref="LogicalPitch"/> say the seat aims, the direction
    /// its movement composes against.</summary>
    /// <param name="views">The routed world's views section.</param>
    /// <param name="bodyOrientation">The perceived body's orientation.</param>
    /// <param name="interpolationAlpha">How far the frame sits between the last two fixed ticks, in <c>[0, 1]</c>.</param>
    /// <param name="level">Whether the look's pitch is the seat's live pitch alone, level at rest, leaving out the seat
    /// rig's authored pitch, which is its boom's elevation above the body: a framing row the player aims from the face
    /// (<see cref="WorldSeatFraming.Look"/>) looks level until the player looks up or down.</param>
    /// <returns>The look sample.</returns>
    public SdfCameraLook ApplicationLook(WorldViewDefaults views, Quaternion bodyOrientation, float interpolationAlpha, bool level = false) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: views);

        var (yaw, pitch) = PresentedLook(interpolationAlpha: interpolationAlpha);

        return WorldSeatCameraResolver.Look(
            bodyOrientation: bodyOrientation,
            livePitch: ((level ? 0f : AuthoredPitch(views: views)) + pitch),
            liveYaw: yaw,
            yawReference: views.SeatControl.YawReference
        );
    }
    public float LogicalYaw(WorldViewDefaults views, Quaternion bodyOrientation) {
        // The seat's FACING — what steering writes and movement frames against: the live look yaw over the yaw
        // reference, and nothing of the camera program. The rig's orbit yaw (authored or state-bound — look behind)
        // is where the EYE sits relative to the facing; folding it in here is what once made "look behind" turn the
        // body round with the camera.
        var bodyYaw = ((views.SeatControl.YawReference == WorldSeatYawReference.Body)
            ? VectorFunctions.YawOf(attitude: bodyOrientation)
            : 0f
        );

        lock (m_gate) {
            return VectorFunctions.WrapAngle(radians: (m_yaw + bodyYaw));
        }
    }
    /// <summary>Turns the look by a player's own input: a pointer drag, a look stick or a gyro.</summary>
    /// <param name="input">The look direction, +X right and +Y up.</param>
    /// <param name="yawScale">Radians of yaw per unit of <paramref name="input"/>'s X.</param>
    /// <param name="pitchScale">Radians of pitch per unit of <paramref name="input"/>'s Y.</param>
    /// <param name="preference">The seat's camera feel, whose inversions apply.</param>
    /// <param name="views">The document's view defaults.</param>
    /// <returns>The yaw the look turned by, in radians.</returns>
    public float Nudge(Vector2 input, float yawScale, float pitchScale, WorldSeatCameraFeel preference, WorldViewDefaults views) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: preference);
        ArgumentNullException.ThrowIfNull(argument: views);

        var control = views.SeatControl;
        var authoredPitch = AuthoredPitch(views: views);

        // Input is semantic look direction (+X right, +Y up). OrbitRig stores the eye's offset around the target,
        // so the corresponding orbit angles move in the opposite direction.
        var turn = -((input.X * yawScale) * (preference.InvertYaw
            ? -1f
            : 1f));

        lock (m_gate) {
            if (m_fixed) { return 0f; }
            m_yaw = VectorFunctions.WrapAngle(radians: (m_yaw + turn));
            m_pitch = ClampLivePitch(
                authoredPitch: authoredPitch,
                control: control,
                livePitch: (m_pitch - ((input.Y * pitchScale) * (preference.InvertPitch
                ? -1f
                : 1f)))
            );
        }

        return turn;
    }
    /// <summary>Returns the rotation of the world a mapped arrival turns its traveler by: the boundary pair's yaw delta
    /// (<see cref="WorldFrameIsometry.YawDelta"/>, the arrival yaw less the departure yaw) as a turn about world up.</summary>
    /// <param name="yawDelta">The arrival's yaw delta, fixed-point radians.</param>
    /// <returns>The turn.</returns>
    public static Quaternion ArrivalTurn(Puck.Maths.FixedQ4816 yawDelta) => Quaternion.CreateFromAxisAngle(
        angle: ((float)yawDelta),
        axis: Vector3.UnitY
    );
    /// <summary>Carries the seat's view through an in-place crossing (a turned door or seam within the authority the
    /// seat is routed to) that turns its traveler by <paramref name="turn"/>, so the seat looks through the door it
    /// walked through as a window onto the same door showed it (<see cref="KeepPlace"/>). A crossing that hands the
    /// traveler to another authority turns the view through <see cref="ObserveBody"/> instead.</summary>
    /// <param name="turn">The crossing's turn (<see cref="ArrivalTurn"/>).</param>
    /// <param name="yawReference">The yaw reference of the world the seat is framed in.</param>
    public void Cross(Quaternion turn, WorldSeatYawReference yawReference) {
        lock (m_gate) {
            KeepPlace(
                boomTurn: turn,
                yawTurn: ((yawReference == WorldSeatYawReference.World) ? VectorFunctions.YawOf(attitude: turn) : 0f)
            );
        }
    }
    // The one way a view keeps its place around a body that turned without the look steering it (a crossing, a carry,
    // a jump): the live yaw takes the part of the turn its reference does not already ride, and the eased boom, which
    // holds the eye's offset in world axes, turns whole. A cut, so no tick step is interpolated across it.
    private void KeepPlace(float yawTurn, Quaternion boomTurn) {
        TurnTo(yaw: VectorFunctions.WrapAngle(radians: (m_yaw + yawTurn)));
        m_boom.Rotate(rotation: boomTurn);
        CutTickStep();
    }
    /// <summary>Resets the live orbit and boom to the authored frame: behind the body (see <see cref="RecenterLook"/>),
    /// at the authored pitch and distance, with the eased boom reseeded.</summary>
    /// <param name="heading">The body's authoritative heading, in radians about world up.</param>
    /// <param name="views">The live seat view structure, whose yaw reference decides what the live yaw rides on.</param>
    public void Recenter(float heading, WorldViewDefaults views) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: views);

        lock (m_gate) {
            TurnTo(yaw: BehindYaw(heading: heading, views: views));
            m_pitch = 0f;
            m_distance = null;
            m_boom.Reseed();
            CutTickStep();
        }
    }
    // The live yaw that seats the camera behind a body heading: nothing under a body-relative reference (the yaw rides
    // the body's own heading), the heading itself under a world one.
    private static float BehindYaw(float heading, WorldViewDefaults views) => BehindYaw(heading: heading, yawReference: views.SeatControl.YawReference);
    private static float BehindYaw(float heading, WorldSeatYawReference yawReference) => ((yawReference == WorldSeatYawReference.Body)
        ? 0f
        : VectorFunctions.WrapAngle(radians: heading));
    /// <summary>Carries the seat's view through any in-place portal crossings (<see cref="Puck.World.Protocol.EntityContinuityKind.Carry"/>)
    /// delivered by a remote authority under the current route claim (<see cref="KeepPlace"/>).</summary>
    /// <param name="routeEpoch">The seat's authority claim epoch; carries are taken only under the claim last observed.</param>
    /// <param name="carries">The routed endpoint's carry log.</param>
    /// <param name="index">The routed body's entity index.</param>
    /// <param name="yawReference">The yaw reference of the world the seat is framed in.</param>
    /// <param name="clockOwnedHere">Whether this process steps the routed world, whose crossings turn the view through
    /// <see cref="Cross"/> instead.</param>
    /// <returns>The net yaw turn the carries applied to the body, in radians; zero for none.</returns>
    public float ObserveCarry(ulong routeEpoch, Puck.World.Protocol.WorldPoseCarries carries, int index, WorldSeatYawReference yawReference, bool clockOwnedHere) {
        var current = carries.Epoch(index: index);
        var turnApplied = 0f;

        lock (m_gate) {
            if (!clockOwnedHere && (m_observedRoute == routeEpoch) && (m_observedCarry != current)) {
                if (carries.TrySince(index: index, since: m_observedCarry, carry: out var carry)) {
                    var yawDelta = VectorFunctions.YawOf(attitude: carry.Rotation);

                    if (yawDelta != 0f) {
                        KeepPlace(
                            boomTurn: carry.Rotation,
                            yawTurn: ((yawReference == WorldSeatYawReference.World) ? yawDelta : 0f)
                        );
                        turnApplied = yawDelta;
                    }
                }
            }
            m_observedCarry = current;
        }

        return turnApplied;
    }
    /// <summary>Carries a body that jumped into the live look. A jump is a new authority claim (a door, seam or spawn
    /// that handed the body to another world, or the seat routed to another body) or, under the same claim, a new pose
    /// epoch (posed, teleported, its model switched). The first body a view frames has no place to keep, so the orbit
    /// starts behind it. A first-person look is the body's facing, and the facing it steers the body to, so a jump's
    /// heading commands it: the look lands level on that heading and keeps nothing of where it pointed before. A
    /// third-person look does what <paramref name="control"/>'s <see cref="WorldSeatViewControl.Jump"/> says: it keeps
    /// its place around the body (<see cref="KeepPlace"/>), turning by the turn the body was seen to take since the last
    /// observation, which through a door is the door's frame change, or cuts to behind the new heading. Every call
    /// records the heading, claim and reference the next jump is measured from.</summary>
    /// <param name="routeEpoch">The seat's authority claim epoch.</param>
    /// <param name="poseEpoch">The body's pose-discontinuity counter.</param>
    /// <param name="heading">The body's authoritative heading, in radians about world up.</param>
    /// <param name="control">The seat control of the world the seat is framed in.</param>
    /// <param name="keptTurn">The turn the body took, in radians, when a third-person look kept its place through a
    /// jump; otherwise <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the body jumped since the last observation; the first observation is not a
    /// jump.</returns>
    public bool ObserveBody(ulong routeEpoch, int poseEpoch, float heading, WorldSeatViewControl control, out float? keptTurn) {
        ArgumentNullException.ThrowIfNull(argument: control);

        var yawReference = control.YawReference;
        var jumped = false;

        keptTurn = null;

        lock (m_gate) {
            if (m_observedRoute == ulong.MaxValue) {
                // The first body this view frames: the orbit starts behind it, as a recenter leaves it, not at a world
                // yaw the body's spawn heading has no part in.
                TurnTo(yaw: BehindYaw(heading: heading, yawReference: yawReference));
                CutTickStep();
            } else if ((m_observedRoute != routeEpoch) || (m_observedPose != poseEpoch)) {
                jumped = true;
                // A carried first-person offset would steer the posed body off its posed heading on the next tick, and
                // a recenter after that tick centres on the turned body, so the offset would outlive every pose.
                if (m_viewTransition.LookFirstPerson || (control.Jump == WorldSeatJump.Recenter)) {
                    TurnTo(yaw: BehindYaw(heading: heading, yawReference: yawReference));
                    if (m_viewTransition.LookFirstPerson) { m_pitch = 0f; }
                    m_boom.Reseed();
                    CutTickStep();
                } else {
                    var turn = VectorFunctions.WrapAngle(radians: (heading - m_observedHeading));

                    // The live yaw's offset from behind the body is what keeps; the reference on either side says how
                    // much of the heading the live yaw carries, so a door into a world of the other reference keeps it too.
                    KeepPlace(
                        boomTurn: Quaternion.CreateFromAxisAngle(angle: turn, axis: Vector3.UnitY),
                        yawTurn: (BehindYaw(heading: heading, yawReference: yawReference) - BehindYaw(heading: m_observedHeading, yawReference: m_observedReference))
                    );
                    keptTurn = turn;
                }
            }

            m_observedRoute = routeEpoch;
            m_observedPose = poseEpoch;
            m_observedHeading = heading;
            m_observedReference = yawReference;
        }

        return jumped;
    }
    /// <summary>Turns the camera round BEHIND the body: the live yaw is set so the resulting logical facing is
    /// <paramref name="targetYaw"/>. Presentation-only; the rig's own smoothing eases the turn.</summary>
    /// <param name="targetYaw">The world heading to sit behind, in radians.</param>
    /// <param name="views">The live seat view structure, whose yaw reference determines whether the body heading
    /// is already supplied by the rig's reference frame.</param>
    public void RecenterLook(float targetYaw, WorldViewDefaults views) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: views);

        lock (m_gate) {
            TurnTo(yaw: BehindYaw(heading: targetYaw, views: views));
        }
    }
    public void Reclamp(WorldViewDefaults views) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: views);

        var control = views.SeatControl;
        var authoredPitch = AuthoredPitch(views: views);

        lock (m_gate) {
            m_pitch = ClampLivePitch(
                authoredPitch: authoredPitch,
                control: control,
                livePitch: m_pitch
            );
        }
    }
    /// <summary>The seat's compiled chase rig for this frame, with the live look sample already folded in.</summary>
    /// <param name="views">The routed world's views section.</param>
    /// <param name="bodyOrientation">The perceived body's orientation.</param>
    /// <param name="definition">The routed world's live document.</param>
    /// <param name="mirror">The state mirror the rig's bound operands read through.</param>
    /// <param name="domains">The guard that holds the last valid value of a bound operand and reports its transitions.</param>
    /// <param name="anchors">The seat's resolver its program's subjects are read through
    /// (<see cref="IWorldCameraProgramRig.Anchors"/>).</param>
    /// <param name="interpolationAlpha">How far the frame sits between the last two fixed ticks: the fraction the
    /// framed body is drawn at (<see cref="PresentedLook"/>). <c>1</c>, the default, presents the latest tick's look.</param>
    /// <returns>The rig.</returns>
    /// <remarks>The compiled rig is cached against the AUTHORED program instance, so a delivery that only advances
    /// the document reuses it — the seat's live orbit is an evaluator input, never a recompile.</remarks>
    public IWorldCameraProgramRig ResolveChase(WorldViewDefaults views, Quaternion bodyOrientation, WorldDefinition definition, WorldStateMirror mirror, WorldValueDomainGuard domains, WorldAnchorResolver anchors, float interpolationAlpha = 1f) {
        views = Framing(views: views);

        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: domains);
        ArgumentNullException.ThrowIfNull(argument: views);

        var fixedView = (WorldCameraPrograms.SeatOrbit(views: views) is null);

        lock (m_gate) { m_fixed = fixedView; }

        var rig = m_rigCache.Resolve(
            anchors: anchors,
            definition: definition,
            domains: domains,
            interactive: true,
            mirror: mirror,
            program: views.SeatRig
        );

        lock (m_gate) {
            m_pitch = ClampLivePitch(
                authoredPitch: AuthoredPitch(views: views),
                control: views.SeatControl,
                livePitch: m_pitch
            );
        }

        var (yaw, pitch) = PresentedLook(interpolationAlpha: interpolationAlpha);

        float? distance;

        lock (m_gate) { distance = RequestedDistance(views: views); }
        rig.Look = WorldSeatCameraResolver.Look(
            bodyOrientation: bodyOrientation,
            livePitch: pitch,
            liveYaw: yaw,
            yawReference: views.SeatControl.YawReference
        ) with { Distance = distance, DistanceReference = AuthoredDistance(views: views) };

        return rig;
    }
}
