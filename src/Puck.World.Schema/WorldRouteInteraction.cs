using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>Input edges and selection order for a route target. An omitted interaction leaves route composition to
/// commands. Engaging targets are ranked by priority, then distance, then tie priority.</summary>
/// <param name="Enter">Channel whose rising edge composes the route.</param>
/// <param name="Leave">Channel whose rising edge releases the route.</param>
/// <param name="Exclusive">Whether to drop the operator's own-body route while composing.</param>
/// <param name="Priority">Larger values win before comparing distances.</param>
/// <param name="TiePriority">Larger values win when priorities and distances match.</param>
public sealed record WorldRouteInteraction(
    [property: DocumentText("a logical input channel")] string? Enter = null,
    [property: DocumentText("a logical input channel")] string? Leave = null,
    bool Exclusive = false,
    int Priority = 0,
    int TiePriority = 0
);

/// <summary>Measures distance for route admission in three dimensions or in a bounded slab.</summary>
/// <param name="Axis">The slab normal. A missing normal measures spherical distance. In slab mode, radius bounds
/// both the perpendicular distance from the plane and the distance projected onto it.</param>
/// <param name="HalfDepth">Optional slab half-depth in world units. Omission uses the reach.</param>
public sealed record WorldRouteDistance(DocumentVector3? Axis = null, float? HalfDepth = null) {
    /// <summary>Measures the squared distance used to rank targets and checks it against the reach.</summary>
    /// <param name="offset">The offset from the target to the operator.</param>
    /// <param name="radius">The reach in world units.</param>
    /// <param name="metric">The optional slab declaration.</param>
    /// <param name="distance">The squared distance in the selected metric.</param>
    /// <returns>Whether the offset is inside the reach.</returns>
    public static bool Within(FixedVector3 offset, FixedQ4816 radius, WorldRouteDistance? metric, out FixedQ4816 distance) {
        if (metric?.Axis is { } axis) {
            var normal = FixedVector3.FromVector3(value: axis).Normalize();
            var height = FixedVector3.Dot(left: offset, right: normal);
            distance = (offset - (normal * height)).LengthSquared;

            var depth = metric.HalfDepth is { } authored ? FixedQ4816.FromDouble(value: authored) : radius;
            return FixedQ4816.Abs(value: height) <= depth && distance <= radius * radius;
        }

        distance = offset.LengthSquared;
        return distance <= radius * radius;
    }
}
