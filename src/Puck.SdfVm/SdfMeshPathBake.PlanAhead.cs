using System.Buffers;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The bake's groups by place, as a plan of a change set reads them (Reached, ChangedInstances): the group list under the
    // gate, or a plan's snapshot of it off the gate (PlanAheadSnapshot). Each place's group, and the chains of places by
    // the key a group's demand box moves by (GroupList.OwnerKey), which only listed groups join.
    private interface IPlacedGroups {
        Group this[int index] { get; }
        int FirstOf(bool dynamic, int key);
        int NextOf(int index);
    }

    // One group of a plan's snapshot: the group at its place, whether it stood listed, and what it stood at for a plan of
    // the snapshot's generation (HeldTiers.Standing), or null where it holds nothing a plan reads.
    private readonly record struct PlacedGroup(Group Group, bool Listed, HeldTier? Held);

    // What a plan a build makes ahead reads of the bake (PlanAhead), taken under the gate on the thread that starts the
    // build, so the plan, on the build's thread, takes no gate: the generation it plans for and whether the bake's groups
    // are of it (m_plan), the far distance it plans at, the program the bake holds, claimed until the snapshot is let go
    // of, and each group by its place, with whether it stood listed and what it stood at. A group's place, part, selector,
    // owner key, instances and shape are fixed from its plan, so the snapshot reads them off the gate; what moves under the
    // gate (its tier's standing, its arrival, its failure) it takes as values. The build runs it at most once (Built) and
    // lets go of it once (Dispose), which gives back its rented storage and its claim.
    private sealed class PlanAheadSnapshot : ISdfBuildObservation, IPlacedGroups {
        private readonly SdfMeshPathBake m_bake;
        private readonly int m_count;
        private PlacedGroup[]? m_groups;
        private SdfProgram? m_held;
        // The chains of listed places by owner key, made at the first ask (a change set's reach) on the build's thread.
        private GpuRowIndex<(bool Dynamic, int Key)>? m_byOwner;
        private int m_released;

        // Under the bake's gate.
        public PlanAheadSnapshot(SdfMeshPathBake bake, float farDistance) {
            m_bake = bake;
            FarDistance = farDistance;
            Generation = bake.m_generation;
            OfPlan = (Generation == bake.m_plan);
            m_held = bake.m_program?.Acquire();
            m_count = bake.m_groups.Count;
            m_groups = ArrayPool<PlacedGroup>.Shared.Rent(minimumLength: Math.Max(val1: 1, val2: m_count));
            for (var index = 0; (index < m_count); index++) {
                var group = bake.m_groups[index];

                m_groups[index] = new PlacedGroup(Group: group, Held: HeldTiers.Standing(generation: Generation, old: group), Listed: GroupList.Holds(group: group));
            }
        }

        // The generation the plan is made for, and whether the bake's groups were planned under it, so a change set from
        // the held program reaches them.
        public BakeGeneration Generation { get; }
        public bool OfPlan { get; }
        public float FarDistance { get; }
        // The program the bake held, claimed until the snapshot is let go of; null before the bake holds one.
        public SdfProgram? Held => m_held;

        public Group this[int index] => Groups[index].Group;
        public int FirstOf(bool dynamic, int key) => ByOwner().First(key: (dynamic, key));
        public int NextOf(int index) => ByOwner().Next(row: index);

        // What the groups at the places stood at (every place's, for null), as a plan reads them.
        public HeldTiers HeldTiersAt(IReadOnlyList<int>? places) {
            var held = new List<(Group Old, HeldTier Held)>(capacity: (places?.Count ?? m_count));
            var groups = Groups;

            if (places is null) {
                for (var index = 0; (index < m_count); index++) {
                    if (groups[index].Held is { } tier) { held.Add(item: (groups[index].Group, tier)); }
                }
            } else {
                foreach (var index in places) {
                    if (groups[index].Held is { } tier) { held.Add(item: (groups[index].Group, tier)); }
                }
            }
            return new HeldTiers(held: held);
        }

        public void Built(SdfProgram program, IReadOnlyList<DynamicTransform> transforms, SdfProgramDelta? delta) {
            try {
                m_bake.PlanFrom(delta: delta, program: program, snapshot: this, transforms: transforms);
            } finally {
                Dispose();
            }
        }
        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_released, value: 1) != 0) { return; }

            var groups = m_groups;

            m_groups = null;
            m_byOwner = null;
            if (groups is not null) { ArrayPool<PlacedGroup>.Shared.Return(array: groups, clearArray: true); }
            Interlocked.Exchange(location1: ref m_held, value: null)?.Release();
        }

        private PlacedGroup[] Groups => (m_groups ?? throw new ObjectDisposedException(objectName: nameof(PlanAheadSnapshot)));

        private GpuRowIndex<(bool Dynamic, int Key)> ByOwner() {
            if (m_byOwner is { } index) { return index; }

            var groups = Groups;

            index = new GpuRowIndex<(bool Dynamic, int Key)>();
            for (var place = 0; (place < m_count); place++) {
                if (groups[place].Listed) { index.Set(key: GroupList.OwnerKey(group: groups[place].Group), row: place); }
            }
            m_byOwner = index;
            return index;
        }
    }
}
