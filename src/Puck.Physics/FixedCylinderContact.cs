using Puck.Maths;

namespace Puck.Physics;

/// <summary>Closest-point geometry for a capped circular cylinder in its local Y frame: the drawn cylinder exactly, its
/// rims cut by a 45-degree chamfer (<see cref="FixedStaticCollider.Chamfer"/>, the revolved chamfered rectangle) and the
/// whole solid offset by a sphere (<see cref="FixedStaticCollider.Radius"/>, a rounded rim or a margin).</summary>
/// <remarks>A solid of revolution's nearest point to an off-axis point lies in that point's own meridian half-plane, so
/// every query is the profile's 2D nearest point in <c>(radial distance, |y|)</c>, carried back along the point's radial
/// direction. The profile is the rectangle <c>[0, radius] × [−halfHeight, halfHeight]</c> less the corner half-planes
/// <c>s + |y| > radius + halfHeight − chamfer</c>: a convex polygon, whose distance inside is the greatest of its
/// constraints' signed distances and outside is the rectangle's clamp, or the chamfer segment's nearest point where the
/// clamp lands past the cut. A sphere offset subtracts its radius from that distance, which is exact for the Minkowski sum
/// outside the core. With no chamfer the cut never binds, and the answer is the plain capped cylinder's.</remarks>
public static class FixedCylinderContact {
    private static readonly FixedQ4816 Two = FixedQ4816.FromInteger(value: 2L);
    private static readonly FixedQ4816 RootTwo = FixedQ4816.Sqrt(value: Two);

    /// <summary>Returns the nearest surface point of a cylinder collider's whole solid (its core offset by its
    /// <see cref="FixedStaticCollider.Radius"/>) to a point, all in the collider's own frame.</summary>
    /// <param name="cylinder">The <see cref="FixedStaticColliderKind.Cylinder"/> collider.</param>
    /// <param name="point">The point, as an offset from the collider's centre turned back by its rotation.</param>
    /// <returns>The surface point, its unit outward normal and the signed distance to it in metres, negative inside;
    /// exact outside the core, and inside it the depth to the nearest face.</returns>
    public static (FixedVector3 Point, FixedVector3 Normal, FixedQ4816 Distance) Nearest(in FixedStaticCollider cylinder, FixedVector3 point) {
        var core = Nearest(chamfer: cylinder.Chamfer, halfHeight: cylinder.Extent.Y, point: point, radius: cylinder.Extent.X);

        return ((cylinder.Radius == FixedQ4816.Zero)
            ? core
            : ((core.Point + (core.Normal * cylinder.Radius)), core.Normal, (core.Distance - cylinder.Radius)));
    }
    // The nearest point of the chamfered core, before the sphere offset.
    internal static (FixedVector3 Point, FixedVector3 Normal, FixedQ4816 Distance) Nearest(
        FixedVector3 point, FixedQ4816 radius, FixedQ4816 halfHeight, FixedQ4816 chamfer) {
        var radial = new FixedVector3(X: point.X, Y: FixedQ4816.Zero, Z: point.Z);
        var length = radial.Length;
        var side = (length - radius);
        var height = FixedQ4816.Abs(value: point.Y);
        var cap = (height - halfHeight);
        var radialNormal = ((length > FixedQ4816.Zero) ? (radial / length) : FixedVector3.UnitX);
        var capNormal = (FixedVector3.UnitY * FixedQ4816.CopySign(value: FixedQ4816.One, sign: point.Y));
        // The cut's line s + |y| = limit; a point past it lies outside even when it is inside the rectangle.
        var limit = ((radius + halfHeight) - chamfer);
        var cut = ((chamfer > FixedQ4816.Zero) ? (((length + height) - limit) / RootTwo) : FixedQ4816.MinValue);

        if ((side <= FixedQ4816.Zero) && (cap <= FixedQ4816.Zero) && (cut <= FixedQ4816.Zero)) {
            var normal = ((cap >= side) ? capNormal : radialNormal);
            var distance = FixedQ4816.Max(x: side, y: cap);

            if (cut > distance) {
                (normal, distance) = (Bevel(capNormal: capNormal, radialNormal: radialNormal), cut);
            }

            return ((point - (normal * distance)), normal, distance);
        }
        var closestLength = FixedQ4816.Min(x: length, y: radius);
        var closestHeight = FixedQ4816.Min(x: height, y: halfHeight);

        if ((chamfer > FixedQ4816.Zero) && ((closestLength + closestHeight) > limit)) {
            // The clamp lands in the cut corner, so the nearest point lies on the chamfer segment from
            // (radius, halfHeight − chamfer) to (radius − chamfer, halfHeight), at its projection clamped to the ends.
            var along = FixedQ4816.Clamp(value: (((radius - length) + ((height - halfHeight) + chamfer)) / (chamfer * Two)),
                minimum: FixedQ4816.Zero, maximum: FixedQ4816.One);

            closestLength = (radius - (chamfer * along));
            closestHeight = ((halfHeight - chamfer) + (chamfer * along));
        }
        var closestRadial = ((closestLength == length) ? radial : (radialNormal * closestLength));
        var closest = new FixedVector3(X: closestRadial.X,
            Y: ((closestHeight == height) ? point.Y : FixedQ4816.CopySign(value: closestHeight, sign: point.Y)), Z: closestRadial.Z);
        var delta = (point - closest);
        var gap = delta.Length;
        // Rounding the radial projection can land a point a raw unit outside the wall exactly on `closest`.
        var outward = ((gap > FixedQ4816.Zero)
            ? (delta / gap)
            : ((cut > FixedQ4816.Zero) ? Bevel(capNormal: capNormal, radialNormal: radialNormal) : ((side > FixedQ4816.Zero) ? radialNormal : capNormal)));

        return (closest, outward, gap);
    }
    // The chamfer face's outward normal in a meridian: halfway between the radial and cap normals.
    private static FixedVector3 Bevel(FixedVector3 capNormal, FixedVector3 radialNormal) => ((capNormal + radialNormal) / RootTwo);

    /// <summary>The support point of a cylinder collider in a direction of its own frame: the chamfered profile's
    /// vertex the direction's meridian components favour, carried along its radial direction, plus the sphere offset.</summary>
    internal static FixedVector3 Support(in FixedStaticCollider cylinder, FixedVector3 direction) {
        var planar = new FixedVector3(X: direction.X, Y: FixedQ4816.Zero, Z: direction.Z);
        var across = planar.Length;
        var up = FixedQ4816.Abs(value: direction.Y);
        var chamfer = cylinder.Chamfer;
        // Of the two vertices on the direction's side, (radius, halfHeight − chamfer) wins while the direction leans
        // radial at least as much as it leans along the axis.
        var (length, height) = (((chamfer == FixedQ4816.Zero) || (across >= up))
            ? (cylinder.Extent.X, (cylinder.Extent.Y - chamfer))
            : ((cylinder.Extent.X - chamfer), cylinder.Extent.Y));
        var radial = ((across > FixedQ4816.Zero) ? ((planar / across) * length) : FixedVector3.Zero);

        return ((radial + (FixedVector3.UnitY * ((direction.Y == FixedQ4816.Zero) ? FixedQ4816.Zero : FixedQ4816.CopySign(value: height, sign: direction.Y))))
            + ((cylinder.Radius == FixedQ4816.Zero) ? FixedVector3.Zero : (direction.Normalize() * cylinder.Radius)));
    }

    // The chamfered core's distance from the point a fraction along a segment, keeping the nearest answer read.
    private struct SegmentDistance(FixedVector3 first, FixedVector3 last, FixedQ4816 radius, FixedQ4816 halfHeight, FixedQ4816 chamfer,
        (FixedVector3 Point, FixedVector3 Normal, FixedQ4816 Distance) nearest) : IFixedLineObjective {
        public (FixedVector3 Point, FixedVector3 Normal, FixedQ4816 Distance) Nearest = nearest;

        public FixedQ4816 Score(FixedQ4816 parameter) {
            var answer = FixedCylinderContact.Nearest(chamfer: chamfer, halfHeight: halfHeight,
                point: FixedVector3.Lerp(amount: parameter, from: first, to: last), radius: radius);

            if (answer.Distance < Nearest.Distance) { Nearest = answer; }
            return answer.Distance;
        }
    }

    internal static bool TryPush(in FixedStaticCollider cylinder, FixedVector3 position,
        in FixedQuaternion orientation, in FixedBodyColliderVolume volume, FixedQ4816 skin,
        out FixedContactPush push) {
        var rotation = cylinder.Rotation;
        var first = rotation.RotateInverse(vector: ((position + orientation.Rotate(vector: volume.Center)) - cylinder.Center));
        var last = ((volume.Kind == FixedBodyColliderKind.Capsule)
            ? rotation.RotateInverse(vector: ((position + orientation.Rotate(vector: volume.Endpoint)) - cylinder.Center))
            : first);
        // The sphere offset joins the body's own radius: a rounded solid's distance is its core's less the offset.
        var radius = ((volume.Radius + skin) + cylinder.Radius);
        var cylinderRadius = cylinder.Extent.X;
        var halfHeight = cylinder.Extent.Y;
        var chamfer = cylinder.Chamfer;

        if (volume.Kind == FixedBodyColliderKind.Box) {
            // The existing capsule/box path is conservative at box edges. Here retain the body's bounds in
            // the cylinder frame, but test its rectangle against the circle rather than against a square. The rim
            // reads as the outer cylinder's sharp one, which a chamfer or offset only cuts back: conservative there too.
            var extent = FixedColliderBounds.WorldBounds(position: FixedVector3.Zero,
                orientation: (rotation.Conjugate() * orientation).Normalize(), volume: in volume).Extent;
            var radial = new FixedVector3(
                X: (first.X - FixedQ4816.Clamp(value: first.X, minimum: -extent.X, maximum: extent.X)),
                Y: FixedQ4816.Zero,
                Z: (first.Z - FixedQ4816.Clamp(value: first.Z, minimum: -extent.Z, maximum: extent.Z)));
            var radialLength = radial.Length;
            var side = (((cylinderRadius + cylinder.Radius) + skin) - radialLength);
            var cap = ((((halfHeight + cylinder.Radius) + extent.Y) + skin) - FixedQ4816.Abs(value: first.Y));
            var sideNormal = ((radialLength > FixedQ4816.Zero) ? (radial / radialLength) : FixedVector3.UnitX);

            if (radialLength == FixedQ4816.Zero) {
                var xGap = (extent.X - FixedQ4816.Abs(value: first.X));
                var zGap = (extent.Z - FixedQ4816.Abs(value: first.Z));

                side += FixedQ4816.Min(x: xGap, y: zGap);
                sideNormal = ((xGap <= zGap)
                    ? (FixedVector3.UnitX * FixedQ4816.CopySign(value: FixedQ4816.One, sign: first.X))
                    : (FixedVector3.UnitZ * FixedQ4816.CopySign(value: FixedQ4816.One, sign: first.Z)));
            }
            if ((side <= FixedQ4816.Zero) || (cap <= FixedQ4816.Zero)) {
                push = default;
                return false;
            }
            var normal = ((cap <= side) ? (FixedVector3.UnitY * FixedQ4816.CopySign(value: FixedQ4816.One, sign: first.Y))
                : sideNormal);

            push = new FixedContactPush(Normal: rotation.Rotate(vector: normal), Penetration: FixedQ4816.Min(x: side, y: cap));
            return true;
        }

        var nearest = Nearest(chamfer: chamfer, halfHeight: halfHeight, point: first, radius: cylinderRadius);

        if ((last != first) && (first.X == last.X) && (first.Z == last.Z)) {
            // A segment along the axis: the profile is symmetric about its equator and convex, so the segment's point
            // nearest it is the one nearest the equator.
            var middle = new FixedVector3(X: first.X,
                Y: FixedQ4816.Clamp(value: FixedQ4816.Zero,
                    minimum: FixedQ4816.Min(x: first.Y, y: last.Y),
                    maximum: FixedQ4816.Max(x: first.Y, y: last.Y)), Z: first.Z);

            nearest = Nearest(chamfer: chamfer, halfHeight: halfHeight, point: middle, radius: cylinderRadius);
        } else if (last != first) {
            var endpoint = Nearest(chamfer: chamfer, halfHeight: halfHeight, point: last, radius: cylinderRadius);

            if (endpoint.Distance < nearest.Distance) { nearest = endpoint; }
            // Distance to a convex solid along a segment is convex, so its least lies where the line search narrows to;
            // the objective keeps the nearest answer it reads, the ends' included.
            var along = new SegmentDistance(chamfer: chamfer, first: first, halfHeight: halfHeight, last: last, nearest: nearest, radius: cylinderRadius);

            _ = FixedLineSearch.Minimize(high: FixedQ4816.One, low: FixedQ4816.Zero, objective: ref along);
            nearest = along.Nearest;
        }
        if (nearest.Distance >= radius) {
            push = default;
            return false;
        }
        push = new FixedContactPush(Normal: rotation.Rotate(vector: nearest.Normal), Penetration: (radius - nearest.Distance),
            IsEdge: ((nearest.Normal.Y != FixedQ4816.Zero) && ((nearest.Normal.X != FixedQ4816.Zero) || (nearest.Normal.Z != FixedQ4816.Zero))));
        return true;
    }
}
