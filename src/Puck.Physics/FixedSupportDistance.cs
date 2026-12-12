using Puck.Maths;

namespace Puck.Physics;

/// <summary>How far a body volume may travel in a straight line before one collider first comes within the contact skin
/// of it: the support distance a ground snap lands by (<see cref="FixedStepUp.TrySnap{TStep}"/>, a descent along the
/// body's up), read from the collider's own push query rather than searched for with whole sweeps. A strike's first
/// touch runs the same Newton from below in its sub-step's own parameter (<see cref="FixedStrikeContact"/>).</summary>
/// <remarks>
/// <para><b>Convex colliders.</b> Every kind but <see cref="FixedStaticColliderKind.Field"/> is convex, as is every body
/// volume, and the separation between two convex solids is a convex function of a straight translation of one of them.
/// The push query with its skin padded by the remaining reach measures that separation exactly (its penetration is the
/// padded skin less the separation) and its normal is the separation's direction, so the separation falls along the
/// descent at the rate <c>normal · up</c>. Advancing by the separation left over the skin divided by that rate is a
/// Newton step from below on a convex function: it never passes the first touching descent, it reaches a flat face's in
/// one step, and it closes on a rounded edge's or a sphere's in a few. A collider the padded query does not reach, or
/// whose separation does not fall along the descent, is never met within the reach.</para>
/// <para><b>Field colliders.</b> A field's solid is not convex, so its nearest surface need not lie along the descent
/// (a wall beside a body is nearer than the ground under it). The descent is read along the descent instead: a ray from
/// the volume's lowest core point down the reach crosses the surface at <c>t</c>, where the field measures the normal
/// <c>n</c>, and the plane through that crossing stands a sphere of the core's radius plus the skin, <c>ρ</c>, off it at
/// the descent <c>t − ρ / (n · up)</c>, exact for a plane. Then the solve with its skin padded by the remaining reach
/// measures the whole volume's separation there (a rise beside the axis included) and closes it by the convex rule's
/// Newton steps, at most <see cref="FieldRefines"/>, each stopping once the step is inside the solve's own bracket. A ray
/// that meets nothing proposes the full reach, where the same steps find the support or none.</para>
/// <para>Either way the answer only proposes where the body lands: the caller's landing sweep proves the support and
/// decides whether the body stands on it.</para>
/// </remarks>
public static class FixedSupportDistance {
    /// <summary>The most padded solves a field collider's descent spends after its ray: a plane takes one, which confirms
    /// the ray's descent, and a curved or stepped surface closes within this.</summary>
    public const int FieldRefines = 3;
    /// <summary>The most Newton steps one convex collider spends: a flat face takes one and a confirming query, and a
    /// curved feature converges well within this.</summary>
    public const int ConvexSteps = 16;

    // A step this short has converged: the touching descent lies within it.
    private static readonly FixedQ4816 Converged = FixedQ4816.FromRawBits(value: 4L);
    // The rounding a padded query carries: the reach is padded by this, so a collider exactly the reach away is still
    // measured.
    private static readonly FixedQ4816 PaddingSlack = FixedQ4816.FromRawBits(value: 4L);
    // The least rate, n · up, at which a field surface's separation is read as falling along the descent: a face
    // steeper than about 75° is a wall beside the body, not ground under it.
    private static readonly FixedQ4816 MinimumRate = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value / 4L));
    // The ray runs past the reach by the standoff over MinimumRate, where the steepest ground it reads still stands it.
    private static readonly FixedQ4816 FieldRayReach = FixedQ4816.FromInteger(value: 4L);
    // A field step this short has converged: the solve's own contact bracket, 32 raws.
    private static readonly FixedQ4816 Bracket = FixedQ4816.FromRawBits(value: 32L);

    /// <summary>Finds the least descent along <paramref name="up"/>, within <paramref name="reach"/>, at which a body
    /// volume first comes within <paramref name="skin"/> of a collider.</summary>
    /// <param name="collider">The collider.</param>
    /// <param name="position">The body's foot point before the descent.</param>
    /// <param name="orientation">The body's orientation.</param>
    /// <param name="volume">The body-local volume.</param>
    /// <param name="skin">The contact skin.</param>
    /// <param name="up">The body's unit up axis; the descent runs along its opposite.</param>
    /// <param name="reach">The greatest descent searched, positive.</param>
    /// <param name="descent">The descent at which the volume first comes within the skin: zero when it already is,
    /// and never past the touching descent for a convex collider.</param>
    /// <returns><see langword="true"/> when the collider is met within the reach.</returns>
    public static bool TryDescend(in FixedStaticCollider collider, FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, FixedQ4816 skin, in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent) {
        if (collider.Kind != FixedStaticColliderKind.Field) {
            return TryAdvance(collider: in collider, descent: out descent, orientation: in orientation, position: position,
                reach: reach, skin: skin, up: in up, volume: in volume);
        }

        // The whole descent's swept box, narrowed once: a descent its field's carves cannot reach is the convex descent
        // onto the one exact collider the solid there is.
        var start = FixedColliderBounds.WorldBounds(orientation: in orientation, position: position, volume: in volume);
        var end = FixedColliderBounds.WorldBounds(orientation: in orientation, position: (position - (up * reach)), volume: in volume);

        switch (collider.NarrowQuery(collider: out var narrowed, reach: skin, region: start.Enclose(other: in end))) {
            case FixedFieldRegion.Empty: {
                    descent = FixedQ4816.Zero;
                    return false;
                }
            case FixedFieldRegion.Base: {
                    return TryAdvance(collider: in narrowed, descent: out descent, orientation: in orientation, position: position,
                        reach: reach, skin: skin, up: in up, volume: in volume);
                }
            default: {
                    return TryFieldDescent(collider: in collider, descent: out descent, orientation: in orientation, position: position,
                        reach: reach, skin: skin, up: in up, volume: in volume);
                }
        }
    }

    // A descent is a travel against the up axis.
    private static bool TryAdvance(in FixedStaticCollider collider, FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, FixedQ4816 skin, in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent) =>
        TryTravel(collider: in collider, direction: -up, distance: out descent, orientation: in orientation, position: position,
            reach: reach, skin: skin, volume: in volume);
    /// <summary>Finds the least travel along <paramref name="direction"/>, within <paramref name="reach"/>, at which a
    /// body volume first comes within <paramref name="skin"/> of a convex collider: Newton from below on the convex
    /// separation (the type's remarks), so the answer never passes the first touching travel.</summary>
    /// <param name="collider">The collider, of any kind but <see cref="FixedStaticColliderKind.Field"/>.</param>
    /// <param name="position">The body's position before the travel.</param>
    /// <param name="orientation">The body's orientation, held through the travel.</param>
    /// <param name="volume">The body-local volume.</param>
    /// <param name="skin">The contact skin, in metres, at least zero.</param>
    /// <param name="direction">The unit direction the volume travels along.</param>
    /// <param name="reach">The greatest travel searched, in metres, at least zero.</param>
    /// <param name="distance">The travel at which the volume first comes within the skin: zero when it already is, and
    /// never past the touching travel.</param>
    /// <returns><see langword="true"/> when the collider is met within the reach.</returns>
    /// <remarks>A curved feature closes within <see cref="ConvexSteps"/> steps; a search that spends them all answers the
    /// travel it reached, still short of the touch. Every step is one push query, counted by
    /// <see cref="FixedStaticContactWork"/>.</remarks>
    public static bool TryTravel(in FixedStaticCollider collider, FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, FixedQ4816 skin, FixedVector3 direction, FixedQ4816 reach, out FixedQ4816 distance) {
        // The separation falls along the travel at the rate its normal meets the direction travelled against.
        var up = -direction;

        distance = FixedQ4816.Zero;
        for (var step = 0; (step < ConvexSteps); step++) {
            var padded = ((skin + (reach - distance)) + PaddingSlack);
            var pushes = collider.TryGetPush(orientation: in orientation, position: (position - (up * distance)), push: out var push,
                skin: padded, uncertain: out _, volume: in volume);

            FixedStaticContactWork.Process.CountQuery(pushed: pushes);
            if (!pushes) {
                return false;
            }
            // The separation is the padded skin less the penetration; what lies over the skin is still to travel.
            var gap = ((padded - push.Penetration) - skin);

            if (gap <= FixedQ4816.Zero) {
                return true;
            }
            var rate = FixedVector3.Dot(left: push.Normal, right: up);

            if (rate <= FixedQ4816.Zero) {
                return false;
            }
            var advance = (gap / rate);

            distance += advance;
            if (distance > reach) {
                return false;
            }
            if (advance <= Converged) {
                return true;
            }
        }
        return true;
    }
    // A field collider's first push, read along the descent and closed by the convex rule: see the type's remarks.
    private static bool TryFieldDescent(in FixedStaticCollider collider, FixedVector3 position, in FixedQuaternion orientation,
        in FixedBodyColliderVolume volume, FixedQ4816 skin, in FixedVector3 up, FixedQ4816 reach, out FixedQ4816 descent) {
        descent = FixedQ4816.Zero;

        // The ray leaves the core's lower end, a core sphere of the volume's radius, or a box's or an ellipsoid's lowest
        // point, which stands the skin alone off the plane it meets.
        FixedVector3 origin;
        FixedQ4816 standoff;

        if (volume.Kind is FixedBodyColliderKind.Sphere or FixedBodyColliderKind.Capsule) {
            var (start, end) = FixedDynamicBodyContacts.Segment(orientation: orientation, position: position, volume: in volume);

            origin = ((FixedVector3.Dot(left: start, right: up) <= FixedVector3.Dot(left: end, right: up)) ? start : end);
            standoff = (volume.Radius + skin);
        } else {
            origin = (position + FixedRigidWitness.Anchor(centerOffset: FixedVector3.Zero, orientation: orientation, volume: volume, worldDirection: -up));
            standoff = skin;
        }

        // A plane at most as steep as MinimumRate meets the ray up to its standoff over that rate past the descent.
        var proposed = reach;

        switch (FixedFieldColliderContact.Cast(collider: in collider, distance: out var crossing, maxDistance: (reach + (standoff * FieldRayReach)),
            normal: out var normal, origin: origin, unitDirection: -up)) {
            case FixedFieldCastOutcome.Inside: {
                    proposed = FixedQ4816.Zero;
                    break;
                }
            case FixedFieldCastOutcome.Hit: {
                    var rate = FixedVector3.Dot(left: normal, right: up);

                    proposed = (crossing - ((rate >= MinimumRate) ? (standoff / rate) : standoff));
                    break;
                }
        }

        proposed = FixedQ4816.Clamp(maximum: reach, minimum: FixedQ4816.Zero, value: proposed);

        for (var step = 0; (step < FieldRefines); step++) {
            var padded = ((skin + (reach - proposed)) + PaddingSlack);
            var pushes = collider.TryGetPush(orientation: in orientation, position: (position - (up * proposed)), push: out var push,
                skin: padded, uncertain: out _, volume: in volume);

            FixedStaticContactWork.Process.CountQuery(pushed: pushes);
            if (!pushes) {
                return false;
            }

            // The separation over the skin, and how fast the descent closes it; a surface whose separation does not fall
            // along the descent (a wall beside the body) leaves the ray's descent standing.
            var gap = ((padded - push.Penetration) - skin);
            var closing = FixedVector3.Dot(left: push.Normal, right: up);

            if (closing < MinimumRate) {
                break;
            }

            var advance = (gap / closing);
            var next = (proposed + advance);

            if (next > reach) {
                return false;
            }

            next = FixedQ4816.Max(x: next, y: FixedQ4816.Zero);
            advance = (next - proposed);
            proposed = next;
            if (FixedQ4816.Abs(value: advance) <= Bracket) {
                break;
            }
        }

        descent = proposed;
        return true;
    }
}
