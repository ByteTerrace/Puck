using Puck.Maths;

namespace Puck.Physics;

/// <summary>What a pair-manifold slot is doing this step.</summary>
public enum FixedPairManifoldSlotDisposition {
    /// <summary>The slot is not associated with a candidate this step.</summary>
    Idle,
    /// <summary>The slot is solved as an ordinary or speculative contact.</summary>
    Constraint,
}
/// <summary>One persistent manifold slot for a two-body contact: the geometry a candidate wrote into it, the impulses it
/// accumulates across steps, and the per-step terms the solver derives from both. The persistent part — occupancy,
/// identity, anchors, normal, the normal and friction impulses and the idle count — is what a checkpoint carries;
/// every other field is re-derived before it is read.</summary>
public struct FixedPairManifoldSlot : IManifoldSlot<FixedTwoBodyContact> {
    /// <summary>Whether the slot holds a live association.</summary>
    public bool Occupied;
    /// <summary>The associated candidate's source identity.</summary>
    public int SourceId;
    /// <summary>The associated candidate's feature identity.</summary>
    public int FeatureId;
    /// <summary>The contact point relative to body A's centre of mass, in world axes.</summary>
    public FixedVector3 AnchorA;
    /// <summary>The contact point relative to body B's centre of mass, in world axes.</summary>
    public FixedVector3 AnchorB;
    /// <summary>The unit contact normal, in world axes, pointing from A toward B.</summary>
    public FixedVector3 Normal;
    /// <summary>The accumulated normal impulse raw, at <see cref="FixedRigidScales.Impulse"/>; the normal warm-start
    /// carrier.</summary>
    public long NormalImpulseRaw;
    /// <summary>The accumulated friction impulse in world axes, each component's raw at
    /// <see cref="FixedRigidScales.Impulse"/> rather than Q48.16; the friction warm-start carrier, kept as a world vector
    /// because the tangent basis is rebuilt from <see cref="Normal"/> every step. Only linear operations (a sum, a dot
    /// with a unit vector, a scale by a Q48.16 factor) read it, and each keeps the raw's placement.</summary>
    public FixedVector3 FrictionImpulse;
    /// <summary>The associations the slot has missed since it was last claimed.</summary>
    public int IdleSteps;
    /// <summary>The separation the candidate reported this step.</summary>
    public FixedQ4816 Separation;
    /// <summary>The radius of body A's round core behind the contact point the candidate reported this step
    /// (<see cref="FixedTwoBodyContact.RadiusA"/>).</summary>
    public FixedQ4816 RadiusA;
    /// <summary>The radius of body B's round core behind the contact point the candidate reported this step
    /// (<see cref="FixedTwoBodyContact.RadiusB"/>).</summary>
    public FixedQ4816 RadiusB;
    /// <summary>The separation with both tracked points' own normal components removed, so a substep can re-derive the
    /// current separation from the relative displacement the two bodies have accumulated. Each side's tracked point is
    /// its round core's (<see cref="TrackedA"/>, <see cref="TrackedB"/>), the anchor itself for a corner or a face.</summary>
    public FixedQ4816 BaseSeparation;
    /// <summary>The constraint's effective mass raw, at <see cref="FixedRigidScales.EffectiveMass"/>.</summary>
    public long NormalMassRaw;
    /// <summary>The relative normal velocity captured before the step's first solve, for restitution.</summary>
    public FixedQ4816 RelativeVelocity;
    /// <summary>The largest accumulated normal impulse raw, at <see cref="FixedRigidScales.Impulse"/>, the current step
    /// reached: a slot that carried load at any substep restitutes, even when the pair has separated by the step's end
    /// and its accumulated impulse is zero.</summary>
    public long MaxNormalImpulseRaw;
    /// <summary>The first friction direction, orthogonal to <see cref="Normal"/>, for the current step.</summary>
    public FixedVector3 Tangent1;
    /// <summary>The second friction direction, orthogonal to <see cref="Normal"/> and <see cref="Tangent1"/>.</summary>
    public FixedVector3 Tangent2;
    /// <summary>The effective mass raw along <see cref="Tangent1"/>, at <see cref="FixedRigidScales.EffectiveMass"/>;
    /// zero disables friction on the slot this step.</summary>
    public long TangentMass1Raw;
    /// <summary>The effective mass raw along <see cref="Tangent2"/>, at <see cref="FixedRigidScales.EffectiveMass"/>.</summary>
    public long TangentMass2Raw;
    /// <summary>The accumulated friction impulse raw along <see cref="Tangent1"/>, at
    /// <see cref="FixedRigidScales.Impulse"/>, for the current step.</summary>
    public long TangentImpulse1Raw;
    /// <summary>The accumulated friction impulse raw along <see cref="Tangent2"/>, at
    /// <see cref="FixedRigidScales.Impulse"/>, for the current step.</summary>
    public long TangentImpulse2Raw;
    /// <summary>The effective angular mass raw about <see cref="Tangent1"/>, at <see cref="FixedRigidScales.EffectiveMass"/>;
    /// zero disables rolling resistance on the slot this step.</summary>
    public long RollingMass1Raw;
    /// <summary>The effective angular mass raw about <see cref="Tangent2"/>, at <see cref="FixedRigidScales.EffectiveMass"/>.</summary>
    public long RollingMass2Raw;
    /// <summary>The effective angular mass raw about <see cref="Normal"/>, at
    /// <see cref="FixedRigidScales.EffectiveMass"/>; zero disables torsional resistance this step.</summary>
    public long TorsionalMassRaw;
    /// <summary>The accumulated rolling-resistance angular impulse raw about <see cref="Tangent1"/> (metres times an
    /// impulse raw at <see cref="FixedRigidScales.Impulse"/>) for the current step; it starts each step at zero.</summary>
    public long RollingImpulse1Raw;
    /// <summary>The accumulated rolling-resistance angular impulse raw about <see cref="Tangent2"/> for the current
    /// step.</summary>
    public long RollingImpulse2Raw;
    /// <summary>The accumulated angular impulse raw about <see cref="Normal"/> for this step; starts at zero.</summary>
    public long TorsionalImpulseRaw;
    /// <summary>What the slot is doing this step.</summary>
    public FixedPairManifoldSlotDisposition Disposition;

    /// <summary>Gets the point of body A whose motion the solve measures the gap by, relative to A's centre of mass in
    /// world axes: the centre of A's round core behind the contact point, which a turn about that centre leaves in
    /// place as the contact point slides over the surface, or the anchor itself where A meets with a corner or a
    /// face.</summary>
    public readonly FixedVector3 TrackedA => ((RadiusA == FixedQ4816.Zero) ? AnchorA : (AnchorA - (Normal * RadiusA)));
    /// <summary>Gets the point of body B whose motion the solve measures the gap by, relative to B's centre of mass in
    /// world axes: its round core's centre behind the contact point, or the anchor itself.</summary>
    public readonly FixedVector3 TrackedB => ((RadiusB == FixedQ4816.Zero) ? AnchorB : (AnchorB + (Normal * RadiusB)));

    readonly bool IManifoldSlot<FixedTwoBodyContact>.Occupied => Occupied;
    readonly int IManifoldSlot<FixedTwoBodyContact>.IdleSteps => IdleSteps;
    readonly long IManifoldSlot<FixedTwoBodyContact>.NormalImpulseRaw => NormalImpulseRaw;
    readonly int IManifoldSlot<FixedTwoBodyContact>.SourceId => SourceId;
    readonly int IManifoldSlot<FixedTwoBodyContact>.FeatureId => FeatureId;
    readonly FixedVector3 IManifoldSlot<FixedTwoBodyContact>.Normal => Normal;
    readonly bool IManifoldSlot<FixedTwoBodyContact>.IsIdle => (Disposition == FixedPairManifoldSlotDisposition.Idle);

    void IManifoldSlot<FixedTwoBodyContact>.Claim(in FixedTwoBodyContact candidate) {
        Occupied = true;
        SourceId = candidate.SourceId;
        FeatureId = candidate.FeatureId;
        AnchorA = candidate.AnchorA;
        AnchorB = candidate.AnchorB;
        Normal = candidate.Normal;
        Separation = candidate.Separation;
        RadiusA = candidate.RadiusA;
        RadiusB = candidate.RadiusB;
        MaxNormalImpulseRaw = 0L;
        IdleSteps = 0;
        Disposition = FixedPairManifoldSlotDisposition.Constraint;
    }
    void IManifoldSlot<FixedTwoBodyContact>.ClearWarmStart() {
        NormalImpulseRaw = 0L;
        FrictionImpulse = FixedVector3.Zero;
    }
    void IManifoldSlot<FixedTwoBodyContact>.MarkIdle() {
        Disposition = FixedPairManifoldSlotDisposition.Idle;

        if (Occupied) {
            ++IdleSteps;
        }
    }
    readonly bool IManifoldSlot<FixedTwoBodyContact>.TryMatchDistance(in FixedTwoBodyContact candidate, FixedQ4816 matchRadiusSquared, out FixedQ4816 distanceSquared) {
        distanceSquared = default;

        var offsetA = (AnchorA - candidate.AnchorA);

        if (
            !offsetA.TryLengthSquared(squaredLength: out var distanceA) ||
            (distanceA > matchRadiusSquared)
        ) {
            return false;
        }

        var offsetB = (AnchorB - candidate.AnchorB);

        if (
            !offsetB.TryLengthSquared(squaredLength: out var distanceB) ||
            (distanceB > matchRadiusSquared)
        ) {
            return false;
        }

        distanceSquared = (distanceA + distanceB);

        return true;
    }
}
/// <summary>
/// The persistent manifold slots one body pair carries, and the deterministic association that maps a step's candidates
/// into them (<see cref="FixedManifoldSlotCore"/>): a fixed-capacity ordered array held inline, association and solving
/// both scanning it in index order, eviction by an explicit total key, no hash container and no heap object anywhere.
/// It is a value: reach it by reference (a manifold's field), never by copy.
/// </summary>
public struct FixedPairManifoldSlotTable {
    /// <summary>The number of slots one pair carries.</summary>
    public const int Capacity = 16;
    /// <summary>The number of associations a slot survives without being claimed.</summary>
    public const int IdleStepBudget = 4;

    private SlotArray m_slots;

    [System.Runtime.CompilerServices.InlineArray(length: Capacity)]
    private struct SlotArray {
        private FixedPairManifoldSlot m_element;
    }

    /// <summary>Gets the slot at an index.</summary>
    /// <param name="index">The slot index, below <see cref="Capacity"/>.</param>
    /// <returns>A reference to the slot.</returns>
    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public ref FixedPairManifoldSlot this[int index] => ref m_slots[index];
    /// <summary>Gets every slot, in index order.</summary>
    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public Span<FixedPairManifoldSlot> All => m_slots;

    /// <summary>Gets the number of slots associated with a candidate on the most recent association.</summary>
    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public int ActiveCount => FixedManifoldSlotCore.ActiveCount<FixedPairManifoldSlot, FixedTwoBodyContact>(slots: m_slots);
    /// <summary>Gets whether any slot holds a live association.</summary>
    public readonly bool AnyOccupied {
        get {
            for (var index = 0; (index < Capacity); ++index) {
                if (m_slots[index].Occupied) {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Associates one step's candidates — already filtered to this pair, oriented from its A body toward its B
    /// body and in canonical order — into slots.</summary>
    /// <param name="candidates">The pair's candidates for the step.</param>
    public void Associate(List<FixedTwoBodyContact> candidates) {
        Span<bool> claimed = stackalloc bool[Capacity];

        FixedManifoldSlotCore.Associate<FixedPairManifoldSlot, FixedTwoBodyContact>(
            candidates: candidates,
            claimed: claimed,
            idleStepBudget: IdleStepBudget,
            slots: m_slots
        );
    }
    /// <summary>Clears every slot.</summary>
    public void Clear() => ((Span<FixedPairManifoldSlot>)m_slots).Clear();
}
