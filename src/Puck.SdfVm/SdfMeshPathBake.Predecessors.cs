namespace Puck.SdfVm;

// What a group of a new program takes the place of. A group's selector is its address in one program (the first instance
// of a static run, the slot of a dynamic group), which every instance or slot a program gains or loses before it moves; a
// group is what its emitter names it (SdfMeshBakeGroup.Part, the same part of the same placed creation) and what it
// meshes (SdfMeshBakeGroup.Shape, its geometry before its tier and operands).
//
// Invariant: a planned group's predecessor is a previous group of its shape (its own part's first, then one at its own
// binding), else, for a group an edit reshaped, the previous group of its part, or where its emitter keys none the group
// at its selector, provided no planned group keeps that group's shape; never a group whose surface another planned group
// carries on. Restart and a plan made ahead (PlanAhead, from its snapshot) read the previous groups only through this
// index (Of, HeldTiers), so no path pairs two programs' groups by selector alone.
public sealed partial class SdfMeshPathBake {
    private sealed class Predecessors {
        private readonly List<Group> m_groups;
        private readonly Dictionary<ulong, Group> m_byPart = [];
        private readonly Dictionary<UInt128, List<Group>> m_byShape = [];
        private readonly Dictionary<int, Group> m_bySelector = [];

        public Predecessors(List<Group> groups) {
            m_groups = groups;
            foreach (var group in groups) {
                if (group.Part != 0UL) { _ = m_byPart.TryAdd(key: group.Part, value: group); }
                if (!m_byShape.TryGetValue(key: group.Shape, value: out var shaped)) { m_byShape.Add(key: group.Shape, value: shaped = []); }
                shaped.Add(item: group);
                m_bySelector[group.Selector] = group;
            }
        }

        // The previous program's groups, in its order.
        public List<Group> All => m_groups;

        // The group a planned group takes the place of (the invariant above), or null for a group new to the bake.
        // `planned` names the shapes the new program's groups hold, which admits a reshaped predecessor only once no
        // planned group keeps its shape; null admits none, only a group of the planned group's own shape.
        public Group? Of(SdfMeshBakeGroup group, HashSet<UInt128>? planned) {
            if (m_byShape.TryGetValue(key: group.Shape, value: out var shaped)) { return Nearest(group: group, shaped: shaped); }
            if (planned is null) { return null; }

            var reshaped = ((group.Part != 0UL)
                ? m_byPart.GetValueOrDefault(key: group.Part)
                : (m_bySelector.TryGetValue(key: group.Selector, value: out var at) && (at.Part == 0UL)) ? at : null);

            return (((reshaped is not null) && (reshaped.Dynamic == group.Dynamic) && !planned.Contains(item: reshaped.Shape)) ? reshaped : null);
        }
        // Of several groups of a planned group's shape, the one whose draws serve it best: its own part's, else one at its
        // own binding, else one drawing a mesh whose ids it reads as they stand, else one whose ids shift onto its order,
        // else the first.
        private static Group Nearest(SdfMeshBakeGroup group, List<Group> shaped) {
            Group? shifted = null;

            foreach (var old in shaped) {
                if ((group.Part != 0UL) && (old.Part == group.Part) && (old.Dynamic == group.Dynamic)) { return old; }
            }
            foreach (var old in shaped) {
                if (old.SameBinding(other: group)) { return old; }
            }
            foreach (var old in shaped) {
                if (old.Shown is null) { continue; }
                if (old.ShownNumbering.ShiftTo(to: group.MaterialOrder) is { } shift) {
                    if (shift == 0) { return old; }
                    shifted ??= old;
                }
            }
            return (shifted ?? shaped[0]);
        }
    }

    // What a group the bake holds stands at, for a plan of a new program: its shape, the tier it stands at (a ladder's rung
    // being filled stands in for the group it replaces, whose tier that is), and whether it still owes its first detail.
    // A group that arrives (Arrives) holds none, and plans as an arrival does.
    private readonly record struct HeldTier(UInt128 Shape, int Tier, bool FirstDetailOwed);

    // The tiers the groups a bake holds stand at, as values a plan made on a build's thread can read after the frame's
    // thread has retired those groups: by part, by shape (the finest tier of several groups of one shape, the detail some
    // view of it already shows) and, for a group of no keyed part whose shape follows a slot's pose, by selector.
    private sealed class HeldTiers {
        private readonly Dictionary<ulong, HeldTier> m_byPart = [];
        private readonly Dictionary<UInt128, HeldTier> m_byShape = [];
        private readonly Dictionary<int, HeldTier> m_bySelector = [];

        // Under the gate, of the groups it reads.
        public HeldTiers(BakeGeneration generation, IEnumerable<Group> groups) {
            foreach (var old in groups) {
                if (Standing(generation: generation, old: old) is { } held) { Add(held: held, old: old); }
            }
        }
        // Of values a plan's snapshot took under the gate (PlanAheadSnapshot), off it.
        public HeldTiers(IEnumerable<(Group Old, HeldTier Held)> held) {
            foreach (var (old, tier) in held) { Add(held: tier, old: old); }
        }

        // What a group the bake holds stands at for a plan of its generation, read under the gate; null for a group a plan
        // reads as holding nothing: another generation's, failed, or arriving with nothing of its own to draw.
        public static HeldTier? Standing(BakeGeneration generation, Group old) {
            if (old.Generation != generation || old.Failed || Arrives(old: old)) { return null; }

            var standing = ((old.Fill && (old.Replaces is { } replaced)) ? replaced : old);

            return new HeldTier(FirstDetailOwed: standing.FirstDetailOwed, Shape: old.Shape, Tier: standing.Tier);
        }

        // Records a group's standing by its part, its selector and its shape; its part and selector are fixed from its plan.
        private void Add(Group old, HeldTier held) {
            if (old.Part != 0UL) { m_byPart[old.Part] = held; }
            m_bySelector[old.Selector] = held;
            if (!m_byShape.TryGetValue(key: held.Shape, value: out var other) || (held.Tier < other.Tier)) { m_byShape[held.Shape] = held; }
        }

        // What the group of a planned group's part stands at where it has the planned shape, else the finest group of that
        // shape; null where no group the bake holds draws the shape.
        public HeldTier? Of(SdfMeshBakeGroup group) =>
            (((group.Part != 0UL) && m_byPart.TryGetValue(key: group.Part, value: out var held) && (held.Shape == group.Shape)) || m_byShape.TryGetValue(key: group.Shape, value: out held))
                ? held
                : null;
        // Whether a planned group arrives with nothing of its own to draw: no group the bake holds draws its shape, so an
        // edit made it (a shape moved, resized or added) and whatever stood for it before is the shape before the edit;
        // its floor lands first and shows the edit at once, and the detail follows. A static group whose geometry reads a
        // slot's pose takes another shape whenever that slot moves, which is no edit, so it is judged by its part, or its
        // selector where its emitter keys none.
        public bool PlansFloor(SdfMeshBakeGroup group) =>
            ((group.Dynamic || !group.Geometry.ReadsSlots)
                ? !m_byShape.ContainsKey(key: group.Shape)
                : ((group.Part != 0UL) ? !m_byPart.ContainsKey(key: group.Part) : !m_bySelector.ContainsKey(key: group.Selector)));
    }
}
