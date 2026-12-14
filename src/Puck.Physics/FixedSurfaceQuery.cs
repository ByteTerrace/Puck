using Puck.Maths;

namespace Puck.Physics;

/// <summary>Which of <see cref="FixedSurfaceQuery"/>'s two collider spans supplied a candidate — the same
/// static/dynamic split <see cref="FixedStaticContactSolver.Resolve"/> takes as a compiled set and a per-tick span, so a
/// caller holding colliders it compiled once beside ones it rebuilds per tick reads back which one answered.</summary>
public enum FixedSurfaceColliderSource : byte {
    /// <summary>The first span (<c>colliders</c>) — compiled once.</summary>
    Static,
    /// <summary>The second span (<c>dynamicColliders</c>) — recomputed by the caller every tick.</summary>
    Dynamic,
}
/// <summary>One surface-attach candidate: the nearest analytic surface point within the caller's reach, its
/// outward unit normal there, which collider owns it, and the probe's distance to it.</summary>
/// <param name="Point">The nearest point on the owning collider's surface.</param>
/// <param name="Normal">The unit outward surface normal at <paramref name="Point"/> (see
/// <see cref="FixedSurfaceQuery"/> for the per-primitive exactness this carries).</param>
/// <param name="Distance">The non-negative Euclidean distance from the probe (or, for
/// <see cref="FixedSurfaceQuery.TryNearestDirected"/>, the ray origin) to <paramref name="Point"/>.</param>
/// <param name="Source">Which span <paramref name="ColliderIndex"/> indexes into.</param>
/// <param name="ColliderIndex">The candidate's index within its <paramref name="Source"/> span — half of the
/// deterministic tie-break identity two equidistant (or, for the directed query, equally-scored) colliders are
/// resolved by; see <see cref="FixedSurfaceQuery"/>.</param>
public readonly record struct FixedSurfaceAttachCandidate(
    FixedVector3 Point,
    FixedVector3 Normal,
    FixedQ4816 Distance,
    FixedSurfaceColliderSource Source,
    int ColliderIndex
);
/// <summary>
/// The nearest-surface-point primitive surface holds (attach/conform) and grappling (tether anchor selection)
/// both resolve against — one deterministic query over the same analytic collider vocabulary
/// <see cref="FixedStaticContactSolver"/> depenetrates a body out of: <see cref="FixedStaticColliderKind.Sphere"/>,
/// <see cref="FixedStaticColliderKind.AxisAlignedBox"/>, <see cref="FixedStaticColliderKind.OrientedBox"/>,
/// <see cref="FixedStaticColliderKind.RoundedBox"/>, <see cref="FixedStaticColliderKind.ChamferedBox"/>,
/// <see cref="FixedStaticColliderKind.Superellipsoid"/>, <see cref="FixedStaticColliderKind.Cylinder"/>,
/// <see cref="FixedStaticColliderKind.HalfSpace"/>, and <see cref="FixedStaticColliderKind.Field"/> (the certified
/// surface solve's projection, <see cref="FixedFieldColliderContact.TryNearest"/>; a field whose solve reaches no
/// surface from the probe offers no candidate). A
/// later slice reads a candidate's <see cref="FixedSurfaceAttachCandidate.Point"/> as the anchor and
/// <see cref="FixedSurfaceAttachCandidate.Normal"/> as the surface-tangent-plane basis; nothing here decides grip,
/// rope length, or reach — every distance and angle is caller-supplied, never a constant baked in.
/// </summary>
/// <remarks>
/// <para><b>Exactness per collider kind.</b> An axis-aligned box's nearest point is an exact componentwise clamp — pure add/sub/
/// compare, no rounding at all — for every face, edge, and corner case. Its normal is exact too on a face (the
/// probe is outside on exactly one axis, so the normal is that axis's unit vector by construction); on an edge or
/// corner (outside on two or three axes) the normal is <see cref="FixedVector3.Normalize"/>'s correctly-rounded
/// unit direction — the nearest representable Q16 vector to the true direction, each component within one
/// <see cref="FixedQ4816.Epsilon"/>, deterministic and bit-identical for the same input (see
/// <see cref="FixedVector3.Normalize"/>'s own remarks and the single corrective increment
/// <c>FixedVectorMath.RootOfSquaredSum</c>/<c>TryNormalizeWithMagnitude</c> apply to an exact integer square root —
/// not an unbounded iteration). A half-space's point and normal are exact by construction: the normal is the
/// collider's own already-unit <see cref="FixedStaticCollider.Extent"/> (never recomputed), and the point is one
/// projection — a dot product and one scaled subtract, each rounding once the way every <see cref="FixedQ4816"/>
/// operation does. A sphere's point and normal use the same correctly-rounded <see cref="FixedVector3.Normalize"/>
/// as a box's edge/corner case, so it carries the same one-<see cref="FixedQ4816.Epsilon"/>-per-component bound; a
/// probe exactly at a sphere's center has no defined gradient, so that degenerate case reports <c>+Y</c> rather
/// than an arbitrary or discontinuous direction. An oriented box runs the axis-aligned query in its own frame and
/// turns the point and normal back, so each carries one more rounding per rotation.</para>
/// <para><b>Tie-breaking.</b> <see cref="TryNearest"/> ranks candidates by ascending <c>Distance</c>; ties (and,
/// for <see cref="TryNearestDirected"/>, ties on its two-key score — see that method) fall back to a total order
/// over <c>(Source, ColliderIndex)</c>: <see cref="FixedSurfaceColliderSource.Static"/> before
/// <see cref="FixedSurfaceColliderSource.Dynamic"/>, then ascending index within that span. The rule depends on
/// nothing but the two spans' own contents and order, so the same two spans — rebuilt from the same colliders in
/// the same order any number of times, in any order relative to each other — always resolve the same winner.</para>
/// <para><b>Reach.</b> A candidate exactly at the caller's reach bound is included: <c>Distance &lt;= reach</c>, a
/// closed interval, not <c>&lt;</c>.</para>
/// <para>Zero allocation: every method walks the caller's own spans, updating one by-value running best, and retains
/// no reference into them; a cast whose bounds cull keeps more colliders than fit on the stack rents its list from the
/// shared array pool.</para>
/// </remarks>
public static class FixedSurfaceQuery {
    /// <summary>Casts to the first field surface and samples its outward normal in open space just before the hit.
    /// A consumer that places persistent geometry requires an exact surface proof; an obstruction consumer may
    /// retain the query's conservative non-convergence result.</summary>
    /// <param name="query">The directed surface provider.</param>
    /// <param name="field">The same geometry's gradient provider.</param>
    /// <param name="origin">Ray origin in world units.</param>
    /// <param name="direction">Ray direction.</param>
    /// <param name="reach">Maximum ray length.</param>
    /// <param name="normalBackoff">Distance back along the ray for the normal sample.</param>
    /// <param name="candidate">The surface and source identity.</param>
    /// <param name="sampledNormal">Whether this call queried the field gradient.</param>
    /// <param name="requireExact">Reject an unproven conservative obstruction.</param>
    /// <returns>Whether the query and nonzero normal both succeeded.</returns>
    public static bool TryRaycast(IWorldQuery query, IFieldEvaluator field, in FixedVector3 origin,
        in FixedVector3 direction, FixedQ4816 reach, FixedQ4816 normalBackoff,
        out FixedSurfaceAttachCandidate candidate, out bool sampledNormal, bool requireExact = false) {
        candidate = default;
        sampledNormal = false;
        if (!query.Raycast(FixedPosition.FromLocal(origin), direction, reach, out var hit) ||
            (requireExact && hit.Confidence != WorldQueryConfidence.Exact)) { return false; }
        sampledNormal = true;
        if (!field.TryFieldGradient(FixedPosition.FromLocal(hit.Point.Local - direction.Normalize() * normalBackoff),
            out var normal) || normal == FixedVector3.Zero) { return false; }
        candidate = new FixedSurfaceAttachCandidate(hit.Point.Local, normal, hit.Distance,
            FixedSurfaceColliderSource.Static, hit.Material);
        return true;
    }

    private static void ConsiderSpan(
        ReadOnlySpan<FixedStaticCollider> colliders,
        FixedSurfaceColliderSource source,
        FixedVector3 probe,
        FixedQ4816 reach,
        ref bool found,
        ref FixedSurfaceAttachCandidate best
    ) {
        for (var index = 0; (index < colliders.Length); index++) {
            if (!TryNearestOnCollider(
                collider: in colliders[index],
                normal: out var normal,
                point: out var point,
                probe: probe
            )) {
                continue;
            }

            var distance = (probe - point).Length;

            if (
                (distance <= reach) &&
                (!found || IsCloser(
                best: in best,
                distance: distance,
                index: index,
                source: source
            ))
            ) {
                found = true;
                best = new FixedSurfaceAttachCandidate(
                    ColliderIndex: index,
                    Distance: distance,
                    Normal: normal,
                    Point: point,
                    Source: source
                );
            }
        }
    }
    private static void ConsiderSetDirected(
        FixedStaticColliderSet colliders,
        FixedSurfaceColliderSource source,
        FixedVector3 origin,
        FixedVector3 unitDirection,
        FixedQ4816 maxDistance,
        FixedQ4816 cosineHalfAngle,
        ref bool found,
        ref FixedQ4816 bestCosine,
        ref FixedSurfaceAttachCandidate best
    ) {
        for (var index = 0; (index < colliders.Count); index++) {
            ConsiderDirectedCollider(
                best: ref best,
                bestCosine: ref bestCosine,
                collider: in colliders.ColliderAt(index: index),
                cosineHalfAngle: cosineHalfAngle,
                found: ref found,
                index: index,
                maxDistance: maxDistance,
                origin: origin,
                source: source,
                unitDirection: unitDirection
            );
        }
    }
    private static void ConsiderSpanDirected(
        ReadOnlySpan<FixedStaticCollider> colliders,
        FixedSurfaceColliderSource source,
        FixedVector3 origin,
        FixedVector3 unitDirection,
        FixedQ4816 maxDistance,
        FixedQ4816 cosineHalfAngle,
        ref bool found,
        ref FixedQ4816 bestCosine,
        ref FixedSurfaceAttachCandidate best
    ) {
        for (var index = 0; (index < colliders.Length); index++) {
            ConsiderDirectedCollider(
                best: ref best,
                bestCosine: ref bestCosine,
                collider: in colliders[index],
                cosineHalfAngle: cosineHalfAngle,
                found: ref found,
                index: index,
                maxDistance: maxDistance,
                origin: origin,
                source: source,
                unitDirection: unitDirection
            );
        }
    }
    private static void ConsiderDirectedCollider(
        in FixedStaticCollider collider,
        int index,
        FixedSurfaceColliderSource source,
        FixedVector3 origin,
        FixedVector3 unitDirection,
        FixedQ4816 maxDistance,
        FixedQ4816 cosineHalfAngle,
        ref bool found,
        ref FixedQ4816 bestCosine,
        ref FixedSurfaceAttachCandidate best
    ) {
        if (!TryNearestOnCollider(
            collider: in collider,
            normal: out var normal,
            point: out var point,
            probe: origin
        )) {
            return;
        }

        var delta = (point - origin);
        var distance = delta.Length;

        if (distance > maxDistance) {
            return;
        }

        // A candidate already at the origin has no defined bearing; it is maximally aligned (angle zero) rather
        // than excluded by the cone test or scored against an undefined direction.
        var cosine = ((distance == FixedQ4816.Zero)
            ? FixedQ4816.One
            : FixedVector3.Dot(
                left: delta.Normalize(),
                right: unitDirection
            )
        );

        if (
            (cosine >= cosineHalfAngle) &&
            (!found || IsBetterDirected(
            best: in best,
            bestCosine: bestCosine,
            cosine: cosine,
            distance: distance,
            index: index,
            source: source
        ))
        ) {
            found = true;
            bestCosine = cosine;
            best = new FixedSurfaceAttachCandidate(
                ColliderIndex: index,
                Distance: distance,
                Normal: normal,
                Point: point,
                Source: source
            );
        }
    }
    private static bool IsBetterDirected(FixedQ4816 cosine, FixedQ4816 distance, FixedSurfaceColliderSource source, int index, FixedQ4816 bestCosine, in FixedSurfaceAttachCandidate best) {
        // Angular deviation is the primary key: a larger cosine is a smaller angle, so a strictly larger cosine
        // always wins regardless of distance. Distance is the secondary key, then the same (Source, ColliderIndex)
        // total order TryNearest uses.
        if (cosine != bestCosine) {
            return (cosine > bestCosine);
        }
        if (distance != best.Distance) {
            return (distance < best.Distance);
        }
        if (source != best.Source) {
            return (source < best.Source);
        }

        return (index < best.ColliderIndex);
    }
    private static bool IsCloser(FixedQ4816 distance, FixedSurfaceColliderSource source, int index, in FixedSurfaceAttachCandidate best) {
        if (distance != best.Distance) {
            return (distance < best.Distance);
        }
        if (source != best.Source) {
            return (source < best.Source);
        }

        return (index < best.ColliderIndex);
    }
    // Exact for every face, edge, and corner: a componentwise clamp always lands `clamped` on the box's boundary
    // whenever the probe is outside on at least one axis (the interior case below is the only one where clamping
    // alone is not enough, because clamping a point already inside the range changes nothing). The normal is exact
    // on a face (delta nonzero on exactly one axis) and Normalize()-correct on an edge/corner (delta nonzero on two
    // or three) — see the type's remarks.
    // Sharp and rounded boxes share their core's nearest feature and exit-face tie order. An axis-aligned box's
    // frame is an exact translation, so the core's point and face normal stay exact (the type's remarks).
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnBox(in FixedOrientedBox box, FixedVector3 probe) {
        var nearest = FixedRoundedBoxContact.Nearest(halfExtents: box.HalfExtents, point: box.ToLocal(point: probe));

        return (Point: box.ToWorld(local: nearest.Point), Normal: box.ToWorldOffset(local: nearest.Normal));
    }

    // A collider's nearest surface point and its outward normal; false only for a field whose surface solve reaches no
    // surface from the probe, which offers no point at all rather than the probe itself.
    internal static bool TryNearestOnCollider(in FixedStaticCollider collider, FixedVector3 probe, out FixedVector3 point, out FixedVector3 normal) {
        if (collider.Kind == FixedStaticColliderKind.Field) {
            return FixedFieldColliderContact.TryNearest(collider: in collider, normal: out normal, point: out point, probe: probe);
        }

        (point, normal) = NearestOnAnalytic(collider: in collider, probe: probe);
        return true;
    }
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnAnalytic(in FixedStaticCollider collider, FixedVector3 probe) => collider.Kind switch {
        FixedStaticColliderKind.ChamferedBox or FixedStaticColliderKind.Superellipsoid => FixedConvexContact.Nearest(collider: in collider, probe: probe),
        FixedStaticColliderKind.RoundedBox => NearestOnRoundedBox(collider: in collider, probe: probe),
        FixedStaticColliderKind.Cylinder => NearestOnCylinder(collider: in collider, probe: probe),
        FixedStaticColliderKind.Sphere => NearestOnSphere(
        center: collider.Center,
        probe: probe,
        radius: collider.Extent.X
    ),
        FixedStaticColliderKind.AxisAlignedBox => NearestOnBox(
        box: FixedOrientedBox.AxisAligned(
            center: collider.Center,
            halfExtents: collider.Extent
        ),
        probe: probe
    ),
        FixedStaticColliderKind.OrientedBox => NearestOnOrientedBox(
        center: collider.Center,
        halfExtents: collider.Extent,
        probe: probe,
        rotation: collider.Rotation
    ),
        FixedStaticColliderKind.HalfSpace => NearestOnHalfSpace(
        boundaryPoint: collider.Center,
        normal: collider.Extent,
        probe: probe
    ),
        _ => throw new InvalidOperationException(message: $"Unknown collider kind {collider.Kind}."),
    };

    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnRoundedBox(in FixedStaticCollider collider, FixedVector3 probe) {
        var nearest = FixedRoundedBoxContact.Nearest(point: collider.Rotation.RotateInverse(vector: (probe - collider.Center)),
            halfExtents: collider.Extent);

        return ((collider.Center + collider.Rotation.Rotate(vector: (nearest.Point + (nearest.Normal * collider.Radius)))),
            collider.Rotation.Rotate(vector: nearest.Normal));
    }
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnCylinder(in FixedStaticCollider collider, FixedVector3 probe) {
        var nearest = FixedCylinderContact.Nearest(cylinder: in collider, point: collider.Rotation.RotateInverse(vector: (probe - collider.Center)));

        return ((collider.Center + collider.Rotation.Rotate(vector: nearest.Point)), collider.Rotation.Rotate(vector: nearest.Normal));
    }
    // The frame change is the unit rotation's own fused kernel, one rounding per component, rather than the box's
    // three axis projections: the query then runs on the axis-aligned box at the origin, exactly.
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnOrientedBox(FixedVector3 center, FixedVector3 halfExtents, FixedQuaternion rotation, FixedVector3 probe) {
        var (point, normal) = NearestOnBox(
            box: FixedOrientedBox.AxisAligned(
                center: FixedVector3.Zero,
                halfExtents: halfExtents
            ),
            probe: rotation.RotateInverse(vector: (probe - center))
        );

        return (Point: (center + rotation.Rotate(vector: point)), Normal: rotation.Rotate(vector: normal));
    }
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnHalfSpace(FixedVector3 boundaryPoint, FixedVector3 normal, FixedVector3 probe) {
        // A plane projection: the probe's offset from the boundary point rejected from the normal, the same
        // single-rounded dot/multiply/subtract every other fixed-point vector operation already carries.
        return (Point: (boundaryPoint + (probe - boundaryPoint).RejectFrom(unitAxis: normal)), Normal: normal);
    }
    private static (FixedVector3 Point, FixedVector3 Normal) NearestOnSphere(FixedVector3 center, FixedQ4816 radius, FixedVector3 probe) {
        var delta = (probe - center);
        var normal = delta.Normalize();

        // The center itself has no defined gradient; report the canonical up rather than an arbitrary or
        // discontinuous direction (see the type's remarks).
        if (normal == FixedVector3.Zero) {
            normal = FixedVector3.UnitY;
        }

        return (Point: (center + (normal * radius)), Normal: normal);
    }

    /// <summary>Finds the nearest analytic surface point to a probe within a caller-supplied reach — the surface-
    /// attach query a surface hold resolves an anchor against.</summary>
    /// <param name="colliders">The colliders compiled once (<see cref="FixedSurfaceColliderSource.Static"/>).</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick
    /// (<see cref="FixedSurfaceColliderSource.Dynamic"/>), or empty.</param>
    /// <param name="probe">The world-space point to search from — a hand, a tether muzzle, a foot.</param>
    /// <param name="reach">The non-negative maximum distance a result may sit from <paramref name="probe"/>; a
    /// result exactly at <paramref name="reach"/> is included. Always caller-supplied — never a constant here.</param>
    /// <param name="candidate">The nearest surface point within reach, or <see langword="default"/> when none
    /// exists.</param>
    /// <returns><see langword="true"/> when a collider surface lies within <paramref name="reach"/> of
    /// <paramref name="probe"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="reach"/> is negative.</exception>
    public static bool TryNearest(
        ReadOnlySpan<FixedStaticCollider> colliders,
        ReadOnlySpan<FixedStaticCollider> dynamicColliders,
        in FixedVector3 probe,
        FixedQ4816 reach,
        out FixedSurfaceAttachCandidate candidate
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(
            paramName: nameof(reach),
            value: reach.Value
        );

        var found = false;

        candidate = default;

        ConsiderSpan(
            best: ref candidate,
            colliders: colliders,
            found: ref found,
            probe: probe,
            reach: reach,
            source: FixedSurfaceColliderSource.Static
        );
        ConsiderSpan(
            best: ref candidate,
            colliders: dynamicColliders,
            found: ref found,
            probe: probe,
            reach: reach,
            source: FixedSurfaceColliderSource.Dynamic
        );

        return found;
    }
    // How near a cast's ray must stand to a surface to have met it, and how many steps it takes to get there. A step
    // covers the whole free distance, so a ray meeting a face at thirty degrees or steeper halves its gap each step
    // and arrives well inside the count; a ray that only grazes a face runs out of steps and reports no hit.
    private static readonly FixedQ4816 CastTolerance = FixedQ4816.FromRawBits(value: (1L << 6));
    private const int CastSteps = 32;
    // The most colliders a cast keeps on the stack; a cast whose bounds cull keeps more rents its list.
    private const int CastStackColliders = 32;

    // One analytic collider a cast's bounds cull kept, and the distance it measured at its latest evaluation.
    private struct CastCollider {
        public int Index;
        public FixedSurfaceColliderSource Source;
        // Whether the collider's nearest distance is the true Euclidean distance, which moves no faster than the probe:
        // an analytic solid whose nearest point is exact. An iterative convex nearest is not.
        public bool Lipschitz;
        public bool Measured;
        public FixedQ4816 Distance;
        public FixedQ4816 MeasuredAt;
    }

    // How a cast's trace over its analytic colliders ended.
    private enum TraceOutcome : byte {
        // The ray met no analytic surface within its limit.
        Clear,
        // The ray met an analytic surface facing it.
        Hit,
        // The ray met a surface facing along it: it started inside a solid or grazed out of one, and meets none.
        Refused,
    }

    /// <summary>Returns the world box a cast's ray can meet a surface within: the segment from
    /// <paramref name="origin"/> along the unit direction for <paramref name="maxDistance"/>, grown by the distance at
    /// which the ray counts as standing on a surface. A collider whose bounds miss the box can neither stop the ray nor
    /// be the surface it reports.</summary>
    /// <param name="origin">The world-space ray origin.</param>
    /// <param name="direction">The ray direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative length of the ray.</param>
    /// <returns>The box.</returns>
    public static FixedAabb CastReach(in FixedVector3 origin, in FixedVector3 direction, FixedQ4816 maxDistance) =>
        FixedAabb.Empty.Enclose(point: origin).Enclose(point: (origin + (direction.Normalize() * maxDistance))).Grow(margin: CastTolerance);

    /// <summary>Casts a ray to the first surface it meets. Only the colliders whose bounds meet <see cref="CastReach"/>
    /// take part: the static ones <paramref name="candidates"/> lists (every one whose bounds meet the box when it is
    /// inactive), then the dynamic ones. A field collider is cast at directly
    /// (<see cref="FixedFieldColliderContact.Cast"/>): its box bounds prove a segment clear without a read, and otherwise
    /// its crossing search walks the ray by the field's Lipschitz step. The analytic colliders are sphere-traced: the
    /// nearest surface's distance from a point on the ray is how far the ray is free of every one of them, so the ray
    /// advances by it until it stands on a surface or reaches the nearer of its length and the nearest field crossing.
    /// The trace starts where the ray first comes within the hit tolerance of a kept collider's box
    /// (<see cref="FixedAabb.ClearFraction"/>, which also drops a collider the segment never nears), and a step skips an
    /// exact-distance collider while its last distance less the ray's travel since stays further than the nearest found
    /// this step by more than the hit tolerance: a distance changes no faster than the probe moves, and its rounding
    /// never reaches the tolerance, so each step finds the nearest surface the whole kept set would. The directed probe
    /// a surface hold takes and tracks a face with.</summary>
    /// <param name="colliders">The colliders compiled once (<see cref="FixedSurfaceColliderSource.Static"/>).</param>
    /// <param name="candidates">The static colliders the bounds cull keeps for <see cref="CastReach"/>: a grid's
    /// candidates for that region (<see cref="FixedColliderGrid.Candidates"/>), or the default value, which tests every
    /// static collider's bounds.</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick
    /// (<see cref="FixedSurfaceColliderSource.Dynamic"/>).</param>
    /// <param name="origin">The world-space ray origin, in open space.</param>
    /// <param name="direction">The ray direction; need not be pre-normalized.</param>
    /// <param name="maxDistance">The non-negative length of the ray.</param>
    /// <param name="candidate">The surface point the ray meets, its outward normal and its distance along the ray, or
    /// <see langword="default"/> when the ray meets none. Its index is the collider's own in its span.</param>
    /// <param name="dynamicCandidates">The per-tick colliders the cast may meet (<see cref="FixedStaticColliderSet.Candidates"/>
    /// for <see cref="CastReach"/>), or the default value, which tests every per-tick collider's bounds.</param>
    /// <returns><see langword="true"/> when the ray meets a surface facing it within <paramref name="maxDistance"/>.
    /// A ray that grazes a face without closing on it, or that starts inside a collider, meets none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="colliders"/> or <paramref name="dynamicColliders"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> is negative.</exception>
    public static bool TryCast(
        FixedStaticColliderSet colliders,
        FixedColliderCandidates candidates,
        FixedStaticColliderSet dynamicColliders,
        in FixedVector3 origin,
        in FixedVector3 direction,
        FixedQ4816 maxDistance,
        out FixedSurfaceAttachCandidate candidate,
        FixedColliderCandidates dynamicCandidates = default
    ) {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        ArgumentNullException.ThrowIfNull(argument: dynamicColliders);
        ArgumentOutOfRangeException.ThrowIfNegative(
            paramName: nameof(maxDistance),
            value: maxDistance.Value
        );

        candidate = default;

        var unitDirection = direction.Normalize();

        if (unitDirection == FixedVector3.Zero) {
            return false;
        }

        var cast = new CastGather(origin: origin, unitDirection: unitDirection, maxDistance: maxDistance);
        var capacity = ((candidates.IsActive ? candidates.Indices.Length : colliders.Count) +
            (dynamicCandidates.IsActive ? dynamicCandidates.Indices.Length : dynamicColliders.Count));
        CastCollider[]? rented = null;
        var kept = ((capacity <= CastStackColliders)
            ? stackalloc CastCollider[CastStackColliders]
            : (rented = System.Buffers.ArrayPool<CastCollider>.Shared.Rent(minimumLength: capacity)).AsSpan());

        try {
            var reach = (candidates.IsActive ? candidates.Region : CastReach(direction: in unitDirection, maxDistance: maxDistance, origin: in origin));

            if (!colliders.HasOverrides) {
                if (candidates.IsActive) {
                    foreach (var index in candidates.Indices) {
                        cast.Consider(box: in colliders.Boxes[index], collider: in colliders.Colliders[index], index: index, kept: kept, source: FixedSurfaceColliderSource.Static);
                    }
                } else {
                    cast.ConsiderWithin(boxes: colliders.Boxes, colliders: colliders.Colliders, kept: kept, reach: in reach, source: FixedSurfaceColliderSource.Static);
                }
            } else {
                if (candidates.IsActive) {
                    foreach (var index in candidates.Indices) {
                        cast.Consider(box: in colliders.BoxAt(index: index), collider: in colliders.ColliderAt(index: index), index: index, kept: kept, source: FixedSurfaceColliderSource.Static);
                    }
                } else {
                    cast.ConsiderWithin(set: colliders, kept: kept, reach: in reach, source: FixedSurfaceColliderSource.Static);
                }
            }
            if (!dynamicColliders.HasOverrides) {
                if (dynamicCandidates.IsActive) {
                    foreach (var index in dynamicCandidates.Indices) {
                        cast.Consider(box: in dynamicColliders.Boxes[index], collider: in dynamicColliders.Colliders[index], index: index, kept: kept, source: FixedSurfaceColliderSource.Dynamic);
                    }
                } else {
                    cast.ConsiderWithin(boxes: dynamicColliders.Boxes, colliders: dynamicColliders.Colliders, kept: kept, reach: in reach, source: FixedSurfaceColliderSource.Dynamic);
                }
            } else {
                if (dynamicCandidates.IsActive) {
                    foreach (var index in dynamicCandidates.Indices) {
                        cast.Consider(box: in dynamicColliders.BoxAt(index: index), collider: in dynamicColliders.ColliderAt(index: index), index: index, kept: kept, source: FixedSurfaceColliderSource.Dynamic);
                    }
                } else {
                    cast.ConsiderWithin(set: dynamicColliders, kept: kept, reach: in reach, source: FixedSurfaceColliderSource.Dynamic);
                }
            }
            if (cast.Inside) {
                return false;
            }

            var traced = (((cast.Count == 0) || (cast.Start >= cast.Limit))
                ? TraceOutcome.Clear
                : ((!colliders.HasOverrides && !dynamicColliders.HasOverrides)
                    ? Trace(candidate: out candidate, colliders: colliders.Colliders, dynamicColliders: dynamicColliders.Colliders, kept: kept[..cast.Count],
                        maxDistance: cast.Limit, origin: in origin, start: cast.Start, unitDirection: in unitDirection, queries: ref cast.Queries)
                    : TraceSets(candidate: out candidate, colliders: colliders, dynamicColliders: dynamicColliders, kept: kept[..cast.Count],
                        maxDistance: cast.Limit, origin: in origin, start: cast.Start, unitDirection: in unitDirection, queries: ref cast.Queries)));

            if (traced == TraceOutcome.Refused) {
                candidate = default;
                return false;
            }
            if (cast.FieldHit && ((traced == TraceOutcome.Clear) ||
                IsCloser(best: in candidate, distance: cast.Field.Distance, index: cast.Field.ColliderIndex, source: cast.Field.Source))) {
                if (FixedVector3.Dot(left: cast.Field.Normal, right: unitDirection) >= FixedQ4816.Zero) {
                    candidate = default;
                    return false;
                }
                candidate = cast.Field;
                return true;
            }
            return (traced == TraceOutcome.Hit);
        } finally {
            FixedStaticContactWork.Process.CountCast(queries: cast.Queries);
            if (rented is not null) { System.Buffers.ArrayPool<CastCollider>.Shared.Return(array: rented); }
        }
    }

    // A cast's gathering pass over the colliders its bounds cull kept: each field collider cast at directly, each
    // analytic one kept for the trace with where the ray first nears its box.
    private struct CastGather {
        private readonly FixedVector3 m_origin;
        private readonly FixedVector3 m_unitDirection;
        private readonly FixedQ4816 m_maxDistance;
        private readonly FixedAabb m_originBox;
        private readonly FixedVector3 m_move;

        public int Count;
        public int Queries;
        // Whether a field collider holds the origin inside its solid.
        public bool Inside;
        // The nearest field crossing, and the ray's length short of it the trace searches.
        public bool FieldHit;
        public FixedSurfaceAttachCandidate Field;
        public FixedQ4816 Limit;
        // The least distance along the ray at which it comes within the hit tolerance of a kept analytic collider's box.
        public FixedQ4816 Start;

        public CastGather(FixedVector3 origin, FixedVector3 unitDirection, FixedQ4816 maxDistance) {
            m_origin = origin;
            m_unitDirection = unitDirection;
            m_maxDistance = maxDistance;
            m_originBox = FixedAabb.FromCenter(center: origin, extent: FixedVector3.Zero);
            m_move = (unitDirection * maxDistance);
            Limit = maxDistance;
            Start = maxDistance;
        }

        public void ConsiderWithin(ReadOnlySpan<FixedStaticCollider> colliders, ReadOnlySpan<FixedAabb> boxes, in FixedAabb reach, FixedSurfaceColliderSource source, Span<CastCollider> kept) {
            for (var index = 0; (index < colliders.Length); index++) {
                if (boxes[index].Intersects(other: in reach)) { Consider(box: in boxes[index], collider: in colliders[index], index: index, kept: kept, source: source); }
            }
        }
        public void ConsiderWithin(FixedStaticColliderSet set, in FixedAabb reach, FixedSurfaceColliderSource source, Span<CastCollider> kept) {
            for (var index = 0; (index < set.Count); index++) {
                ref readonly var box = ref set.BoxAt(index: index);

                if (box.Intersects(other: in reach)) { Consider(box: in box, collider: in set.ColliderAt(index: index), index: index, kept: kept, source: source); }
            }
        }
        public void Consider(in FixedAabb box, in FixedStaticCollider collider, int index, FixedSurfaceColliderSource source, Span<CastCollider> kept) {
            if (Inside) {
                return;
            }
            if (collider.Kind == FixedStaticColliderKind.Field) {
                Queries++;
                switch (FixedFieldColliderContact.Cast(collider: in collider, distance: out var distance, maxDistance: Limit, normal: out var normal, origin: m_origin, unitDirection: m_unitDirection)) {
                    case FixedFieldCastOutcome.Inside:
                        Inside = true;
                        break;
                    case FixedFieldCastOutcome.Hit when (!FieldHit || IsCloser(best: in Field, distance: distance, index: index, source: source)):
                        FieldHit = true;
                        Field = new FixedSurfaceAttachCandidate(ColliderIndex: index, Distance: distance, Normal: normal, Point: (m_origin + (m_unitDirection * distance)), Source: source);
                        Limit = distance;
                        break;
                }
                return;
            }

            var entry = FixedAabb.ClearFraction(displacement: m_move, margin: CastTolerance, moving: in m_originBox, target: in box);

            if (entry >= FixedQ4816.One) {
                return;
            }
            Start = FixedQ4816.Min(x: Start, y: FixedQ4816.Max(x: FixedQ4816.Zero, y: ((entry * m_maxDistance) - FixedQ4816.Epsilon)));
            kept[Count++] = new CastCollider {
                Index = index,
                Source = source,
                Lipschitz = ((collider.Kind is FixedStaticColliderKind.Sphere or FixedStaticColliderKind.AxisAlignedBox or FixedStaticColliderKind.OrientedBox
                    or FixedStaticColliderKind.RoundedBox or FixedStaticColliderKind.Cylinder or FixedStaticColliderKind.HalfSpace) || collider.MeasuresDistance()),
            };
        }
    }
    // The sphere trace over the analytic colliders the bounds cull kept, from where the ray first nears one of their boxes
    // to the limit. Each step measures the previous step's nearest first, so the distance bound has the nearest found so
    // far to skip the rest against.
    private static TraceOutcome TraceSets(FixedStaticColliderSet colliders, FixedStaticColliderSet dynamicColliders, Span<CastCollider> kept,
        in FixedVector3 origin, in FixedVector3 unitDirection, FixedQ4816 start, FixedQ4816 maxDistance, ref int queries, out FixedSurfaceAttachCandidate candidate) {
        candidate = default;

        var travelled = FixedQ4816.Min(x: start, y: maxDistance);
        var previous = -1;

        for (var step = 0; (step < CastSteps); step++) {
            var point = (origin + (unitDirection * travelled));
            var remaining = (maxDistance - travelled);
            var found = false;
            var nearest = default(FixedSurfaceAttachCandidate);
            var nearestAt = -1;

            for (var visit = -1; (visit < kept.Length); visit++) {
                var at = ((visit < 0) ? previous : visit);

                if ((at < 0) || ((visit >= 0) && (at == previous))) { continue; }

                ref var entry = ref kept[at];

                if (entry.Lipschitz && entry.Measured &&
                    (((entry.Distance - (travelled - entry.MeasuredAt)) - CastTolerance) > (found ? nearest.Distance : remaining))) {
                    continue;
                }

                ref readonly var collider = ref ((entry.Source == FixedSurfaceColliderSource.Static) ? ref colliders.ColliderAt(index: entry.Index) : ref dynamicColliders.ColliderAt(index: entry.Index));

                queries++;
                if (!TryNearestOnCollider(collider: in collider, normal: out var normal, point: out var surface, probe: point)) {
                    continue;
                }

                var distance = (point - surface).Length;

                entry.Measured = true;
                entry.Distance = distance;
                entry.MeasuredAt = travelled;
                if ((distance <= remaining) && (!found || IsCloser(best: in nearest, distance: distance, index: entry.Index, source: entry.Source))) {
                    found = true;
                    nearestAt = at;
                    nearest = new FixedSurfaceAttachCandidate(
                        ColliderIndex: entry.Index,
                        Distance: distance,
                        Normal: normal,
                        Point: surface,
                        Source: entry.Source
                    );
                }
            }

            if (!found) {
                return TraceOutcome.Clear;
            }

            var crossed = ((step > 0) && (FixedVector3.Dot(
                left: (point - nearest.Point),
                right: nearest.Normal
            ) < FixedQ4816.Zero));

            if (crossed || (nearest.Distance <= CastTolerance)) {
                if (FixedVector3.Dot(
                    left: nearest.Normal,
                    right: unitDirection
                ) >= FixedQ4816.Zero) {
                    return TraceOutcome.Refused;
                }

                candidate = (nearest with { Distance = (travelled + nearest.Distance) });

                return TraceOutcome.Hit;
            }

            travelled += nearest.Distance;
            previous = nearestAt;
        }

        return TraceOutcome.Clear;
    }
    private static TraceOutcome Trace(ReadOnlySpan<FixedStaticCollider> colliders, ReadOnlySpan<FixedStaticCollider> dynamicColliders, Span<CastCollider> kept,
        in FixedVector3 origin, in FixedVector3 unitDirection, FixedQ4816 start, FixedQ4816 maxDistance, ref int queries, out FixedSurfaceAttachCandidate candidate) {
        candidate = default;

        var travelled = FixedQ4816.Min(x: start, y: maxDistance);
        var previous = -1;

        for (var step = 0; (step < CastSteps); step++) {
            var point = (origin + (unitDirection * travelled));
            var remaining = (maxDistance - travelled);
            var found = false;
            var nearest = default(FixedSurfaceAttachCandidate);
            var nearestAt = -1;

            for (var visit = -1; (visit < kept.Length); visit++) {
                var at = ((visit < 0) ? previous : visit);

                if ((at < 0) || ((visit >= 0) && (at == previous))) { continue; }

                ref var entry = ref kept[at];

                if (entry.Lipschitz && entry.Measured &&
                    (((entry.Distance - (travelled - entry.MeasuredAt)) - CastTolerance) > (found ? nearest.Distance : remaining))) {
                    continue;
                }

                ref readonly var collider = ref ((entry.Source == FixedSurfaceColliderSource.Static) ? ref colliders[entry.Index] : ref dynamicColliders[entry.Index]);

                queries++;
                if (!TryNearestOnCollider(collider: in collider, normal: out var normal, point: out var surface, probe: point)) {
                    continue;
                }

                var distance = (point - surface).Length;

                entry.Measured = true;
                entry.Distance = distance;
                entry.MeasuredAt = travelled;
                if ((distance <= remaining) && (!found || IsCloser(best: in nearest, distance: distance, index: entry.Index, source: entry.Source))) {
                    found = true;
                    nearestAt = at;
                    nearest = new FixedSurfaceAttachCandidate(
                        ColliderIndex: entry.Index,
                        Distance: distance,
                        Normal: normal,
                        Point: surface,
                        Source: entry.Source
                    );
                }
            }

            if (!found) {
                return TraceOutcome.Clear;
            }

            // A collider whose nearest point is not its true distance (an iterative convex nearest) can let a step carry
            // the ray through its surface. The ray is then behind the surface it reports, which is the surface it met.
            var crossed = ((step > 0) && (FixedVector3.Dot(
                left: (point - nearest.Point),
                right: nearest.Normal
            ) < FixedQ4816.Zero));

            if (crossed || (nearest.Distance <= CastTolerance)) {
                if (FixedVector3.Dot(
                    left: nearest.Normal,
                    right: unitDirection
                ) >= FixedQ4816.Zero) {
                    return TraceOutcome.Refused;
                }

                candidate = (nearest with { Distance = (travelled + nearest.Distance) });

                return TraceOutcome.Hit;
            }

            travelled += nearest.Distance;
            previous = nearestAt;
        }

        return TraceOutcome.Clear;
    }
    /// <summary>Finds the best tether anchor candidate along an aim direction against a collider set and per-tick colliders.</summary>
    public static bool TryNearestDirectedSet(
        FixedStaticColliderSet colliders,
        ReadOnlySpan<FixedStaticCollider> dynamicColliders,
        in FixedVector3 origin,
        in FixedVector3 direction,
        FixedQ4816 maxDistance,
        FixedQ4816 assistHalfAngle,
        out FixedSurfaceAttachCandidate candidate
    ) {
        ArgumentNullException.ThrowIfNull(argument: colliders);
        if (!colliders.HasOverrides) {
            return TryNearestDirected(colliders: colliders.Colliders, dynamicColliders: dynamicColliders, origin: in origin,
                direction: in direction, maxDistance: maxDistance, assistHalfAngle: assistHalfAngle, candidate: out candidate);
        }
        ArgumentOutOfRangeException.ThrowIfNegative(paramName: nameof(maxDistance), value: maxDistance.Value);
        ArgumentOutOfRangeException.ThrowIfNegative(paramName: nameof(assistHalfAngle), value: assistHalfAngle.Value);

        var unitDirection = direction.Normalize();
        var cosineHalfAngle = FixedQ4816.Cos(angle: assistHalfAngle);
        var found = false;
        var bestCosine = FixedQ4816.Zero;

        candidate = default;
        ConsiderSetDirected(best: ref candidate, bestCosine: ref bestCosine, colliders: colliders, cosineHalfAngle: cosineHalfAngle,
            found: ref found, maxDistance: maxDistance, origin: origin, source: FixedSurfaceColliderSource.Static, unitDirection: unitDirection);
        ConsiderSpanDirected(best: ref candidate, bestCosine: ref bestCosine, colliders: dynamicColliders, cosineHalfAngle: cosineHalfAngle,
            found: ref found, maxDistance: maxDistance, origin: origin, source: FixedSurfaceColliderSource.Dynamic, unitDirection: unitDirection);
        return found;
    }
    /// <summary>Finds the best tether anchor candidate along an aim direction — a soft-lock cone rather than an
    /// exact ray cast: every collider's own <see cref="TryNearest"/> point to <paramref name="origin"/> is a
    /// candidate, filtered to <paramref name="maxDistance"/> and to within <paramref name="assistHalfAngle"/> of
    /// <paramref name="direction"/>, then ranked by angular deviation first and distance second (a candidate closer
    /// to <paramref name="origin"/> but farther off-axis loses to one farther away but better aligned).</summary>
    /// <param name="colliders">The colliders compiled once (<see cref="FixedSurfaceColliderSource.Static"/>).</param>
    /// <param name="dynamicColliders">The colliders the caller recomputes per tick
    /// (<see cref="FixedSurfaceColliderSource.Dynamic"/>), or empty.</param>
    /// <param name="origin">The world-space aim origin — a tether muzzle.</param>
    /// <param name="direction">The aim direction; need not be pre-normalized (renormalized once here, not
    /// per-candidate).</param>
    /// <param name="maxDistance">The non-negative maximum distance a candidate's surface point may sit from
    /// <paramref name="origin"/>; a candidate exactly at <paramref name="maxDistance"/> is included. Always
    /// caller-supplied.</param>
    /// <param name="assistHalfAngle">The non-negative half-angle, in radians, of the aim-assist cone around
    /// <paramref name="direction"/> a candidate's bearing must fall within. Always caller-supplied — a later slice
    /// derives it from a document field, never a constant here.</param>
    /// <param name="candidate">The best anchor candidate, or <see langword="default"/> when none qualifies.</param>
    /// <returns><see langword="true"/> when a qualifying candidate exists.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxDistance"/> or
    /// <paramref name="assistHalfAngle"/> is negative.</exception>
    public static bool TryNearestDirected(
        ReadOnlySpan<FixedStaticCollider> colliders,
        ReadOnlySpan<FixedStaticCollider> dynamicColliders,
        in FixedVector3 origin,
        in FixedVector3 direction,
        FixedQ4816 maxDistance,
        FixedQ4816 assistHalfAngle,
        out FixedSurfaceAttachCandidate candidate
    ) {
        ArgumentOutOfRangeException.ThrowIfNegative(
            paramName: nameof(maxDistance),
            value: maxDistance.Value
        );
        ArgumentOutOfRangeException.ThrowIfNegative(
            paramName: nameof(assistHalfAngle),
            value: assistHalfAngle.Value
        );

        var unitDirection = direction.Normalize();
        // Comparing cosines instead of angles keeps every per-candidate comparison transcendental-free: cosine is
        // strictly decreasing on [0, pi], so ranking by descending cosine is exactly ranking by ascending angular
        // deviation. This is the only transcendental call the query makes, computed once per call rather than once
        // per candidate.
        var cosineHalfAngle = FixedQ4816.Cos(angle: assistHalfAngle);
        var found = false;
        var bestCosine = FixedQ4816.Zero;

        candidate = default;

        ConsiderSpanDirected(
            best: ref candidate,
            bestCosine: ref bestCosine,
            colliders: colliders,
            cosineHalfAngle: cosineHalfAngle,
            found: ref found,
            maxDistance: maxDistance,
            origin: origin,
            source: FixedSurfaceColliderSource.Static,
            unitDirection: unitDirection
        );
        ConsiderSpanDirected(
            best: ref candidate,
            bestCosine: ref bestCosine,
            colliders: dynamicColliders,
            cosineHalfAngle: cosineHalfAngle,
            found: ref found,
            maxDistance: maxDistance,
            origin: origin,
            source: FixedSurfaceColliderSource.Dynamic,
            unitDirection: unitDirection
        );

        return found;
    }
}
