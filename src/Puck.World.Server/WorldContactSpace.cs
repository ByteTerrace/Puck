using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

// Static geometry in one moving placement space. The field, its bounds and its optional distance grid
// remain in metres of that space. Only the transform is published at the authority tick boundary.
internal sealed class WorldContactSpace(string root, IFieldEvaluator field, IFieldBounds bounds, int[] materials, WorldContactSpace? exact = null) : WorldPosedField {
    public WorldContactSpace Exact => exact ?? this;
    private CompiledPlacementFrame m_frame;
    private FixedStaticCollider? m_collider;
    protected override FixedStaticCollider? Collider => m_collider;
    protected override int Material(int local) => (uint)local < (uint)materials.Length ? materials[local] : 0;
    public override FieldEvaluatorCapabilities Capabilities => @field.Capabilities;

    public bool Place(IReadOnlyDictionary<string, CompiledPlacementFrame> frames) {
        exact?.Place(frames);
        var frame = frames[root];
        if (m_frame == frame) { return false; }
        var posed = m_collider?.Field;
        if (posed is null || m_frame.FixedScale != frame.FixedScale) {
            var scaled = new UniformScaledField(field, bounds, frame.FixedScale);
            posed = new FixedColliderField(scaled, FixedColliderField.DefaultGradientStep, bounded: false) { Bounds = scaled };
        }
        m_frame = frame;
        m_collider = FixedStaticCollider.FieldSurface(frame.FixedPosition, frame.FixedRotation, FixedVector3.Zero, posed);
        return true;
    }
}
