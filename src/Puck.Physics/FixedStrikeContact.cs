using Puck.Maths;

namespace Puck.Physics;

/// <summary>Where a strike's sphere first meets a body over one tick: the fraction of the tick, the point and the
/// normal in world axes, and the point in the struck body's own frame.</summary>
/// <param name="Fraction">The fraction of the tick at the first touch, in <c>[0, 1]</c>; zero when the sphere already
/// touches the body as the tick begins.</param>
/// <param name="Point">The sphere's point nearest the body at the touch, in world units.</param>
/// <param name="Normal">The struck body's unit surface normal at the touch, pointing toward the striker.</param>
/// <param name="LocalPoint">The same point in the struck body's frame (<c>−Z</c> forward), unscaled world units.</param>
public readonly record struct FixedStrikeMeeting(FixedQ4816 Fraction, FixedVector3 Point, FixedVector3 Normal, FixedVector3 LocalPoint) {
    /// <summary>Gets the signed angle, in radians, from the struck body's facing to the point it was met at, about its
    /// up: zero met from the front, a positive angle from its left (Puck's yaw convention), <c>π</c> from behind.</summary>
    /// <returns>The angle in <c>(−π, π]</c>; zero for a point on the body's up axis.</returns>
    public FixedQ4816 Bearing => new FixedVector3(X: LocalPoint.X, Y: FixedQ4816.Zero, Z: LocalPoint.Z).Yaw();
}
/// <summary>The first touch of a strike's sphere and a body's compound collider over one tick, each on its own straight
/// path: the sphere from its centre where the tick began to where it ended, the body from its pose where the tick began
/// to where it ended.</summary>
/// <remarks>
/// <para>The meeting is taken in the struck body's frame. The sphere's centre stands at <c>a0</c> in the body's starting
/// frame and <c>a1</c> in its ending one, and its path relative to the body is the straight line between, so a body that
/// turns through the tick is met where its own frame carries it. Each convex volume against a sphere moving along a line
/// is a convex separation: the volume travels against the sphere's relative motion toward the sphere held as a static
/// collider, and <see cref="FixedSupportDistance.TryTravel"/> finds the first touching travel by Newton from below, which
/// never passes it. The earliest touch over the body's volumes is the meeting, the earlier volume on a tie.</para>
/// <para>Every quantity is fixed point and a function of the two paths alone: the same poses and sphere give the same
/// meeting on every machine.</para>
/// </remarks>
public static class FixedStrikeContact {
    // The skin the normal's confirming query is padded by, so a touch the travel stopped just short of still answers
    // a push and its normal.
    private static readonly FixedQ4816 NormalSkin = FixedQ4816.FromRawBits(value: 64L);

    /// <summary>Finds where a strike's sphere first meets a body over one tick.</summary>
    /// <param name="volumes">The body's collider volumes in its own frame, at its live scale.</param>
    /// <param name="startPosition">The body's position where the tick began.</param>
    /// <param name="startOrientation">The body's orientation where the tick began.</param>
    /// <param name="endPosition">The body's position where the tick ended.</param>
    /// <param name="endOrientation">The body's orientation where the tick ended.</param>
    /// <param name="centreStart">The sphere's centre where the tick began, in world units.</param>
    /// <param name="centreEnd">The sphere's centre where the tick ended, in world units.</param>
    /// <param name="radius">The sphere's radius, in world units, positive.</param>
    /// <param name="meeting">The first touch on success.</param>
    /// <returns><see langword="true"/> when the sphere touches one of the volumes within the tick.</returns>
    public static bool TryFirstContact(ReadOnlySpan<FixedBodyColliderVolume> volumes, FixedVector3 startPosition, FixedQuaternion startOrientation,
        FixedVector3 endPosition, FixedQuaternion endOrientation, FixedVector3 centreStart, FixedVector3 centreEnd, FixedQ4816 radius,
        out FixedStrikeMeeting meeting) {
        meeting = default;
        if (volumes.IsEmpty) { return false; }

        var start = startOrientation.RotateInverse(vector: (centreStart - startPosition));
        var end = endOrientation.RotateInverse(vector: (centreEnd - endPosition));
        var travel = (end - start);
        var reach = travel.Length;
        // The volume travels toward the sphere as the sphere travels toward it.
        var direction = ((reach == FixedQ4816.Zero) ? FixedVector3.Zero : (-travel).Normalize());
        var sphere = FixedStaticCollider.Sphere(center: start, radius: radius);
        var best = -1;
        var earliest = FixedQ4816.MaxValue;

        for (var index = 0; (index < volumes.Length); index++) {
            FixedQ4816 distance;

            if (reach == FixedQ4816.Zero) {
                var touches = sphere.TryGetPush(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero, push: out _, skin: FixedQ4816.Zero,
                    uncertain: out _, volume: in volumes[index]);

                FixedStaticContactWork.Process.CountQuery(pushed: touches);
                if (!touches) { continue; }
                distance = FixedQ4816.Zero;
            } else if (!FixedSupportDistance.TryTravel(collider: in sphere, direction: direction, distance: out distance, orientation: FixedQuaternion.Identity,
                position: FixedVector3.Zero, reach: reach, skin: FixedQ4816.Zero, volume: in volumes[index])) {
                continue;
            }
            if (distance < earliest) {
                earliest = distance;
                best = index;
            }
        }
        if (best < 0) { return false; }

        var fraction = ((reach == FixedQ4816.Zero) ? FixedQ4816.Zero : FixedQ4816.Min(x: FixedQ4816.One, y: (earliest / reach)));
        var centre = (start + (travel * fraction));
        // The push moves the volume out of the sphere: it points from the sphere's centre toward the body.
        var pushed = FixedStaticCollider.Sphere(center: centre, radius: radius).TryGetPush(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero,
            push: out var push, skin: NormalSkin, uncertain: out _, volume: in volumes[best]);

        FixedStaticContactWork.Process.CountQuery(pushed: pushed);
        var toward = ((pushed && (push.Normal != FixedVector3.Zero))
            ? push.Normal
            : ((travel == FixedVector3.Zero) ? -centre : travel).Normalize());
        var local = (centre + (toward * radius));
        var position = (startPosition + ((endPosition - startPosition) * fraction));
        var orientation = ((startOrientation == endOrientation)
            ? endOrientation
            : FixedQuaternion.Slerp(amount: fraction, from: startOrientation, to: endOrientation));

        meeting = new FixedStrikeMeeting(
            Fraction: fraction,
            LocalPoint: local,
            Normal: orientation.Rotate(vector: -toward),
            Point: (position + orientation.Rotate(vector: local))
        );
        return true;
    }
}
