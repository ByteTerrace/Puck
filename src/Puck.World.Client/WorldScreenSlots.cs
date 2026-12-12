using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

// Screens on one placement share a pose: one row a placement carrying local slabs, a seat of the table's seat space it
// keeps for as long as a screen rides it, so a placement's screens coming or going move no other owner's rows. The program
// holds the slabs and their sampling frames in local units.
internal sealed class WorldScreenSlots(SdfSlotSeats seats) {
    // The tag the screens' seats carry (SdfSlotSeats.Take).
    private const string Tag = "screens";

    private readonly Dictionary<string, int> m_slots = new(StringComparer.Ordinal);
    private readonly HashSet<string> m_reconciled = new(StringComparer.Ordinal);
    private readonly List<string> m_gone = [];
    private IReadOnlyList<WorldScreen>? m_declared, m_derived;
    private IReadOnlyDictionary<string, CompiledPlacementFrame>? m_packedFrames;
    private int m_packedRevision;

    // The number of placements carrying local slabs.
    public int Count => m_slots.Count;
    // A counter that moves whenever a placement's row moved: one took or gave its seat back. A program that emitted the
    // slabs (Index) under another revision addresses other rows.
    public int Revision { get; private set; }
    // The row of a placement carrying local slabs.
    public int Index(string parent) => m_slots[parent];

    public void Reconcile(IReadOnlyList<WorldScreen> declared, IReadOnlyList<WorldScreen> derived) {
        if (ReferenceEquals(m_declared, declared) && ReferenceEquals(m_derived, derived)) { return; }
        m_declared = declared;
        m_derived = derived;
        m_reconciled.Clear();
        Add(declared);
        Add(derived);
        m_gone.Clear();
        foreach (var parent in m_slots.Keys) {
            if (!m_reconciled.Contains(parent)) { m_gone.Add(parent); }
        }
        foreach (var parent in m_gone) {
            seats.Give(start: m_slots[parent]);
            _ = m_slots.Remove(parent);
            Revision++;
        }
        void Add(IReadOnlyList<WorldScreen> screens) {
            foreach (var screen in screens) {
                if ((screen.Local?.Parent is { } parent) && m_reconciled.Add(parent) && !m_slots.ContainsKey(parent)) {
                    m_slots.Add(parent, seats.Take(count: 1, tag: Tag));
                    Revision++;
                }
            }
        }
    }
    public void Pack(IReadOnlyDictionary<string, CompiledPlacementFrame> frames, DynamicTransform[] transforms, SdfMovedTransforms moved) {
        // The frame table belongs to one immutable placement compilation. A replay of that compilation
        // needs its rows again only after a seat transfer or when the composition parked the table.
        if (!moved.Everything && (Revision == m_packedRevision) && ReferenceEquals(frames, m_packedFrames)) { return; }
        foreach (var (parent, index) in m_slots) {
            var frame = frames[parent];
            var pose = new DynamicTransform(frame.Position, frame.Rotation) { Scale = frame.Scale, MaterialScale = frame.Scale };
            moved.Commit(start: index, count: 1, moved: SdfMovedTransforms.Write(transforms, index, pose), reseat: false);
        }
        m_packedFrames = frames;
        m_packedRevision = Revision;
    }
}
