using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The queue holds continuations, never a second admission. A queued job owns its inputs and one work
    // reference. Only the account knows whether that slot can grow. Neither worker nor frame waits for growth.
    [Puck.Abstractions.CodeIdentityBoundary]
    private sealed class Refinement(SdfMeshPathBake bake, Group group, FinalLattice final, long peak,
        Action<SdfMeshPathBake, Group, FinalLattice> run) {
        private static readonly Lock Gate = new();
        private static readonly List<Refinement> Queue = [];
        private static int WaitingCount;
        private static int RefiningCount;
        private readonly double m_weight = bake.Weight;
        private readonly SdfMeshPathBake m_bake = bake;
        private readonly Group m_group = group;
        private bool m_reported;

        public static int Waiting => Volatile.Read(ref WaitingCount);
        public static int Refining => Volatile.Read(ref RefiningCount);

        public static void Enqueue(SdfMeshPathBake bake, Group group, FinalLattice final, long peak,
            Action<SdfMeshPathBake, Group, FinalLattice> run) {
            if (!group.QueueWork()) { return; }
            var next = new Refinement(bake, group, final, peak, run);
            lock (Gate) {
                var at = Queue.Count;
                while (at > 0 && Queue[at - 1].m_weight < next.m_weight) { at--; }
                Queue.Insert(at, next);
                Volatile.Write(ref WaitingCount, Queue.Count);
            }
            Start();
        }

        // Takes also call here when room changed outside a bake worker. A contended pass is already servicing
        // this queue. Finishing a stage calls Start again after its job reference and storage have been released.
        public static void Start() {
            if (Waiting == 0 || !Gate.TryEnter()) { return; }
            List<Refinement>? dropped = null;
            List<Refinement>? started = null;
            try {
                var kept = 0;
                for (var at = 0; at < Queue.Count; at++) {
                    var next = Queue[at];
                    if (!next.Current) { (dropped ??= []).Add(next); }
                    else if (next.Ready()) { (started ??= []).Add(next); }
                    else { Queue[kept++] = next; }
                }
                Queue.RemoveRange(kept, Queue.Count - kept);
                Volatile.Write(ref WaitingCount, kept);
            } finally {
                Gate.Exit();
            }
            if (dropped is not null) {
                foreach (var next in dropped) { next.m_group.EndWork(); }
            }
            if (started is not null) {
                foreach (var next in started) {
                    next.m_group.HoldRefinement();
                    _ = Interlocked.Increment(ref RefiningCount);
                    next.m_bake.EnqueueStage(next.m_group, next.Run, urgent: true);
                }
            }
        }

        private bool Current => RefinementIsCurrent(m_group, final);

        private bool Ready() {
            if (m_group.Memory.TryReserve(peak)) { return true; }
            if (!m_reported) {
                m_reported = true;
                _ = Interlocked.Increment(ref m_bake.m_accounts.RefinementWaits);
                SdfMeshBakeReport.RefinementDeferred(account: m_bake.HostAccount, peak: peak, refining: Refining,
                    residency: m_bake.Residency, selector: m_group.Selector, waiting: Queue.Count);
            }
            return false;
        }

        private void Run() {
            try {
                if (Current) { run(m_bake, m_group, final); }
            } finally {
                _ = Interlocked.Decrement(ref RefiningCount);
            }
        }

        public static void Drop(SdfMeshPathBake bake) {
            List<Refinement>? dropped = null;
            lock (Gate) {
                for (var at = Queue.Count - 1; at >= 0; at--) {
                    if (Queue[at].m_bake != bake) { continue; }
                    (dropped ??= []).Add(Queue[at]);
                    Queue.RemoveAt(at);
                }
                Volatile.Write(ref WaitingCount, Queue.Count);
            }
            if (dropped is null) { return; }
            foreach (var next in dropped) { next.m_group.EndWork(); }
            Start();
        }
    }

    private static bool RefinementIsCurrent(Group group, FinalLattice final) =>
        !group.Retired && ReferenceEquals(objA: group.Final, objB: final);

    // What a final lattice holds while its slabs are sampled, before Prepare builds anything from them: a value and a
    // material a sample its band stores (FinalLattice.Samples), which is what a group's admission promises.
    private static long SampledPeakOf(FinalLattice final) => SdfLatticeSamples.BytesOf(band: final.Band);

    // Ends a group's wait for its first stage (SdfMeshBakeBacklog counts the groups still on their way): at the stage's
    // queueing, or its refinement's, so a refinement waiting for room never reads as the pool's.
    private static void EndLead(Group group) => group.EndAwaiting();
}
