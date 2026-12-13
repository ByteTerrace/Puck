using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Fields;
using Puck.SignedDistance.Queries;

namespace Puck.World.Server;

public sealed partial class WorldColliderSet {
    private IReadOnlyList<WorldContactSpace> m_contactSpaces = [];
    internal bool HasLiveGeometry => m_contactSpaces.Count != 0 || m_attachedRows.Count != 0;
    internal IReadOnlyList<WorldContactSpace> ContactSpaces => m_contactSpaces;
    internal void PlaceSpaces(IReadOnlyList<WorldContactSpace> spaces, WorldDefinition definition) {
        m_contactSpaces = spaces;
        m_movingQuery = null;
        m_movingField = null;
        m_spaceTable = null;
        RefreshSpaces(definition);
    }
    private void RefreshSpaces(WorldDefinition definition) {
        if (m_contactSpaces.Count == 0 && m_spaceRanges.Count == 0) { return; }
        var frames = definition.PlacementFrames;
        if (ReferenceEquals(m_spaceTable, frames)) { return; }
        m_spaceTable = frames;
        var moved = RefreshRigidColliders(frames);
        foreach (var space in m_contactSpaces) { moved |= space.Place(frames); }
        if (moved) {
            AttachedRevision++;
            m_contentRevision++;
            m_attachedMoves.Fold(FixedAabb.Everywhere);
        }
    }
    // The union owners compose live posed views once; a zero-sized or unresolved root reads empty.
    internal IFieldEvaluator MovingField => m_movingField ??= MovingView(false);
    internal IFieldEvaluator MovingQuery => m_movingQuery ??= MovingView(true);
    private SampledField MovingView(bool exact) {
        IFieldEvaluator? combined = null;
        IFieldBounds? bounds = null;

        for (var row = 0; (row < m_attachedRows.Count); row++) {
            var view = new PosedField(owner: this, row: row);

            combined = ((combined is null) ? view : new UnionField(a: combined, b: view));
            bounds = ((bounds is null) ? view : new FieldBoundsUnion(a: bounds, b: view));
        }
        foreach (var contact in m_contactSpaces) {
            var space = exact ? contact.Exact : contact;
            combined = combined is null ? space : new UnionField(combined, space);
            bounds = bounds is null ? space : new FieldBoundsUnion(bounds, space);
        }
        if (m_scatter?.Field is { } scatter) {
            combined = ((combined is null) ? scatter : new UnionField(a: combined, b: scatter));
            bounds = ((bounds is null) ? (IFieldBounds)scatter : new FieldBoundsUnion(a: bounds, b: (IFieldBounds)scatter));
        }
        return new SampledField(bounds: bounds, field: combined);
    }

    private SampledField? m_movingField;
    private SampledField? m_movingQuery;

    private readonly FixedStaticCollider?[] m_liveFields;

    private sealed class SampledField(IFieldEvaluator? field, IFieldBounds? bounds) : IFieldEvaluator, IFieldBounds {
        public FieldEvaluatorCapabilities Capabilities => (@field?.Capabilities ?? new(true, FixedQ4816.One));
        public FixedQ4816 StepScale => Capabilities.StepScale;

        public bool TryDistance(FixedPosition position, out FixedQ4816 distance, out int material) {
            distance = FixedQ4816.MaxValue; material = 0;
            return (field?.TryDistance(distance: out distance, material: out material, position: position) ?? true);
        }
        public bool TryFieldGradient(FixedPosition position, out FixedVector3 gradient) => TryFieldGradient(position, FixedQ4816.Zero, out gradient);
        public bool TryFieldGradient(FixedPosition position, FixedQ4816 epsilon, out FixedVector3 gradient) {
            gradient = default;
            return (field?.TryFieldGradient(epsilon: epsilon, gradient: out gradient, position: position) ?? false);
        }
        public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
            distance = FixedInterval.FromPoint(value: FixedQ4816.MaxValue);
            return (bounds?.TryDistanceBounds(distance: out distance, lower: lower, upper: upper) ?? true);
        }
    }
    private sealed class PosedField(WorldColliderSet owner, int row) : WorldPosedField {
        protected override FixedStaticCollider? Collider => owner.Excludes(row) ? null : owner.m_liveFields[row];
        protected override int Material(int local) => -row - 1;
        public override FieldEvaluatorCapabilities Capabilities => owner.m_attachedFields[row]?.Field?.Field.Capabilities ?? new(true, FixedQ4816.One);
    }
}
