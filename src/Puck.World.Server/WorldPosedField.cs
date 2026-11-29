using Puck.Maths;
using Puck.Physics;
using Puck.SignedDistance.Queries;

namespace Puck.World.Server;

// A contact query through a posed local field. FixedColliderField holds uniform scale, the collider holds translation and rotation.
internal abstract class WorldPosedField : IFieldEvaluator, IFieldBounds {
    protected abstract FixedStaticCollider? Collider { get; }
    protected abstract int Material(int local);
    public abstract FieldEvaluatorCapabilities Capabilities { get; }
    public FixedQ4816 StepScale => Capabilities.StepScale;

    public bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material) {
        distance = FixedQ4816.MaxValue; material = 0;
        if (Collider is not { } collider) { return true; }
        if (!(position.TryDelta(FixedPosition.Zero, out var point) && collider.Field!.Field.TryDistance(
            FixedPosition.FromLocal(local: FixedFieldColliderContact.ToLocal(collider: collider, world: point)), out distance, out var local))) { return false; }
        material = Material(local);
        return true;
    }
    public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) => TryFieldGradient(position, FixedQ4816.Zero, out gradient);
    public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
        gradient = default;
        if (Collider is not { } collider || !position.TryDelta(FixedPosition.Zero, out var point) ||
            !collider.Field!.Field.TryFieldGradient(FixedPosition.FromLocal(local: FixedFieldColliderContact.ToLocal(collider: collider, world: point)), epsilon, out var local)) { return false; }
        gradient = collider.Rotation.Rotate(vector: local);
        return true;
    }
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        distance = FixedInterval.FromPoint(value: FixedQ4816.MaxValue);
        if (Collider is not { } collider) { return true; }
        if (!lower.TryDelta(FixedPosition.Zero, out var lo) || !upper.TryDelta(FixedPosition.Zero, out var hi) ||
            (collider.Field?.Bounds is not { } bounds) ||
            !FixedVector3.TrySubtract(lo, collider.Center, out var localLo) || !FixedVector3.TrySubtract(hi, collider.Center, out var localHi) ||
            !SdfFieldEvaluator.TryInverseRotationBounds(collider.Rotation, localLo, localHi, out var box) ||
            !bounds.TryDistanceBounds(FixedPosition.FromLocal(local: box.Minimum), FixedPosition.FromLocal(local: box.Maximum), out var value)) { return false; }
        distance = value;
        return true;
    }
}
