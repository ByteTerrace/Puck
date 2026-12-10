using System.Numerics;
using Puck.Maths;

namespace Puck.SdfVm.Views;

/// <summary>
/// A number one <see cref="SdfCameraOp"/> reads: a compiled-in literal, or a per-frame SLOT the host refills before
/// every <see cref="SdfCameraProgramRig.Resolve"/>. The slot arm is what keeps document vocabulary out of this
/// library — a host whose authoring grammar lets an author bind a field to live data resolves that binding itself and
/// writes the plain number here, so the evaluator never learns what a binding is.
/// </summary>
public readonly record struct SdfCameraScalar {
    /// <summary>The <see cref="Slot"/> value of a literal — one that reads no per-frame scalar.</summary>
    public const int NoSlot = -1;

    /// <summary>Gets the compiled-in value, used when <see cref="Slot"/> is <see cref="NoSlot"/> or names no supplied
    /// scalar.</summary>
    public float Literal { get; private init; }
    /// <summary>Gets the per-frame scalar slot this reads, or <see cref="NoSlot"/> for a literal.</summary>
    public int Slot { get; private init; }

    /// <summary>Creates a literal.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The scalar.</returns>
    public static SdfCameraScalar FromLiteral(float value) => new() { Literal = value, Slot = NoSlot };
    /// <summary>Creates a per-frame slot read.</summary>
    /// <param name="slot">The scalar slot index.</param>
    /// <param name="fallback">The value used when the frame supplies no such slot.</param>
    /// <returns>The scalar.</returns>
    public static SdfCameraScalar FromSlot(int slot, float fallback = 0f) => new() { Literal = fallback, Slot = slot };
    /// <summary>Resolves this number against one frame's scalars.</summary>
    /// <param name="scalars">The frame's scalars.</param>
    /// <returns>The slot's value, or <see cref="Literal"/>.</returns>
    public float Resolve(ReadOnlySpan<float> scalars) {
        var slot = Slot;

        return (((slot >= 0) && (slot < scalars.Length))
            ? scalars[slot]
            : Literal
        );
    }
}
/// <summary>The pole-matched second-order response an <see cref="SdfCameraOp.Dynamics"/> op sets for the boom to ease
/// through — the authored triple only. Deriving the propagator from it is <see cref="SecondOrderResponse.Create"/>'s
/// job, done by whichever component actually eases (<see cref="SdfCameraBoomFollower"/>), never here.</summary>
/// <param name="Frequency">The natural frequency, in Hz. Non-positive (zero by default) means <see cref="None"/> —
/// no dynamics authored.</param>
/// <param name="Damping">The damping ratio (dimensionless).</param>
/// <param name="Response">The initial response (dimensionless).</param>
public readonly record struct SdfCameraDynamics(float Frequency, float Damping, float Response) {
    /// <summary>Gets whether this response is live (an authored positive frequency) rather than <see cref="None"/>.</summary>
    public bool IsLive => (Frequency > 0f);
    /// <summary>Gets the "no dynamics authored" value — a program with no <see cref="SdfCameraOp.Dynamics"/> op, or a
    /// <see cref="SdfCameraOp.Blend"/> of two programs neither of which authors one.</summary>
    public static SdfCameraDynamics None => default;
}
/// <summary>
/// One instruction of a compiled camera program — the pose algebra a rig walks in order every frame. Each op is
/// trivial and total; a camera behavior is a LIST of these rather than a closed kind union, so a new framing is data
/// the host compiles rather than a new rig type here. Every op reads only plain numbers and poses (see
/// <see cref="SdfCameraScalar"/> and <see cref="SdfCameraProgramFrame.Subjects"/>): nothing in this vocabulary knows
/// what a document, a binding, or an entity is.
/// </summary>
public abstract record SdfCameraOp {
    /// <summary>Reports an avatar-local first-person destination; the seat applies the transition.</summary>
    public sealed record FirstPerson(Vector3 EyePoint, SdfCameraScalar Active, float TransitionSeconds, float HideRadius) : SdfCameraOp;

    private SdfCameraOp() {
    }

    /// <summary>Establishes the CURRENT subject — the pose <see cref="Offset"/>/<see cref="Orbit"/> place the eye
    /// relative to, and <see cref="LookAt"/> aims along the facing of when it names no subject of its own — and
    /// re-seeds the eye at that subject's own position (the first-person start before any placement op runs).</summary>
    /// <param name="SubjectSlot">The frame subject slot, or <see cref="SdfCameraProgram.ReferenceSubject"/> for the
    /// externally supplied reference pose.</param>
    public sealed record Anchor(int SubjectSlot) : SdfCameraOp;
    /// <summary>Places the eye at an offset from the current subject's pose.</summary>
    /// <param name="Value">The offset.</param>
    /// <param name="WorldAxes">Whether <paramref name="Value"/> uses world axes rather than the subject's own.</param>
    public sealed record Offset(Vector3 Value, bool WorldAxes) : SdfCameraOp;
    /// <summary>Asks the caller to fit the view to the group the camera is anchored on: the eye's distance along the view
    /// axis (and, past its farthest, the field of view) such that every member's bounding sphere lies inside the frustum
    /// (<see cref="SdfCameraGroupFramer"/>), resolved as <see cref="SdfCameraPose.Fit"/>. It never moves the resolved pose:
    /// the members and the viewport's aspect are the caller's.</summary>
    /// <param name="Value">The fit.</param>
    public sealed record FitGroup(SdfCameraGroupFit Value) : SdfCameraOp;
    /// <summary>Sets the aim target.</summary>
    /// <param name="SubjectSlot">The frame subject slot to look at,
    /// <see cref="SdfCameraProgram.ReferenceSubject"/> for the reference pose, or
    /// <see cref="SdfCameraProgram.FacingSubject"/> to look along the current subject's own forward axis from the eye
    /// at <paramref name="FocusDistance"/>.</param>
    /// <param name="TargetOffset">An offset from the resolved subject's pose; unread for
    /// <see cref="SdfCameraProgram.FacingSubject"/>.</param>
    /// <param name="WorldAxes">Whether <paramref name="TargetOffset"/> uses world axes rather than the subject's
    /// own.</param>
    /// <param name="FocusDistance">The finite target distance along the current subject's forward axis, read only for
    /// <see cref="SdfCameraProgram.FacingSubject"/>.</param>
    /// <param name="AppliesLook">Whether a <see cref="SdfCameraProgram.FacingSubject"/> look follows
    /// <see cref="SdfCameraProgramFrame.Look"/>'s world yaw and pitch instead of the subject's own forward axis — an
    /// interactive first-person rig sets this, so the lens turns as the seat looks.</param>
    public sealed record LookAt(int SubjectSlot, Vector3 TargetOffset, bool WorldAxes, SdfCameraScalar FocusDistance, bool AppliesLook = false) : SdfCameraOp;
    /// <summary>Reports how a chase eye keeps clear of the room and the body it frames, resolved as
    /// <see cref="SdfCameraPose.Clearance"/>. It never moves the resolved pose: placing the eye is the caller's, which
    /// alone holds the geometry and the body. Distances are full-size, before the caller's live scale.</summary>
    /// <param name="Cutaway">Whether the eye keeps the body solid and cuts walls away (at least one half) rather than
    /// keeping the room.</param>
    /// <param name="EyeRadius">The radius of the sphere the eye keeps clear.</param>
    /// <param name="SurfaceSkin">The nearest the eased eye's centre comes to geometry along the boom.</param>
    /// <param name="MaxRise">The most the boom rises above the rig's own elevation, radians.</param>
    /// <param name="MinimumBoom">The shortest boom the eye keeps where the room allows it.</param>
    /// <param name="FadeStart">The boom length at which the framed body starts to fade.</param>
    /// <param name="FadeEnd">The boom length at which the framed body is hidden.</param>
    /// <param name="CloseTargetOffset">The close target in the axes of the preceding <see cref="LookAt"/>'s
    /// <see cref="LookAt.TargetOffset"/>, or <see langword="null"/> for none; read only after a look-at that names a
    /// subject.</param>
    /// <param name="CloseTargetStartFraction">The boom fraction below which the target migrates.</param>
    /// <param name="CloseTargetFullFraction">The boom fraction at which the target reaches the close target.</param>
    /// <param name="NearMargin">How far short of the body's nearest surface a cutaway's near plane stops.</param>
    /// <param name="RetractionSkin">How far short of a hit the room is reported.</param>
    /// <param name="ObstructedTargetSkin">How far out the sweep starts when the target is inside geometry.</param>
    public sealed record Clearance(SdfCameraScalar Cutaway, SdfCameraScalar EyeRadius, SdfCameraScalar SurfaceSkin, SdfCameraScalar MaxRise,
        SdfCameraScalar MinimumBoom, SdfCameraScalar FadeStart, SdfCameraScalar FadeEnd, Vector3? CloseTargetOffset,
        SdfCameraScalar CloseTargetStartFraction, SdfCameraScalar CloseTargetFullFraction, SdfCameraScalar NearMargin,
        SdfCameraScalar RetractionSkin, SdfCameraScalar ObstructedTargetSkin) : SdfCameraOp;
    /// <summary>Reports how the view clears the walls on its centre ray (a volume about the line of sight, cleared to past
    /// a counted surface), resolved as <see cref="SdfCameraPose.Cut"/>. It never moves the resolved pose: finding the
    /// surfaces is the caller's, which alone holds the geometry.</summary>
    /// <param name="Surface">The surface the cut lies past, counted from the eye; below one cuts nothing.</param>
    /// <param name="Skin">How far past the surface's far side the cleared volume reaches, in metres.</param>
    /// <param name="Reach">The farthest the centre ray is walked, in metres.</param>
    /// <param name="Hold">How far the focused wall may move along the ray between frames and still be held, in
    /// metres.</param>
    /// <param name="Radius">The cleared volume's radius about the line of sight at the eye, in metres.</param>
    /// <param name="Spread">The radius the cleared volume gains a metre along the line of sight.</param>
    /// <param name="LeadFieldOfView">The field of view the view is heading to, in radians; zero or less leads with the
    /// drawn one.</param>
    public sealed record Cut(SdfCameraScalar Surface, SdfCameraScalar Skin, SdfCameraScalar Reach, SdfCameraScalar Hold, SdfCameraScalar Radius, SdfCameraScalar Spread, SdfCameraScalar LeadFieldOfView) : SdfCameraOp;
    /// <summary>Places the eye by orbiting the current subject's pose.</summary>
    /// <param name="Distance">The orbit distance.</param>
    /// <param name="Yaw">The orbit heading in radians.</param>
    /// <param name="Pitch">The orbit tilt in radians, clamped by the governing <see cref="ClampPitch"/> after the look
    /// sample is added.</param>
    /// <param name="PivotOffset">The world-axis offset from the current subject's origin to the pivot.</param>
    /// <param name="AppliesLook">Whether <see cref="SdfCameraProgramFrame.Look"/> adds to
    /// <paramref name="Yaw"/>/<paramref name="Pitch"/> — an interactive rig sets this; a scripted framing does
    /// not.</param>
    public sealed record Orbit(SdfCameraScalar Distance, SdfCameraScalar Yaw, SdfCameraScalar Pitch, Vector3 PivotOffset, bool AppliesLook) : SdfCameraOp;
    /// <summary>Establishes the CURRENT subject at a point sampled from <paramref name="Curve"/> by arc-length
    /// fraction, and re-seeds the eye there — <see cref="Anchor"/>'s subject-seeding role, played by a curve sample
    /// instead of a resolved subject slot. The sampled subject's orientation faces the curve's own heading under the
    /// −Z-forward convention (<see cref="VectorFunctions.YawOf(Vector3)"/>), pitched along the three-dimensional
    /// tangent when <paramref name="FollowsSlope"/>, so a following <see cref="LookAt"/> with no subject of its own
    /// looks ahead along the curve.</summary>
    /// <param name="Curve">The compiled curve to sample, through <see cref="CompiledCurvatureSpline.Evaluate"/>.</param>
    /// <param name="Fraction">The curve's arc-length fraction to resolve this frame, wrapped (a closed curve) or
    /// clamped to <c>[0, 1]</c> (an open one) in fraction space before it scales the curve's length, so any finite
    /// fraction samples a point; a fraction that is not a number samples the start.</param>
    /// <param name="FollowsSlope">Whether the subject pitches with the curve's slope rather than staying level.</param>
    public sealed record Path(CompiledCurvatureSpline Curve, SdfCameraScalar Fraction, bool FollowsSlope = false) : SdfCameraOp;
    /// <summary>Sets the second-order response reported as <see cref="SdfCameraPose.Dynamics"/>;
    /// <see cref="SdfCameraDynamics.None"/> reports no easing. It never moves the resolved pose — the eased result is
    /// the CALLER's to apply (see <see cref="SdfCameraBoomFollower"/>), because where in a host's pipeline the ease
    /// belongs (before or after that host's own re-framing) is the host's contract, not this vocabulary's.</summary>
    /// <param name="Value">The response — a literal, never a per-frame slot: a dynamics row cannot change without
    /// recompiling its whole holding program, so there is no live-rebind case for a slot to serve.</param>
    public sealed record Dynamics(SdfCameraDynamics Value) : SdfCameraOp;
    /// <summary>Clamps the effective pitch every later <see cref="Orbit"/> op resolves with — its own pitch plus any
    /// applied look sample — to <c>[MinPitch, MaxPitch]</c>.</summary>
    /// <param name="MinPitch">The minimum pitch, radians.</param>
    /// <param name="MaxPitch">The maximum pitch, radians.</param>
    public sealed record ClampPitch(SdfCameraScalar MinPitch, SdfCameraScalar MaxPitch) : SdfCameraOp;
    /// <summary>Sets the rendered vertical field of view, radians.</summary>
    /// <param name="FieldOfViewRadians">The field of view.</param>
    public sealed record Fov(SdfCameraScalar FieldOfViewRadians) : SdfCameraOp;
    /// <summary>Evaluates two other programs of the same <see cref="SdfCameraProgramSet"/> and linearly interpolates
    /// their resolved eye, target, field of view, and dynamics response.</summary>
    /// <param name="ProgramA">The set index resolved at <paramref name="Weight"/> 0.</param>
    /// <param name="ProgramB">The set index resolved at <paramref name="Weight"/> 1.</param>
    /// <param name="Weight">The blend weight, clamped to <c>[0, 1]</c>.</param>
    public sealed record Blend(int ProgramA, int ProgramB, SdfCameraScalar Weight) : SdfCameraOp;
    /// <summary>Evaluates exactly one of several other programs of the same <see cref="SdfCameraProgramSet"/>, chosen
    /// by rounding <paramref name="Key"/> to the nearest whole number and matching it against
    /// <paramref name="Cases"/> — the discrete counterpart of <see cref="Blend"/>: the winning program's resolved
    /// pose passes through unchanged, no lerp.</summary>
    /// <param name="Key">The selecting value.</param>
    /// <param name="Cases">The candidate set index per matching key value, in authored order — the first match
    /// wins.</param>
    /// <param name="DefaultProgram">The set index resolved when no case matches.</param>
    public sealed record Select(SdfCameraScalar Key, IReadOnlyList<SdfCameraSelectCase> Cases, int DefaultProgram) : SdfCameraOp;
}
/// <summary>One <see cref="SdfCameraOp.Select"/> candidate.</summary>
/// <param name="Value">The matching key value.</param>
/// <param name="Program">The candidate's set index.</param>
public readonly record struct SdfCameraSelectCase(long Value, int Program);
/// <summary>One compiled camera program — the ordered op list a rig resolves through every frame.</summary>
/// <param name="Name">The program's name, carried for diagnostics only (a <see cref="SdfCameraOp.Blend"/> selects by
/// INDEX — name resolution belongs to whatever authoring vocabulary compiled this set).</param>
/// <param name="Operations">The ops, in evaluation order.</param>
public sealed record SdfCameraProgram(string Name, IReadOnlyList<SdfCameraOp> Operations) {
    /// <summary>The <see cref="SdfCameraOp.LookAt.SubjectSlot"/> value naming "along the current subject's own
    /// forward axis" rather than a resolved subject pose.</summary>
    public const int FacingSubject = -2;
    /// <summary>The subject-slot value naming the externally supplied reference pose.</summary>
    public const int ReferenceSubject = -1;

    private readonly IReadOnlyList<SdfCameraOp> m_operations = (Operations ?? []);

    /// <summary>Gets the ops, in evaluation order.</summary>
    public IReadOnlyList<SdfCameraOp> Operations {
        get => m_operations;
        init => m_operations = (value ?? []);
    }
}
/// <summary>
/// The programs one rig can reach — its root at index 0, followed by every program a <see cref="SdfCameraOp.Blend"/>
/// can reach transitively. A set is the whole blend namespace: an index outside it resolves nothing, so a compiler
/// that cannot resolve a name simply omits the blend rather than handing this evaluator a dangling reference.
/// </summary>
/// <param name="Programs">The programs; index 0 is the root.</param>
public sealed record SdfCameraProgramSet(IReadOnlyList<SdfCameraProgram> Programs) {
    /// <summary>The deepest blend nesting evaluated — a bound that holds even for a set whose compiler admitted a
    /// cycle, so a malformed set costs a bounded walk rather than a stack overflow.</summary>
    public const int MaxBlendDepth = 8;

    private readonly IReadOnlyList<SdfCameraProgram> m_programs = (Programs ?? []);

    /// <summary>Gets the programs; index 0 is the root.</summary>
    public IReadOnlyList<SdfCameraProgram> Programs {
        get => m_programs;
        init => m_programs = (value ?? []);
    }
}
/// <summary>One frame's live look sample, in radians — the interactive delta a seat's own control adds to an
/// <see cref="SdfCameraOp.Orbit"/> that declares <see cref="SdfCameraOp.Orbit.AppliesLook"/>. Sensitivity, inversion,
/// and any envelope clamp are the host's: what arrives here is already the composed angle.</summary>
/// <param name="Yaw">The yaw delta, radians.</param>
/// <param name="Pitch">The pitch delta, radians.</param>
public readonly record struct SdfCameraLook(float Yaw, float Pitch) {
    /// <summary>An optional live distance for interactive orbit operations; null retains their authored distance.</summary>
    public float? Distance { get; init; }
    /// <summary>The authored distance of the orbit <see cref="Distance"/> was requested against, or zero for none. An
    /// interactive orbit authored at another distance keeps its proportion to this one, so a rig that blends or selects
    /// between a near and a far framing stays near and far at any requested distance; zero gives every interactive
    /// orbit <see cref="Distance"/> itself.</summary>
    public float DistanceReference { get; init; }

    /// <summary>Returns the distance an interactive orbit resolves at.</summary>
    /// <param name="authored">The orbit's own authored distance.</param>
    /// <returns><paramref name="authored"/> with no live distance; the live distance in the orbit's proportion to
    /// <see cref="DistanceReference"/> otherwise.</returns>
    public float OrbitDistance(float authored) => ((Distance is not { } live)
        ? authored
        : (((DistanceReference > 0f) && (authored != DistanceReference))
            ? (live * (authored / DistanceReference))
            : live
    ));
}
/// <summary>One frame's resolved camera.</summary>
/// <param name="Eye">The eye position.</param>
/// <param name="Target">The look-at target.</param>
/// <param name="FovRadians">The vertical field of view, radians.</param>
/// <param name="Dynamics">The response the program's <see cref="SdfCameraOp.Dynamics"/> reported, or
/// <see cref="SdfCameraDynamics.None"/>.</param>
public readonly record struct SdfCameraPose(Vector3 Eye, Vector3 Target, float FovRadians, SdfCameraDynamics Dynamics) {
    /// <summary>The winning program's chase clearance, or <see langword="null"/> when it authors none.</summary>
    public SdfCameraClearance? Clearance { get; init; }
    /// <summary>The winning program's first-person destination and transition, if authored.</summary>
    public SdfCameraFirstPerson? FirstPerson { get; init; }
    /// <summary>The winning program's cut through the walls on its centre ray, or <see langword="null"/> when it
    /// authors none.</summary>
    public SdfCameraCut? Cut { get; init; }
    /// <summary>The winning program's group fit, or <see langword="null"/> when it authors none.</summary>
    public SdfCameraGroupFit? Fit { get; init; }
}
/// <summary>One frame's resolved <see cref="SdfCameraOp.Cut"/>: every parameter a number.</summary>
/// <param name="Surface">The surface the cut lies past, counted from the eye; zero cuts nothing.</param>
/// <param name="Skin">How far past the surface's far side the cleared volume reaches, in metres.</param>
/// <param name="Reach">The farthest the centre ray is walked, in metres.</param>
/// <param name="Hold">How far the focused wall may move along the ray between frames and still be held, in metres.</param>
/// <param name="LeadFieldOfView">The field of view the view is heading to, in radians, or zero to lead with the drawn
/// one.</param>
/// <param name="Radius">The cleared volume's radius about the line of sight at the eye, in metres.</param>
/// <param name="Spread">The radius the cleared volume gains a metre along the line of sight.</param>
public readonly record struct SdfCameraCut(int Surface, float Skin, float Reach, float Hold, float LeadFieldOfView, float Radius = 0f, float Spread = 0f);
/// <summary>A first-person eye point in the reference body's local axes at full size, with its authored request
/// and transition parameters. The host applies the body's presented pose and live scale.</summary>
public readonly record struct SdfCameraFirstPerson(Vector3 EyePoint, bool Active, float TransitionSeconds, float HideRadius);
/// <summary>One frame's resolved <see cref="SdfCameraOp.Clearance"/>: every parameter a number, distances full-size
/// before the caller's live scale.</summary>
/// <param name="Cutaway">Whether the eye keeps the body solid and cuts walls away rather than keeping the room.</param>
/// <param name="EyeRadius">The radius of the sphere the eye keeps clear.</param>
/// <param name="SurfaceSkin">The nearest the eased eye's centre comes to geometry along the boom.</param>
/// <param name="MaxRise">The most the boom rises above the rig's own elevation, radians.</param>
/// <param name="MinimumBoom">The shortest boom the eye keeps where the room allows it.</param>
/// <param name="FadeStart">The boom length at which the framed body starts to fade.</param>
/// <param name="FadeEnd">The boom length at which the framed body is hidden.</param>
/// <param name="CloseTarget">The displacement, in world axes, from the rest target to the close target.</param>
/// <param name="CloseTargetStartFraction">The boom fraction below which the target migrates.</param>
/// <param name="CloseTargetFullFraction">The boom fraction at which the target reaches the close target.</param>
/// <param name="NearMargin">How far short of the body's nearest surface a cutaway's near plane stops.</param>
/// <param name="RetractionSkin">How far short of a hit the room is reported.</param>
/// <param name="ObstructedTargetSkin">How far out the sweep starts when the target is inside geometry; zero never
/// skips.</param>
public readonly record struct SdfCameraClearance(bool Cutaway, float EyeRadius, float SurfaceSkin, float MaxRise, float MinimumBoom,
    float FadeStart, float FadeEnd, Vector3 CloseTarget, float CloseTargetStartFraction, float CloseTargetFullFraction,
    float NearMargin, float RetractionSkin, float ObstructedTargetSkin) {
    /// <summary>Gets whether the framed body fades as the boom shortens: a fade start beyond its end.</summary>
    public bool Fades => (FadeStart > FadeEnd);

    /// <summary>Returns the clearance a fraction of the way from <paramref name="from"/> to <paramref name="to"/>:
    /// every number interpolated, the cutaway taken from the nearer side.</summary>
    /// <param name="from">The clearance at zero.</param>
    /// <param name="to">The clearance at one.</param>
    /// <param name="weight">The fraction, in <c>[0, 1]</c>.</param>
    /// <returns>The interpolated clearance.</returns>
    public static SdfCameraClearance Lerp(in SdfCameraClearance from, in SdfCameraClearance to, float weight) => new(
        Cutaway: ((weight < 0.5f) ? from.Cutaway : to.Cutaway),
        EyeRadius: float.Lerp(from.EyeRadius, to.EyeRadius, weight),
        SurfaceSkin: float.Lerp(from.SurfaceSkin, to.SurfaceSkin, weight),
        MaxRise: float.Lerp(from.MaxRise, to.MaxRise, weight),
        MinimumBoom: float.Lerp(from.MinimumBoom, to.MinimumBoom, weight),
        FadeStart: float.Lerp(from.FadeStart, to.FadeStart, weight),
        FadeEnd: float.Lerp(from.FadeEnd, to.FadeEnd, weight),
        CloseTarget: Vector3.Lerp(from.CloseTarget, to.CloseTarget, weight),
        CloseTargetStartFraction: float.Lerp(from.CloseTargetStartFraction, to.CloseTargetStartFraction, weight),
        CloseTargetFullFraction: float.Lerp(from.CloseTargetFullFraction, to.CloseTargetFullFraction, weight),
        NearMargin: float.Lerp(from.NearMargin, to.NearMargin, weight),
        RetractionSkin: float.Lerp(from.RetractionSkin, to.RetractionSkin, weight),
        ObstructedTargetSkin: float.Lerp(from.ObstructedTargetSkin, to.ObstructedTargetSkin, weight)
    );
}
/// <summary>The per-frame inputs a program evaluates against — everything that varies while the compiled ops do
/// not.</summary>
public readonly ref struct SdfCameraProgramFrame {
    /// <summary>Gets the live look sample.</summary>
    public SdfCameraLook Look { get; init; }
    /// <summary>Gets the resolved scalars, indexed by <see cref="SdfCameraScalar.Slot"/>.</summary>
    public ReadOnlySpan<float> Scalars { get; init; }
    /// <summary>Gets the resolved subject poses, indexed by an op's subject slot.</summary>
    public ReadOnlySpan<SdfAnchor> Subjects { get; init; }
}
/// <summary>
/// Walks a compiled <see cref="SdfCameraProgramSet"/> and produces one frame's pose. Allocation-free and stateless:
/// the ops are immutable, the frame is spans, and the only recursion is <see cref="SdfCameraOp.Blend"/>, bounded by
/// <see cref="SdfCameraProgramSet.MaxBlendDepth"/>.
/// </summary>
public static class SdfCameraProgramEvaluator {
    // The smallest focus distance a facing look-at resolves at: below this the target collapses onto the eye and the
    // look direction has no answer.
    private const float MinimumFocusDistance = 0.01f;

    /// <summary>The distance ahead the aim target sits when a program authors no <see cref="SdfCameraOp.LookAt"/> —
    /// far enough that the look direction is well conditioned, near enough to stay a plausible focus.</summary>
    public const float DefaultFocusDistance = 6f;

    // Both live: the blended response itself. One live: that one, unweighted — a blend against a program that
    // authors none has nothing to interpolate toward, so the live side stands rather than fading toward None (which
    // is not a smaller response, only an absent one). Neither live: None.
    private static SdfCameraDynamics BlendDynamics(in SdfCameraDynamics a, in SdfCameraDynamics b, float weight) {
        if (
            a.IsLive &&
            b.IsLive
        ) {
            return new SdfCameraDynamics(
                Frequency: float.Lerp(
                    amount: weight,
                    value1: a.Frequency,
                    value2: b.Frequency
                ),
                Damping: float.Lerp(
                    amount: weight,
                    value1: a.Damping,
                    value2: b.Damping
                ),
                Response: float.Lerp(
                    amount: weight,
                    value1: a.Response,
                    value2: b.Response
                )
            );
        }

        return (a.IsLive
            ? a
            : (b.IsLive
                ? b
                : SdfCameraDynamics.None
        ));
    }
    private static SdfCameraPose Evaluate(SdfCameraProgramSet programs, int programIndex, in SdfAnchor reference, in SdfCameraProgramFrame frame, int depth) {
        var table = programs.Programs;

        if (
            (programIndex < 0) ||
            (programIndex >= table.Count) ||
            (table[programIndex] is not { } program)
        ) {
            return new SdfCameraPose(
                Eye: reference.Position,
                FovRadians: OrbitRig.DefaultFieldOfViewRadians,
                Dynamics: SdfCameraDynamics.None,
                Target: (reference.Position + (Forward(orientation: reference.Orientation) * DefaultFocusDistance))
            );
        }

        var scalars = frame.Scalars;
        var subject = reference;
        var eye = subject.Position;
        var target = eye;
        var haveTarget = false;
        var fov = OrbitRig.DefaultFieldOfViewRadians;
        var dynamics = SdfCameraDynamics.None;
        SdfCameraClearance? clearance = null;
        SdfCameraFirstPerson? firstPerson = null;
        SdfCameraCut? cut = null;
        SdfCameraGroupFit? fit = null;
        // The latest look-at that aimed at a subject: where its subject stood, its target offset and their axes, which a
        // clearance's close target is placed against.
        var aimed = false;
        var aimSubject = reference;
        var aimOffset = Vector3.Zero;
        var aimWorldAxes = false;
        var pitchMin = (-MathF.PI / 2f);
        var pitchMax = (MathF.PI / 2f);
        var operations = program.Operations;

        for (var index = 0; (index < operations.Count); index++) {
            switch (operations[index]) {
                case SdfCameraOp.FirstPerson firstPersonOp:
                    firstPerson = new SdfCameraFirstPerson(firstPersonOp.EyePoint,
                        (firstPersonOp.Active.Resolve(scalars: scalars) >= 0.5f),
                        firstPersonOp.TransitionSeconds, firstPersonOp.HideRadius);
                    break;
                case SdfCameraOp.Cut cutOp:
                    var surface = cutOp.Surface.Resolve(scalars: scalars);

                    cut = new SdfCameraCut(
                        Hold: cutOp.Hold.Resolve(scalars: scalars),
                        LeadFieldOfView: cutOp.LeadFieldOfView.Resolve(scalars: scalars),
                        Radius: cutOp.Radius.Resolve(scalars: scalars),
                        Spread: cutOp.Spread.Resolve(scalars: scalars),
                        Reach: cutOp.Reach.Resolve(scalars: scalars),
                        Skin: cutOp.Skin.Resolve(scalars: scalars),
                        Surface: ((float.IsFinite(f: surface) && (surface >= 0.5f)) ? ((int)MathF.Min(x: MathF.Round(x: surface), y: int.MaxValue)) : 0)
                    );

                    break;
                case SdfCameraOp.Anchor anchor:
                    subject = ResolveSubject(
                        frame: in frame,
                        reference: in reference,
                        slot: anchor.SubjectSlot
                    );
                    eye = subject.Position;

                    break;
                case SdfCameraOp.Path pathOp:
                    var (pathPosition, pathTangent) = SamplePath(
                        curve: pathOp.Curve,
                        fraction: pathOp.Fraction.Resolve(scalars: scalars)
                    );

                    subject = new SdfAnchor(
                        // Under −Z forward, a positive pitch about X raises the facing by its sine.
                        Orientation: Quaternion.CreateFromYawPitchRoll(
                            pitch: (pathOp.FollowsSlope ? MathF.Asin(x: Math.Clamp(value: pathTangent.Y, min: -1f, max: 1f)) : 0f),
                            roll: 0f,
                            yaw: VectorFunctions.YawOf(facing: pathTangent)
                        ),
                        Position: pathPosition
                    );
                    eye = subject.Position;

                    break;
                case SdfCameraOp.Offset offset:
                    eye = Place(
                        subject: in subject,
                        value: offset.Value,
                        worldAxes: offset.WorldAxes
                    );

                    break;
                case SdfCameraOp.FitGroup fitGroup:
                    fit = fitGroup.Value;

                    break;
                case SdfCameraOp.Orbit orbit:
                    var look = (orbit.AppliesLook
                        ? frame.Look
                        : default
                    );
                    var pitch = Math.Clamp(
                        max: pitchMax,
                        min: pitchMin,
                        value: (orbit.Pitch.Resolve(scalars: scalars) + look.Pitch)
                    );
                    var pivot = (subject.Position + orbit.PivotOffset);

                    eye = (pivot + OrbitRig.Offset(
                        distance: look.OrbitDistance(authored: orbit.Distance.Resolve(scalars: scalars)),
                        pitch: pitch,
                        yaw: (orbit.Yaw.Resolve(scalars: scalars) + look.Yaw)
                    ));

                    break;
                case SdfCameraOp.Clearance clearanceOp:
                    var restTarget = Place(subject: in aimSubject, value: aimOffset, worldAxes: aimWorldAxes);

                    clearance = new SdfCameraClearance(
                        Cutaway: (clearanceOp.Cutaway.Resolve(scalars: scalars) >= 0.5f),
                        EyeRadius: clearanceOp.EyeRadius.Resolve(scalars: scalars),
                        SurfaceSkin: clearanceOp.SurfaceSkin.Resolve(scalars: scalars),
                        MaxRise: clearanceOp.MaxRise.Resolve(scalars: scalars),
                        MinimumBoom: clearanceOp.MinimumBoom.Resolve(scalars: scalars),
                        FadeStart: clearanceOp.FadeStart.Resolve(scalars: scalars),
                        FadeEnd: clearanceOp.FadeEnd.Resolve(scalars: scalars),
                        CloseTarget: ((aimed && (clearanceOp.CloseTargetOffset is { } close))
                            ? (Place(subject: in aimSubject, value: close, worldAxes: aimWorldAxes) - restTarget)
                            : Vector3.Zero),
                        CloseTargetStartFraction: clearanceOp.CloseTargetStartFraction.Resolve(scalars: scalars),
                        CloseTargetFullFraction: clearanceOp.CloseTargetFullFraction.Resolve(scalars: scalars),
                        NearMargin: clearanceOp.NearMargin.Resolve(scalars: scalars),
                        RetractionSkin: clearanceOp.RetractionSkin.Resolve(scalars: scalars),
                        ObstructedTargetSkin: clearanceOp.ObstructedTargetSkin.Resolve(scalars: scalars)
                    );

                    break;
                case SdfCameraOp.LookAt lookAt:
                    aimed = false;
                    if (lookAt.SubjectSlot == SdfCameraProgram.FacingSubject) {
                        // The look's pitch is the orbit's: positive is the eye above its target, looking down.
                        var facing = (lookAt.AppliesLook
                            ? VectorFunctions.Heading(
                                pitch: Math.Clamp(
                                    max: pitchMax,
                                    min: pitchMin,
                                    value: -frame.Look.Pitch
                                ),
                                yaw: frame.Look.Yaw
                            )
                            : Forward(orientation: subject.Orientation)
                        );

                        target = (eye + (facing * MathF.Max(
                            x: lookAt.FocusDistance.Resolve(scalars: scalars),
                            y: MinimumFocusDistance
                        )));
                    } else {
                        var aim = ResolveSubject(
                            frame: in frame,
                            reference: in reference,
                            slot: lookAt.SubjectSlot
                        );

                        target = Place(
                            subject: in aim,
                            value: lookAt.TargetOffset,
                            worldAxes: lookAt.WorldAxes
                        );
                        (aimed, aimSubject, aimOffset, aimWorldAxes) = (true, aim, lookAt.TargetOffset, lookAt.WorldAxes);
                    }

                    haveTarget = true;

                    break;
                case SdfCameraOp.Dynamics dynamicsOp:
                    dynamics = dynamicsOp.Value;

                    break;
                case SdfCameraOp.ClampPitch clampPitch:
                    pitchMin = clampPitch.MinPitch.Resolve(scalars: scalars);
                    pitchMax = clampPitch.MaxPitch.Resolve(scalars: scalars);

                    break;
                case SdfCameraOp.Fov fovOp:
                    fov = fovOp.FieldOfViewRadians.Resolve(scalars: scalars);

                    break;
                case SdfCameraOp.Blend blend:
                    if (depth >= SdfCameraProgramSet.MaxBlendDepth) {
                        break;
                    }

                    var resolvedA = Evaluate(
                        depth: (depth + 1),
                        frame: in frame,
                        programIndex: blend.ProgramA,
                        programs: programs,
                        reference: in reference
                    );
                    var resolvedB = Evaluate(
                        depth: (depth + 1),
                        frame: in frame,
                        programIndex: blend.ProgramB,
                        programs: programs,
                        reference: in reference
                    );
                    var weight = Math.Clamp(
                        max: 1f,
                        min: 0f,
                        value: blend.Weight.Resolve(scalars: scalars)
                    );

                    eye = Vector3.Lerp(
                        amount: weight,
                        value1: resolvedA.Eye,
                        value2: resolvedB.Eye
                    );
                    fov = float.Lerp(
                        amount: weight,
                        value1: resolvedA.FovRadians,
                        value2: resolvedB.FovRadians
                    );
                    dynamics = BlendDynamics(
                        a: resolvedA.Dynamics,
                        b: resolvedB.Dynamics,
                        weight: weight
                    );
                    clearance = (((resolvedA.Clearance is { } clearanceA) && (resolvedB.Clearance is { } clearanceB))
                        ? SdfCameraClearance.Lerp(from: in clearanceA, to: in clearanceB, weight: weight)
                        : (resolvedA.Clearance ?? resolvedB.Clearance));
                    firstPerson = ((weight < 0.5f) ? resolvedA.FirstPerson : resolvedB.FirstPerson);
                    // A surface count has no halfway: the nearer side's cut stands, as its first-person request does.
                    cut = ((weight < 0.5f) ? resolvedA.Cut : resolvedB.Cut);
                    fit = ((weight < 0.5f) ? resolvedA.Fit : resolvedB.Fit);
                    target = Vector3.Lerp(
                        amount: weight,
                        value1: resolvedA.Target,
                        value2: resolvedB.Target
                    );
                    haveTarget = true;

                    break;
                case SdfCameraOp.Select select:
                    if (depth >= SdfCameraProgramSet.MaxBlendDepth) {
                        break;
                    }

                    var key = ((long)MathF.Round(x: select.Key.Resolve(scalars: scalars)));
                    var chosen = select.DefaultProgram;
                    var cases = select.Cases;

                    for (var caseIndex = 0; (caseIndex < cases.Count); caseIndex++) {
                        if (cases[caseIndex].Value == key) {
                            chosen = cases[caseIndex].Program;

                            break;
                        }
                    }

                    var resolvedSelect = Evaluate(
                        depth: (depth + 1),
                        frame: in frame,
                        programIndex: chosen,
                        programs: programs,
                        reference: in reference
                    );

                    eye = resolvedSelect.Eye;
                    target = resolvedSelect.Target;
                    fov = resolvedSelect.FovRadians;
                    dynamics = resolvedSelect.Dynamics;
                    clearance = resolvedSelect.Clearance;
                    firstPerson = resolvedSelect.FirstPerson;
                    cut = resolvedSelect.Cut;
                    fit = resolvedSelect.Fit;
                    haveTarget = true;

                    break;
            }
        }

        return new SdfCameraPose(
            Eye: eye,
            FovRadians: fov,
            Dynamics: dynamics,
            Target: (haveTarget
            ? target
            : (eye + (Forward(orientation: subject.Orientation) * DefaultFocusDistance)))
        ) { Clearance = clearance, Cut = cut, Fit = fit, FirstPerson = firstPerson };
    }
    private static Vector3 Forward(Quaternion orientation) => Vector3.Transform(
        rotation: orientation,
        value: -Vector3.UnitZ
    );
    private static (Vector3 Position, Vector3 Tangent) SamplePath(CompiledCurvatureSpline curve, float fraction) {
        var wrapped = (curve.Closed
            ? VectorFunctions.Fract(x: ((double)fraction))
            : Math.Clamp(
                max: 1d,
                min: 0d,
                value: fraction
            ));
        var sample = curve.Evaluate(arcLength: FixedQ4816.FromDouble(value: (double.IsNaN(d: wrapped)
            ? 0d
            : (wrapped * ((double)curve.TotalLength)))));

        return (sample.Position.ToVector3(), sample.Tangent.ToVector3());
    }
    private static Vector3 Place(in SdfAnchor subject, Vector3 value, bool worldAxes) {
        var scaled = value * (worldAxes ? 1f : subject.FrameScale);

        return (subject.Position + (worldAxes
            ? scaled
            : Vector3.Transform(
                rotation: subject.Orientation,
                value: scaled
            )));
    }
    private static SdfAnchor ResolveSubject(int slot, in SdfAnchor reference, in SdfCameraProgramFrame frame) {
        var subjects = frame.Subjects;

        return (((slot >= 0) && (slot < subjects.Length))
            ? subjects[slot]
            : reference
        );
    }

    /// <summary>Resolves one program of a set.</summary>
    /// <param name="programs">The compiled set.</param>
    /// <param name="programIndex">The program to resolve (0 is the root).</param>
    /// <param name="reference">The externally supplied reference pose — what
    /// <see cref="SdfCameraProgram.ReferenceSubject"/> names.</param>
    /// <param name="frame">The frame's resolved inputs.</param>
    /// <returns>The resolved pose.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    public static SdfCameraPose Evaluate(SdfCameraProgramSet programs, int programIndex, in SdfAnchor reference, in SdfCameraProgramFrame frame) {
        ArgumentNullException.ThrowIfNull(argument: programs);

        return Evaluate(
            depth: 0,
            frame: in frame,
            programIndex: programIndex,
            programs: programs,
            reference: in reference
        );
    }
}
/// <summary>
/// A compiled camera program wearing the <see cref="ISdfCameraRig"/> seam, so a program frames a camera view. The rig
/// owns the per-frame buffers the evaluator reads: a host writes <see cref="Subjects"/>, <see cref="Scalars"/>, and
/// <see cref="Look"/> for the coming frame, then resolves.
/// </summary>
public sealed class SdfCameraProgramRig : ISdfCameraRig {
    private readonly SdfCameraProgramSet m_programs;
    private readonly float[] m_scalars;
    private readonly SdfAnchor[] m_subjects;

    /// <summary>Initializes a new instance of the <see cref="SdfCameraProgramRig"/> class.</summary>
    /// <param name="programs">The compiled set; its index 0 is what this rig resolves.</param>
    /// <param name="scalarCount">How many per-frame scalar slots the set's ops read.</param>
    /// <param name="subjectCount">How many per-frame subject slots the set's ops read.</param>
    /// <exception cref="ArgumentNullException"><paramref name="programs"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A count is negative.</exception>
    public SdfCameraProgramRig(SdfCameraProgramSet programs, int scalarCount, int subjectCount) {
        ArgumentNullException.ThrowIfNull(argument: programs);
        ArgumentOutOfRangeException.ThrowIfNegative(value: scalarCount);
        ArgumentOutOfRangeException.ThrowIfNegative(value: subjectCount);

        m_programs = programs;
        m_scalars = new float[scalarCount];
        m_subjects = new SdfAnchor[subjectCount];
    }

    /// <summary>Gets the response the last <see cref="Resolve"/> reported (see <see cref="SdfCameraOp.Dynamics"/>).</summary>
    public SdfCameraDynamics Dynamics { get; private set; }
    /// <summary>Gets the last resolved program's chase clearance, or <see langword="null"/> when it authors none.</summary>
    public SdfCameraClearance? Clearance { get; private set; }
    /// <summary>The last resolved program's first-person destination.</summary>
    public SdfCameraFirstPerson? FirstPerson { get; private set; }
    /// <summary>Gets the last resolved program's cut through the walls on its centre ray, or <see langword="null"/>
    /// when it authors none.</summary>
    public SdfCameraCut? Cut { get; private set; }
    /// <summary>Gets the last resolved program's group fit, or <see langword="null"/> when it authors none.</summary>
    public SdfCameraGroupFit? Fit { get; private set; }
    /// <summary>Gets the live look sample added to every <see cref="SdfCameraOp.Orbit"/> that applies it.</summary>
    public SdfCameraLook Look { get; set; }
    /// <summary>Gets the compiled set this rig resolves.</summary>
    public SdfCameraProgramSet Programs => m_programs;
    /// <summary>Gets the per-frame scalar slots, for the host to fill before resolving.</summary>
    public Span<float> Scalars => m_scalars;
    /// <summary>Gets the per-frame subject poses, for the host to fill before resolving.</summary>
    public Span<SdfAnchor> Subjects => m_subjects;

    /// <inheritdoc/>
    public (Vector3 Eye, Vector3 Target, float FovRadians) Resolve(in SdfAnchor anchor) {
        var pose = ResolvePose(anchor: in anchor);

        return (pose.Eye, pose.Target, pose.FovRadians);
    }
    /// <summary>Resolves this frame's full pose, including the reported dynamics response.</summary>
    /// <param name="anchor">The reference pose.</param>
    /// <returns>The resolved pose.</returns>
    public SdfCameraPose ResolvePose(in SdfAnchor anchor) {
        var pose = SdfCameraProgramEvaluator.Evaluate(
            frame: new SdfCameraProgramFrame {
                Look = Look,
                Scalars = m_scalars,
                Subjects = m_subjects,
            },
            programIndex: 0,
            programs: m_programs,
            reference: in anchor
        );

        Dynamics = pose.Dynamics;
        Clearance = pose.Clearance;
        FirstPerson = pose.FirstPerson;
        Cut = pose.Cut;
        Fit = pose.Fit;

        return pose;
    }
}
/// <summary>
/// The pole-matched second-order boom ease an <see cref="SdfCameraOp.Dynamics"/> response drives: the eye's offset
/// from the target lags, while the target stays exactly where the program put it.
/// </summary>
/// <remarks>Only the boom eases. Easing absolute eye and target coordinates would give presentation a second,
/// delayed subject trajectory that disagrees with the rendered one.</remarks>
public sealed class SdfCameraBoomFollower {
    private SdfCameraDynamics m_cachedDynamics;
    private SecondOrderResponse m_cachedResponse;
    private SecondOrderFollower3 m_follower;
    private bool m_hasCachedResponse;

    /// <summary>Gets the eased boom — the eye's offset from the target.</summary>
    public Vector3 Boom => m_follower.Value;
    /// <summary>Gets whether the boom currently holds an eased value rather than needing a fresh seed.</summary>
    public bool Seeded => m_follower.Seeded;
    /// <summary>Gets the number of explicit camera cuts.</summary>
    public long CutRevision { get; private set; }

    /// <summary>Eases <paramref name="eye"/> toward the boom held from earlier frames.</summary>
    /// <param name="dynamics"><see cref="SdfCameraDynamics.None"/> reseeds and passes the pose through untouched,
    /// bit for bit; a live response drives the ease.</param>
    /// <param name="deltaSeconds">The frame step.</param>
    /// <param name="eye">The resolved eye, eased in place.</param>
    /// <param name="target">The resolved target, read but never moved.</param>
    /// <remarks>The derived response is cached against the authored (f, ζ, r) triple — an <see cref="SdfCameraOp.Blend"/>
    /// program can change it frame to frame, so the cache is checked, not assumed stable, but a steady triple across
    /// frames (the common case) re-derives nothing.</remarks>
    public void Apply(in SdfCameraDynamics dynamics, float deltaSeconds, ref Vector3 eye, ref Vector3 target) {
        if (!dynamics.IsLive) {
            if (m_follower.Seeded) {
                Reseed();
            }
            m_hasCachedResponse = false;

            return;
        }

        if (
            !m_hasCachedResponse ||
            (m_cachedDynamics != dynamics)
        ) {
            m_cachedResponse = SecondOrderResponse.Create(
                dampingRatio: dynamics.Damping,
                frequencyHz: dynamics.Frequency,
                initialResponse: dynamics.Response
            );
            m_cachedDynamics = dynamics;
            m_hasCachedResponse = true;
        }

        var boom = m_follower.Step(
            deltaSeconds: deltaSeconds,
            response: in m_cachedResponse,
            target: (eye - target)
        );

        eye = (target + boom);
    }
    /// <summary>Carries the eased boom through a rigid rotation of the world it eases in, so a framing the rotation
    /// moves whole keeps easing from where it was rather than swinging round to it.</summary>
    /// <param name="rotation">The rotation the world's coordinates turn by.</param>
    public void Rotate(Quaternion rotation) {
        if (!m_follower.Seeded) {
            return;
        }

        m_follower.Value = Vector3.Transform(
            rotation: rotation,
            value: m_follower.Value
        );
        m_follower.Velocity = Vector3.Transform(
            rotation: rotation,
            value: m_follower.Velocity
        );
        m_follower.PreviousTarget = Vector3.Transform(
            rotation: rotation,
            value: m_follower.PreviousTarget
        );
    }
    /// <summary>Drops the eased value, so the next <see cref="Apply"/> seeds at that frame's pose — the cut a caller
    /// wants when the framing changes discontinuously.</summary>
    public void Reseed() {
        CutRevision++;
        m_follower.Reseed();
    }
}
