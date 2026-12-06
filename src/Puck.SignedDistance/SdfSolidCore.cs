using System.Numerics;

namespace Puck.SignedDistance;

/// <summary>
/// A ball certified wholly inside a solid, which hides from a viewpoint outside it everything that lies behind it. The
/// rays from a point that meet the ball form a cone, and each of them enters the ball no farther along the cone's axis
/// than the plane through the ball's circle of tangency, so a point of the cone past that plane lies behind the ball or
/// inside it. A convex set, such as a box, whose every corner lies in the cone and past that plane is hidden whole.
/// Unlike an <see cref="SdfOccluder"/>, which stands in for a creation about as far outside its surface as inside it to
/// darken light, a core lies inside the surface everywhere, so what it hides is hidden.
/// </summary>
/// <param name="Center">The ball's center, in world space.</param>
/// <param name="Radius">The ball's radius, in metres, positive.</param>
public readonly record struct SdfSolidCore(Vector3 Center, float Radius) {
    /// <summary>Returns whether the ball hides a world-axis box from a viewpoint, and how far the viewpoint may move before
    /// it might not.</summary>
    /// <param name="eye">The viewpoint.</param>
    /// <param name="center">The box's center.</param>
    /// <param name="half">The box's half extents, none negative.</param>
    /// <param name="slack">The distance, in metres, the viewpoint may move with the box still hidden, when it is hidden;
    /// zero otherwise.</param>
    /// <returns><see langword="true"/> when every corner of the box lies in the ball's shadow from the viewpoint; never for
    /// a viewpoint at or inside the ball.</returns>
    public bool Hides(Vector3 eye, Vector3 center, Vector3 half, out float slack) {
        slack = 0f;

        var toCenter = (Center - eye);
        var distanceSquared = toCenter.LengthSquared();
        var radiusSquared = (Radius * Radius);

        if (!(Radius > 0f) || !(distanceSquared > radiusSquared)) { return false; }

        var distance = MathF.Sqrt(x: distanceSquared);
        var axis = (toCenter / distance);
        // The cosine of the cone's half-angle, and the tangency plane's distance along the axis.
        var cosine = (MathF.Sqrt(x: (distanceSquared - radiusSquared)) / distance);
        var plane = ((distanceSquared - radiusSquared) / distance);
        var least = float.PositiveInfinity;
        var reach = 0f;

        for (var corner = 0; (corner < 8); corner++) {
            var point = new Vector3(
                x: (center.X + ((((corner & 1) == 0) ? -1f : 1f) * half.X)),
                y: (center.Y + ((((corner & 2) == 0) ? -1f : 1f) * half.Y)),
                z: (center.Z + ((((corner & 4) == 0) ? -1f : 1f) * half.Z))
            );
            var ray = (point - eye);
            var length = ray.Length();
            var along = Vector3.Dot(vector1: ray, vector2: axis);
            var clear = MathF.Min(x: (along - (length * cosine)), y: (along - plane));

            if (!(clear > 0f)) { return false; }
            least = MathF.Min(x: least, y: clear);
            reach = MathF.Max(x: reach, y: length);
        }

        // How fast a move of the viewpoint can spend a corner's margin, a metre at a time: the corner's own reach along
        // the axis (one), the axis turning toward the moved viewpoint (the corner's reach over the ball's distance), the
        // corner's distance (one) against the cone's cosine, which the ball's distance moves by its radius squared over
        // the distance cubed and the cosine, and the tangency plane, which it moves by at most two.
        var rate = ((((1f + (reach / distance)) + 1f) + ((reach * radiusSquared) / ((distanceSquared * distance) * MathF.Max(x: cosine, y: 1e-3f)))) + 2f);

        slack = (least / rate);
        return true;
    }
}
