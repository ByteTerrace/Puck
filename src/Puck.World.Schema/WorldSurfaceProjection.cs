using System.Runtime.InteropServices;
using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance.Queries;

namespace Puck.World;

/// <summary>What one <see cref="WorldSurfaceProjection.Project"/> found.</summary>
public enum WorldSurfaceProjectionOutcome {
    /// <summary>The ray met no exact surface within its reach, or the surface had no normal.</summary>
    Missed,
    /// <summary>The ray met a surface that faces away from the facing direction by more than the policy admits.</summary>
    TooSteep,
    /// <summary>The ray met a surface the policy admits.</summary>
    Landed,
}
/// <summary>A placement's <see cref="WorldPlacementSurface"/> policy in fixed point: the one routine that projects a
/// candidate onto its ground, shared by a stamp's surface projection and procedural scatter, so the two land a point on
/// the same surface by the same ray.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct WorldSurfaceProjection {
    // How far back along the ray the surface gradient is sampled, so the normal is read from open space.
    private static readonly FixedQ4816 NormalBackoff = FixedQ4816.FromDouble(value: 0.02);

    /// <summary>Initializes a new instance of the <see cref="WorldSurfaceProjection"/> struct from an authored policy.</summary>
    /// <param name="policy">The authored surface policy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="policy"/> is <see langword="null"/>.</exception>
    public WorldSurfaceProjection(WorldPlacementSurface policy) {
        ArgumentNullException.ThrowIfNull(argument: policy);
        FromOffset = FixedVector3.FromVector3(value: policy.FromOffset);
        Direction = FixedVector3.FromVector3(value: policy.Direction).Normalize();
        Reach = FixedQ4816.FromDouble(value: policy.Reach);
        Embed = FixedQ4816.FromDouble(value: policy.Offset);
        MinFacing = FixedQ4816.FromDouble(value: policy.MinFacing);
        RequireHit = policy.RequireHit;
    }

    /// <summary>Gets the offset, in metres, from a candidate to the ray's origin.</summary>
    public FixedVector3 FromOffset { get; }
    /// <summary>Gets the unit direction the ray travels.</summary>
    public FixedVector3 Direction { get; }
    /// <summary>Gets the ray's length, in metres.</summary>
    public FixedQ4816 Reach { get; }
    /// <summary>Gets the distance, in metres, a landed point stands off the surface along its normal.</summary>
    public FixedQ4816 Embed { get; }
    /// <summary>Gets the least cosine between the surface normal and the facing direction a landing admits.</summary>
    public FixedQ4816 MinFacing { get; }
    /// <summary>Gets whether a candidate that does not land is an error rather than a skip.</summary>
    public bool RequireHit { get; }
    /// <summary>Gets the farthest, in metres, a landed point can stand from its candidate: the ray's offset, its reach
    /// and the stand-off together.</summary>
    public FixedQ4816 Displacement => ((FromOffset.Length + Reach) + FixedQ4816.Abs(value: Embed));

    /// <summary>Casts the policy's ray from a candidate onto a ground field.</summary>
    /// <param name="field">The ground field, also the query the ray marches.</param>
    /// <param name="origin">The candidate, in world metres.</param>
    /// <param name="facing">The unit direction a surface's normal is measured against.</param>
    /// <param name="hit">The surface met, when the outcome is not <see cref="WorldSurfaceProjectionOutcome.Missed"/>.</param>
    /// <param name="direction">The direction to cast along instead of <see cref="Direction"/>, or <see langword="null"/>.</param>
    /// <param name="from">The ray's origin instead of the candidate plus <see cref="FromOffset"/>, or <see langword="null"/>.</param>
    /// <param name="reach">The ray's length instead of <see cref="Reach"/>, or <see langword="null"/>.</param>
    /// <returns>What the ray found.</returns>
    public WorldSurfaceProjectionOutcome Project(SdfFieldEvaluator field, FixedVector3 origin, FixedVector3 facing, out FixedSurfaceAttachCandidate hit,
        FixedVector3? direction = null, FixedVector3? from = null, FixedQ4816? reach = null) {
        ArgumentNullException.ThrowIfNull(argument: field);
        if (!FixedSurfaceQuery.TryRaycast(field, field, (from ?? (origin + FromOffset)), (direction ?? Direction), (reach ?? Reach),
            NormalBackoff, out hit, out _, requireExact: true)) {
            return WorldSurfaceProjectionOutcome.Missed;
        }
        return ((FixedVector3.Dot(left: hit.Normal, right: facing) < MinFacing) ? WorldSurfaceProjectionOutcome.TooSteep : WorldSurfaceProjectionOutcome.Landed);
    }
    /// <summary>Returns the point a landing stands at: the surface point stood off along its normal.</summary>
    /// <param name="hit">The surface the ray met.</param>
    /// <returns>The landed point, in world metres.</returns>
    public FixedVector3 Root(in FixedSurfaceAttachCandidate hit) => (hit.Point + (hit.Normal * Embed));
}
