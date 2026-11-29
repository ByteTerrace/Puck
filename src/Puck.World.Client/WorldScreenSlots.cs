using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

// Screens on one placement share a pose. The program holds the slabs and their sampling frames in local units.
internal sealed class WorldScreenSlots {
    private readonly Dictionary<string, int> m_slots = new(StringComparer.Ordinal);
    private IReadOnlyList<WorldScreen>? m_declared, m_derived;
    public int Count => m_slots.Count;
    public int Index(string parent) => m_slots[parent];

    public void Reconcile(IReadOnlyList<WorldScreen> declared, IReadOnlyList<WorldScreen> derived) {
        if (ReferenceEquals(m_declared, declared) && ReferenceEquals(m_derived, derived)) { return; }
        m_declared = declared;
        m_derived = derived;
        m_slots.Clear();
        Add(declared);
        Add(derived);
        void Add(IReadOnlyList<WorldScreen> screens) {
            foreach (var screen in screens) {
                if (screen.Local?.Parent is { } parent) { m_slots.TryAdd(parent, m_slots.Count); }
            }
        }
    }
    public void Pack(IReadOnlyDictionary<string, CompiledPlacementFrame> frames, DynamicTransform[] transforms, SdfMovedTransforms moved, int start) {
        foreach (var (parent, offset) in m_slots) {
            var frame = frames[parent];
            var pose = new DynamicTransform(frame.Position, frame.Rotation) { Scale = frame.Scale, MaterialScale = frame.Scale };
            var index = start + offset;
            moved.Commit(start: index, count: 1, moved: SdfMovedTransforms.Write(transforms, index, pose), reseat: false);
        }
    }
}
