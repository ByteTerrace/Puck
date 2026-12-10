using Puck.Abstractions.Documents;
using Puck.Assets.Documents;

namespace Puck.World;

/// <summary>
/// The subject an <see cref="WorldCameraProgramOp.Anchor"/>/<see cref="WorldCameraProgramOp.LookAt"/> op resolves
/// against — the closed "what a camera program can key off" vocabulary. A subject that names a thing drawn in the world
/// (<see cref="Placement"/>, <see cref="Entity"/>, <see cref="Seat"/>) is a <see cref="WorldAnchor"/> spelled as a
/// subject (<see cref="AsAnchor"/>), resolved every frame by the one resolver every anchor reads
/// (<c>Puck.World.Client.WorldAnchorPoses</c>), so a program frames it where the frame draws it: a body at its
/// interpolated pose, a row that rides a body, shifts or turns at its presented root, a shape at its animated pose.
/// </summary>
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.Reference), typeDiscriminator: "reference")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.Placement), typeDiscriminator: "placement")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.Entity), typeDiscriminator: "entity")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.Seat), typeDiscriminator: "seat")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.WorldPoint), typeDiscriminator: "worldPoint")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraSubject.BoundPoint), typeDiscriminator: "boundPoint")]
[System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldCameraSubject {
    private WorldCameraSubject() {
    }

    /// <summary>Returns the anchor a subject that names a drawn thing resolves through, or <see langword="null"/> for a
    /// subject that names a point or the program's reference.</summary>
    /// <returns>The anchor, or <see langword="null"/>.</returns>
    public WorldAnchor? AsAnchor() => this switch {
        Placement placement => new WorldAnchor.Placement(PlacementId: placement.PlacementId, ShapeId: placement.ShapeId),
        Entity { PartId: { } partId } entity => new WorldAnchor.EntityPart(Index: entity.Index, PartId: partId),
        Entity entity => new WorldAnchor.Entity(Index: entity.Index),
        Seat seat => new WorldAnchor.Seat(Number: seat.Number, PartId: seat.PartId),
        _ => null,
    };

    /// <summary>The program's externally supplied reference pose: a named camera's own <see cref="WorldAnchor"/>, the
    /// picture's face a carried screen's camera runs against (<see cref="WorldScreenCarry.Camera"/>), or a seat rig's
    /// currently perceived body (the seat's own avatar, or a possessed camera body). Resolved outside the program and
    /// handed to it as the <c>SdfAnchor</c> the compiled rig receives every frame. A named camera that rides nothing and
    /// that no carry names has no reference to name (the validator refuses it there).</summary>
    public sealed record Reference : WorldCameraSubject;
    /// <summary>Rides a placement where the frame draws it: its live root and facing, or the named shape's animated
    /// pose (<see cref="WorldAnchor.Placement"/>).</summary>
    /// <param name="PlacementId">The referenced <see cref="WorldPlacement.Id"/> (must resolve).</param>
    /// <param name="ShapeId">The referenced creation's own shape to ride, or <see langword="null"/> for the
    /// placement's root.</param>
    public sealed record Placement([property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)] string PlacementId, int? ShapeId = null) : WorldCameraSubject;
    /// <summary>Rides a body by its population index where the frame draws it: its drawn root, or a part its look
    /// publishes (<see cref="WorldAnchor.Entity"/>, <see cref="WorldAnchor.EntityPart"/>). A camera that rides or
    /// frames another body (a vehicle, a lift car, a companion that operates the camera) names it here.</summary>
    /// <param name="Index">The 0-based entity index, bounded by the world's authored population capacity.</param>
    /// <param name="PartId">The part id the body's look publishes, or <see langword="null"/> for its root.</param>
    public sealed record Entity(
        int Index,
        [property: DocumentText("a part id local to a creation")]
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? PartId = null
    ) : WorldCameraSubject;
    /// <summary>Rides the body a seat perceives as its own, so possession follows (<see cref="WorldAnchor.Seat"/>), at its
    /// root or a part.</summary>
    /// <param name="Number">The 1-based seat, or <see langword="null"/> for the seat the view is resolved for (seat 1
    /// for a view no seat owns).</param>
    /// <param name="PartId">The part id the body's look publishes, or <see langword="null"/> for its root.</param>
    public sealed record Seat(
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] int? Number = null,
        [property: DocumentText("a part id local to a creation")]
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? PartId = null
    ) : WorldCameraSubject;
    /// <summary>A fixed world-space point.</summary>
    /// <param name="Point">The world-space position.</param>
    public sealed record WorldPoint(DocumentVector3 Point) : WorldCameraSubject;
    /// <summary>A world-space point whose axes are each a literal or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding,
    /// read from the state mirror every frame as presented (eased between ticks), so a program aims at something the
    /// rules place: a locked target, a point between two bodies. A <c>$body</c> key reads the body the program
    /// frames.</summary>
    /// <param name="X">The x axis, in metres.</param>
    /// <param name="Y">The y axis, in metres.</param>
    /// <param name="Z">The z axis, in metres.</param>
    public sealed record BoundPoint(BindableScalar X, BindableScalar Y, BindableScalar Z) : WorldCameraSubject;
}
/// <summary>
/// One instruction in an authored camera program's ordered op list — the presentation-side pose algebra
/// <c>bodyMotionPrograms</c> established for sim-side movement, promoted to cameras: an authored rig is an ordered
/// list of these trivial ops rather than a bespoke closed motion/aim union, so a new camera behavior is authored data,
/// never new engine code. This is the AUTHORING vocabulary only: <c>Puck.World.Client.WorldCameraRigCompiler</c>
/// translates it to <c>Puck.SdfVm.Views.SdfCameraOp</c> and resolves each frame's bindings and subject poses, and
/// <c>Puck.SdfVm.Views.SdfCameraProgramEvaluator</c> — which parses no document — walks the result. Floats
/// throughout; presentation carries no fixed-point burden.
/// </summary>
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Anchor), typeDiscriminator: "anchor")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Offset), typeDiscriminator: "offset")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.LookAt), typeDiscriminator: "lookAt")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Orbit), typeDiscriminator: "orbit")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Path), typeDiscriminator: "path")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Dynamics), typeDiscriminator: "dynamics")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.ClampPitch), typeDiscriminator: "clampPitch")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.FieldOfView), typeDiscriminator: "fieldOfView")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Blend), typeDiscriminator: "blend")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.SelectProgram), typeDiscriminator: "selectProgram")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.FirstPerson), typeDiscriminator: "firstPerson")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Clearance), typeDiscriminator: "clearance")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.FitGroup), typeDiscriminator: "fitGroup")]
[System.Text.Json.Serialization.JsonDerivedType(typeof(WorldCameraProgramOp.Cut), typeDiscriminator: "cut")]
[System.Text.Json.Serialization.JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldCameraProgramOp {
    private WorldCameraProgramOp() {
    }

    /// <summary>Gets this op's authored <c>$type</c> token — the one spelling a refusal, a read-back, and the
    /// document all use.</summary>
    public string Opcode => (this switch {
        Anchor => "anchor",
        Blend => "blend",
        ClampPitch => "clampPitch",
        Clearance => "clearance",
        Cut => "cut",
        Dynamics => "dynamics",
        FieldOfView => "fieldOfView",
        FirstPerson => "firstPerson",
        FitGroup => "fitGroup",
        LookAt => "lookAt",
        Offset => "offset",
        Orbit => "orbit",
        Path => "path",
        SelectProgram => "selectProgram",
        _ => "unknown",
    });

    /// <summary>Authors the seat's first-person destination and eased transition. The eye point is in the
    /// reference body's local axes at full size. Active may bind state: zero requests third person, one first person;
    /// an explicit player choice overrides it. The caller applies live body scale and view-local hiding.</summary>
    /// <param name="EyePoint">The eye in the avatar's local frame.</param>
    /// <param name="Active">The authored view request, a literal or state binding in [0, 1].</param>
    /// <param name="TransitionSeconds">The duration of a complete eased move.</param>
    /// <param name="HideRadius">The head shell radius within which the own stamp is hidden.</param>
    public sealed record FirstPerson(DocumentVector3 EyePoint, BindableScalar Active, float TransitionSeconds = 0f, float HideRadius = 0f) : WorldCameraProgramOp;
    /// <summary>Establishes the CURRENT subject — the pose <see cref="Offset"/>/<see cref="Orbit"/> place the eye
    /// relative to, and <see cref="LookAt"/> aims along the facing of when it names no subject of its own. Also
    /// re-seeds the eye at the resolved subject's own position (the "first person" default before any
    /// <see cref="Offset"/>/<see cref="Orbit"/> runs). At most one per program, and it must be the first operation
    /// when present; a program that omits it starts from <see cref="WorldCameraSubject.Reference"/> implicitly.</summary>
    /// <param name="Subject">The subject to resolve.</param>
    public sealed record Anchor(WorldCameraSubject Subject) : WorldCameraProgramOp;
    /// <summary>Places the eye at an offset from the current subject's pose.</summary>
    /// <param name="Value">The offset.</param>
    /// <param name="WorldAxes">Whether <paramref name="Value"/> uses world axes rather than the subject's own.</param>
    public sealed record Offset(DocumentVector3 Value, bool WorldAxes = false) : WorldCameraProgramOp;
    /// <summary>
    /// <para>Fits the view to the group the camera is anchored on (<see cref="WorldAnchor.Group"/>) so every member's
    /// body stays inside the frame: the caller places the eye on the view axis the program chose, at the smallest
    /// distance from its aim point at which each active member's bounding sphere (its position plus its collision
    /// extent at its live scale, widened by <paramref name="Margin"/>) lies inside the frustum at the view's aspect. The
    /// fit is closed form each frame, from the members' positions as the frame draws them. The frame opens at once,
    /// so a member never waits outside the view, and closes at <paramref name="CloseRate"/>, so it does not pump as
    /// fighters pass one another. The program picks the orientation (an offset or orbit places the eye in the direction it
    /// should look from, and a look-at aims it); the distance those ops author is replaced by the fit. At most one per
    /// program; inert for a camera not anchored on a group.</para>
    /// <para>The fit holds a member in view while the distance stays within <paramref name="MaximumDistance"/> and, when
    /// <paramref name="MaximumFieldOfView"/> is authored, the lens within it; a group wider than both allow leaves its
    /// outermost members outside the view.</para>
    /// </summary>
    /// <param name="Margin">The metres added to every member's radius, so the frame leaves that much room round each
    /// body.</param>
    /// <param name="MinimumDistance">The nearest the eye stands to the aim point, so a lone or close group is not framed
    /// tighter than this.</param>
    /// <param name="MaximumDistance">The farthest the eye stands from the aim point; absent, no limit.</param>
    /// <param name="MaximumFieldOfView">The widest vertical field of view the fit may open the lens to once the eye stands
    /// at <paramref name="MaximumDistance"/>; absent, the lens stays the program's own.</param>
    /// <param name="CloseRate">The fastest the frame closes, as the fraction of its current size it sheds each second;
    /// absent, it closes at once.</param>
    /// <param name="Centre">Whether the aim point slides across the view to the middle of the group's extent, so a lone
    /// outlier is framed with the others rather than at the edge; false keeps the aim point the program chose. The slide
    /// eases at the group anchor's own smoothing rate.</param>
    public sealed record FitGroup(
        [property: DocumentUnit("m")] float Margin = 0f,
        [property: DocumentUnit("m")] float MinimumDistance = 0f,
        [property: DocumentUnit("m"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? MaximumDistance = null,
        [property: DocumentUnit("rad"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? MaximumFieldOfView = null,
        [property: DocumentUnit("hz"), System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] float? CloseRate = null,
        bool Centre = false
    ) : WorldCameraProgramOp;
    /// <summary>Sets the aim target.</summary>
    /// <param name="Subject">The subject to look at, or <see langword="null"/> to look along the current subject's
    /// own forward axis from the eye, at <paramref name="FocusDistance"/>.</param>
    /// <param name="TargetOffset">An offset from the resolved <paramref name="Subject"/>'s pose; ignored when
    /// <paramref name="Subject"/> is <see langword="null"/>.</param>
    /// <param name="WorldAxes">Whether <paramref name="TargetOffset"/> uses world axes rather than the subject's
    /// own.</param>
    /// <param name="FocusDistance">The finite target distance along the current subject's forward axis, used only
    /// when <paramref name="Subject"/> is <see langword="null"/>. Zero supplies the direction alone.</param>
    public sealed record LookAt(WorldCameraSubject? Subject, DocumentVector3? TargetOffset = null, bool WorldAxes = false, float FocusDistance = 0f) : WorldCameraProgramOp;
    /// <summary>
    /// <para>Keeps a seat's chase eye in the room: the seat probes the static geometry and the framed body along the
    /// boom each frame and places the eye on a spring arm eased on the program's <see cref="Dynamics"/>. It shortens
    /// the boom along its own heading, rises it toward the seat's up by at most <paramref name="MaxRise"/> when no
    /// level boom stands far enough out, and migrates the look target toward <paramref name="CloseTargetOffset"/> as
    /// the boom compresses. Two capabilities only the engine has are offered: cutting away the walls between an eye
    /// the body put beyond them and the body (<paramref name="Cutaway"/>), and fading the framed body in this seat's
    /// own view (<paramref name="FadeStart"/> to <paramref name="FadeEnd"/>). How a world trades them is authored:
    /// a program per treatment, chosen by a <see cref="SelectProgram"/>. A program without this op passes the eye
    /// through. At most one per program; read only by a seat framing its own body.</para>
    /// <para>Every parameter is a literal or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding. Distances are
    /// full-size metres, scaled by the framed body's live scale; angles are radians.</para>
    /// </summary>
    /// <param name="Cutaway">One keeps the body solid: the eye stays out of the body (its collider and drawn shapes),
    /// a boom that no rise clears goes up and over at <paramref name="MaxRise"/>, a target inside geometry skips
    /// <paramref name="ObstructedTargetSkin"/>, and the near plane cuts away the geometry between the eye and the
    /// body. Zero keeps the room: the eye stays level and short of every wall, at least
    /// <paramref name="MinimumBoom"/> out where the room allows.</param>
    /// <param name="EyeRadius">The radius of the sphere the eye keeps clear of geometry and, under
    /// <paramref name="Cutaway"/>, of the body.</param>
    /// <param name="SurfaceSkin">The nearest the eased eye's centre comes to geometry along the boom: a sudden
    /// obstruction cuts the eye in to here at once and the ease carries it the rest of the way.</param>
    /// <param name="MaxRise">The most the boom rises above the rig's own elevation, in [0, π/2].</param>
    /// <param name="MinimumBoom">The shortest boom the eye keeps where the room allows it, rising if it must; a nearer
    /// wall takes precedence. Zero holds none.</param>
    /// <param name="FadeStart">The boom length at which the body starts to fade from this seat's view.</param>
    /// <param name="FadeEnd">The boom length at which the body is hidden; no less than <paramref name="FadeStart"/>
    /// never fades it.</param>
    /// <param name="CloseTargetStartFraction">The boom fraction below which the target migrates.</param>
    /// <param name="CloseTargetFullFraction">The boom fraction at which the target reaches
    /// <paramref name="CloseTargetOffset"/>.</param>
    /// <param name="NearMargin">How far short of the body's nearest surface a cutaway's near plane stops.</param>
    /// <param name="RetractionSkin">How far short of a hit the probe reports the room.</param>
    /// <param name="ObstructedTargetSkin">How far out along the boom the sweep starts when the target is inside
    /// geometry, past a shell such as a portal frame round the pivot; zero never skips.</param>
    /// <param name="CloseTargetOffset">The target the look migrates to as the boom compresses, in the axes of the
    /// preceding <see cref="LookAt"/>'s target offset, which must name a subject; absent keeps the rest target.</param>
    public sealed record Clearance(
        BindableScalar Cutaway,
        [property: DocumentUnit("m")] BindableScalar EyeRadius,
        [property: DocumentUnit("m")] BindableScalar SurfaceSkin,
        [property: DocumentUnit("rad")] BindableScalar MaxRise,
        [property: DocumentUnit("m")] BindableScalar MinimumBoom,
        [property: DocumentUnit("m")] BindableScalar FadeStart,
        [property: DocumentUnit("m")] BindableScalar FadeEnd,
        BindableScalar CloseTargetStartFraction,
        BindableScalar CloseTargetFullFraction,
        [property: DocumentUnit("m")] BindableScalar NearMargin,
        [property: DocumentUnit("m")] BindableScalar RetractionSkin,
        [property: DocumentUnit("m")] BindableScalar ObstructedTargetSkin,
        [property: DocumentUnit("m")] DocumentVector3? CloseTargetOffset = null
    ) : WorldCameraProgramOp;
    /// <summary>
    /// <para>Cuts the view just past the <paramref name="Surface"/>-th surface its centre ray crosses: the seat walks the
    /// ray from the eye through the static geometry it holds and clears a volume about the line of sight, from the eye to
    /// the far side of that surface plus <paramref name="Skin"/>, <paramref name="Radius"/> wide at the eye and widening
    /// by <paramref name="Spread"/> a metre, so every wall before it is seen through where it crosses the line of sight
    /// while the ground beside the line and everything outside the volume draws as usual. The
    /// cut holds the wall it focuses while the ray still crosses that wall, so running and turning keep it steady: it
    /// takes another wall only when its wall leaves the line (no crossing within <paramref name="Hold"/> of where the
    /// wall stood) or the surface number changes, and every such change eases on the program's
    /// <see cref="Dynamics"/>. With fewer surfaces on the line than asked for, it cuts past the last one; with none, or a
    /// surface number below one, it cuts nothing. The geometry seen through is the static field the client holds; what
    /// stands behind a wall draws only as the authority discloses it. At most one per program; read by a seat's camera
    /// (its chase rig, a camera mode's program, or a held framing's).</para>
    /// <para>Every parameter is a literal or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding. Distances are metres.</para>
    /// </summary>
    /// <param name="Surface">The surface the cut lies past, counted from the eye: one is the first wall, rounded to the
    /// nearest whole number.</param>
    /// <param name="Skin">How far past the surface's far side the cleared volume reaches, so the surface's own back is not
    /// drawn edge-on.</param>
    /// <param name="Reach">The farthest the centre ray is walked; a wall beyond it is never cut.</param>
    /// <param name="Hold">How far the focused wall's far side may move along the ray between two frames, past what the
    /// eye's own travel explains, and still be the same wall.</param>
    /// <param name="LeadFieldOfView">The field of view, in radians, the view is heading to (a zoom's stored target,
    /// <c>.$target</c>), which the residency is asked to make ready with the cut's own goal before the view eases onto
    /// them; absent leads with the drawn field of view.</param>
    /// <param name="Radius">The cleared volume's radius about the line of sight at the eye, in metres.</param>
    /// <param name="Spread">The radius the cleared volume gains a metre along the line of sight: zero clears a cylinder,
    /// and with a zero <paramref name="Radius"/> a positive spread clears a cone whose circle on the screen holds its size
    /// at every depth.</param>
    public sealed record Cut(
        BindableScalar Surface,
        [property: DocumentUnit("m")] BindableScalar Skin,
        [property: DocumentUnit("m")] BindableScalar Reach,
        [property: DocumentUnit("m")] BindableScalar Hold,
        [property: DocumentUnit("m")] BindableScalar Radius,
        BindableScalar Spread,
        [property: DocumentUnit("rad")] [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] BindableScalar? LeadFieldOfView = null
    ) : WorldCameraProgramOp;
    /// <summary>Orbits the eye about its pivot. <paramref name="Yaw"/> and <paramref name="Pitch"/> are live-bindable
    /// like <see cref="FieldOfView"/>'s field of view: a seat rig whose yaw reads a state cell turns the CAMERA when that cell
    /// changes — look behind is <c>state.look.behind</c> flipping between 0 and π — while the seat's facing (what
    /// steering and movement resolve against) is untouched, because the facing never includes the rig's offsets.</summary>
    /// <param name="Distance">The finite positive orbit distance.</param>
    /// <param name="Yaw">The orbit heading in radians, as a literal, a numeric state binding, or keys on a clock that
    /// turn along the shorter arc.</param>
    /// <param name="Pitch">The orbit tilt in radians, as a literal, a numeric state binding, or keys on a clock.</param>
    /// <param name="PivotOffset">The world-axis offset from the current subject's origin to the pivot.</param>
    /// <param name="Look">Whether a seat's live look turns this orbit, adding to its yaw and pitch. False holds the
    /// orbit at its authored angles while the seat looks around, for a framing the rules aim (a lock-on that keeps the
    /// eye behind the body, facing its target).</param>
    public sealed record Orbit([property: DocumentUnit("m")] float Distance, BindableAngle Yaw, BindableAngle Pitch, [property: DocumentUnit("m")] DocumentVector3? PivotOffset = null,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Look = null) : WorldCameraProgramOp;
    /// <summary>Establishes the CURRENT subject at a point sampled from a named <c>curves</c> row by arc-length
    /// fraction, and re-seeds the eye there — the same subject-seeding role <see cref="Anchor"/> plays, so at most one
    /// of the two may appear in a program, and when present this must be the first operation. The sampled subject's
    /// orientation faces the curve's own heading at that point, level unless <see cref="FollowSlope"/> tilts it along
    /// the curve's three-dimensional tangent. A following <see cref="Offset"/> with
    /// <c>WorldAxes: false</c> (the default) rotates its offset into that tangent frame, and a following
    /// <see cref="LookAt"/> with no subject of its own looks ahead along it; a following <see cref="Orbit"/> pivots
    /// at the traveling point but resolves its own yaw/pitch as literal world-frame angles regardless of the
    /// tangent — it never reads the subject's orientation. A dollied eye is <c>path</c> + <see cref="LookAt"/> +
    /// <see cref="FieldOfView"/>; a dollied pivot is <c>path</c> + <see cref="Orbit"/> with an authored yaw that already
    /// accounts for the curve's own heading. Composes with <see cref="Dynamics"/>'s boom follower untouched.
    /// Carries no rate field: a constant-rate dolly binds <see cref="Fraction"/> to a <c>state</c> row carrying the
    /// <c>advance</c> trait (base + rate·ticks) rather than duplicating a rate spelling here.</summary>
    /// <param name="Curve">The referenced <c>curves</c> row name; must resolve.</param>
    /// <param name="Fraction">The curve's arc-length fraction to sample, in <c>[0, 1]</c> for an open row (values
    /// outside clamp) or unrestricted for a closed row (values wrap) — a literal, or a state binding.</param>
    /// <param name="FollowSlope">Whether the subject also pitches with the curve's slope, so a following
    /// <see cref="LookAt"/> looks ahead along the three-dimensional tangent and an <see cref="Offset"/> rides the
    /// tilted frame. Omitted or false, the subject stays level, facing the curve's heading.</param>
    public sealed record Path([property: DocumentText("a curve name")] string Curve, BindableScalar Fraction,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? FollowSlope = null) : WorldCameraProgramOp;
    /// <summary>Sets the second-order response the resolved eye/target boom eases through. Read by the caller after
    /// resolving a frame — never affects the resolved pose itself. At most one per program.</summary>
    /// <param name="Row">The referenced <c>dynamics</c> row name; must resolve.</param>
    public sealed record Dynamics([property: DocumentName(WorldNameKind.Dynamics, WorldNameRole.Names, WorldExportFacet.Binding)] string Row) : WorldCameraProgramOp;
    /// <summary>Clamps the effective pitch the NEXT <see cref="Orbit"/> op resolves with (its authored
    /// <see cref="Orbit.Pitch"/> plus any live seat delta) to <c>[MinPitch, MaxPitch]</c>. At most one per program;
    /// must precede the <see cref="Orbit"/> op it governs. A joined seat's own <c>views.seatControl</c> band already
    /// clamps its LIVE delta before this ever runs — this op exists for a program with no seat behind it (a named
    /// camera orbiting a state-bound pitch).</summary>
    /// <param name="MinPitch">The minimum pitch, radians.</param>
    /// <param name="MaxPitch">The maximum pitch, radians.</param>
    public sealed record ClampPitch(float MinPitch, float MaxPitch) : WorldCameraProgramOp;
    /// <summary>Sets the rendered vertical field of view, radians — a literal, or a <c>state.&lt;row&gt;[.&lt;key&gt;]</c>
    /// binding so a world rule can pull focus or frame a moment (decisions in the sim, framing in presentation). At
    /// most one per program.</summary>
    /// <param name="FieldOfViewRadians">The field of view.</param>
    public sealed record FieldOfView(BindableScalar FieldOfViewRadians) : WorldCameraProgramOp;
    /// <summary>Evaluates two other authored programs by name and linearly interpolates their resolved eye, target,
    /// and field of view — the whole document's camera-program table (every <c>cameras[].rig</c> plus
    /// <c>views.seatRig</c>/<c>views.programs</c>) is the namespace <paramref name="A"/>/<paramref name="B"/>
    /// resolve against. At most one per program; refused when it would create a reference cycle.</summary>
    /// <param name="A">The program resolved at <paramref name="Weight"/> 0.</param>
    /// <param name="B">The program resolved at <paramref name="Weight"/> 1.</param>
    /// <param name="Weight">The blend weight in <c>[0, 1]</c> — a literal, or a state binding.</param>
    public sealed record Blend(
        [property: DocumentText("a camera program name")] string A,
        [property: DocumentText("a camera program name")] string B,
        BindableScalar Weight
    ) : WorldCameraProgramOp;
    /// <summary>Evaluates exactly one of several other named programs, chosen by a live key — the state-driven
    /// counterpart of <see cref="Blend"/>'s two-way continuous mix: a rule-advanced integer row selects a whole
    /// framing outright rather than easing toward one, so a document can drive which of N stations a single camera
    /// program shows without a per-frame console override. The winning program's eye, target, field of view, and
    /// dynamics response pass through unchanged (no lerp). At most one per program; refused when it would create a
    /// reference cycle.</summary>
    /// <param name="Key">The selecting value — a literal, or (the intended use) a
    /// <c>state.&lt;row&gt;[.&lt;key&gt;]</c> binding — rounded to the nearest whole number and matched against
    /// <paramref name="Cases"/>.</param>
    /// <param name="Cases">The candidate programs, keyed by <see cref="WorldCameraSelectCase.Value"/>. At most one
    /// case per value.</param>
    /// <param name="Default">The program resolved when no case's value matches <paramref name="Key"/>.</param>
    public sealed record SelectProgram(BindableScalar Key, IReadOnlyList<WorldCameraSelectCase> Cases, [property: DocumentText("a camera program name")] string Default) : WorldCameraProgramOp;
}
/// <summary>One <see cref="WorldCameraProgramOp.SelectProgram"/> candidate: the program named by <see cref="Program"/> wins
/// when the op's key rounds to <see cref="Value"/>.</summary>
/// <param name="Value">The matching key value.</param>
/// <param name="Program">The candidate program's name — the same blend namespace <see cref="WorldCameraProgramOp.Blend"/>
/// resolves against (every <c>cameras[].rig</c>, plus <c>views.seatRig</c>/<c>views.programs</c>).</param>
public sealed record WorldCameraSelectCase(long Value, [property: DocumentText("a camera program name")] string Program);
/// <summary>What temporal history a view keeps while a camera program frames it (<see cref="WorldCameraProgram.History"/>):
/// an author's trade between a view that resolves its samples over frames and one that does no temporal work at all.
/// Either way a pixel a cut or a moved near plane uncovers never shows the surface that stood in front of it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StrictEnumConverter<WorldCameraHistory>))]
public enum WorldCameraHistory {
    /// <summary>The view keeps its temporal history: it jitters and resolves its samples over frames, and a pixel a cut
    /// uncovers starts its history afresh, because every history read is validated against the surface the pixel shows
    /// now.</summary>
    Kept,
    /// <summary>The view keeps no temporal history while the program frames it: it renders its view's non-temporal
    /// passes, with no jitter, resolve history, stationary window, reflection reuse or probe reuse, so nothing is
    /// computed and discarded. Entering and leaving the program changes the view's pass graph.</summary>
    None,
    /// <summary>The view keeps its temporal history, and a pixel that uncovers another surface (one a cut clears, or one a
    /// moving body leaves) keeps a share of the colour that stood there and fades it as the program's
    /// <see cref="WorldCameraProgram.Trail"/> says, a deliberate look, where <see cref="Kept"/> shows the uncovered
    /// surface at once.</summary>
    Trail,
}
/// <summary>The trail a program that keeps <see cref="WorldCameraHistory.Trail"/> leaves.</summary>
/// <param name="Strength">The share, from zero to one, of the colour that stood at a pixel the pixel keeps when it
/// uncovers another surface.</param>
/// <param name="HalfLife">The seconds in which that share halves.</param>
public sealed record WorldCameraTrail(float Strength, float HalfLife);
/// <summary>The clock a camera program moves on over time (<see cref="WorldCameraProgram.Clock"/>): the boom its
/// <see cref="WorldCameraProgramOp.Dynamics"/> row eases and a group anchor's centroid and group fit settle on it.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StrictEnumConverter<WorldCameraClock>))]
public enum WorldCameraClock {
    /// <summary>The presentation time of the world the program frames (<c>WorldSessionMirror.PresentationSecondsAt</c>):
    /// the camera stops when its world pauses, and a local view and a portal or session view of the same world move
    /// together.</summary>
    World,
    /// <summary>The process's wall clock: the camera keeps moving while its world is paused, for presentation outside
    /// the world such as a menu or an editor camera. Not reproducible run to run.</summary>
    Wall,
}
/// <summary>An authored camera program — the ordered op list a rig resolves through every frame.</summary>
/// <param name="Name">The stable name a <see cref="WorldCameraProgramOp.Blend"/> op selects this program by.</param>
/// <param name="Version">The instruction-set version.</param>
/// <param name="Operations">The selected ops, in authored evaluation order.</param>
/// <param name="Bloom">The camera's optical scatter override; absent inherits the world.</param>
/// <param name="History">What temporal history the view keeps while this program frames it; absent keeps the view's
/// own (<see cref="WorldCameraHistory.Kept"/>).</param>
/// <param name="Trail">The trail the view leaves while this program frames it with <see cref="WorldCameraHistory.Trail"/>;
/// absent, the view leaves none and keeps its history as <see cref="WorldCameraHistory.Kept"/> does.</param>
/// <param name="Shade">The shade program every surface the view shows wears while this program frames it (a
/// see-through look, a debug view, a photo mode's grade); absent, each surface wears its own material's.</param>
/// <param name="ShadeMode">How <paramref name="Shade"/> meets each material's own program: laid over it (the default,
/// <see cref="Puck.SignedDistance.SdfShadeOverride.Wrap"/>), or replacing it.</param>
/// <param name="Clock">The clock the program moves on over time; absent, the world's (<see cref="WorldCameraClock.World"/>).</param>
public sealed record WorldCameraProgram(
    [property: DocumentText("a camera program name")] string Name,
    [property: DocumentText("a schema or program version")] string Version,
    IReadOnlyList<WorldCameraProgramOp> Operations,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.Hosting.CameraBloom? Bloom = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldCameraHistory? History = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldCameraTrail? Trail = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.World.Authoring.ShadeReference? Shade = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Puck.SignedDistance.SdfShadeOverride? ShadeMode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorldCameraClock? Clock = null
) {
    /// <summary>The supported camera-program instruction-set version.</summary>
    public const string CurrentVersion = "puck.camera.program.v1";
    /// <summary>The largest admitted operation count.</summary>
    public const int MaxOperations = 16;

    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Anchor"/> op, or <see langword="null"/> when absent
    /// (an absent anchor starts from <see cref="WorldCameraSubject.Reference"/> implicitly).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Anchor? AnchorOp => FirstOrDefault<WorldCameraProgramOp.Anchor>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Blend"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Blend? BlendOp => FirstOrDefault<WorldCameraProgramOp.Blend>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.ClampPitch"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.ClampPitch? ClampPitchOp => FirstOrDefault<WorldCameraProgramOp.ClampPitch>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Clearance"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Clearance? ClearanceOp => FirstOrDefault<WorldCameraProgramOp.Clearance>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Dynamics"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Dynamics? DynamicsOp => FirstOrDefault<WorldCameraProgramOp.Dynamics>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.FieldOfView"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.FieldOfView? FovOp => FirstOrDefault<WorldCameraProgramOp.FieldOfView>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.LookAt"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.LookAt? LookAtOp => FirstOrDefault<WorldCameraProgramOp.LookAt>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Offset"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Offset? OffsetOp => FirstOrDefault<WorldCameraProgramOp.Offset>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Orbit"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Orbit? OrbitOp => FirstOrDefault<WorldCameraProgramOp.Orbit>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.Path"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.Path? PathOp => FirstOrDefault<WorldCameraProgramOp.Path>();
    /// <summary>Gets the program's <see cref="WorldCameraProgramOp.SelectProgram"/> op, or <see langword="null"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public WorldCameraProgramOp.SelectProgram? SelectOp => FirstOrDefault<WorldCameraProgramOp.SelectProgram>();

    private TOp? FirstOrDefault<TOp>() where TOp : WorldCameraProgramOp {
        var operations = Operations;

        if (operations is null) {
            return null;
        }

        for (var index = 0; (index < operations.Count); index++) {
            if (operations[index] is TOp match) {
                return match;
            }
        }

        return null;
    }
}
