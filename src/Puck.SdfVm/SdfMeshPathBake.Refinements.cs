using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The refinement queue: the door of a group's finishing job. A group's sampling job holds a slot of the authoring pool
    // for what its final lattice holds while its slabs are sampled and what planning its refinement holds
    // (AdmissionPeakOf); the last slab's answer plans the refinement (PlanRefinement), counting the fine samples it will
    // measure before any storage for them exists. The finishing job (the refinement, the surface rows, the creases, the
    // material points, the contour and the landing) is sized from that plan (PeakOf, with the plan's count), so a planned
    // lattice waits here, holding its sampling slot and no worker, until the pool gives it a slot that holds that peak.
    // Finishing work comes before any new group: no group is admitted while a refinement waits here (Refinement.Waiting,
    // read by the take), so a slot given back reaches this queue's head before any admission can take it.
    //
    // Invariant: a refinement starts only with its finishing slot held, and no bake worker waits on the memory account
    // for it. The one door is Refinement.Start, the queue's dequeue: the only code that constructs a started refinement,
    // which Prepare refuses otherwise, and it asks the account without waiting (Owner.TryReserve with finishing), so a
    // refused head stays queued and the caller carries on. Workers never wait on the account anywhere else either: the
    // pool's threads are marked so the account's one waiting door answers at once (MemoryAccount.NeverWaitOnThisThread).
    //
    // The same door admits a group's contour (AwaitContourRoom): once its surface rows are chosen its crossings are known,
    // and the group's finishing reservation grows to cover what the contour will hold before the rows are answered.
    //
    // Invariant: the queue always moves. Every entry holds a slot it took earlier (its sampling slot, or its finishing
    // slot growing for its contour), so the door asks every entry in order and starts each one whose peak it can reserve,
    // leaving a refused entry in its place: an entry waiting behind a refused head may hold the very slot the head waits
    // for. A finishing reservation may take the pool's progress slot, which nothing else takes, and an entry past the
    // largest class grows it by the free slots, keeping what it has while it waits for the rest: no group is admitted
    // while it waits, so the jobs still running end and their slots come to it. It runs once it holds its peak, or once
    // every other slot holder waits at this door or holds a readback window, when no slot can come back: it is then
    // larger than the pool, and runs past it, counted (MemoryAdmissionReading.PastPool). So while the progress slot is
    // free the first refused entry takes it, and an entry holding it always comes to run. No admission is ever forced.
    //
    // The queue is one for every bake in the process, served by its bake's weight (SdfMeshPathBake.Weight) and then in
    // arrival order, so the residencies' bakes draw on one pool in one order, the world the player sees first. A large
    // entry refused while smaller ones behind it start does not starve: no group is admitted while any entry waits, so
    // the entries that start finish and give their slots back, and none takes their place. A refined group's answers need
    // nothing of the door's: its bake holds its readback window from before the group was admitted until its last answer
    // ends (PromiseReadback, GroupTally).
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
                // A pass that starts nothing and refuses an entry for the first time runs once more: that entry now waits
                // at the door, and an entry asked before it in the pass may hold the progress slot, which starts past the
                // pool once every other holder waits (Owner.TryReserve with finishing), with no later call here to ask
                // it again.
                if (Pass(dropped: ref dropped, started: ref started) && (started is null)) { _ = Pass(dropped: ref dropped, started: ref started); }
                Volatile.Write(location: ref WaitingCount, value: Queue.Count);
            }
            if (dropped is not null) {
                foreach (var refinement in dropped) { refinement.Group.EndWork(); }
            }
            if (started is not null) {
                foreach (var refinement in started) { refinement.m_run(refinement); }
            }
        }
        // Under Gate: asks every entry in order, starting each one whose peak the account reserves and dropping those whose
        // groups their bakes no longer hold. Whether an entry was refused for the first time.
        private static bool Pass(ref List<Refinement>? dropped, ref List<Refinement>? started) {
            var at = 0;
            var newlyRefused = false;

            while (at < Queue.Count) {
                var next = Queue[at];
                var group = next.Group;

                if (!RefinementIsCurrent(group: group, final: next.Final)) {
                    Queue.RemoveAt(index: at);
                    (dropped ??= []).Add(item: next);
                    continue;
                }

                var peak = next.Peak;

                // A refused entry stays in its place and the door asks the next: every entry holds a slot it took
                // earlier, so one waiting behind a refused head could hold the very slot the head waits for.
                if (!group.Memory.TryReserve(finishing: true, peak: peak)) {
                    if (!next.m_reported) {
                        next.m_reported = true;
                        newlyRefused = true;
                        _ = Interlocked.Increment(location: ref next.Bake.m_accounts.RefinementWaits);
                        SdfMeshBakeReport.RefinementDeferred(account: next.Bake.HostAccount, peak: peak, refining: RefiningCount, residency: next.Bake.Residency, selector: group.Selector, waiting: Queue.Count);
                    }
                    at++;
                    continue;
                }
                Queue.RemoveAt(index: at);
                RefiningCount++;
                next.m_hold(group);
                next.Started = true;
                (started ??= []).Add(item: next);
            }
            return newlyRefused;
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
        // Ends a started refinement's hold on the peak count once, after its peak narrowed or its stage ended, and runs the
        // door, since the slot it moved down from may start the head. On the refinement's worker, off any gate.
        public void Finish() {
            if (Interlocked.Exchange(location1: ref m_finished, value: 1) != 0) { return; }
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
    // material a sample its band stores (FinalLattice.Samples), which is what a group's admission promises.
    private static long SampledPeakOf(FinalLattice final) => SdfLatticeSamples.BytesOf(band: final.Band);

    // Ends a group's wait for its first stage (SdfMeshBakeBacklog counts the groups still on their way): at the stage's
    // queueing, or its refinement's, so a refinement waiting for room never reads as the pool's.
    private static void EndLead(Group group) => group.EndAwaiting();
}
