using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    // The state-hash components that fold one digest a slot, each from a cache the slot's note version keys.
    private enum SlotHashComponent {
        PopulationPose = 0,
        Flock = 1,
        Navigation = 2,
    }

    // One component's per-slot digests and the slot version and fold epoch each was taken under.
    private sealed class SlotDigestCache {
        internal ulong[] Versions = [];
        internal long[] Epochs = [];
        internal ulong[] Digests = [];
        internal ulong SampleCursor;

        internal void Ensure(int capacity) {
            if (Versions.Length == capacity) { return; }
            Versions = new ulong[capacity];
            Epochs = new long[capacity];
            Digests = new ulong[capacity];
        }
    }

    private readonly SlotDigestCache[] m_slotHashCaches = [new(), new(), new()];

    /// <summary>Folds the population's poses (<see cref="WorldStateHashComponent.PopulationPose"/>): each slot's
    /// <see cref="WorldReplaySnapshot.HashState"/> share as one digest.</summary>
    /// <param name="hash">The running hash.</param>
    /// <param name="recompute">Whether every slot's digest is taken afresh.</param>
    internal void AppendPoseStateHash(ref ProbeHash hash, bool recompute = false) =>
        FoldSlotDigests(component: SlotHashComponent.PopulationPose, hash: ref hash, recompute: recompute);
    /// <summary>Folds the producers' flock and cadence state (<see cref="WorldStateHashComponent.Flock"/>), one digest
    /// a slot.</summary>
    /// <param name="hash">The running hash.</param>
    /// <param name="recompute">Whether every slot's digest is taken afresh.</param>
    internal void AppendFlockStateHash(ref ProbeHash hash, bool recompute = false) =>
        FoldSlotDigests(component: SlotHashComponent.Flock, hash: ref hash, recompute: recompute);
    /// <summary>Folds the producers' navigation state (<see cref="WorldStateHashComponent.Navigation"/>), one digest a
    /// slot.</summary>
    /// <param name="hash">The running hash.</param>
    /// <param name="recompute">Whether every slot's digest is taken afresh.</param>
    internal void AppendNavigationStateHash(ref ProbeHash hash, bool recompute = false) =>
        FoldSlotDigests(component: SlotHashComponent.Navigation, hash: ref hash, recompute: recompute);

    // Folds one digest a slot, in slot order. A slot nothing noted since its digest was taken, under the same fold
    // epoch, folds that digest: everything these components read is behind a door that notes the slot (the body's
    // holders, the entry's doors, its navigation state's setters, a change of occupant). A checked fold re-takes a few
    // cached digests a fold and reports any that differ.
    private void FoldSlotDigests(ref ProbeHash hash, SlotHashComponent component, bool recompute) {
        _ = m_slotNotes.Publish();

        var cache = m_slotHashCaches[(int)component];
        var versions = m_slotNotes.Versions;

        cache.Ensure(capacity: Capacity);
        hash.Add(value: ((uint)Capacity));
        for (var index = 0; (index < Capacity); index++) {
            ulong digest;

            if (!recompute && (cache.Epochs[index] == m_foldEpoch) && (cache.Versions[index] == versions[index])) {
                digest = cache.Digests[index];
            } else {
                digest = SlotComponentDigest(component: component, index: index);
                if (!recompute) {
                    cache.Digests[index] = digest;
                    cache.Versions[index] = versions[index];
                    cache.Epochs[index] = m_foldEpoch;
                }
            }
            hash.Add(value: digest);
        }
        if (m_slotNotes.Checked && !recompute && (Capacity > 0)) {
            const int Sample = 4;

            for (var checkedCount = 0; (checkedCount < Math.Min(val1: Sample, val2: Capacity)); checkedCount++) {
                var index = (int)(cache.SampleCursor++ % (ulong)Capacity);

                if (cache.Epochs[index] != m_foldEpoch) { continue; }

                var fresh = SlotComponentDigest(component: component, index: index);

                if (fresh != cache.Digests[index]) {
                    m_slotNotes.ReportStale(fault: $"slot {index}: the cached {component} digest {cache.Digests[index]:X16} differs from its fresh fold's {fresh:X16}, so a write reached the slot without noting it");
                    cache.Digests[index] = fresh;
                }
            }
        }
    }
    private ulong SlotComponentDigest(SlotHashComponent component, int index) {
        var digest = ProbeHash.Create();

        switch (component) {
            case SlotHashComponent.PopulationPose:
                WorldReplaySnapshot.AppendBodyState(hash: ref digest, index: index, population: this);
                break;
            case SlotHashComponent.Flock:
                AppendFlockSlot(hash: ref digest, index: index);
                break;
            case SlotHashComponent.Navigation:
                AppendNavigationSlot(hash: ref digest, index: index);
                break;
            default:
                throw new ArgumentOutOfRangeException(paramName: nameof(component));
        }
        return digest.Value;
    }
}
