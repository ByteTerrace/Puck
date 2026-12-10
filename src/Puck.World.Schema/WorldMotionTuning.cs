using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using System.Text.Json.Serialization;
using Puck.Maths;
using Puck.Physics.Motion;
using Puck.State.Rules;

namespace Puck.World;

/// <summary>
/// A kit's locomotion tuning — the shape of the values <c>WorldKit.BodyMotionProgram</c>'s selected operations read
/// each tick. These float values are compiled once into <see cref="FixedMotionTuning"/> before simulation and never
/// become runtime simulation state.
/// </summary>
/// <remarks>Contact-solved locomotion: vertical velocity is the current <see cref="WorldHold"/> row's own arc,
/// integrated by <c>ApplyHold</c> and resolved against the world contact field; planar velocity converges toward
/// the commanded target through <see cref="Shaping"/>. Gravity, lift, and MoveUp thrust are <see cref="Holds"/>
/// facets, not this row's own — every Motion-kind kit authors at least one hold row, so a kit with no vertical law
/// of its own still authors a row of kind <c>None</c>.</remarks>
/// <param name="Speed">The kit's movement rate (see <see cref="WorldSpeed"/>).</param>
/// <param name="Turn">The kit's steering rate (see <see cref="WorldTurn"/>).</param>
/// <param name="Shaping">The ordered velocity-shaping table (see <see cref="WorldShaping"/>) the <c>ShapeVelocity</c>
/// operation reads — the first row whose <c>when</c> gate opens governs. Required (non-empty) for a kit whose
/// program selects <c>ShapeVelocity</c>; <see langword="null"/> for a kit whose program never shapes planar
/// velocity through it (a free-flight kit that owns its whole velocity channel directly).</param>
/// <param name="MoveFrame">Which frame <c>MoveAdvance</c>/<c>MoveStrafe</c> resolve in.
/// <see cref="MotionMoveFrame.Heading"/> explicitly rotates the commanded planar target by the body's own
/// integrated heading. <see cref="MotionMoveFrame.World"/> (the default) takes the two channels as
/// axes already in world frame — the seat's client composes the camera yaw into the submitted intent before it ever
/// reaches the wire, so the sim never reads a camera pose (determinism: no camera state enters simulation).
/// <see cref="MotionMoveFrame.Aim"/> is <see cref="MotionMoveFrame.World"/> to the sim; while the body is held up
/// by a free hold the seat composes its camera's pitch as well, so a flier travels along its view ray.</param>
/// <param name="Facing">Under a frame that submits world axes only (<see cref="MotionMoveFrames.SubmitsWorldAxes"/>):
/// how the body's heading turns toward the way it is pushed while nothing else faces it — see <see cref="WorldFacing"/>.
/// Omitted (<see langword="null"/>), only the Turn and Face roles and a faced point turn it.</param>
/// <param name="Holds">The ordered list of what may hold this body — see <see cref="WorldHold"/> — read by the
/// <c>ResolveHold</c>/<c>ApplyHold</c> operations. A Motion-kind kit authoring none refuses validation by name: the
/// hold list is the only spelling of a vertical channel, so a kit with no vertical law of its own still authors
/// one row of kind <see cref="BodyHoldKind.None"/>.</param>
/// <param name="UpTurnRaw">How fast a solved gravity field and a measured contact normal may each turn the body's
/// up axis — see <see cref="WorldUpTurnRates"/>. Omitted (<see langword="null"/>) reproduces the engine's own
/// steering rates exactly; read the effective rates from <see cref="UpTurn"/>.</param>
/// <param name="ObstructionRaw">The non-walkable contact witness's latch tuning — see
/// <see cref="WorldObstructionLatch"/>. Omitted (<see langword="null"/>) reproduces the engine's own latch exactly;
/// read the effective latch from <see cref="Obstruction"/>.</param>
/// <param name="GroundSnap">The greatest downward distance a grounded walker follows a surface across a crest,
/// down a slope or off a small edge. Scaled with the body. Jumping and deliberate upward launches release
/// support. Zero disables snapping; must be finite and non-negative.</param>
/// <param name="StepHeight">The tallest riser, in world units scaled with the body, a grounded body walks up onto
/// rather than stopping against (see <see cref="Puck.Physics.FixedStepUp"/>). A step the ordinary contact solve finds blocked is
/// retried raised by this height, moved, and lowered back, and is kept only when it lands grounded on a walkable
/// surface no higher than this above where it started. Read only by a program that owns the vertical contact
/// channel, and never while the body is airborne or held by a pull. Zero, the default, never steps. Must be finite
/// and non-negative, and a positive value must remain positive after Q48.16 compilation.</param>
/// <param name="Factors">The live multipliers read by the motion program.</param>
/// <param name="EmbedEscape">How far, in metres, a body that takes this kit while its new collider is embedded in
/// static geometry (leaving a volumeless kit inside a wall, or taking a taller form under a low ceiling) may be moved to
/// the nearest pose where it is free: searched in sixty-fourths of this distance along the body's up first, then world
/// X and Z, never down, with no sweep along the way, so a reach longer than the geometry about the body can set it past
/// a ceiling or a wall. Zero, the default, moves it nowhere: the ordinary contact solve resolves it from where it
/// stands. Must be finite and non-negative.</param>
/// <param name="Slope">How a grade changes a grounded walk's speed — see <see cref="WorldSlope"/>. Omitted
/// (<see langword="null"/>), a body walks along any walkable ground at the speed its drive asks, up a slope, down it or
/// across it.</param>
/// <param name="Plane">The plane a body of this kit moves in — see <see cref="WorldMotionPlane"/>. Omitted
/// (<see langword="null"/>), nothing holds it to one.</param>
public sealed record WorldMotion(
    WorldSpeed Speed,
    WorldTurn Turn,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldShaping>? Shaping = null,
    MotionMoveFrame MoveFrame = MotionMoveFrame.World,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldFacing? Facing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldHold>? Holds = null,
    [property: JsonPropertyName("upTurn"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldUpTurnRates? UpTurnRaw = null,
    [property: JsonPropertyName("obstruction"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldObstructionLatch? ObstructionRaw = null,
    [property: DocumentUnit("m")] float GroundSnap = 0f,
    [property: DocumentUnit("m")] float StepHeight = 0f,
    WorldMotionFactors? Factors = null,
    [property: DocumentUnit("m")] float EmbedEscape = 0f,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSlope? Slope = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldMotionPlane? Plane = null
) {
    /// <summary>Gets the obstruction witness latch tuning, defaulted when the kit authors none.</summary>
    [JsonIgnore]
    public WorldObstructionLatch Obstruction => (ObstructionRaw ?? WorldObstructionLatch.Default);
    /// <summary>Gets the up-axis steering rates, defaulted when the kit authors none.</summary>
    [JsonIgnore]
    public WorldUpTurnRates UpTurn => (UpTurnRaw ?? WorldUpTurnRates.Default);
}
/// <summary>Multiplier inputs for physical quantities. Omission uses world units, "$size" reads the admitted
/// geometric size, and a body counter supplies an independently authored factor.</summary>
public sealed record WorldMotionFactors(
    [property: DocumentText("a body counter or $size")] string? Speed = null,
    [property: DocumentText("a body counter or $size")] string? Launch = null,
    [property: DocumentText("a body counter or $size")] string? Gravity = null,
    [property: DocumentText("a body counter or $size")] string? Caps = null,
    [property: DocumentText("a body counter or $size")] string? Medium = null,
    [property: DocumentText("a body counter or $size")] string? Reach = null
);
/// <summary>How fast a body's up axis may turn to follow ambient gravity versus a measured ground contact, both as
/// the HALF angle the steering rotor is built from (a rate of <c>r</c> turns the body a half angle of <c>r</c>
/// radians in one second — an actual reorientation of <c>2r</c> radians).</summary>
/// <param name="Field">The ceiling on how fast a solved gravity field may turn the up axis. Crossing this rate lets
/// an attractor's pull replace the world's own as one continuous roll rather than a single-tick inversion; every
/// ordinary reorientation turns far slower and is untouched.</param>
/// <param name="Contact">The ceiling on how fast a measured ground-contact normal may turn the up axis — a
/// discontinuity filter, not a smoothing rate: it should sit an order of magnitude above the fastest curvature this
/// kit's own top speed can walk, so ordinary running adopts the surface exactly and only a collider crease is spread
/// across a few ticks. Each rate is non-negative, and a positive rate must stay positive after Q48.16 compilation.</param>
/// <param name="MinField">The weakest solved gravity field, in metres per second squared, that gives the body an up:
/// a field at least this strong turns the up axis toward it, measures its hold cones and decides which surfaces are
/// ground, and a weaker one moves the body without turning it and reads as the <c>weightless</c> fact. 0 (the default)
/// lets every field that pulls at all orient the body, so only a body in no pull at all is weightless. Non-negative.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldUpTurnRates(float Field = 0f, float Contact = 0f, float MinField = 0f) {
    /// <summary>Gets the rates every kit authoring none advances under.</summary>
    public static WorldUpTurnRates Default { get; } = new();
}
/// <summary>The non-walkable contact witness's persistence — see <c>WorldBody.UpdateObstructionWitness</c>. The
/// witness is the last non-walkable push's normal, held across ticks while the body stays actively driven and
/// hasn't moved since, so a solver tick that happens not to re-register the push cannot flicker the witness back to
/// "none" mid-obstruction.</summary>
/// <param name="Displacement">World units a body must move from where the witness last (re)latched before it is
/// considered to have genuinely moved on. Its squared comparison threshold must remain positive after Q48.16
/// compilation.</param>
/// <param name="IdleThreshold">The raw <c>MoveAdvance</c>/<c>MoveStrafe</c> role-channel magnitude (each reads in
/// <c>[-1, 1]</c>) below which the body counts as not actively driving.</param>
/// <param name="GraceSeconds">How long, in real time, an un-refreshed latch survives a solver pass reporting no push
/// at all — absorbs ordinary query noise near a surface (a gradient/quantization boundary, or a body settled into a
/// wall/ground corner under blended contact geometry). Must convert to a positive exact whole engine-tick count.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldObstructionLatch(float Displacement = 0f, float IdleThreshold = 0f, decimal GraceSeconds = 0m) {
    /// <summary>Gets the latch every kit authoring none advances under.</summary>
    public static WorldObstructionLatch Default { get; } = new();
}
/// <summary>The world's motion defaults — the profileless locomotion speeds a stand-in with no seated profile advances on.
/// This is the whole top-level motion section: shaping and holds are per-kit
/// (<see cref="WorldKit.Motion"/>), which is the only place
/// a body ever reads them from, and <c>world.row.set kits</c> is the surface that moves them.
/// </summary>
/// <remarks>Unmapped members are rejected by name rather than accepting a value nothing reads.</remarks>
/// <param name="MoveSpeed">Locomotion speed in world units per second — the profileless fallback a stand-in advances on
/// (a seated player whose identity CLAIMS a rate reads that claim instead, live, so <c>identity.motion</c> stays
/// real-time; an identity claiming none rides the kit's own rate).</param>
/// <param name="TurnSpeed">Turn speed in radians per second (the profileless fallback counterpart to <paramref name="MoveSpeed"/>).</param>
/// <param name="MaxSmoothError">The largest server-correction position error, in world units, that presentation may
/// ease instead of snapping.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public readonly record struct WorldMotionDefaults(
    [property: DocumentUnit("m/s")] float MoveSpeed,
    [property: DocumentUnit("rad/s")] float TurnSpeed,
    [property: DocumentUnit("m")] float MaxSmoothError
) {
    /// <summary>Gets the motion of an unconfigured world.</summary>
    public static WorldMotionDefaults Default => default;
}
/// <summary>An authored inclusive bound on one overridable motion scalar — the reusable shape every
/// overridable scalar clamps through (today: <see cref="WorldSpeed.Envelope"/>). Applied at the
/// seat-time profile resolve, never inside the sim: the value simulation reads is already clamped, so the guarantee
/// holds regardless of what a player's identity requests. Absent (the field default) is wide-open — today's
/// behavior exactly.</summary>
/// <param name="Min">The least admitted value (inclusive).</param>
/// <param name="Max">The greatest admitted value (inclusive) — <see cref="WorldDefinitionValidator"/> refuses
/// <paramref name="Max"/> &lt; <paramref name="Min"/> by name. Equal to <paramref name="Min"/> pins the scalar
/// outright regardless of what a profile requests.</param>
public readonly record struct MotionScalarEnvelope(float Min, float Max);
/// <summary>A kit's movement rate. Replaces the old top-level <c>moveSpeed</c>/<c>moveSpeedEnvelope</c>/
/// <c>sprintChannel</c>/<c>sprintMultiplier</c> fields with one row: the seated profile read and the envelope
/// clamp stay one law for every kit.</summary>
/// <param name="Value">Locomotion speed in world units per second — the profileless fallback a stand-in advances
/// on (a seated player reads its live profile's speed instead, so <c>identity.motion</c> stays real-time).</param>
/// <param name="Envelope">The inclusive bound a seated player's live profile speed (and the profileless
/// <paramref name="Value"/> fallback) is clamped to at seat time, or <see langword="null"/> (the default) for
/// no bound — a feel-pinned world authors this to keep a seat's speed inside its own kit's envelope regardless of
/// what the player's identity requests. <see langword="null"/> reproduces an unclamped resolve exactly;
/// <c>Min == Max</c> pins the effective speed outright; a narrower-than-wide-open range still admits a bounded
/// profile override.</param>
/// <param name="Held">The held-multiplier channel (a "boost"/"sprint"), or <see langword="null"/> for a kit with
/// no held speed multiplier. The multiplier applies AFTER <paramref name="Envelope"/> clamps the resolved value:
/// the envelope pins the base rate, the multiplier rides on top.</param>
public sealed record WorldSpeed(
    [property: DocumentUnit("m/s")] float Value,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] MotionScalarEnvelope? Envelope = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldSpeedHeld? Held = null
);
/// <summary>How a grade changes a grounded body's walk. A body on walkable ground moves along it at the speed its drive
/// asks; on a grade it keeps a share of that speed, which runs from all of it on level ground to <see cref="Climb"/> or
/// <see cref="Descend"/> straight up or down, in proportion to how steeply its travel along the ground rises or falls
/// (the sine of the travel's pitch). Travel across a slope keeps all of it.</summary>
/// <param name="Climb">The share of its walk a body keeps travelling straight up; one (the default) keeps all of it,
/// less slows a climb and more speeds it.</param>
/// <param name="Descend">The share of its walk a body keeps travelling straight down; one (the default) keeps all of
/// it.</param>
public sealed record WorldSlope(float Climb = 1f, float Descend = 1f);
/// <summary>A plane a body's motion is held to: the points <c>p</c> of the world where
/// <c>dot(p, normal) = offset</c>. Every move of the body is made in it: the place a move asks for is set onto the
/// plane and the velocity across the plane is removed before the move meets the world, and again on what contact
/// leaves, so no push, impulse, carrier or drift takes the body out of it. A body that starts off the plane, or is
/// posed off it, stands on it from its next move. The plane holds where the body is and how it moves, never how it
/// turns. Contact never moves the body back along the normal afterwards, so a world that holds bodies to a plane
/// builds what they meet to span it.</summary>
/// <param name="Normal">The plane's normal in the world's frame, finite and nonzero; its length is not read.</param>
/// <param name="Offset">Where the plane stands along its unit normal from the world's origin, in metres. Zero, the
/// default, passes through the origin.</param>
public sealed record WorldMotionPlane(DocumentVector3 Normal, [property: DocumentUnit("m")] float Offset = 0f);
/// <summary>How a walker's heading follows the way it is pushed: while it is pushed across the ground and nothing else
/// faces it (no faced point, no Face role from its seat's aim or steer), its heading turns toward the commanded planar
/// travel, the attitude with it, so a third-person body faces where it goes and swings round onto a new direction instead
/// of sliding into it. A Face role or a faced point outranks it, so an aiming or locked-on body strafes.</summary>
/// <param name="Rate">The fastest the heading turns toward the travel, radians per second; zero (the default) sets no
/// limit.</param>
/// <param name="HalfLife">The seconds in which the angle between the heading and the travel halves: each step the
/// heading closes its share of what remains, quickly through a large angle and gently into a small one, and a push that
/// keeps turning (a stick swept round in a circle) is trailed by a bounded angle rather than one that grows. Zero (the
/// default) closes it at once, up to <paramref name="Rate"/>.</param>
/// <param name="AtOnceBelow">The planar speed, world units per second, below which the heading turns at once whatever
/// <paramref name="Rate"/> and <paramref name="HalfLife"/> say, as a body starting from standing faces its push before
/// its first step. Zero (the default) never does.</param>
/// <param name="TurnAround">How the body turns round when pushed back against its heading at speed, or
/// <see langword="null"/> (the default) to turn as the facing does whatever the angle.</param>
public sealed record WorldFacing([property: DocumentUnit("rad/s")] float Rate = 0f, [property: DocumentUnit("s")] float HalfLife = 0f, [property: DocumentUnit("m/s")] float AtOnceBelow = 0f, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldTurnAround? TurnAround = null);
/// <summary>A walker's turn-around: pushed on the ground more than <see cref="Beyond"/> from its heading while it
/// moves at <see cref="Above"/> or faster, the body skids, then pivots. For <see cref="Skid"/> seconds its heading holds
/// and its planar target is zero, so its shaping brakes it; then for <see cref="Spin"/> seconds its heading swings to
/// the push, an even share of what remains each step, so it faces the push as the move ends. The move runs on the body
/// timer <see cref="Timer"/>, set at the skid's first step to <see cref="Skid"/> plus <see cref="Spin"/>, which is how
/// the body's avatar animates it (its rules read the timer, as they read any action's, against the same two authored
/// lengths) and how the body knows it is mid-move: it starts no other while the timer runs. A body whose kit declares
/// one steps serially, since the move writes a register.</summary>
/// <param name="Timer">The body timer register the move runs on; the body declares it.</param>
/// <param name="Beyond">The angle, radians in (0, π], between the push and the heading past which a push turns the
/// body round.</param>
/// <param name="Above">The planar speed, world units per second and scaled with the body as its speed is, at or above
/// which the body turns round rather than turning at the facing's rate. Zero turns round from standing too.</param>
/// <param name="Skid">How long the body brakes holding its heading before it pivots, seconds; zero pivots at
/// once.</param>
/// <param name="Spin">How long the pivot takes, seconds; positive. A step that ends inside it turns the heading
/// through its share of the remaining angle, so the last step lands it on the push.</param>
public sealed record WorldTurnAround(
    [property: DocumentText("a per-body slot name")] string Timer,
    [property: DocumentUnit("rad")] float Beyond,
    [property: DocumentUnit("m/s")] float Above = 0f,
    [property: DocumentUnit("s")] float Skid = 0f,
    [property: DocumentUnit("s")] float Spin = 0f
);
/// <summary>A kit's held speed multiplier — the declared channel a body reads while held (not edge-triggered — a
/// continuous multiplier, unlike the press/release <see cref="ActionSpec"/> vocabulary) to apply
/// <paramref name="Multiplier"/>.</summary>
/// <param name="Channel">The declared composition channel name read while held.</param>
/// <param name="Multiplier">The speed multiplier while the channel reads held. Required positive.</param>
public sealed record WorldSpeedHeld([property: DocumentText("logical input channels")] string Channel, float Multiplier);
/// <summary>A kit's steering rate. Replaces the old top-level <c>turnSpeed</c> and a <c>drive</c> row's own
/// <c>steerReferenceSpeed</c>/<c>steerFalloff</c>/<c>pitchRate</c> with one row every yaw-writing motion operation
/// reads.</summary>
/// <param name="Rate">Turn speed in radians per second at full authority (the profileless fallback counterpart to
/// <see cref="WorldSpeed.Value"/>).</param>
/// <param name="ReferenceSpeed">The longitudinal (drive) or local (grounded/free) speed, world units per second,
/// at which steering authority peaks — authority rises linearly from zero at standstill and falls linearly past it
/// toward <paramref name="Falloff"/> at the kit's resolved move speed. Omitted (the default): full authority at
/// every speed, the behavior every kit authoring no curve keeps.</param>
/// <param name="Falloff">The fraction of full steering authority remaining at the kit's resolved move speed, in
/// <c>[0, 1]</c>. Unread while <paramref name="ReferenceSpeed"/> is omitted.</param>
/// <param name="PitchRate">The pitch rate (rad/s) a drive kit's Pitch channel commands; <c>0</c> (the default)
/// locks the drive frame planar (the ground and hover variants). Positive selects the flying variant's pitched
/// facing, clamped inside the integrator so the frame can never flip past vertical.</param>
/// <param name="MaxPitch">The drive pitch clamp (radians): how far the flying variant's facing may climb or dive
/// before the integrator holds it, so it can never flip past vertical and invert the yaw frame mid-flight. Unread
/// while <paramref name="PitchRate"/> is zero.</param>
public sealed record WorldTurn(
    float Rate,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? ReferenceSpeed = null,
    float Falloff = 1f,
    float PitchRate = 0f,
    float? MaxPitch = null
) {
    /// <summary>Gets the drive pitch clamp, in radians, of a kit that authors no <see cref="MaxPitch"/>: one Q48.16 step
    /// short of vertical.</summary>
    public static float DefaultMaxPitch { get; } = (float)((Math.PI / 2) - (1.0 / FixedQ4816.One.Value));
}
/// <summary>The along-the-target (whole vector) or along-the-heading (drive longitudinal) facet of one
/// <see cref="WorldShaping"/> row. An absent convergence rate means exact, immediate convergence; zero is never a
/// hidden spelling of either "instant" or "disabled". <see cref="ReversalRate"/> and <see cref="BackwardSpeed"/> are
/// admitted only when the row also carries <see cref="WorldShaping.Across"/>.</summary>
/// <param name="Engage">The whole-vector engage rate (u/s²) while the commanded target exceeds the body's current
/// magnitude, or — paired with <see cref="WorldShaping.Across"/> — the drive's longitudinal accel rate while
/// throttle commands more speed. <see langword="null"/> means converge immediately.</param>
/// <param name="ReversalRate">The drive's sign-reversal rate (u/s²) while back-throttle opposes forward travel.
/// <see langword="null"/> means reverse sign immediately. Refused without a paired
/// <see cref="WorldShaping.Across"/>.</param>
/// <param name="Release">The whole-vector release rate (u/s²) while the target does not exceed the current
/// magnitude, or — paired with <see cref="WorldShaping.Across"/> — the drive's coast rate toward rest with
/// throttle centered, and the decay rate while over the commanded speed. <see langword="null"/> means converge
/// immediately.</param>
/// <param name="BackwardSpeed">The backward speed (u/s) full back-throttle converges on from rest; absence forbids
/// travelling backward. Refused whenever authored without a paired <see cref="WorldShaping.Across"/>.</param>
public sealed record WorldShapingAlong(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Engage = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? ReversalRate = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Release = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? BackwardSpeed = null
);
/// <summary>The across-the-heading (lateral) facet of one <see cref="WorldShaping"/> row — its presence is what
/// selects the anisotropic drive decomposition over the whole-vector response law.</summary>
/// <param name="Lateral">The lateral convergence rate (u/s²) toward zero slip while this row governs, or
/// <see langword="null"/> to remove slip immediately.</param>
public sealed record WorldShapingAcross(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Lateral = null
);
/// <summary>One row of a kit's ordered <c>shaping</c> table: how velocity converges on the commanded intent while
/// <see cref="When"/> holds. Rows evaluate in order, first match wins; the table may carry one unconditional
/// (<see cref="When"/> omitted) row, and when present it must be last. Exactly one of <see cref="Along"/> or
/// <see cref="Dynamics"/> is authored per row; <see cref="Across"/> is legitimate only beside <see cref="Along"/>.
/// A drift/boost row is authored as an ordinary row gated on a <c>held</c> predicate: the FIRST open row governs,
/// so a drift row belongs ahead of the kit's ordinary anisotropic row.</summary>
/// <param name="When">The gate that must hold for this row to win, or <see langword="null"/> for the unconditional
/// row (permitted only as the final row). The gate reuses the action-lane predicate vocabulary, admitting
/// body-fact kinds (<c>now</c>/<c>recently</c>/<c>all</c>/<c>any</c>/<c>not</c>) and <c>held</c> (a composition
/// channel's own live read) — never a per-body action-state predicate.</param>
/// <param name="Along">The along facet — see <see cref="WorldShapingAlong"/> — or <see langword="null"/> for a
/// <see cref="Dynamics"/> row.</param>
/// <param name="Across">The across facet — see <see cref="WorldShapingAcross"/> — selecting the drive
/// decomposition, or <see langword="null"/> for a row that shapes the whole vector. Refused paired with
/// <see cref="Dynamics"/> or without <see cref="Along"/>.</param>
/// <param name="Dynamics">The <c>dynamics</c> row a second-order follower shapes velocity through instead of
/// <see cref="Along"/>, or <see langword="null"/> (the default) for the response/drive law. Exactly one of the two
/// is authored per row.</param>
/// <param name="TurnScale">The steering-authority multiplier while this row governs — the tightened drift arc's
/// spelling, and the neutral default for every ordinary row.</param>
public sealed record WorldShaping(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPredicate? When = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldShapingAlong? Along = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldShapingAcross? Across = null,
    [property: DocumentName(WorldNameKind.Dynamics, WorldNameRole.Names)] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Dynamics = null,
    float TurnScale = 1f
);
/// <summary>The document intake for the engine's compiled motion tunings — the one place an authored
/// <see cref="WorldMotion"/> row becomes the fixed-point form simulation reads. Channel names (a shaping row's
/// <c>held</c> gate, <see cref="WorldSpeedHeld.Channel"/>) resolve through the world's compiled channel table here,
/// the same resolved-outside/consumed-as-ordinal seam <see cref="WorldHoldFactory"/> uses.</summary>
public static class WorldMotionTuningFactory {
    private static FixedMotionDynamics? CompileDynamics(string? name, IReadOnlyList<DynamicsRow> dynamics, int simulationRateHz) {
        if (
            (name is not { Length: > 0 }) ||
            (StateRows.FindDynamics(
            dynamics: dynamics,
            name: name
        ) is not { } row)
        ) {
            return null;
        }

        var compiled = SecondOrderDynamics.Create(
            dampingRatio: FixedQ4816.FromDouble(value: row.Damping),
            frequencyHz: FixedQ4816.FromDouble(value: row.Frequency),
            initialResponse: FixedQ4816.FromDouble(value: row.Response)
        );

        return new FixedMotionDynamics(Source: compiled, Planar: compiled.Compile(
            stepTicks: FixedTickConversion.PerRate(ratePerSecond: checked((uint)simulationRateHz)),
            ticksPerSecond: FixedTickConversion.TicksPerSecond
        ));
    }
    private static FixedBodyShaping[] CompileShaping(IReadOnlyList<WorldShaping>? shaping, WorldChannelTable channels, IReadOnlyList<DynamicsRow> dynamics, int simulationRateHz, List<ActionFact> recencyFacts, List<ulong> recencyWindows) {
        if (shaping is not { Count: > 0 } rows) {
            return [];
        }

        var compiled = new FixedBodyShaping[rows.Count];

        for (var index = 0; (index < rows.Count); index++) {
            var row = rows[index];
            // The shaping table shares ONE recency-clock table across all rows (as one lane's press/release channels
            // share one), slotted by the same predicate flattener the action lanes use — extended here to resolve a
            // `held` predicate's channel against the world's own table.
            var gate = BodyActionSpecFactory.CompileGate(
                owner: $"motion shaping row {index}",
                predicate: row.When,
                recencyFacts: recencyFacts,
                recencyWindows: recencyWindows,
                channels: channels
            );

            compiled[index] = new FixedBodyShaping(
                When: gate,
                Along: ((row.Along is { } along)
                ? new FixedShapingAlong(
                        Engage: FixedQ4816.FromDouble(value: (along.Engage ?? 0f)),
                        ReversalRate: FixedQ4816.FromDouble(value: (along.ReversalRate ?? 0f)),
                        Release: FixedQ4816.FromDouble(value: (along.Release ?? 0f)),
                        BackwardSpeed: FixedQ4816.FromDouble(value: (along.BackwardSpeed ?? 0f)),
                        Instant: ((along.Engage is null)
                    ? ShapingInstant.Engage
                    : ShapingInstant.None)
                        | ((along.ReversalRate is null)
                    ? ShapingInstant.Reversal
                    : ShapingInstant.None)
                        | ((along.Release is null)
                    ? ShapingInstant.Release
                    : ShapingInstant.None)
                    )
                : null),
                Across: ((row.Across is { } across)
                ? new FixedShapingAcross(
                        Lateral: FixedQ4816.FromDouble(value: (across.Lateral ?? 0f)),
                        Instant: (across.Lateral is null)
                    )
                : null),
                Dynamics: CompileDynamics(
                    name: row.Dynamics,
                    dynamics: dynamics,
                    simulationRateHz: simulationRateHz
                ),
                TurnScale: FixedQ4816.FromDouble(value: row.TurnScale)
            );
        }

        return compiled;
    }

    /// <summary>Compiles an authored scalar envelope to its fixed-point form.</summary>
    /// <param name="envelope">The authored inclusive bound.</param>
    /// <returns>The compiled bound.</returns>
    public static FixedMotionScalarEnvelope Compile(in MotionScalarEnvelope envelope) => new(
        Min: FixedQ4816.FromDouble(value: envelope.Min),
        Max: FixedQ4816.FromDouble(value: envelope.Max)
    );
    /// <summary>Compiles the authored floating-point motion defaults to their fixed-point form.</summary>
    /// <param name="motion">The authored world motion defaults.</param>
    /// <returns>The compiled defaults.</returns>
    public static FixedMotionDefaults Compile(in WorldMotionDefaults motion) => new(
        MoveSpeed: FixedQ4816.FromDouble(value: motion.MoveSpeed),
        TurnSpeed: FixedQ4816.FromDouble(value: motion.TurnSpeed),
        MaxSmoothError: FixedQ4816.FromDouble(value: motion.MaxSmoothError)
    );
    /// <summary>Compiles an authored kit motion row to its fixed-point form against a world's compiled channel
    /// table and its own <c>dynamics</c>-row table.</summary>
    /// <param name="tuning">The authored motion row.</param>
    /// <param name="channels">The world's compiled channel table.</param>
    /// <param name="dynamics">The world's declared <c>dynamics</c> rows a shaping row may name.</param>
    /// <param name="simulationRateHz">The world's own simulation rate — a named dynamics row's step-width
    /// divisor.</param>
    /// <param name="stateSlots">The world's body register ordinals by name, which a hold row's <c>when</c> gate
    /// resolves its register and timer predicates against, or <see langword="null"/> when no row names one.</param>
    /// <returns>The compiled tuning.</returns>
    public static FixedMotionTuning Compile(WorldMotion tuning, WorldChannelTable channels, IReadOnlyList<DynamicsRow> dynamics, int simulationRateHz, IReadOnlyDictionary<string, int>? stateSlots = null) {
        if (!FixedTickConversion.TryDurationEngineTicksExact(
            seconds: tuning.Obstruction.GraceSeconds,
            ticks: out var obstructionGraceTicks
        )) {
            throw new ArgumentOutOfRangeException(
                actualValue: tuning.Obstruction.GraceSeconds,
                message: $"obstruction.graceSeconds does not convert to an exact whole engine tick across the {FixedTickConversion.TicksPerSecond} engine-tick bridge; WorldDefinitionValidator refuses it before compilation.",
                paramName: nameof(tuning)
            );
        }
        int Factor(string? source) => source switch {
            null => 0,
            "$size" => -1,
            _ when stateSlots is not null && stateSlots.TryGetValue(source, out var slot) => slot + 1,
            _ => throw new ArgumentException($"Unknown motion factor '{source}'."),
        };
        var recencyFacts = new List<ActionFact>();
        var recencyWindows = new List<ulong>();
        var shaping = CompileShaping(
            shaping: tuning.Shaping,
            channels: channels,
            dynamics: dynamics,
            simulationRateHz: simulationRateHz,
            recencyFacts: recencyFacts,
            recencyWindows: recencyWindows
        );
        // A hold row's gate shares the shaping table's recency clocks, which the step refreshes before any operation
        // runs, so ResolveHold reads the same tick's answer the shaping row does.
        var holdGates = new CompiledGate[(tuning.Holds?.Count ?? 0)];
        var holdRestoreGates = new CompiledGate[holdGates.Length];

        for (var index = 0; (index < holdGates.Length); index++) {
            holdGates[index] = BodyActionSpecFactory.CompileGate(
                owner: $"motion hold row {index}",
                channels: channels,
                predicate: tuning.Holds![index]?.When,
                recencyFacts: recencyFacts,
                recencyWindows: recencyWindows,
                stateSlots: stateSlots
            );
            holdRestoreGates[index] = BodyActionSpecFactory.CompileGate(
                owner: $"motion hold row {index} restore",
                channels: channels,
                predicate: tuning.Holds[index]?.Restore?.When,
                recencyFacts: recencyFacts,
                recencyWindows: recencyWindows,
                stateSlots: stateSlots
            );
        }

        var heldOrdinal = (((tuning.Speed.Held?.Channel is { Length: > 0 } held) && channels.TryGetOrdinal(
            name: held,
            ordinal: out var heldResolved
        ))
            ? heldResolved
            : -1
        );

        return new(
            Speed: new FixedSpeed(
                Value: FixedQ4816.FromDouble(value: tuning.Speed.Value),
                Envelope: ((tuning.Speed.Envelope is { } envelope)
            ? Compile(envelope: envelope)
            : null),
                HeldOrdinal: heldOrdinal,
                HeldMultiplier: FixedQ4816.FromDouble(value: (tuning.Speed.Held?.Multiplier ?? 1f))
            ),
            Turn: new FixedTurn(
                Rate: FixedQ4816.FromDouble(value: tuning.Turn.Rate),
                ReferenceSpeed: FixedQ4816.FromDouble(value: (tuning.Turn.ReferenceSpeed ?? 0f)),
                Falloff: FixedQ4816.FromDouble(value: tuning.Turn.Falloff),
                PitchRate: FixedQ4816.FromDouble(value: tuning.Turn.PitchRate),
                MaxPitch: FixedQ4816.FromDouble(value: tuning.Turn.MaxPitch ?? WorldTurn.DefaultMaxPitch)
            ),
            Shaping: shaping,
            ShapingRecencyFacts: recencyFacts.ToArray(),
            ShapingRecencyWindows: recencyWindows.ToArray(),
            HoldGates: holdGates,
            HoldRestoreGates: holdRestoreGates,
            Factors: new(Factor(tuning.Factors?.Speed), Factor(tuning.Factors?.Launch), Factor(tuning.Factors?.Gravity), Factor(tuning.Factors?.Caps), Factor(tuning.Factors?.Medium), Factor(tuning.Factors?.Reach)),
            MoveFrame: tuning.MoveFrame,
            Facing: ((tuning.Facing is { } facing)
                ? new FixedFacing(
                    Rate: FixedQ4816.FromDouble(value: facing.Rate),
                    HalfLifeTicks: FixedTickConversion.DurationEngineTicks(seconds: (decimal)facing.HalfLife),
                    AtOnceBelow: FixedQ4816.FromDouble(value: facing.AtOnceBelow),
                    TurnAround: ((facing.TurnAround is { } around)
                        ? CompileTurnAround(around: around, stateSlots: stateSlots)
                        : null)
                )
                : null),
            UpTurn: new FixedUpTurnRates(
                Field: FixedQ4816.FromDouble(value: tuning.UpTurn.Field),
                Contact: FixedQ4816.FromDouble(value: tuning.UpTurn.Contact),
                MinField: FixedQ4816.FromDouble(value: tuning.UpTurn.MinField)
            ),
            Obstruction: new FixedObstructionLatch(
                DisplacementSquared: FixedQ4816.FromDouble(value: (((double)tuning.Obstruction.Displacement) * tuning.Obstruction.Displacement)),
                IdleThreshold: FixedQ4816.FromDouble(value: tuning.Obstruction.IdleThreshold),
                GraceTicks: obstructionGraceTicks
            ),
            Slope: ((tuning.Slope is { } slope)
                ? new FixedSlope(
                    Climb: FixedQ4816.FromDouble(value: slope.Climb),
                    Descend: FixedQ4816.FromDouble(value: slope.Descend)
                )
                : null),
            GroundSnap: FixedQ4816.FromDouble(value: tuning.GroundSnap),
            StepHeight: FixedQ4816.FromDouble(value: tuning.StepHeight),
            EmbedEscape: FixedQ4816.FromDouble(value: tuning.EmbedEscape),
            Plane: ((tuning.Plane is { } plane)
                ? new FixedMotionPlane(
                    Normal: FixedVector3.FromVector3(value: plane.Normal).Normalize(),
                    Offset: FixedQ4816.FromDouble(value: plane.Offset)
                )
                : null)
        );
    }
    // A turn-around's timer resolves to the kit's register ordinal.
    private static FixedTurnAround CompileTurnAround(WorldTurnAround around, IReadOnlyDictionary<string, int>? stateSlots) {
        if ((stateSlots is null) || !stateSlots.TryGetValue(key: around.Timer, value: out var slot)) {
            throw new ArgumentException(
                message: $"facing.turnAround.timer '{around.Timer}' names no declared body register; WorldDefinitionValidator refuses it before compilation.",
                paramName: nameof(around)
            );
        }

        return new FixedTurnAround(
            TimerSlot: slot,
            Beyond: FixedQ4816.FromDouble(value: around.Beyond),
            Above: FixedQ4816.FromDouble(value: around.Above),
            SkidTicks: FixedTickConversion.DurationEngineTicks(seconds: (decimal)around.Skid),
            PivotTicks: FixedTickConversion.DurationEngineTicks(seconds: (decimal)around.Spin)
        );
    }
}
