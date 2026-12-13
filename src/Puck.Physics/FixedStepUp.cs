using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>One swept contact solve a step-up runs: the caller's own sweep over its own contact field, bound to one
/// body's orientation, volumes and up axis, so the step-up measures against exactly what the body's ordinary step
/// resolves against.</summary>
public interface IFixedContactStep {
    /// <summary>Resolves one swept move from <paramref name="previousPosition"/> to <paramref name="position"/>, as
    /// <see cref="IContactField.ResolveSweep"/> does.</summary>
    /// <param name="previousPosition">The foot point the move starts from.</param>
    /// <param name="position">The foot point the move aims for (in/out): the resolved foot point on return.</param>
    /// <param name="velocity">The body's velocity (in/out): the component driving into a resolved surface is
    /// removed.</param>
    /// <returns>The move's resolution.</returns>
    ContactResolution Sweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity);
    /// <summary>Resolves a support-driven landing. Fields composing untrusted support can admit the descent as
    /// part of the response rather than treating it as the body's own integrated motion.</summary>
    /// <param name="previousPosition">The position before the descent.</param>
    /// <param name="responseOrigin">The body's own motion endpoint before any support-selected lift or descent.</param>
    /// <param name="position">The proposed landing, then its admitted position.</param>
    /// <param name="velocity">The incoming velocity, then its admitted response.</param>
    /// <returns>The admitted landing's contact verdict.</returns>
    ContactResolution SweepSupport(in FixedVector3 previousPosition, in FixedVector3 responseOrigin, ref FixedVector3 position, ref FixedVector3 velocity) =>
        Sweep(previousPosition: in previousPosition, position: ref position, velocity: ref velocity);
    /// <summary>Finds how far the body descends along its up axis from <paramref name="start"/> before anything the
    /// sweep resolves against first comes within the contact skin, as <see cref="IContactField.TrySupportDistance"/>
    /// does.</summary>
    /// <param name="start">The foot point the descent starts from.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="descent">The least descent, in metres, at which the body first comes within the skin of a
    /// surface.</param>
    /// <returns><see langword="true"/> when a surface is met within the reach.</returns>
    bool TrySupportDistance(in FixedVector3 start, FixedQ4816 reach, out FixedQ4816 descent);
    /// <summary>Finds the walkable ground under the body's axis below <paramref name="start"/>, as
    /// <see cref="FixedStepUp.TryAxisGround"/> does over the step's own field and up axis; the flat foot
    /// (<see cref="FixedStepUp.TryFoot{TStep}"/>) stands on what it answers.</summary>
    /// <param name="start">The foot point the search starts from.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="ground">The ground found.</param>
    /// <returns><see langword="true"/> when walkable ground, or an edge, lies under the axis within the reach.</returns>
    bool TryAxisGround(in FixedVector3 start, FixedQ4816 reach, out FixedAxisGround ground);
}
/// <summary>The walkable ground under a body's axis (<see cref="FixedStepUp.TryAxisGround"/>).</summary>
/// <param name="Depth">How far below the search's start, along up, the probe met the ground, in metres.</param>
/// <param name="Normal">The ground's unit normal: a face's own, or up over an edge, which has no plane.</param>
/// <param name="Point">Where a foot point stands level on the ground the probe met
/// (<see cref="ContactSupportWitness.StandPoint"/>): over a face's plane, or over an edge's own point.</param>
public readonly record struct FixedAxisGround(FixedQ4816 Depth, FixedVector3 Normal, FixedVector3 Point);
/// <summary>The accepted outcome of <see cref="FixedStepUp.TryStep{TStep}"/>.</summary>
/// <param name="Position">The foot point on the riser's landing surface, including its rounded edge.</param>
/// <param name="Velocity">The velocity after the step-up's moves, projected onto the landing support.</param>
/// <param name="Resolution">The landing move's resolution, grounded on a walkable surface.</param>
public readonly record struct FixedStepUpResult(FixedVector3 Position, FixedVector3 Velocity, ContactResolution Resolution) {
    /// <summary>Gets where the body's foot point stands level on a step's edge (<see cref="FixedStepUp.TryFoot{TStep}"/>,
    /// <see cref="ContactSupportWitness.StandPoint"/>), or <see langword="null"/> when it rests on its collider.</summary>
    public FixedVector3? Foothold { get; init; }
    /// <summary>Gets how far, in metres along up, the walkable ground under the body's axis lies below the edge it stands
    /// level on (<see cref="Foothold"/>): the riser it stands over; zero when none lies within the search's reach.</summary>
    public FixedQ4816 Drop { get; init; }
}
/// <summary>What one <see cref="FixedStepUp.Attempt{TStep}"/> decided, in the order its checks run.</summary>
public enum FixedStepUpOutcome : byte {
    /// <summary>The step was accepted: the body stands on the riser's top.</summary>
    Taken = 0,
    /// <summary>Nothing to step: no step height, or no planar displacement to carry over a riser.</summary>
    NotAttempted,
    /// <summary>The blocked sweep reported an edge taller than the step height, so the face is a wall.</summary>
    OverHeight,
    /// <summary>The raise was refused or gained no height: a ceiling lower than any lift.</summary>
    Ceiling,
    /// <summary>A face still stood in the way at the raised height, or the raised move got no further than the blocked
    /// step: a wall, or a riser taller than the step height.</summary>
    Wall,
    /// <summary>The body cleared the riser at the step height but the lowering found no walkable support it proves within
    /// reach: a refused step.</summary>
    NoLanding,
    /// <summary>The body cleared the riser and landed, but on nothing it may stand on as a step: above the step height,
    /// no higher than the blocked step, or not grounded. A refused step.</summary>
    Unstandable,
}
/// <summary>Reads a <see cref="FixedStepUpOutcome"/>.</summary>
public static class FixedStepUpOutcomes {
    /// <summary>Returns whether an outcome is a refused step: the body cleared the riser at the step height and could not
    /// stand on what lay beyond it, as opposed to a wall, a riser taller than the step height or nothing to step.</summary>
    /// <param name="outcome">The outcome.</param>
    /// <returns><see langword="true"/> for <see cref="FixedStepUpOutcome.NoLanding"/> and
    /// <see cref="FixedStepUpOutcome.Unstandable"/>.</returns>
    public static bool IsRefusal(this FixedStepUpOutcome outcome) => (outcome is FixedStepUpOutcome.NoLanding or FixedStepUpOutcome.Unstandable);
}
/// <summary>Lifts a grounded body over a riser its ordinary step met as a wall: raise by the step height, move the
/// step's planar displacement, and lower onto what lies beneath, each through the caller's own sweep.</summary>
/// <remarks>
/// <para>The step is accepted only when the raised move gets further along the planar displacement than the blocked
/// step did, and the landing grounds on a walkable surface (the contact field's own <c>cos(maxSlope)</c> test, so a
/// steeper face is never stepped onto), rises no more than the step height above the start, and stands higher than
/// the blocked step did. Otherwise the blocked step stands, so a riser taller than the step height, or any wall, is
/// still a wall.</para>
/// <para>The lowering reaches down to the start's height, or to where the original step would have ended along the up
/// axis where that is lower, so a step that rose along its ground finds a surface that rises less steeply beyond the
/// riser (a crest), and a step down a slope finds the slope. The caller attempts a step only for a body on the ground,
/// so a rising step here is one that follows its ground, never a jump. It asks the sweep's own support
/// distance (<see cref="IFixedContactStep.TrySupportDistance"/>) and lands on it, the contact skin off the riser's top: the
/// landing stands within the solve's resting band of the riser's top and resolves it as ground, where one deep move would read the riser's
/// side as the nearer face.</para>
/// <para>Bounded: two sweeps reject a wall, and an accepted step costs four sweeps and one support-distance query.</para>
/// </remarks>
public static class FixedStepUp {
    /// <summary>Projects a velocity onto the walkable support a body stands on, which is what a walking body aims its
    /// step by before it moves: the ground its last step ended on (<paramref name="standing"/>) when the caller kept it,
    /// else the ground it rests on where it stands, found by one sweep that does not move it (a resting contact,
    /// <see cref="FixedContactPushMath.RestingBand"/>), else the support a ground snap (<see cref="TrySnap"/>) finds
    /// within the distance. A body that stands on the ground its last step kept pays no sweep and no query.</summary>
    /// <typeparam name="TStep">The caller's contact sweep.</typeparam>
    /// <param name="step">The contact sweep.</param>
    /// <param name="start">Where the body stands.</param>
    /// <param name="velocity">The velocity to project onto the support.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="distance">The greatest descent a snap searches; zero or less searches nothing.</param>
    /// <param name="result">The support's resolution and the projected velocity; its position is where the body stands
    /// or the snap's landing.</param>
    /// <param name="standing">The unit normal of the walkable ground the body's last step ended on where it still stands,
    /// or zero when the caller kept none.</param>
    /// <returns>Whether proven walkable support was found.</returns>
    public static bool TryFollowSupport<TStep>(ref TStep step, in FixedVector3 start, in FixedVector3 velocity,
        in FixedVector3 up, FixedQ4816 distance, out FixedStepUpResult result, FixedVector3 standing = default)
        where TStep : IFixedContactStep, allows ref struct {
        result = default;
        if (distance <= FixedQ4816.Zero) { return false; }
        if (standing != FixedVector3.Zero) {
            result = new FixedStepUpResult(Position: start, Velocity: velocity.ProjectOntoPlaneAlong(unitAxis: up, unitNormal: standing),
                Resolution: new ContactResolution(Grounded: true, GroundNormal: standing, ObstructionNormal: FixedVector3.Zero));
            return true;
        }
        var stood = start;
        var moved = velocity;
        var resting = step.SweepSupport(position: ref stood, previousPosition: in start, responseOrigin: start, velocity: ref moved);

        return ((stood == start) && TryAccept(landed: start, landing: in resting, moved: moved, uncertain: default, up: in up, result: out result)) ||
            TrySnap(distance: distance, result: out result, start: in start, step: ref step, up: in up, velocity: in velocity);
    }
    // A support sweep proves walkable support when it was not refused, grounded, and left uncertain only the pairs the
    // pose it started from did; the accepted velocity follows the support along up, as walkable ground holds a body
    // (FixedContactPushMath.ComputeOrdinary), so its planar motion stays as it drives it.
    private static bool TryAccept(in FixedVector3 landed, in ContactResolution landing, in FixedVector3 moved, ContactUncertainty uncertain,
        in FixedVector3 up, out FixedStepUpResult result) {
        if ((landing.Refusal != ContactRefusal.None) || !landing.Uncertainty.IsWithin(earlier: uncertain) || !landing.Grounded) {
            result = default;
            return false;
        }
        result = new FixedStepUpResult(Position: landed, Velocity: moved.ProjectOntoPlaneAlong(unitAxis: up, unitNormal: landing.GroundNormal), Resolution: landing);
        return true;
    }

    /// <summary>Finds the first walkable support below a position within a caller-supplied snap distance: one
    /// support-distance query, then one landing sweep down to it, which stands the body the contact skin off the
    /// support, where the solve's resting band (<see cref="FixedContactPushMath.RestingBand"/>) grounds it. Shared by
    /// a step up's lowering; an unsuccessful search changes nothing.</summary>
    /// <typeparam name="TStep">The caller's contact sweep.</typeparam>
    /// <param name="step">The contact sweep.</param>
    /// <param name="start">The position to lower from.</param>
    /// <param name="velocity">The velocity to project onto the support.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="distance">The greatest permitted descent.</param>
    /// <param name="result">The accepted landing.</param>
    /// <param name="responseOrigin">The body's own motion endpoint; omitted for an ordinary snap from start.</param>
    /// <param name="footReach">How far, in metres, below an edge the landing meets the ground under the body's axis may
    /// lie for the body to stand level on the edge (<see cref="TryFoot{TStep}"/>); zero or less is
    /// <paramref name="distance"/>.</param>
    /// <param name="uncertain">The pose lowered from's own uncertainty (<see cref="ContactResolution.Uncertainty"/>). The
    /// landing must ground, and may leave uncertain only pairs this one names: the snap moves the body onto support it
    /// proves and adds no volume and collider it cannot prove clear or in contact, so a field that was clear at the start
    /// and is newly unproved at the landing refuses it.</param>
    /// <returns>Whether the search found proven walkable support.</returns>
    public static bool TrySnap<TStep>(ref TStep step, in FixedVector3 start, in FixedVector3 velocity,
        in FixedVector3 up, FixedQ4816 distance, out FixedStepUpResult result, ContactUncertainty uncertain = default,
        FixedVector3? responseOrigin = null, FixedQ4816 footReach = default)
        where TStep : IFixedContactStep, allows ref struct {
        result = default;
        if ((distance <= FixedQ4816.Zero) || !step.TrySupportDistance(descent: out var descent, reach: distance, start: in start)) {
            return false;
        }
        var landed = (start - (up * descent));
        var moved = velocity;
        var landing = step.SweepSupport(position: ref landed, previousPosition: in start,
            responseOrigin: responseOrigin ?? start, velocity: ref moved);
        var reach = ((footReach > FixedQ4816.Zero) ? footReach : distance);

        if (TryAccept(landed: landed, landing: in landing, moved: moved, uncertain: uncertain, up: in up, result: out result)) {
            return TryFoot(landed: ref result, reach: reach, step: ref step, up: in up);
        }

        // An edge under the body that the round of its collider meets too steeply to walk on still holds a flat foot,
        // which stands level on its top; a landing that does not stand so is none.
        if ((landing.Refusal != ContactRefusal.None) || !landing.Uncertainty.IsWithin(earlier: uncertain) ||
            (landing.Support is not { Walkable: false, Push.IsEdge: true })) {
            return false;
        }
        // The landing held the round off the edge as a wall; a foot standing on it keeps the walk it came with.
        result = new FixedStepUpResult(Position: landed, Velocity: velocity, Resolution: landing);
        return TryFoot(landed: ref result, reach: reach, step: ref step, up: in up) && (result.Foothold is not null);
    }

    // The probe a body's axis is searched with (Stands, TryAxisGround): small enough that it meets an edge only where the
    // axis passes within its radius of it, its lowest point at the foot point.
    private static FixedBodyColliderVolume AxisProbe(in FixedVector3 up) =>
        FixedBodyColliderVolume.Sphere(center: (up * AxisProbeRadius), radius: AxisProbeRadius);

    /// <summary>Gets the least height, in metres, an edge stands above the plane of the ground under a body's axis to be
    /// a step's (<see cref="TryFoot{TStep}"/>): a crest, where a slope runs on up to its edge, stands within it.</summary>
    public static FixedQ4816 StepTolerance => (AxisProbeRadius * FixedQ4816.FromInteger(value: 4L));

    /// <summary>Finds the walkable ground under a body's axis: a probe of radius <see cref="AxisProbeRadius"/> lowered
    /// from <paramref name="start"/> through the field's own support distance, then resolved where it meets the ground
    /// for the ground's plane. It moves no body.</summary>
    /// <param name="field">The contact field.</param>
    /// <param name="start">The foot point the search starts from.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">The greatest descent searched, in metres, positive.</param>
    /// <param name="ground">The ground found.</param>
    /// <param name="scratch">The scratch the field's queries borrow from: the caller's.</param>
    /// <returns><see langword="true"/> when a walkable face lies under the axis within the reach, or an edge passes
    /// within the probe's reach of it (its ground is the edge's top, level, whatever the round of the probe met); a
    /// surface the field refuses or proves no support on is none.</returns>
    public static bool TryAxisGround(IContactField field, in FixedVector3 start, in FixedVector3 up, FixedQ4816 reach, out FixedAxisGround ground, ScratchContext scratch) {
        ground = default;
        if (!TryProbe(field: field, back: in up, depth: out var depth, reach: reach, scratch: scratch, start: in start, support: out var support, grounded: out var grounded)) {
            return false;
        }

        // An edge has no plane: a probe that meets one passes within its reach (its radius and the contact skin) of it, and
        // the axis stands over the edge's top, level, as a flat foot stands on it. A face is ground where it is walkable.
        if (support.Push.IsEdge) {
            ground = new FixedAxisGround(Depth: depth, Normal: up, Point: support.StandPoint);
            return true;
        }
        if (!grounded) {
            return false;
        }
        ground = new FixedAxisGround(Depth: depth, Normal: support.Push.Normal, Point: support.StandPoint);
        return true;
    }

    /// <summary>Finds the next nosing of a flight beyond one a body stands on: where the tread beyond
    /// <paramref name="nosing"/> along <paramref name="heading"/> meets a riser that rises or falls about as far as
    /// <paramref name="rise"/>, within <paramref name="reach"/>. Climbing, a probe of radius <see cref="AxisProbeRadius"/>
    /// is cast along the heading half a riser above the tread to the next riser's face, and lowered just past it onto the
    /// tread above; descending, the tread below is searched for at the reach, and where it has ended a probe is cast back
    /// against the heading a riser and a half below the nosing to the face under the next nosing, and lowered just short
    /// of it onto the tread below. Every probe is the field's own support distance and resolve, so every provider answers
    /// it as it answers a ground snap; it moves no body.</summary>
    /// <param name="field">The contact field.</param>
    /// <param name="nosing">Where the body's foot point stands level on the nosing
    /// (<see cref="ContactSupportWitness.StandPoint"/>).</param>
    /// <param name="heading">The unit planar direction of travel.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="rise">The riser expected, in metres along up: positive climbing, negative descending.</param>
    /// <param name="reach">The greatest planar distance, in metres, from the nosing to the next.</param>
    /// <param name="next">Where a foot point stands level on the next nosing, on the line of travel through
    /// <paramref name="nosing"/>.</param>
    /// <param name="scratch">The scratch the field's queries borrow from: the caller's.</param>
    /// <returns><see langword="true"/> when the flight goes on to a next nosing within the reach, its riser within half
    /// the expected one of it; <see langword="false"/> at a flight's top or foot, or where no tread lies beyond.</returns>
    public static bool TryNextNosing(IContactField field, in FixedVector3 nosing, in FixedVector3 heading, in FixedVector3 up, FixedQ4816 rise,
        FixedQ4816 reach, out FixedVector3 next, ScratchContext scratch) {
        next = default;
        var depth = FixedQ4816.Abs(value: rise);
        var half = (depth / FixedQ4816.FromInteger(value: 2L));

        if ((depth <= StepTolerance) || (reach <= StepTolerance)) {
            return false;
        }

        FixedQ4816 along;
        FixedVector3 tread;

        if (rise > FixedQ4816.Zero) {
            if (!TryFace(field: field, along: out along, heading: in heading, reach: reach, scratch: scratch, start: (nosing + (up * half)), toward: in heading)) {
                return false;
            }
            tread = (nosing + (heading * (along + StepTolerance)));
        } else {
            // The tread below running on to the reach has no next nosing within it.
            if (TryAxisGround(field: field, ground: out _, reach: depth, scratch: scratch, start: ((nosing + (heading * reach)) - (up * half)), up: in up)) {
                return false;
            }
            if (!TryFace(field: field, along: out var back, heading: in heading, reach: reach, scratch: scratch,
                start: ((nosing + (heading * reach)) - (up * (depth + half))), toward: -heading)) {
                return false;
            }
            along = (reach + back);
            tread = (nosing + (heading * (along - StepTolerance)));
        }
        if ((along <= StepTolerance) ||
            !TryAxisGround(field: field, ground: out var top, reach: depth, scratch: scratch, start: (tread + (up * (rise + half))), up: in up)) {
            return false;
        }
        next = ((nosing + (heading * along)) + (up * FixedVector3.Dot(left: (top.Point - nosing), right: up)));
        return true;
    }

    // Casts a probe from start along toward to the first face it meets within reach: the signed distance along heading
    // from start at which the face's plane crosses the line of the cast.
    private static bool TryFace(IContactField field, in FixedVector3 start, in FixedVector3 toward, in FixedVector3 heading, FixedQ4816 reach,
        out FixedQ4816 along, ScratchContext scratch) {
        along = FixedQ4816.Zero;
        if (!TryProbe(field: field, back: -toward, depth: out _, reach: reach, scratch: scratch, start: in start, support: out var face, grounded: out _)) {
            return false;
        }

        var crossing = FixedVector3.Dot(left: heading, right: face.Push.Normal);

        if (crossing == FixedQ4816.Zero) {
            return false;
        }
        along = (FixedVector3.Dot(left: (face.SurfacePoint - start), right: face.Push.Normal) / crossing);
        return true;
    }

    // Lowers a probe of radius AxisProbeRadius from start against back, within reach, through the field's own support
    // distance, and resolves it where it meets a surface: the support it meets, read against back, and whether the
    // resolve grounds the probe on it.
    private static bool TryProbe(IContactField field, in FixedVector3 start, in FixedVector3 back, FixedQ4816 reach, out FixedQ4816 depth,
        out ContactSupportWitness support, out bool grounded, ScratchContext scratch) {
        support = default;
        grounded = false;
        ReadOnlySpan<FixedBodyColliderVolume> probe = [AxisProbe(up: in back)];

        if ((reach <= FixedQ4816.Zero) || !field.TrySupportDistance(descent: out depth, orientation: FixedQuaternion.Identity,
            position: in start, reach: reach, scratch: scratch, up: in back, volumes: probe)) {
            depth = FixedQ4816.Zero;
            return false;
        }

        var touch = (start - (back * depth));
        var still = FixedVector3.Zero;
        var met = field.Resolve(orientation: FixedQuaternion.Identity, position: ref touch, scratch: scratch, up: in back, velocity: ref still, volumes: probe);

        if ((met.Refusal != ContactRefusal.None) || (met.Support is not { } found) ||
            (FixedVector3.Dot(left: found.Push.Normal, right: back) <= FixedQ4816.Zero)) {
            return false;
        }
        support = found;
        grounded = met.Grounded;
        return true;
    }

    /// <summary>Stands a body whose collider rests on a step's edge level on the step's top, as a foot stands on a
    /// stair's tread, a kerb or a ledge, rather than on the round of its collider over the edge, which sinks it below the
    /// top and rolls it over the edge as it moves. An edge is a step's where the plane of the walkable ground under the
    /// body's axis passes more than <see cref="StepTolerance"/> below it and no further below it than the reach; at a
    /// crest, where that plane runs on through the edge, the body stands on the ground under its axis, taking its normal,
    /// however far the steepest walkable slope through the edge falls below it across the body's axis; where that ground
    /// lies below the body, it rests on the round of its collider over the edge and takes the edge's normal, the round's
    /// tangent.
    /// <para>The body is raised to the edge's height through one sweep, which a ceiling refuses, grounded level, and its
    /// velocity keeps only its planar part. A body held so over a stair, still or walking, keeps that height until its
    /// collider would land clear of the edge, so the next snap lowers it a whole riser in one step. A body whose axis has
    /// passed an edge with no ground under it within the reach (a ledge) leaves it: the support is refused, and the body
    /// falls from where the ledge ends.</para></summary>
    /// <typeparam name="TStep">The caller's contact sweep.</typeparam>
    /// <param name="step">The contact sweep.</param>
    /// <param name="landed">The landing, grounded on its support (in/out): stood level on the step's top, its
    /// <see cref="FixedStepUpResult.Foothold"/> where its foot point stands, when it stands on a step's edge; else
    /// unchanged.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="reach">How far below the edge the ground under the axis is searched, in metres.</param>
    /// <returns><see langword="false"/> when the body's axis has passed a ledge and it stands on nothing; otherwise
    /// <see langword="true"/>.</returns>
    public static bool TryFoot<TStep>(ref TStep step, ref FixedStepUpResult landed, in FixedVector3 up, FixedQ4816 reach)
        where TStep : IFixedContactStep, allows ref struct {
        if ((landed.Foothold is not null) || (landed.Resolution.Support is not { Push.IsEdge: true } edge)) {
            return true;
        }

        // The foot stands on the edge as on a level face, its skin above the edge's top, however steeply the round of the
        // collider meets it; an edge met at the foot point itself stands no higher than it.
        var rise = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedVector3.Dot(left: (edge.StandPoint - landed.Position), right: up));
        var top = (landed.Position + (up * rise));
        // A walkable slope through the edge falls no further below it across the body's axis than the axis's distance
        // from the edge over the threshold (the cosine of the steepest slope), which bounds the slope's tangent.
        var crest = ((edge.WalkableThreshold > FixedQ4816.Zero)
            ? ((edge.StandPoint - landed.Position).RejectFrom(unitAxis: up).Length / edge.WalkableThreshold)
            : reach);

        // Searched from just above the edge, so a probe whose axis passes within its radius of the edge starts clear of it.
        if (!step.TryAxisGround(ground: out var ground, reach: (FixedQ4816.Max(x: reach, y: crest) + StepTolerance), start: (top + (up * StepTolerance)))) {
            return false;
        }

        // How far above the edge the ground's plane passes it.
        var over = (FixedVector3.Dot(left: ground.Normal, right: (ground.Point - edge.StandPoint)) / FixedVector3.Dot(left: ground.Normal, right: up));
        var normal = up;
        var drop = FixedQ4816.Zero;
        FixedVector3? foothold = edge.StandPoint;

        // A crest: the body stands on the ground under its axis, as high as a foot stands on it there. Where that ground
        // lies below it (over a ramp's top, where a round collider rides above the slope under its axis), it rests on the
        // round of its collider over the edge and walks on along the round, whose tangent the edge's own normal gives.
        if (over >= -StepTolerance) {
            var stand = FixedVector3.Dot(left: (ground.Point - landed.Position), right: up);

            rise = FixedQ4816.Max(x: FixedQ4816.Zero, y: stand);
            normal = (((stand < -StepTolerance) && edge.Walkable) ? edge.Push.Normal : ground.Normal);
            foothold = null;
        } else if (-over > (reach + StepTolerance)) {
            // Ground under the axis lower than a foot reaches from the edge: a ledge.
            return false;
        } else {
            drop = -over;
        }

        var raised = (landed.Position + (up * rise));

        if (rise > FixedQ4816.Zero) {
            var from = landed.Position;
            var target = raised;
            var moved = landed.Velocity;
            var rising = step.Sweep(position: ref raised, previousPosition: in from, velocity: ref moved);

            // A raise a ceiling or an unproved pair stops leaves the body where its collider rests on the edge.
            if ((rising.Refusal != ContactRefusal.None) || !rising.Uncertainty.IsWithin(earlier: landed.Resolution.Uncertainty) ||
                ((target - raised).Length > StepTolerance)) {
                raised = from;
                drop = FixedQ4816.Zero;
                foothold = null;
            }
        }

        landed = new FixedStepUpResult(Position: raised, Velocity: landed.Velocity.ProjectOntoPlaneAlong(unitAxis: up, unitNormal: normal),
            Resolution: (landed.Resolution with { Grounded = true, GroundNormal = normal })) { Drop = drop, Foothold = foothold };
        return true;
    }

    /// <summary>Gets the radius, in metres, of the probe <see cref="Stands"/> lowers along a body's axis: small enough
    /// that it meets an edge only where the axis passes within this distance of it.</summary>
    public static FixedQ4816 AxisProbeRadius => FixedQ4816.FromRawBits(value: 512L);

    /// <summary>Returns whether a body resting on support stands there rather than on an edge it rolls off: the ground
    /// under its foot point, where the axis its weight acts along meets the ground, lies no deeper below the foot point
    /// than the plane of the support it rests on reaches across the body's footprint. A body on a face, level or a
    /// walkable slope, has that plane under its axis; a body whose axis has passed an edge rests on the edge alone,
    /// whose normal leans out over a drop, and the next steps roll it off. A probe of radius
    /// <see cref="AxisProbeRadius"/> is lowered from the foot point through the field's own support distance, so every
    /// provider answers it as it answers a ground snap; it moves no body.</summary>
    /// <param name="field">The contact field the body rests in.</param>
    /// <param name="position">The body's foot point, which no volume of the body lies below along
    /// <paramref name="up"/>.</param>
    /// <param name="orientation">The body's local-to-world orientation.</param>
    /// <param name="volumes">The body's volumes, whose extent across <paramref name="up"/> bounds how far the support
    /// may lie from the axis.</param>
    /// <param name="up">The body's unit up axis.</param>
    /// <param name="groundNormal">The unit normal of the walkable support the body rests on
    /// (<see cref="ContactResolution.GroundNormal"/>).</param>
    /// <param name="scratch">The scratch the field's queries borrow from: the caller's.</param>
    /// <returns><see langword="true"/> when ground lies under the axis within the depth the support's plane allows;
    /// <see langword="false"/> when it does not, or the normal does not face up.</returns>
    public static bool Stands(IContactField field, in FixedVector3 position, in FixedQuaternion orientation,
        ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, in FixedVector3 groundNormal, ScratchContext scratch) {
        var rise = FixedVector3.Dot(left: groundNormal, right: up);

        if (rise <= FixedQ4816.Zero) {
            return false;
        }

        // The support plane drops by its slope over the distance from the contact to the axis, and the contact lies
        // no further from the axis than the body reaches up the slope, against the way the normal leans.
        var depth = AxisProbeRadius;
        var lean = groundNormal.RejectFrom(unitAxis: up);

        if (lean.TryLength(length: out var leaning) && (leaning > FixedQ4816.Zero)) {
            var downhill = (lean / leaning);
            var footprint = FixedQ4816.Zero;

            foreach (var volume in volumes) {
                footprint = FixedQ4816.Max(x: footprint, y: -FixedColliderBounds.MinimumProjection(normal: downhill,
                    orientation: in orientation, position: FixedVector3.Zero, volume: in volume));
            }

            depth += ((footprint * leaning) / rise);
        }

        ReadOnlySpan<FixedBodyColliderVolume> probe = [AxisProbe(up: in up)];

        return field.TrySupportDistance(descent: out _, orientation: FixedQuaternion.Identity, position: in position,
            reach: depth, scratch: scratch, up: in up, volumes: probe);
    }

    /// <summary>Tries the step-up for one blocked step.</summary>
    /// <typeparam name="TStep">The caller's sweep.</typeparam>
    /// <param name="step">The sweep every move and probe runs through.</param>
    /// <param name="start">The foot point the step started from.</param>
    /// <param name="intended">The foot point the step aimed for, before contact resolution.</param>
    /// <param name="velocity">The velocity the step integrated, before contact resolution.</param>
    /// <param name="up">The body's up axis, a unit vector.</param>
    /// <param name="stepHeight">The tallest riser, in world units, the body steps onto; zero or less never steps.</param>
    /// <param name="blocked">The foot point the ordinary, blocked step resolved to.</param>
    /// <param name="result">The accepted step, or <see langword="default"/> when the blocked step stands.</param>
    /// <param name="requiredStepHeight">The edge clearance reported by the blocked sweep.</param>
    /// <returns><see langword="true"/> when the step-up is accepted.</returns>
    public static bool TryStep<TStep>(ref TStep step, in FixedVector3 start, in FixedVector3 intended, in FixedVector3 velocity,
        in FixedVector3 up, FixedQ4816 stepHeight, in FixedVector3 blocked, out FixedStepUpResult result, FixedQ4816 requiredStepHeight = default) where TStep : IFixedContactStep, allows ref struct =>
        (Attempt(blocked: in blocked, intended: in intended, requiredStepHeight: requiredStepHeight, result: out result, start: in start,
            step: ref step, stepHeight: stepHeight, up: in up, velocity: in velocity) == FixedStepUpOutcome.Taken);

    /// <summary>Tries the step-up for one blocked step and says what decided it, as <see cref="TryStep{TStep}"/> does
    /// with its answer; a caller that counts refused steps (<see cref="FixedStepUpOutcomes.IsRefusal"/>) reads the
    /// outcome.</summary>
    /// <typeparam name="TStep">The caller's sweep.</typeparam>
    /// <param name="step">The sweep every move and probe runs through.</param>
    /// <param name="start">The foot point the step started from.</param>
    /// <param name="intended">The foot point the step aimed for, before contact resolution.</param>
    /// <param name="velocity">The velocity the step integrated, before contact resolution.</param>
    /// <param name="up">The body's up axis, a unit vector.</param>
    /// <param name="stepHeight">The tallest riser, in world units, the body steps onto; zero or less never steps.</param>
    /// <param name="blocked">The foot point the ordinary, blocked step resolved to.</param>
    /// <param name="result">The accepted step, or <see langword="default"/> when the blocked step stands.</param>
    /// <param name="requiredStepHeight">The edge clearance reported by the blocked sweep.</param>
    /// <returns><see cref="FixedStepUpOutcome.Taken"/> when the step-up is accepted, else the check that refused it.</returns>
    public static FixedStepUpOutcome Attempt<TStep>(ref TStep step, in FixedVector3 start, in FixedVector3 intended, in FixedVector3 velocity,
        in FixedVector3 up, FixedQ4816 stepHeight, in FixedVector3 blocked, out FixedStepUpResult result, FixedQ4816 requiredStepHeight = default) where TStep : IFixedContactStep, allows ref struct {
        result = default;

        var delta = (intended - start);
        var vertical = FixedVector3.Dot(
            left: delta,
            right: up
        );
        var planar = delta.RejectFrom(unitAxis: up);

        if (
            (stepHeight <= FixedQ4816.Zero) ||
            (planar == FixedVector3.Zero)
        ) {
            return FixedStepUpOutcome.NotAttempted;
        }
        if (stepHeight < requiredStepHeight) {
            return FixedStepUpOutcome.OverHeight;
        }

        var blockedOffset = (blocked - start);
        var blockedProgress = FixedVector3.Dot(
            left: blockedOffset,
            right: planar
        );
        // Raise. A ceiling lower than the step height stops it early, and the lowering gives back only what it gained.
        var moved = velocity;
        var raised = (start + (up * stepHeight));

        if (step.Sweep(
            position: ref raised,
            previousPosition: in start,
            velocity: ref moved
        ).Refusal != ContactRefusal.None) {
            return FixedStepUpOutcome.Ceiling;
        }

        var lift = FixedVector3.Dot(
            left: (raised - start),
            right: up
        );

        if (lift <= FixedQ4816.Zero) {
            return FixedStepUpOutcome.Ceiling;
        }

        // Carry the planar displacement over the riser. A face still in the way at the raised height is a wall.
        var across = (raised + planar);
        var acrossResolution = step.Sweep(position: ref across, previousPosition: in raised, velocity: ref moved);

        if (
            (acrossResolution.Refusal != ContactRefusal.None) || acrossResolution.Unproved ||
            (acrossResolution.ObstructionNormal != FixedVector3.Zero) ||
            (FixedVector3.Dot(
                left: (across - start),
                right: planar
            ) <= blockedProgress)
        ) {
            return FixedStepUpOutcome.Wall;
        }

        // Lower onto the support, down to the start's height, or to where the original step would have ended along up
        // where that is lower (a step down a slope). A step that rose along its ground (a walk up a slope) must still
        // reach a surface that rises less steeply beyond the riser, as a deck does past a crest; the landing still
        // has to stand higher than the blocked step did. Nothing met in that range leaves the body in the air, which is
        // not a step.
        if (!TrySnap(distance: (lift - FixedQ4816.Min(x: vertical, y: FixedQ4816.Zero)), result: out var landingResult, start: in across, step: ref step,
            up: in up, velocity: in moved, responseOrigin: intended)) {
            return FixedStepUpOutcome.NoLanding;
        }
        var landed = landingResult.Position;
        var landing = landingResult.Resolution;

        moved = landingResult.Velocity;
        var rise = FixedVector3.Dot(
            left: (landed - start),
            right: up
        );

        if (
            (landing.Refusal != ContactRefusal.None) ||
            !landing.Grounded ||
            (rise > stepHeight) ||
            (rise <= FixedVector3.Dot(
                left: blockedOffset,
                right: up
            ))
        ) {
            return FixedStepUpOutcome.Unstandable;
        }

        result = landingResult;

        return FixedStepUpOutcome.Taken;
    }
}
