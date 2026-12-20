using Puck.Hosting.Jobs;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The door a continuation of a group's final lattice passes before it grows the group's reservation: the refinement
    // (Prepare) and the surface rows (PublishSurface). Each is an urgent job of its bake's owner holding one work
    // reference, never a second admission: its group's slot is resized to the continuation's peak, at once where the
    // account has room, or by the pool (JobAdmission over Group.Memory, the slot kept as the job settles) once the
    // account's room moves or nothing else of the bake's holds an admission, the job holding its place meanwhile and no
    // worker. Neither a worker nor the frame waits for growth.
    [Puck.Abstractions.CodeIdentityBoundary]
    private sealed class Refinement(SdfMeshPathBake bake, Group group, FinalLattice final, bool waiting,
        Action<SdfMeshPathBake, Group, FinalLattice> run) {
        private static int WaitingCount;
        private static int RefiningCount;

        // Whether the refinement still waits for the pool to admit it, counted in WaitingCount until it runs or is dropped.
        private bool m_waiting = waiting;

        // The refinements every bake holds waiting for room, and those running.
        public static int Waiting => Volatile.Read(location: ref WaitingCount);
        public static int Refining => Volatile.Read(location: ref RefiningCount);

        // Queues a continuation of a group's final lattice behind the reservation of `peak` bytes for its group.
        public static void Enqueue(SdfMeshPathBake bake, Group group, FinalLattice final, long peak,
            Action<SdfMeshPathBake, Group, FinalLattice> run) {
            if (!group.QueueWork()) { return; }

            var admission = default(JobAdmission);
            var waiting = !bake.TryReserveWork(group: group, peak: peak);

            if (!waiting) { bake.ReleaseClaim(group: group); }

            if (waiting) {
                _ = Interlocked.Increment(location: ref bake.m_accounts.RefinementWaits);
                SdfMeshBakeReport.RefinementDeferred(account: bake.HostAccount, claim: bake.ClaimFloorOf(group: group), held: group.Memory.Bytes, peak: peak, refining: Refining,
                    residency: bake.Residency, selector: group.Selector, waiting: Interlocked.Increment(location: ref WaitingCount));
                admission = new JobAdmission(memory: group.Memory, peak: peak) { KeepsReservation = true };
            }

            var next = new Refinement(bake: bake, final: final, group: group, run: run, waiting: waiting);

            bake.EnqueueStage(admission: admission, dropped: next.Dropped, group: group, urgent: true, work: next.Run);
        }

        private bool Current => RefinementIsCurrent(final: final, group: group);

        // Runs the continuation once its reservation is held; a group retired or refined again meanwhile runs nothing.
        private void Run() {
            EndWaiting();
            if (!Current) { return; }
            // The continuation holds its own peak now, the claim's purpose (ClaimFloorOf).
            bake.ReleaseClaim(group: group);
            group.HoldRefinement();
            _ = Interlocked.Increment(location: ref RefiningCount);
            try {
                run(bake, group, final);
            } finally {
                _ = Interlocked.Decrement(location: ref RefiningCount);
            }
        }
        // A continuation the pool discards unrun waits for room no longer.
        private void Dropped() => EndWaiting();
        private void EndWaiting() {
            if (!m_waiting) { return; }
            m_waiting = false;
            _ = Interlocked.Decrement(location: ref WaitingCount);
        }
    }

    private static bool RefinementIsCurrent(Group group, FinalLattice final) =>
        (!group.Retired && ReferenceEquals(objA: group.Final, objB: final));
    // What a final lattice holds while its slabs are sampled, before Prepare builds anything from them: a value and a
    // material a sample its band stores (FinalLattice.Samples), which is what a group's admission promises.
    private static long SampledPeakOf(FinalLattice final) => SdfLatticeSamples.BytesOf(band: final.Band);
    // Ends a group's wait for its first stage (SdfMeshBakeBacklog counts the groups still on their way): at the stage's
    // queueing, or its refinement's, so a refinement waiting for room never reads as the pool's.
    private static void EndLead(Group group) => group.EndAwaiting();
}
