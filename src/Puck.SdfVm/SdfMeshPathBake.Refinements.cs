namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The refinement queue. A group's admission promises what its final lattice holds while its slabs are sampled and what
    // planning its refinement holds (AdmissionPeakOf), which is frames of GPU work; the last slab's answer plans the
    // refinement (PlanRefinement), counting the fine samples it will measure before any storage for them exists, and the
    // group narrows to what it holds. Its refinement (Prepare) is the stage that allocates the fine samples, so a planned
    // lattice waits here, holding its lattice, its plan and no worker, until the account has room for that exact peak
    // (PeakOf, with the plan's count). A refinement finishes a group the account admitted and gives its room back, so it
    // comes before any new group: no group is admitted while a refinement waits here (Refinement.Waiting, read by the
    // take), and the room the account gives back reaches this queue's head before any admission can take it.
    //
    // Invariant: a refinement starts only with its peak reservation held, and no bake worker waits on the memory account
    // for it. The one door is Refinement.Start, the queue's dequeue: the only code that constructs a started refinement,
    // which Prepare refuses otherwise, and it asks the account without waiting (Owner.TryReserve, TryReserveForced), so a
    // refused head stays queued and the caller carries on. Workers never wait on the account anywhere else either: the
    // pool's threads are marked so the account's one waiting door answers at once (MemoryAccount.NeverWaitOnThisThread).
    //
    // The queue is one for every bake in the process, served by its bake's weight (SdfMeshPathBake.Weight) and then in
    // arrival order, and a refused head holds its place: the room the account gives back goes to it before any
    // refinement queued behind it, so a large refinement never starves behind a stream of small ones of its own weight,
    // and the residencies' bakes draw on one room in one order, the world the player sees first. A refinement whose head
    // finds no room starts anyway as the process's one forced job (TryReserveForced) when no refinement holds its peak
    // anywhere, so the bake always progresses. The forced allowance covers the refinement's step alone: once Prepare has
    // narrowed the reservation to what it measured, Finish hands the allowance on (Owner.PassForced) and the group's GPU
    // rounds, contour and landing run on under the narrowed reservation, so the next head can start while they do. A
    // refined group's answers need no room of the door's: its bake holds its readback window from before the group was
    // admitted until its last answer ends (PromiseReadback, GroupTally).
    //
    // Invariant: the forced allowance never stays where no work it waits on can finish. A refinement that hands it on
    // past the passed total's cap keeps it until passed reservations narrow or end, or room comes back (the account
    // runs the pass again on every room signal); such a group is past its refinement, and its rounds, contour and landing
    // ask the allowance for nothing, so it ends and lets the allowance go whatever else waits for it. Every other forced
    // step a bake takes (its readback window, the few groups it admits past the room, ForcedAdmissions) hands the
    // allowance on at once, outside the cap (Owner.PassForced(bool)), so no queued refinement waits on a holder that waits
    // on that refinement.
    [Puck.Abstractions.CodeIdentityBoundary]
    private sealed class Refinement {
        private static readonly Lock Gate = new();
        // Under Gate: the refinements waiting, in arrival order; the refinements started whose peak is not yet narrowed to
        // what they measured (every bake's).
        private static readonly List<Refinement> Queue = [];
        private static int RefiningCount;
        // The queue's depth, readable without the gate.
        private static int WaitingCount;

        private Refinement(SdfMeshPathBake bake, Group group, FinalLattice final, long peak, Action<Group> hold, Action<Refinement> run) {
            Bake = bake;
            Group = group;
            Final = final;
            Peak = peak;
            m_hold = hold;
            m_run = run;
        }

        public SdfMeshPathBake Bake { get; }
        public Group Group { get; }
        public FinalLattice Final { get; }
        private long Peak { get; }
        // Whether the door has reserved its peak and handed it to a worker: set only by Start.
        public bool Started { get; private set; }

        private bool m_reported;
        private int m_finished;
        private readonly Action<Group> m_hold;
        private readonly Action<Refinement> m_run;

        // Gets the refinements waiting for room, every bake's.
        public static int Waiting => Volatile.Read(location: ref WaitingCount);
        // Gets the refinements started and not yet narrowed to what they measured, every bake's.
        public static int Refining {
            get {
                lock (Gate) { return RefiningCount; }
            }
        }

        // Queues a group's refinement, its final lattice sampled whole, and runs the door. The group's job count is taken
        // here and held while it waits, so its workspace stays until its refinement runs or the queue drops it. Off any
        // bake's gate.
        public static void Enqueue(SdfMeshPathBake bake, Group group, FinalLattice final, long peak, Action<Group> hold, Action<Refinement> run) {
            if (!group.QueueWork()) { return; }
            var weight = bake.Weight;

            lock (Gate) {
                // Behind every refinement of a residency at least as heavy, ahead of every lighter one's: a world the
                // player sees through a window waits at the door for the world they stand in.
                var at = Queue.Count;

                while ((at > 0) && (Queue[(at - 1)].Weight < weight)) { at--; }
                Queue.Insert(index: at, item: new Refinement(bake: bake, final: final, group: group, peak: peak, hold: hold, run: run) { Weight = weight });
                Volatile.Write(location: ref WaitingCount, value: Queue.Count);
            }
            Start();
        }
        // The bake's weight when the refinement was queued, which places it at the door.
        private double Weight { get; init; }
        // The door: starts the queue's head while the account has room for its peak, each on the bake's pool ahead of every
        // queued stage, and drops the refinements of groups their bakes no longer hold. Asks the account without waiting and
        // returns once the head is refused or the queue is empty. Off any bake's gate: a refusal can make the account
        // collect (MemoryAccount reclaims for authoring), which a bake's gate must not be held across.
        public static void Start() {
            if (Waiting == 0) { return; }

            List<Refinement>? dropped = null;
            List<Refinement>? started = null;

            lock (Gate) {
                while (Queue.Count > 0) {
                    var next = Queue[0];
                    var group = next.Group;

                    if (!RefinementIsCurrent(group: group, final: next.Final)) {
                        Queue.RemoveAt(index: 0);
                        (dropped ??= []).Add(item: next);
                        continue;
                    }

                    var peak = next.Peak;

                    if (!group.Memory.TryReserve(peak: peak) && ((RefiningCount > 0) || !group.Memory.TryReserveForced(peak: peak))) {
                        if (!next.m_reported) {
                            next.m_reported = true;
                            _ = Interlocked.Increment(location: ref next.Bake.m_accounts.RefinementWaits);
                            SdfMeshBakeReport.RefinementDeferred(account: next.Bake.HostAccount, peak: peak, refining: RefiningCount, residency: next.Bake.Residency, selector: group.Selector, waiting: Queue.Count);
                        }
                        break;
                    }
                    Queue.RemoveAt(index: 0);
                    RefiningCount++;
                    next.m_hold(group);
                    next.Started = true;
                    (started ??= []).Add(item: next);
                }
                Volatile.Write(location: ref WaitingCount, value: Queue.Count);
            }
            if (dropped is not null) {
                foreach (var refinement in dropped) { refinement.Group.EndWork(); }
            }
            if (started is not null) {
                foreach (var refinement in started) { refinement.m_run(refinement); }
            }
        }
        // Drops a bake's waiting refinements, for its residency released. Off the bake's gate.
        public static void Drop(SdfMeshPathBake bake) {
            List<Refinement>? dropped = null;

            lock (Gate) {
                for (var index = (Queue.Count - 1); (index >= 0); index--) {
                    if (!ReferenceEquals(objA: Queue[index].Bake, objB: bake)) { continue; }
                    (dropped ??= []).Add(item: Queue[index]);
                    Queue.RemoveAt(index: index);
                }
                Volatile.Write(location: ref WaitingCount, value: Queue.Count);
            }
            if (dropped is null) { return; }
            foreach (var refinement in dropped) { refinement.Group.EndWork(); }
        }
        // Ends a started refinement's hold on the peak count and on the forced allowance once, after its peak narrowed or
        // its stage ended, and runs the door, since the room it gave back may start the head. On the refinement's worker,
        // off any gate.
        public void Finish() {
            if (Interlocked.Exchange(location1: ref m_finished, value: 1) != 0) { return; }
            Group.Memory.PassForced();
            lock (Gate) { RefiningCount--; }
            Start();
        }
    }

    private static bool RefinementIsCurrent(Group group, FinalLattice final) =>
        !group.Retired && ReferenceEquals(objA: group.Final, objB: final);

    // Hands a started refinement to the pool ahead of every queued stage, under the job its queueing took.
    private void Run(Refinement refinement) => EnqueueStage(group: refinement.Group, urgent: true, work: () => {
        try {
            Prepare(refinement: refinement);
        } finally {
            refinement.Finish();
        }
    });

    // What a final lattice holds while its slabs are sampled, before Prepare builds anything from them: a value and a
    // material a sample (FinalLattice's two buffers), which is what a group's admission promises.
    private static long SampledPeakOf(FinalLattice final) => checked(((long)final.Lattice.Samples) * (sizeof(float) + sizeof(int)));

    // Ends a group's wait for its first stage (SdfMeshBakeBacklog counts the groups still on their way): at the stage's
    // queueing, or its refinement's, so a refinement waiting for room never reads as the pool's.
    private static void EndLead(Group group) => group.EndAwaiting();
}
