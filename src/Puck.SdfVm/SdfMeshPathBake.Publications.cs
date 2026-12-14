using System.Collections.Concurrent;
using System.Diagnostics;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The bake's gate (m_gate) is taken only by the threads that prepare, take, observe and describe the bake: the frame's
    // thread, its pack lane (which also start the composition's builds and take their plan's snapshot, PlanAhead), the
    // demand measure's lane, a verb's. A pool worker never takes it, since a
    // unit never takes a lock the frame holds (J1): what a stage changes of the bake's state it hands over as a
    // publication (Publish), queued here without a lock and applied under the gate by the gate's next holder as that
    // holder enters it and as it leaves it (ApplyPublications), before the release settles the bake's completion and
    // publishes what the bake owes. A publication is the section a stage would have held the gate for: it reads and
    // writes the bake's state whole, schedules the group's next stage (a job's submission, never the work itself) and
    // gives back what the stage let go of; the stage's own work, and anything array-sized, stays on the worker.
    //
    // Invariant: the bake's state still changes only under the gate, and a worker's change waits for no frame. Enforced
    // by the one door (Publish) every section a worker runs passes, and by GateScope, the one entry to the gate, which
    // applies the queue at the outermost entry and release; a worker offers the bake's work as it publishes (Offer), so
    // the take that wakes applies what it published. Publications from one stage apply in the order it made them, and a
    // group's publication holds the group's work (Group.HoldWork) until it is applied, so its workspace stays until then.
    private readonly ConcurrentQueue<Publication> m_publications = new();

    // One section a worker handed to the gate's holder: the group it changes (null for none), the site it would have held
    // the gate at, which the done line accounts its hold under, and the section itself.
    private readonly record struct Publication(Group? Group, BakeGate Site, Action Apply);

    // Hands a section of a stage to the gate's next holder (the bake's publications above): in place of the gate, on a
    // pool worker or wherever the gate may be held by another thread. A section for a group takes a hold on the group's
    // work (the caller, a stage or an answer of the group, holds one already), given back once it is applied. A take
    // applies its own bake's publications as it enters the gate, so what it reads of the bake's producers
    // (ProducersRested) includes them.
    private void Publish(BakeGate site, Action apply, Group? group = null) {
        group?.HoldWork();
        m_publications.Enqueue(item: new Publication(Apply: apply, Group: group, Site: site));
        Offer();
        if (Volatile.Read(location: ref m_unattended)) { ApplyUnattended(); }
    }

    // While parked with interrupted work or retired, no frame enters the gate, so what its running units still publish is
    // applied by whichever thread finds the gate free (ApplyUnattended), and lets go of the groups' work and claims.
    private bool m_unattended;
    // Whether the calling thread is applying an unattended bake's publications, whose own releases leave the rest to it.
    [ThreadStatic] private static bool ApplyingUnattended;

    // Applies an unattended bake's publications on the calling thread while the gate is free, never waiting for it: a holder
    // finds what is queued as it releases (GateScope.Dispose), and a publisher after it, so each queued publication is
    // applied by one or the other. A waking frame takes the gate before resuming normal publication.
    private void ApplyUnattended() {
        if (ApplyingUnattended || m_gate.IsHeldByCurrentThread) { return; }
        ApplyingUnattended = true;
        try {
            while (!m_publications.IsEmpty && TryEnterGateNow(scope: out var scope, site: BakeGate.Read)) { scope.Dispose(); }
        } finally {
            ApplyingUnattended = false;
        }
    }

    // Under the gate, at its outermost entry and release (GateScope): applies every publication queued, in the order they
    // were made. A section that throws fails its group as a stage that throws does (Fail), and never escapes into the
    // holder's own work.
    private void ApplyPublications() {
        while (m_publications.TryDequeue(result: out var publication)) {
            var began = Stopwatch.GetTimestamp();

            try {
                publication.Apply();
            } catch (Exception exception) {
                try {
                    if (publication.Group is { } failed) { FailUnderGate(exception: exception, group: failed); } else { SdfMeshBakeReport.WorkFailed(exception: exception); }
                } catch (Exception failure) {
                    SdfMeshBakeReport.WorkFailed(exception: failure);
                }
            } finally {
                publication.Group?.EndWork();
                m_accounts.GateNested(held: (Stopwatch.GetTimestamp() - began), site: publication.Site);
            }
        }
    }
}
