using System.Diagnostics;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // Lists the groups whose geometry reads a frame input (SdfMeshInputs), after Restart planned the groups: a sampled
    // field's snapshot or an operand's snapped pose. With `indices`, the places a restart that keeps the rest set or moved
    // a group into are listed again and every other place keeps its entry, so the work is those places' and the readers'.
    private void ListReaders(IReadOnlyCollection<int>? indices = null) {
        if (indices is null) {
            m_inputReaders.Clear();
            for (var index = 0; (index < m_groups.Count); index++) {
                if (Reads(geometry: m_groups[index].Geometry)) { m_inputReaders.Add(item: index); }
            }
        } else {
            var changed = new HashSet<int>(collection: indices);
            var count = m_groups.Count;

            _ = m_inputReaders.RemoveAll(match: index => ((index >= count) || changed.Contains(item: index)));
            foreach (var index in changed) {
                if ((index < count) && Reads(geometry: m_groups[index].Geometry)) { m_inputReaders.Add(item: index); }
            }
        }
        m_operandReaders = 0;
        foreach (var index in m_inputReaders) { m_operandReaders += (m_groups[index].Geometry.ReadsOperands ? 1 : 0); }

        static bool Reads(SdfMeshGeometryBuilder geometry) => (geometry.ReadsSampled || geometry.ReadsOperands);
    }
    // Plans again, at a frame's inputs, the groups of the same program whose geometry hashed an input the frame no longer
    // holds: a snapshot its baked sampled set replaced, or an operand standing a step from where the geometry snapped it
    // (SdfMeshGeometryBuilder.OperandsMatch, one snap and compare an operand). Only a reader can (m_inputReaders), so the
    // work is the readers', never the whole plan's, and a frame whose sampled set stands visits only the operands'
    // readers. A reader still baking older inputs keeps baking them, and the newest plan waits as its successor, which the
    // frame after it lands starts (Promote): one bake of a group in flight, the latest inputs winning. A reader whose
    // successor already holds the frame's inputs is not planned again.
    /// <summary>The frames a moving operand stands at one snapped pose, after the frame that moved it there, before the
    /// group it cuts is planned again: long enough to let a blink or an eased transition pass through its steps without
    /// baking them, short enough that a cutter that comes to rest is baked within a tenth of a second.</summary>
    public const int OperandSettleFrames = 6;

    // Whether a group's operands have stood at one snapped pose for OperandSettleFrames successive frames.
    private static bool OperandsSettled(Group group, IReadOnlyList<DynamicTransform> transforms) {
        var signature = group.Geometry.OperandSignature(transforms: transforms);

        if (signature != group.SettlingSignature) {
            group.SettlingSignature = signature;
            group.SettlingFrames = 0;
            return false;
        }
        return (++group.SettlingFrames >= OperandSettleFrames);
    }
    // Takes a frame's baked sampled set as the one the bake plans at (m_sampled), before anything plans at the frame:
    // returns whether it moved, which Revisit then reads to visit every reader. A frame that keeps groups planned at the
    // set before passes here before it plans or places a group, so a group it places and the rungs it asks for
    // (StoredRung, RungOf) read the frame's set, never the one it replaced.
    private bool Resample(SdfSampledSet sampled) {
        if (ReferenceEquals(objA: sampled, objB: m_sampled)) { return false; }
        m_sampled = sampled;
        m_resamples++;
        ReclassifyReaderMisses(sampled: sampled);
        // A slice samples every baked handle.
        m_slice?.Reset();
        return true;
    }
    // Visits the input readers of a frame that keeps the groups planned before it, as every such frame does: an ordinary
    // frame of the held program and an adoption of a program's changes alike (PrepareFrame, Restart). With `resampled`
    // (Resample moved the set) every reader is visited; otherwise only the operands' readers, and nothing without any.
    // The visit is its own method so the closures it captures its locals in are allocated only when a frame reaches a
    // reader, not on every frame that returns here.
    private void Revisit(SdfFrame frame, bool resampled) {
        if (!resampled && (m_operandReaders == 0)) { return; }
        VisitReaders(frame: frame, resampled: resampled);
    }
    private void VisitReaders(SdfFrame frame, bool resampled) {
        var restarted = Stopwatch.GetTimestamp();
        var sampled = frame.Sampled.Baked;
        var transforms = frame.DynamicTransforms;

        List<Group>? stale = null;
        List<int>? indices = null;

        foreach (var index in m_inputReaders) {
            var group = m_groups[index];
            var geometry = group.Geometry;

            if (!resampled && !geometry.ReadsOperands) { continue; }
            if (resampled) { m_resampleGroups++; }
            if (Holds(geometry: geometry, sampled: sampled, transforms: transforms)) {
                // The inputs moved back to the ones the group bakes: a newer plan waiting on it is no longer newer.
                DropSuccessor(group: group);
                continue;
            }
            if ((group.Successor is { } successor) && Holds(geometry: successor.Geometry, sampled: sampled, transforms: transforms)) { continue; }
            // A moving operand is planned for once it stands still, not at every step it passes through: each step snaps
            // to a geometry no store holds, so following a cutter through a blink or a swap baked a new mesh every few
            // frames on the GPU, beside the frame. The settled poses repeat (an eye open or closed, a suit at rest), so
            // they are baked once and then answered by the store. The mesh drawn meanwhile shows the cut where the operand
            // last settled.
            if (!resampled && geometry.ReadsOperands && !OperandsSettled(group: group, transforms: transforms)) { continue; }
            (stale ??= []).Add(item: group);
            (indices ??= []).Add(item: index);
        }
        if (stale is null) { return; }

        var plans = new List<Group>(collection: stale);

        _ = SdfMeshBakeGroup.Refresh(
            create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
            farDistance: frame.PlanDistance,
            groups: plans,
            program: m_program!,
            sampled: sampled,
            stale: group => !group.Geometry.OperandsMatch(transforms: transforms),
            tier: Tiers(m_plan!, transforms: transforms),
            transforms: transforms
        );

        var started = new PlaceCounts();
        var leaders = Leaders(indices: m_inputReaders);
        var counts = Library.Inputs;

        for (var at = 0; (at < plans.Count); at++) {
            var old = stale[at];
            var plan = plans[at];

            if (ReferenceEquals(objA: old, objB: plan)) { continue; }
            plan.Live = true;
            if (!old.Geometry.OperandsMatch(transforms: transforms)) {
                m_operandReplans++;
                counts.Count(kind: SdfMeshInputs.Operand);
            } else {
                counts.Count(kind: SdfMeshInputs.Resampled);
            }
            if (!old.Done) {
                if (old.Successor is null) {
                    m_successors++;
                } else {
                    m_coalesced++;
                    counts.Count(kind: SdfMeshInputs.Coalesced);
                }
                old.Successor = plan;
                continue;
            }
            _ = Succeed(identity: Identity.Value, index: indices![at], leaders: leaders, old: old, plan: plan, started: ref started);
        }
        BeginOrphans(indices: m_inputReaders, started: ref started);
        BeginAccounts(cause: (resampled ? "resample" : "operand"), fresh: false, instances: frame.Program.Instances.Count, restarted: restarted, started: started);
    }
    // Whether a geometry holds a frame's inputs: the snapshots its sampled set carries and its operands' steps.
    private static bool Holds(SdfMeshGeometryBuilder geometry, SdfSampledSet sampled, IReadOnlyList<DynamicTransform> transforms) =>
        (geometry.SampledMatches(sampled: sampled) && geometry.OperandsMatch(transforms: transforms));
}
