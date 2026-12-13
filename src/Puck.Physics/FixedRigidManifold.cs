using Puck.Maths;

namespace Puck.Physics;

/// <summary>
/// The contact between two bodies — or one body and a static surface — that <see cref="FixedRigidWorld"/> solves for
/// one step: the two bodies' solver views, the pair's friction and restitution, and the manifold slots whose impulses
/// warm start the step. It is a value the step's caller builds in its scratch, loads with the pair's persistent slot
/// state before the step and reads back after it: the persistent state is the caller's continuation, which it
/// checkpoints, hashes and restores with the bodies the pair joins. Reach it by reference, never by copy.
/// </summary>
/// <remarks>The normal of every slot points from <see cref="BodyA"/> toward <see cref="BodyB"/>. A static side (zero
/// inverse mass) never receives an impulse; a static surface is <see cref="BodyA"/> with its anchors at zero.</remarks>
public struct FixedRigidManifold {
    /// <summary>The body the contact normal points away from; static for a surface.</summary>
    public FixedRigidBody? BodyA;
    /// <summary>The body the contact normal points toward.</summary>
    public FixedRigidBody? BodyB;
    /// <summary>The pair's Coulomb friction coefficient, dimensionless and non-negative.</summary>
    public FixedQ4816 Friction;
    /// <summary>The pair's coefficient of restitution, in <c>[0, 1]</c>.</summary>
    public FixedQ4816 Restitution;
    /// <summary>The pair's rolling-resistance lever, in metres and non-negative: each contact point resists the bodies'
    /// relative rolling about the tangent axes and spin about the normal. The tangent impulse and the torsional impulse
    /// are each bounded by this lever (the patch radius for spin) times the point's normal impulse.</summary>
    public FixedQ4816 RollingResistance;
    /// <summary>The effective mass raw, at <see cref="FixedRigidScales.EffectiveMass"/>, of the step's points' common
    /// mode: one impulse at their centroid along their shared normal, which equal increments at every point apply. Zero
    /// when fewer than two points are solved or their normals differ, so the mode is not solved this step.</summary>
    public long CommonModeMassRaw;
    /// <summary>The largest applied-impulse change, in raw units at <see cref="FixedRigidScales.Impulse"/>, the most
    /// recent step's solve left — a reading, never a control.</summary>
    public long LastStepMovementRaw;
    /// <summary>The pair's manifold slots.</summary>
    public FixedPairManifoldSlotTable Slots;

    /// <summary>Associates one step's candidates into the slots, putting them in canonical order first.</summary>
    /// <param name="candidates">The pair's candidates for the step, oriented from <see cref="BodyA"/> toward
    /// <see cref="BodyB"/>; reordered in place.</param>
    /// <exception cref="ArgumentNullException"><paramref name="candidates"/> is <see langword="null"/>.</exception>
    public void Associate(List<FixedTwoBodyContact> candidates) {
        ArgumentNullException.ThrowIfNull(argument: candidates);
        FixedTwoBodyContact.Canonicalize(candidates: candidates);
        Slots.Associate(candidates: candidates);
    }
    /// <summary>Gets the largest accumulated normal impulse raw any slot carries.</summary>
    /// <returns>The impulse raw, at <see cref="FixedRigidScales.Impulse"/>, zero when no slot is loaded.</returns>
    public long MaximumNormalImpulseRaw() {
        var maximum = 0L;

        for (var index = 0; (index < FixedPairManifoldSlotTable.Capacity); ++index) {
            maximum = Math.Max(
                val1: maximum,
                val2: Slots[index].NormalImpulseRaw
            );
        }

        return maximum;
    }
}
