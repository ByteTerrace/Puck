using Puck.Abstractions.Documents;
using System.Text.Json.Serialization;
using Puck.Assets.Documents;
using Puck.Physics.Motion;

namespace Puck.World;

/// <summary>The predicate arms the world adds to <see cref="ActionPredicate"/>: body facts and per-body action
/// state a kit's action programs gate on. <see cref="WorldFactsVocabulary"/> registers them under their
/// <c>$type</c> discriminators; none has a world-rule meaning, so a rule gate spelling one refuses by name.</summary>
public static class WorldPredicate {
    /// <summary>The fact holds this tick.</summary>
    /// <param name="Fact">The body fact.</param>
    public sealed record Now(ActionFact Fact) : ActionPredicate;
    /// <summary>The fact held within the last <paramref name="WindowSeconds"/> — a per-instance recency clock,
    /// refreshed while the fact holds and decaying otherwise (coyote time is <c>Recently(Grounded, w)</c>).</summary>
    /// <param name="Fact">The body fact.</param>
    /// <param name="WindowSeconds">The recency window.</param>
    public sealed record Recently(ActionFact Fact, float WindowSeconds) : ActionPredicate;
    /// <summary>Whether a named timer slot has drained.</summary>
    /// <param name="State">The timer slot.</param>
    public sealed record TimerElapsed([property: DocumentText("a per-body slot name")] string State) : ActionPredicate;
    /// <summary>The named composition channel's own live read is at or above its declared threshold. Legitimate
    /// only inside a kit's <c>shaping</c>-row gate, where the world's channel table resolves
    /// <paramref name="Channel"/> to an ordinal at kit-compile time.</summary>
    /// <param name="Channel">The declared composition channel name.</param>
    public sealed record Held([property: DocumentText("logical input channels")] string Channel) : ActionPredicate;
}
/// <summary>The effect arms the world adds to <see cref="ActionEffect"/>, registered by
/// <see cref="WorldFactsVocabulary"/>. The body-motion arms (<see cref="SetVerticalVelocity"/>,
/// <see cref="ScaleVerticalVelocity"/>, <see cref="PlanarImpulse"/>, <see cref="TimedMove"/>, <see cref="Designate"/>) work in
/// both scopes: a kit's action acts on its own body when it names none, and a world rule, which has no body of its
/// own, names one with <c>key</c> (<see cref="WorldBodyEffects"/> is the one check and lowering both read). A timer
/// belongs to a kit's action programs and refuses in a world rule; the document, cue, field, pose, body-state and save
/// arms belong to world rules and refuse in a kit.</summary>
public static class WorldEffect {
    /// <summary>Consumes the named matched event range only when the enclosing rule commits.</summary>
    public sealed record ConsumeInput(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.BodyReference)] string Owner,
        [property: DocumentText("a shared semantic input-pattern name")] string Pattern
    ) : ActionEffect;
    /// <summary>Writes a body's vertical-velocity channel (the jump launch / the surge).</summary>
    /// <param name="Velocity">The vertical velocity, in world units per second at the body's authored size; a body
    /// whose live scale (<c>bodies.scale</c>) is not one launches at this times its scale, so under the gravity
    /// that scales with it the jump rises the same number of its own heights.</param>
    /// <param name="Key">The body a world rule names — an index, a <c>$cell:</c> indirection, or a bound key. A kit's
    /// action names none: it acts on its own body, or on <paramref name="Target"/>.</param>
    /// <param name="Target">The participant a kit's action addresses; a world rule refuses any but the default.</param>
    public sealed record SetVerticalVelocity(
        decimal Velocity,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        ActionTarget Target = ActionTarget.Self
    ) : ActionEffect;
    /// <summary>Multiplies a body's vertical velocity (the jump cut; gate on <see cref="ActionFact.Rising"/>).</summary>
    /// <param name="Factor">The multiplier.</param>
    /// <param name="Key">The body a world rule names — see <see cref="SetVerticalVelocity.Key"/>.</param>
    /// <param name="Target">The participant a kit's action addresses — see <see cref="SetVerticalVelocity.Target"/>.</param>
    public sealed record ScaleVerticalVelocity(
        decimal Factor,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        ActionTarget Target = ActionTarget.Self
    ) : ActionEffect;
    /// <summary>A timed planar velocity overlay (the dash): <paramref name="BodyDirection"/> is rotated by the body's
    /// attitude at fire time and ridden as authored, never normalized, so it must be unit length, at
    /// <paramref name="Speed"/> for <paramref name="DurationSeconds"/>, an exact whole number of engine ticks.</summary>
    /// <param name="BodyDirection">The unit direction in the body's own frame.</param>
    /// <param name="Speed">The overlay's speed, in world units per second at the body's authored size, times the
    /// body's live scale.</param>
    /// <param name="DurationSeconds">How long the overlay rides.</param>
    /// <param name="UseMoveDirection">Uses the normalized current movement command when nonzero, falling back to the authored body direction.</param>
    /// <param name="Key">The body a world rule names — see <see cref="SetVerticalVelocity.Key"/>.</param>
    /// <param name="Target">The participant a kit's action addresses — see <see cref="SetVerticalVelocity.Target"/>.</param>
    /// <param name="HeadingKey">The body whose attitude turns <paramref name="BodyDirection"/> in place of the pushed
    /// body's own, read when the effect fires: a hit's push along its striker's facing whichever way the struck body
    /// faces. A world rule's only, addressed as <paramref name="Key"/> is; <see langword="null"/> (the default) turns the
    /// direction by the pushed body's attitude.</param>
    public sealed record PlanarImpulse(
        DocumentVector3 BodyDirection,
        decimal Speed,
        decimal DurationSeconds,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        ActionTarget Target = ActionTarget.Self,
        bool UseMoveDirection = false,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? HeadingKey = null
    ) : ActionEffect;
    /// <summary>Moves a body over time, turning it through a signed relative yaw: across its launch plane and along
    /// its up in its own frame, or to a point of the world.</summary>
    /// <param name="Right">Travel to the right in body-sized world units.</param>
    /// <param name="Forward">Travel forward in body-sized world units.</param>
    /// <param name="YawDegrees">Signed relative turn in degrees, in Puck's yaw convention.</param>
    /// <param name="DurationSeconds">Positive duration in exact engine ticks, expressed in seconds.</param>
    /// <param name="Curve">How both travel and yaw are distributed over the duration.</param>
    /// <param name="Key">The recipient of a world rule. A kit action supplies its own body.</param>
    /// <param name="Up">Travel along the body's up at the launch, in body-sized world units.</param>
    /// <param name="Arc">The height the path stands off the straight line at its middle, along the body's up at the
    /// launch, in body-sized world units: the path is a parabola that leaves and arrives on the line.</param>
    /// <param name="Exclusive">Whether the move owns the body's translation while it runs: its walk and its fall add
    /// nothing, it is off its support throughout, and it ends at rest. The default adds the move to ordinary
    /// locomotion.</param>
    /// <param name="Toward">The placement the move ends at, read when the effect fires: the travel is from where the
    /// body stands to that placement's position plus <paramref name="TowardOffset"/>, in place of
    /// <paramref name="Right"/>, <paramref name="Forward"/> and <paramref name="Up"/>. A world rule's only.</param>
    /// <param name="TowardOffset">The offset from <paramref name="Toward"/>'s position, in world axes.</param>
    /// <param name="Contact">A swept destination sampled at firing time from the command or the held face.</param>
    public sealed record TimedMove(
        decimal Right,
        decimal Forward,
        decimal YawDegrees,
        decimal DurationSeconds,
        BodyMotionCurve Curve = BodyMotionCurve.Linear,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal Up = 0m,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal Arc = 0m,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Exclusive = false,
        [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Toward = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? TowardOffset = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldContactTarget? Contact = null
    ) : ActionEffect;
    /// <summary>Starts a strike: what the body's action reaches with, a sphere of <paramref name="Radius"/> whose centre
    /// moves in the body's own frame from <paramref name="From"/> to <paramref name="To"/> over
    /// <paramref name="ActiveSeconds"/> after <paramref name="StartupSeconds"/>, along a timed move's curve, arc and yaw.
    /// Each tick the window is open, the authority reports where the sphere first meets another body, and a world rule
    /// reads those meetings with <c>forEach: strikes()</c>; what a meeting does is the rule's. A body holds one strike at a
    /// time: a new strike replaces the one it holds, and a strike meets each body once. A kit's action's only; the
    /// default kit strikes nothing.</summary>
    /// <param name="Name">The strike's name, which a rule's <c>strike(each, name, &lt;name&gt;)</c> reads.</param>
    /// <param name="Radius">The sphere's radius, in body-sized world units, positive.</param>
    /// <param name="From">The centre where the window opens, in the body's frame (<c>+X</c> right, <c>+Y</c> up,
    /// <c>−Z</c> forward), in body-sized world units.</param>
    /// <param name="To">The centre where the window closes, before the turn, in the same frame and units.</param>
    /// <param name="ActiveSeconds">How long the window stays open, a positive exact whole number of engine ticks.</param>
    /// <param name="StartupSeconds">How long after the strike starts its window opens, a non-negative exact whole number
    /// of engine ticks.</param>
    /// <param name="Arc">The offset the centre's path stands off the straight line at its middle, in the body's frame
    /// and body-sized units: the path is a parabola that leaves and arrives on the line.</param>
    /// <param name="YawDegrees">The signed turn the centre's path makes about the body's up over the window, in Puck's
    /// yaw convention: a swing round the body.</param>
    /// <param name="Curve">How the centre's progress runs over the window.</param>
    public sealed record Strike(
        [property: DocumentText("a strike name")] string Name,
        decimal Radius,
        [property: DocumentUnit("m")] DocumentVector3 From,
        [property: DocumentUnit("m")] DocumentVector3 To,
        [property: DocumentUnit("s")] decimal ActiveSeconds,
        [property: DocumentUnit("s")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal StartupSeconds = 0m,
        [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Arc = null,
        [property: DocumentUnit("deg")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] decimal YawDegrees = 0m,
        BodyMotionCurve Curve = BodyMotionCurve.Linear
    ) : ActionEffect;
    /// <summary>Starts a named timer slot with an authored duration.</summary>
    public sealed record StartTimer(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string State,
        [property: DocumentUnit("s")] float Seconds,
        ActionTarget Target = ActionTarget.Self
    ) : ActionEffect;
    /// <summary>Designates a subject into a body's named target register, or clears the register. A kit's action
    /// designates into its own body the participant that last affected it; a world rule names the body with
    /// <paramref name="Key"/> and the subject with <paramref name="TargetKey"/>, or a world point with
    /// <paramref name="Placement"/>, <paramref name="Position"/> and the <c>pointX</c>/<c>pointY</c>/<c>pointZ</c>
    /// expressions: the same point designation <c>body.designate &lt;register&gt; at:x,y,z</c> makes, which a body
    /// program's <c>designated</c> or <c>navigated</c> target walks to.</summary>
    /// <param name="Register">The authored target-register name.</param>
    /// <param name="Kind">Whether the register is filled with a body or a point, or cleared; only a world rule clears
    /// or designates a point.</param>
    /// <param name="Key">The body a world rule names — see <see cref="SetVerticalVelocity.Key"/>.</param>
    /// <param name="TargetKey">The body a world rule designates, required when <paramref name="Kind"/> is
    /// <see cref="WorldBodyDesignationKind.Body"/> and refused otherwise. A kit's action names none.</param>
    /// <param name="Placement">For <see cref="WorldBodyDesignationKind.Point"/>, the placement whose document position
    /// is the point's base (its frame composed over its parent, as every consumer reads it), read when the effect
    /// fires, so a moved placement is followed; the point is the origin when none is named.</param>
    /// <param name="Position">For <see cref="WorldBodyDesignationKind.Point"/>, the literal point, or its offset from
    /// <paramref name="Placement"/> when one is named. Exclusive with the point expressions.</param>
    /// <param name="PointX">For <see cref="WorldBodyDesignationKind.Point"/>, a fixed-point expression for the point's x
    /// axis, evaluated when the effect fires; <paramref name="PointY"/> and <paramref name="PointZ"/> accompany it, and
    /// together they are the point, or its offset from <paramref name="Placement"/>.</param>
    /// <param name="PointY">The y axis of the computed point.</param>
    /// <param name="PointZ">The z axis of the computed point.</param>
    public sealed record Designate(
        [property: DocumentText("a target register name")] string Register,
        WorldBodyDesignationKind Kind = WorldBodyDesignationKind.Body,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? TargetKey = null,
        [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Placement = null,
        [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Position = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? PointX = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? PointY = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? PointZ = null
    ) : ActionEffect;
    /// <summary>Emits a deterministic presentation-neutral cue (<see cref="WorldGameplayCue"/>).</summary>
    /// <param name="Name">The cue name; see <see cref="WorldGameplayCue.IsValidName"/>.</param>
    /// <param name="Payload">An optional bounded payload.</param>
    /// <param name="Key">The body the cue is about — a body index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Argument">An optional integer expression, interpreted by the cue's consumer.</param>
    public sealed record EmitCue(
        [property: DocumentText("a cue name")] string Name,
        [property: DocumentText("literal text")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Payload = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? Key = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Argument = null
    ) : ActionEffect;
    /// <summary>Applies the same instantaneous world-space rigid impulse <c>body.impulse</c> fires (Δv = impulse /
    /// mass, through the server's rigid-body solver — never a second impulse mechanism) to a
    /// <paramref name="Key"/>-addressed body, along <paramref name="HeadingKey"/>'s own body's forward facing,
    /// scaled by a live kind=Fixed state cell's magnitude. The cue gesture's one honest path: billiards charges
    /// <paramref name="MagnitudeState"/> by hold duration and fires this on release. Refused by name when the
    /// struck body resolves to no active body or carries no 'rigid' kit facet, the heading body resolves to no
    /// active body, or the resulting impulse is not representable or exceeds the world's declared rigid speed
    /// ceiling.</summary>
    /// <param name="Key">The struck body reference — <c>body:&lt;n&gt;</c>, <c>argmax:&lt;row&gt;</c>/
    /// <c>argmin:&lt;row&gt;</c>, or <c>placement:&lt;id&gt;</c> (see
    /// <see cref="WorldFactsCompileContext.BodyRefVocabulary"/>).</param>
    /// <param name="HeadingKey">The body reference whose forward facing supplies the impulse direction — the same
    /// reference grammar as <paramref name="Key"/>.</param>
    /// <param name="MagnitudeState">The declared kind=Fixed row naming the impulse's magnitude.</param>
    /// <param name="MagnitudeKey">The row's cell key, or <see langword="null"/> for an unkeyed row.</param>
    public sealed record ApplyRigidImpulse(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] string Key,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] string HeadingKey,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef MagnitudeState,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? MagnitudeKey = null
    ) : ActionEffect;
    /// <summary>Begins a carry: the body <paramref name="Key"/> names picks up the body <paramref name="TargetKey"/>
    /// names, by the relationship <c>body.carry</c> begins (<c>WorldPopulation.TryBeginCarry</c>). The carrier's kit
    /// authors a carry facet, the target has a collider and stands within the carrier's reach, and neither is already a
    /// party to a carry. A rigid target weighs its mass against the carrier's ceiling, and a kinematic one (a walker) its
    /// kit's <see cref="WorldKit.InertialMass"/>. While carried, the target follows the carrier's carry point and takes no step of its own.
    /// Refused by name when any of that does not hold, so the firing applies none of its effects.</summary>
    /// <param name="Key">The carrier — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="TargetKey">The body picked up, addressed the same way.</param>
    public sealed record CarryBody(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef TargetKey
    ) : ActionEffect;
    /// <summary>Releases what a body carries and launches it, in one operation: the target leaves the carry point with
    /// the carrier's own velocity plus <paramref name="Launch"/>, turned by the carrier's facing. A rigid target takes the
    /// sum as its rigid velocity, held to the world's rigid speed ceiling. A kinematic target takes the launch's rise
    /// along its up as its vertical velocity and its planar part as an overlay riding for
    /// <paramref name="LaunchSeconds"/> (the overlay <c>planarImpulse</c> rides), or added to its planar velocity when
    /// that is zero. The neutral default, no launch, is the plain release <c>body.release</c> makes. Refused by name,
    /// with nothing released, when the body carries nothing, the released pose penetrates geometry or another body, or
    /// the launched velocity does not fit.</summary>
    /// <param name="Key">The carrier — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Launch">The launch velocity in the carrier's frame (<c>+X</c> right, <c>+Y</c> up, <c>−Z</c>
    /// forward), in metres a second; <see langword="null"/> for none.</param>
    /// <param name="LaunchSeconds">How long a kinematic target's planar launch rides, at least zero.</param>
    public sealed record ReleaseCarried(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Launch = null,
        decimal LaunchSeconds = 0
    ) : ActionEffect;
    /// <summary>Paints one lattice field cell, or the cube of <paramref name="Radius"/> around it.</summary>
    public sealed record PaintField(
        [property: DocumentName(WorldNameKind.Field, WorldNameRole.Names, WorldExportFacet.Action)] string Field,
        int X,
        int Y,
        int Z,
        decimal Value,
        WorldFieldWriteOp Operation = WorldFieldWriteOp.Set,
        int Radius = 0
    ) : ActionEffect;
    /// <summary>Upserts a HUD panel document row.</summary>
    public sealed record UpsertHudPanel(WorldHudPanel Panel) : ActionEffect;
    /// <summary>Removes a HUD panel document row by id.</summary>
    public sealed record RemoveHudPanel([property: DocumentText("a HUD panel id")] string Id) : ActionEffect;
    /// <summary>Upserts a placement document row; inside a transaction it must sit in the closing suffix.</summary>
    public sealed record UpsertPlacement(WorldPlacement Placement) : ActionEffect;
    /// <summary>Puts down what an aim rests for a body (<see cref="WorldAim"/>): the creation where it rests, at its yaw
    /// and scale, with its template's solidity, under the id <c>aimName(&lt;aim&gt;, &lt;body&gt;, mint)</c> names. The
    /// edit is the body's own: it is admitted under the principal that drives the body, as that principal's own edits
    /// are, and that principal's <c>world.undo</c> takes it back. The effect refuses when the aim rests nothing.</summary>
    /// <param name="Aim">The aim's id.</param>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    public sealed record AimPlace(
        [property: DocumentText("an aim id")] string Aim,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key
    ) : ActionEffect;
    /// <summary>Removes a placement an aim names for a body, as the body's own edit (<see cref="AimPlace"/>); it refuses
    /// when the aim names none.</summary>
    /// <param name="Aim">The aim's id.</param>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Target">Which placement: the one the aim meets, or the aim's current one.</param>
    public sealed record AimRemove(
        [property: DocumentText("an aim id")] string Aim,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        WorldAimTarget Target = WorldAimTarget.Aimed
    ) : ActionEffect;
    /// <summary>Moves, turns or scales a placement an aim names for a body, as the body's own edit
    /// (<see cref="AimPlace"/>): each member authored replaces the placement's own, evaluated when the effect fires, and
    /// a position is in the world's space whatever frame the placement is authored in. It refuses when the aim names
    /// none.</summary>
    /// <param name="Aim">The aim's id.</param>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Target">Which placement: the aim's current one, or the one it meets.</param>
    /// <param name="X">The new x, in metres.</param>
    /// <param name="Y">The new y, in metres.</param>
    /// <param name="Z">The new z, in metres.</param>
    /// <param name="YawDegrees">The new yaw, in degrees.</param>
    /// <param name="Scale">The new uniform scale; positive.</param>
    public sealed record AimMove(
        [property: DocumentText("an aim id")] string Aim,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        WorldAimTarget Target = WorldAimTarget.Current,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? X = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Y = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Z = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? YawDegrees = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Scale = null
    ) : ActionEffect;
    /// <summary>Writes one cell of a state row as a body's own edit, as <see cref="AimPlace"/> puts a placement down: it
    /// is admitted under the principal that drives the body, by that principal's grant over the row (an Edit grant a
    /// <c>verbs:UpsertStateCell</c> mask narrows to the row's cells), and that principal's <c>world.undo</c> takes it
    /// back. A rule's own write (<c>setState</c>) is the world's; this is the write a tool makes for the seat using it,
    /// so the world's grants decide which values a visitor may change. The effect refuses when no principal drives the
    /// body.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="State">The numeric row written.</param>
    /// <param name="Value">The value written, in the row's kind, evaluated when the effect fires.</param>
    /// <param name="Cell">The cell's key; <see langword="null"/> for a slot row's one cell.</param>
    public sealed record EditState(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] string State,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Value,
        [property: DocumentText("a cell key of the row")]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Cell = null
    ) : ActionEffect;
    /// <summary>Removes a placement document row by id; inside a transaction it must sit in the closing suffix.</summary>
    public sealed record RemovePlacement([property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names, WorldExportFacet.Action)] string Id) : ActionEffect;
    /// <summary>Saves the world through the host's save tap.</summary>
    public sealed record Save : ActionEffect;
    /// <summary>Writes one fact on the identity a world-addressed body drives under: the body's cell in the world's
    /// reserved <see cref="WorldIdentityFactLane"/> row and the identity's facts row, together. An owned identity's row
    /// is persisted; a visitor's is its travelling row, which its own authority adopts when it comes home. Exactly
    /// one of <paramref name="Value"/> and <paramref name="Expression"/> is authored; a body driving under no
    /// identity refuses the write rather than minting one.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Fact">The fact key on the identity's row.</param>
    /// <param name="Value">The integer literal.</param>
    /// <param name="Expression">A bounded integer expression evaluated at fire time.</param>
    public sealed record SetIdentityFact(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a fact key on the identity's own row, which the writing world's package qualifies")] string Fact,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Expression = null
    ) : ActionEffect;
    /// <summary>Claims the lowest free slot of a record pool on the identity a world-addressed body drives under, and
    /// writes its fields after the record's defaults: a note, a mark, an item, a quest's progress. The claim lands with
    /// the firing and is rewound with it; once the firing commits, an owned identity saves it and a visitor carries it on
    /// its travelling records. The writing world's package must be admitted for the pool (another package's pool and a
    /// home-scoped one refuse).</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Pool">The pool on the identity's own document.</param>
    /// <param name="Fields">The fields to write, in order.</param>
    public sealed record ClaimIdentityRecord(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a record pool on the identity's own document")] string Pool,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldIdentityRecordValue>? Fields = null
    ) : ActionEffect;
    /// <summary>Claims a pair joining two live instances of an identity's pools (a link between two notes, a tag on a
    /// note) and writes its fields, as <see cref="ClaimIdentityRecord"/> claims an instance.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Pool">The pair pool on the identity's own document.</param>
    /// <param name="Left">The left endpoint's slot, an integer expression evaluated when the effect fires.</param>
    /// <param name="Right">The right endpoint's slot, an integer expression evaluated when the effect fires.</param>
    /// <param name="Fields">The fields to write, in order.</param>
    public sealed record ClaimIdentityPair(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a pair pool on the identity's own document")] string Pool,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Left,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Right,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldIdentityRecordValue>? Fields = null
    ) : ActionEffect;
    /// <summary>Writes fields of the live instance in one slot of an identity's record pool, each under the field's own
    /// kind and bounds. With a <paramref name="Generation"/>, a slot whose lifetime has moved on refuses rather than
    /// writing the instance that replaced it.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Pool">The pool on the identity's own document.</param>
    /// <param name="Slot">The slot, an integer expression evaluated when the effect fires.</param>
    /// <param name="Fields">The fields to write, in order.</param>
    /// <param name="Generation">The lifetime the write names, or <see langword="null"/> for whichever is live.</param>
    public sealed record SetIdentityRecord(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a record pool on the identity's own document")] string Pool,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Slot,
        IReadOnlyList<WorldIdentityRecordValue> Fields,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Generation = null
    ) : ActionEffect;
    /// <summary>Releases the live instance in one slot of an identity's record pool, and every pair it is an endpoint
    /// of; the slot's generation advances, so a reference to the released lifetime reads absent.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="Pool">The pool on the identity's own document.</param>
    /// <param name="Slot">The slot, an integer expression evaluated when the effect fires.</param>
    /// <param name="Generation">The lifetime the release names, or <see langword="null"/> for whichever is live.</param>
    public sealed record ReleaseIdentityRecord(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a record pool on the identity's own document")] string Pool,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Slot,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Generation = null
    ) : ActionEffect;
    /// <summary>Writes one <c>state.body</c> register of a world-addressed body: the register a kit's own
    /// <c>setState</c> or <c>startTimer</c> writes, in the arena's participant lane, settled through the register's
    /// envelope. A counter takes the value. A timer takes it as seconds and counts down from them, rounded up to a whole
    /// engine tick, so a rule starts what a presentation then plays at its own rate between ticks; zero or less stops
    /// it. The register is the body's, so it crosses to another world with the body and survives a kit recompile; an
    /// anonymous seat holds one like any body. Exactly one of <paramref name="Value"/> and
    /// <paramref name="Expression"/> is authored. A kit writes its own registers with <c>setState</c>, so this arm
    /// refuses in a kit.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    /// <param name="State">The <c>state.body</c> register, a counter or a timer.</param>
    /// <param name="Value">The literal value.</param>
    /// <param name="Expression">A bounded fixed-point expression evaluated at fire time.</param>
    public sealed record SetBodyState(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentText("a per-body slot name")] string State,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Expression = null
    ) : ActionEffect;
    /// <summary>Holds a world-addressed body's producer: it stands down, its body coasting to rest under its motion
    /// program, until a rule releases it with <see cref="ReleaseProducer"/>. A hold is one reason a producer stands
    /// down and possession another; the producer starts again, from where the body stands, once neither holds. A rule
    /// reads both through <c>producer(each, held|possessed|down)</c>.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    public sealed record HoldProducer(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key
    ) : ActionEffect;
    /// <summary>Releases a world-addressed body's producer from a <see cref="HoldProducer"/> hold; releasing a body
    /// that is not held does nothing.</summary>
    /// <param name="Key">The body — an index, a <c>$cell:</c> indirection, or a bound key.</param>
    public sealed record ReleaseProducer(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key
    ) : ActionEffect;
    /// <summary>Places a body at a live cell of an anchored topology, plus an authored offset, upright or rolled.</summary>
    /// <param name="Key">A body reference, including placement:$each.</param>
    /// <param name="Topology">The declared topology.</param>
    /// <param name="Expression">The integer cell ordinal evaluated when the effect fires.</param>
    /// <param name="Offset">The displacement from the cell centre, in world units.</param>
    /// <param name="Glide">Whether the body moves there as continuous motion, which a client interpolates and which
    /// keeps the body's attitude, velocity and contact state, rather than a teleport that snaps it and drops them.
    /// For a rule that moves a body a short step every tick (a lift car); a long jump should teleport.</param>
    /// <param name="RollDegrees">The roll a teleport stands the body at, about its forward axis: 180 lays it upside
    /// down, as a rule turning a two-faced piece over does. A glide keeps the body's attitude and ignores it.</param>
    /// <param name="PitchDegrees">The pitch a teleport stands the body at, about its right axis: a creation authored
    /// standing on its edge (a playing card, whose face looks along its forward axis) is laid flat at 90 or -90. A glide
    /// keeps the body's attitude and ignores it.</param>
    /// <param name="YawDegrees">The yaw a teleport turns the body to, in degrees relative to the pose's frame (the named
    /// placement's composed yaw, or the anchored topology's yaw when <paramref name="Frame"/> is null), or
    /// <see langword="null"/> to keep the body's own yaw. A glide keeps the body's attitude and ignores it.</param>
    /// <param name="Frame">The placement whose composed frame the topology's cells and <paramref name="Offset"/> are
    /// read in, or <see langword="null"/> for the world: the cell centre plus the offset is turned by the frame's yaw,
    /// scaled by its scale and added to its position, so a topology authored beside a group of rows under one root
    /// placement moves and turns with that root. <c>placement:$each</c> names the placement whose id is the swept key,
    /// read when the effect fires, so one topology authored in a placement's own frame poses every swept body about
    /// the row that placed it (each station's cards about their own station).</param>
    /// <param name="KeepVelocity">Whether a teleport carries the body's velocity, in world axes, through the jump; by
    /// default a body set down by a teleport arrives at rest, as every arrival does. A glide keeps its velocity anyway.</param>
    public sealed record PoseCell(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] string Key,
        [property: DocumentName(WorldNameKind.Topology, WorldNameRole.Names)] string Topology,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] ExpressionProgram Expression,
        DocumentVector3 Offset,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Glide = false,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float RollDegrees = 0f,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float PitchDegrees = 0f,
        [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Frame = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? YawDegrees = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool KeepVelocity = false
    ) : ActionEffect;
    /// <summary>Teleports a world-addressed body to a spawn point or a literal position. The body arrives at rest unless
    /// <paramref name="KeepVelocity"/> carries its velocity, in world axes, through the jump.</summary>
    /// <param name="Key">The addressed body.</param>
    /// <param name="SpawnPoint">The spawn point the body arrives at, or <see langword="null"/> for a literal pose.</param>
    /// <param name="Position">The literal position, in metres, or <see langword="null"/> for a spawn point.</param>
    /// <param name="YawDegrees">The literal pose's yaw, in degrees.</param>
    /// <param name="PitchDegrees">The literal pose's pitch, in degrees.</param>
    /// <param name="RollDegrees">The literal pose's roll, in degrees.</param>
    /// <param name="KeepVelocity">Whether the body keeps its velocity through the jump.</param>
    public sealed record Pose(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Names)]
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SpawnPoint = null,
        [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DocumentVector3? Position = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float YawDegrees = 0f,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float PitchDegrees = 0f,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] float RollDegrees = 0f,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool KeepVelocity = false
    ) : ActionEffect;
}
/// <summary>One field an identity record effect writes: exactly one of a numeric literal (stored as the field's own
/// kind: an integer, a fixed-point value, or a flag of 0 or 1), a numeric expression evaluated in fixed point when the
/// effect fires (a Fixed field keeps its fraction, an Int field refuses a value with one, a flag reads nonzero as 1),
/// a text literal, or the id of the identity another body drives under (a text field), read when the effect fires.</summary>
/// <param name="Field">The record field.</param>
/// <param name="Value">The numeric literal.</param>
/// <param name="Expression">The numeric expression.</param>
/// <param name="Text">The text literal.</param>
/// <param name="IdentityOf">The body whose identity's id the field holds — an index, a <c>$cell:</c> indirection, or a
/// bound key; a body driving under no identity refuses the firing.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldIdentityRecordValue(
    [property: DocumentText("a record field of an identity pool")] string Field,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? Value = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ExpressionProgram? Expression = null,
    [property: DocumentText("a text value")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Text = null,
    [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateChannelRef? IdentityOf = null
);
/// <summary>How a rule-triggered body designation chooses its target.</summary>
[JsonConverter(typeof(Puck.Abstractions.Documents.StrictEnumConverter<WorldBodyDesignationKind>))]
public enum WorldBodyDesignationKind : byte {
    /// <summary>Designate another active body.</summary>
    Body,
    /// <summary>Clear the register.</summary>
    Clear,
    /// <summary>Designate a world point.</summary>
    Point,
}
/// <summary>One deterministic presentation-neutral cue emitted by an authored rule.</summary>
/// <param name="Name">The cue's stable authored identifier.</param>
/// <param name="Payload">An optional bounded payload interpreted by the consumer.</param>
/// <param name="Body">An optional active-body index associated with the cue.</param>
/// <param name="Tick">The simulation tick that emitted it.</param>
/// <param name="Argument">The optional integer argument.</param>
/// <param name="Generation">The addressed body's generation, or zero when there is no body.</param>
/// <param name="Audience">For an in-process delivery that serves every local seat, the seats whose own views admit the
/// cue, one bit per seat slot; zero for a delivery to one recipient, whose view already admitted it. It never crosses a
/// wire.</param>
public readonly record struct WorldGameplayCue(string Name, string? Payload, int? Body, ulong Tick, long? Argument = null, int Generation = 0, ulong Audience = 0UL) {
    /// <summary>The number of local seat slots <see cref="Audience"/> can name.</summary>
    public const int MaxAudienceSeats = 64;

    /// <summary>Determines whether the cue may be presented for a local seat.</summary>
    /// <param name="seat">The seat slot, or a negative value for a presentation that follows no seat.</param>
    /// <returns><see langword="true"/> when the delivery served one recipient, or when the seat's own view admitted the
    /// cue; for no seat, when any local seat's view admitted it.</returns>
    public bool AdmitsSeat(int seat) => (Audience == 0UL) || (seat < 0) ||
        ((seat < MaxAudienceSeats) && ((Audience & (1UL << seat)) != 0UL));

    /// <summary>Determines whether a cue name is a bounded dot-separated token suitable for a document and log.</summary>
    /// <param name="candidate">The candidate cue name.</param>
    /// <returns><see langword="true"/> when the name is non-empty, bounded, begins and ends with an ASCII letter or
    /// digit, and otherwise contains only ASCII letters, digits, dots, hyphens, or underscores.</returns>
    public static bool IsValidName(string? candidate) {
        if (
            (candidate is not { Length: > 0 }) ||
            (candidate.Length > WorldRuleCapacity.MaxCueNameLength) ||
            !char.IsAsciiLetterOrDigit(c: candidate[0]) ||
            !char.IsAsciiLetterOrDigit(c: candidate[^1])
        ) {
            return false;
        }

        foreach (var character in candidate) {
            if (
                !char.IsAsciiLetterOrDigit(c: character) &&
                (character != '.') &&
                (character != '-') &&
                (character != '_')
            ) {
                return false;
            }
        }

        return true;
    }
}
/// <summary>One trigger of a kit's action program: the effects that fire, the gate that must hold, and the latch
/// that keeps a press armed while the gate is closed.</summary>
/// <param name="Effects">The effects applied in order.</param>
/// <param name="Gate">The predicate that must hold, or <see langword="null"/> for always.</param>
/// <param name="LatchSeconds">How long a press stays armed waiting for the gate (the jump buffer).</param>
public sealed record ActionTrigger(IReadOnlyList<ActionEffect> Effects, ActionPredicate? Gate = null, float LatchSeconds = 0f);
/// <summary>One authored action: what fires on press, on release, and on a body fact's edge.</summary>
/// <param name="OnPress">What a press may be, in the order the alternatives outrank one another: while a press is
/// armed, the first trigger still inside its own latch whose gate holds fires and consumes the press, so a press fires
/// at most one of them (a jump that is a wall jump on a face and a ground jump otherwise lists the wall jump first).
/// Each trigger's latch runs from the press, so alternatives may wait different lengths.</param>
/// <param name="OnRelease">The release trigger.</param>
/// <param name="OnFact">The fact-edge triggers.</param>
public sealed record ActionSpec(IReadOnlyList<ActionTrigger>? OnPress = null, ActionTrigger? OnRelease = null, IReadOnlyList<ActionFactTrigger>? OnFact = null);
/// <summary>A trigger that fires on a body fact, level or edge.</summary>
/// <param name="Fact">The body fact.</param>
/// <param name="Effects">The effects applied in order.</param>
/// <param name="Gate">The predicate that must hold, or <see langword="null"/> for always.</param>
/// <param name="Mode">Level or edge.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActionFactTrigger(
    ActionFact Fact,
    IReadOnlyList<ActionEffect> Effects,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ActionPredicate? Gate = null,
    ActionTriggerMode Mode = ActionTriggerMode.Level
);
/// <summary>Samples a destination and a clearance point using the moving body's contact field. Via weights the
/// clearance point's offset from the chord midpoint. Carry sets the fraction of commanded velocity on exit.
/// Bind takes the sampled grip and Face turns to its normal.</summary>
public sealed record WorldContactTarget(BodyContactSample Sample, BodyContactDirection Direction, decimal Depth,
    decimal Reach = 0m, decimal Height = 0m, decimal Via = 0m, decimal Carry = 0m, bool Bind = false, bool Face = false);
