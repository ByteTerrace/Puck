using System.Diagnostics;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    [CodeIdentityBoundary]
    private static class BakeWorkers {
        // The work waiting off the frame's thread (a store load, a contour stage, a landing) for every bake in the process,
        // each for its group; the lattice answers, which every later stage of their groups waits on, taken first in the
        // order they arrived; and the workers taking them. One pool serves every residency's bake, so residencies baking
        // together share the processors rather than each taking all of them. The workers are threads of the pool's own, one
        // a processor at normal priority, started with the first work queued: a bake's stages run for seconds, and held as
        // shared thread-pool items they kept the process's other pool work waiting while the runtime injected threads. An
        // idle worker blocks on an operating-system semaphore, so nothing spins.
        private static readonly Lock WorkGate = new();
        // Every change a bake's groups see happens inside a pool work item (a stage, a contour or an answer) or a batch's
        // reader (Progressed), so their completions are the producer signal an offline caller waits on (WaitForProgress). A
        // System.Threading.Lock has no Monitor.Wait, so the count has its own monitor.
        private static readonly object ProgressGate = new();

        private static long ProgressCount;

        // Each queued stage with its size: the triangles of a mesh piece it levels (LandPieces), zero for any other stage.
        private static readonly List<(Group Group, Action Work, int Size)> WorkQueue = [];
        private static readonly Queue<Action> AnswerQueue = new();
        // The work items taken and not yet finished, under WorkGate: with both queues empty, the pool holds no work when this
        // is zero (Idle).
        private static int RunningItems;

        // The workers: one a processor.
        private static readonly int Workers = Math.Max(val1: 1, val2: Environment.ProcessorCount);
        // The workers' threads, started with the first work queued, and the semaphore an idle worker waits on. Under
        // WorkGate: the workers waiting for work, and the wakes released that no worker has taken yet, never more than the
        // queued work an idle worker could take.
        private static Thread[]? WorkerThreads;
        private static readonly Semaphore WorkWake = new(initialCount: 0, maximumCount: int.MaxValue);
        private static int IdleWorkers;
        private static int PendingWakes;
        // Whether a worker waits with no wake on its way, read without the gate as a hint: a stage's forks (the contour's
        // placement, the surface rows) take helpers only then, since while every worker is busy the runtime's thread pool
        // reads idle but its threads would only take processors from the workers.
        public static Func<bool> HelpersIdle { get; } = static () => (Volatile.Read(location: ref IdleWorkers) > Volatile.Read(location: ref PendingWakes));

        // Queues a group's work off the frame's thread, taken by priority (TakeWork) or, urgent, before any other in the
        // order it came, and starts a worker for it if one is free. Work that takes the bake's gate waits while a caller
        // holds it, as a restart does.
        public static bool Schedule(SdfMeshPathBake owner, Group group, Action work, int size = 0) {
            if (!group.QueueWork()) { return false; }
            // The first stage queued after a group's admission ends its lead.
            EndLead(group: group);
            Enqueue(owner: owner, group: group, size: size, urgent: false, work: work);
            return true;
        }

        // Advances Progress and wakes its waiters: a pool worker finishing a work item does, and so does a batch's reader
        // (SdfMeshBakeGpuWork) once it has answered the batch, since a field slice's answer queues no work item.
        public static void Progressed() {
            lock (ProgressGate) {
                ProgressCount++;
                Monitor.PulseAll(obj: ProgressGate);
            }
        }

        // Queues work for which the group's job count is already taken (Group.QueueWork). A stage the host memory account
        // refused starts its group's final lattice again under a larger admission (Readmit); any other stage that throws
        // finishes its group with no new mesh (Fail), so its reservation and workspace are released and the bake still
        // settles. An urgent answer runs even once its group retires, since it holds its answered samples and lets them go.
        public static void Enqueue(SdfMeshPathBake owner, Group group, Action work, bool urgent, int size = 0) {
            void Run() {
                try {
                    if (urgent || !group.Retired) { work(); }
                } catch (Exception exception) {
                    if (HostMemoryRefusedException.Of(exception: exception) is { } refused) {
                        owner.Readmit(group: group, refused: refused);
                    } else {
                        owner.Fail(exception: exception, group: group);
                    }
                } finally {
                    group.EndWork();
                    owner.Offer();
                    // A stage that ended may have given room back (a group done lets its reservation go), which the
                    // refinement queue's head may be waiting for.
                    Refinement.Start();
                }
            }
            lock (WorkGate) {
                if (urgent) {
                    AnswerQueue.Enqueue(item: Run);
                } else {
                    WorkQueue.Add(item: (group, Run, size));
                }
                StartWorkers();
            }
        }

        // The pool's queued stages, every residency's.
        public static int QueuedStages() {
            lock (WorkGate) { return WorkQueue.Count; }
        }
        // Whether the pool's stages, those queued and those of groups admitted and still on their way (awaiting), fill the
        // rounds of the workers an admission's lead is priced at (SdfMeshBakeBacklog): a group admitted beyond that would only
        // hold its lattice in the queue. Counts only, so the answer is the same on a fast frame or a slow one.
        public static bool Backlogged(int queued, int awaiting) => SdfMeshBakeBacklog.Holds(stages: (queued + awaiting), workers: Workers);
        // Whether the pool holds no work: nothing queued, answered or running.
        public static bool Idle() {
            lock (WorkGate) { return ((WorkQueue.Count + AnswerQueue.Count + RunningItems) == 0); }
        }
        // Wakes idle workers for the queued work no woken worker will take, starting the workers on the first call. Called
        // only with WorkGate held, after work is queued.
        private static void StartWorkers() {
            if (WorkerThreads is null) {
                WorkerThreads = new Thread[Workers];
                for (var index = 0; (index < WorkerThreads.Length); index++) {
                    WorkerThreads[index] = HostThreads.Start(start: Work, name: $"Puck mesh bake worker {index}", threadClass: HostThreadClass.Background);
                }
            }

            var wakes = (Math.Min(val1: IdleWorkers, val2: (WorkQueue.Count + AnswerQueue.Count)) - PendingWakes);

            if (wakes <= 0) { return; }
            PendingWakes += wakes;
            _ = WorkWake.Release(releaseCount: wakes);
        }

        // A worker: runs the queued work, answers first, then the highest priority, and waits for more once none is queued.
        // It never waits on the memory account: work the account has no room for waits in a queue holding no worker (the
        // refinement queue, a parked copy, a declined load's reload), so the account's one waiting door answers at once here.
        private static void Work() {
            Puck.Hosting.Jobs.MemoryAccount.NeverWaitOnThisThread();
            while (true) {
                if (TakeWork() is not { } work) {
                    // Idle only with nothing queued, under the gate the queuing side wakes idle workers under, so no work
                    // queued meanwhile goes unwoken.
                    lock (WorkGate) {
                        if ((WorkQueue.Count + AnswerQueue.Count) > 0) { continue; }
                        IdleWorkers++;
                    }
                    // The jobs this worker ran freed their native workspace into its own heap, which only this thread can
                    // give back to the allocator's arenas.
                    _ = Puck.Hosting.Jobs.MemoryAccount.Shared.WaitIdle(state: WorkWake, wait: static (wake, timeout) => wake.WaitOne(timeout: timeout));
                    lock (WorkGate) {
                        IdleWorkers--;
                        PendingWakes--;
                    }
                    continue;
                }

                // A work item that throws has already settled what it owns (a group's stage fails its group; an answer
                // returns its batch's unanswered lattices), so the line names the fault, out of memory included, and the
                // worker carries on rather than ending silently.
                try {
                    work();
                } catch (Exception exception) {
                    SdfMeshBakeReport.WorkFailed(exception: exception);
                } finally {
                    lock (WorkGate) { RunningItems--; }
                    Progressed();
                }
            }
        }

        // The heaviest bake whose take last found no room for a group, and when: a lighter bake takes no admission past the
        // room while it stands (WantsRoom), so the room past the account's goes to the world the player sees first. A want
        // older than RoomWantTicks has lapsed: its bake has stopped asking (it was parked, retired or found room).
        private static readonly Lock RoomWantGate = new();
        private static double RoomWantWeight;
        private static long RoomWantAt;
        private static readonly long RoomWantTicks = (Stopwatch.Frequency / 2);

        // Whether a heavier bake than this one wanted room within RoomWantTicks: this bake then admits no group at all, within
        // the room or past it, so the room a heavier world waits for is never spent by a lighter one first.
        public static bool HeavierWantsRoom(double weight) {
            var now = Stopwatch.GetTimestamp();

            lock (RoomWantGate) { return (((now - RoomWantAt) <= RoomWantTicks) && (weight < RoomWantWeight)); }
        }
        // Records that this bake's take found no room for a group, and answers whether it may take an admission past the
        // room: no heavier bake has wanted room within RoomWantTicks.
        public static bool WantsRoom(double weight) {
            var now = Stopwatch.GetTimestamp();

            lock (RoomWantGate) {
                if (((now - RoomWantAt) > RoomWantTicks) || (weight >= RoomWantWeight)) {
                    (RoomWantWeight, RoomWantAt) = (weight, now);
                    return true;
                }
                return false;
            }
        }

        // Takes the earliest queued answer, else the queued work of the heaviest residency (Weight) whose group ranks highest
        // (RankOf: in view first, then by priority), the largest (a mesh piece's triangles, LandPieces) and then the earliest
        // queued among equals, or null when none is queued. A taken item counts as running (RunningItems) until its worker
        // finishes it. A group's rank is read as the frame thread last left it.
        private static Action? TakeWork() {
            lock (WorkGate) {
                if (AnswerQueue.TryDequeue(result: out var answer)) {
                    if ((AnswerQueue.Count + WorkQueue.Count) > 0) { SdfMeshBakeReport.PoolSaturated(); }
                    RunningItems++;
                    return answer;
                }

                var best = -1;

                // Work of a group its bake no longer plans (a program replaced it, or its residency was released) is dropped
                // before it runs.
                DropRetiredUnderGate();
                var bestRank = float.NegativeInfinity;
                var bestWeight = double.NegativeInfinity;

                for (var index = 0; (index < WorkQueue.Count); index++) {
                    var group = WorkQueue[index].Group;
                    var weight = (group.Owner?.Weight ?? 1.0);
                    var rank = RankOf(group: group);
                    var better = ((best < 0) || (weight > bestWeight) || ((weight == bestWeight) && ((rank > bestRank) || ((rank == bestRank) && (WorkQueue[index].Size > WorkQueue[best].Size)))));

                    if (better) { (best, bestRank, bestWeight) = (index, rank, weight); }
                }
                if (best < 0) { return null; }

                var work = WorkQueue[best].Work;

                WorkQueue.RemoveAt(index: best);
                // Work still queued behind this take means every worker is busy: the tail the done line reports starts
                // after the last such take.
                if (WorkQueue.Count > 0) { SdfMeshBakeReport.PoolSaturated(); }
                RunningItems++;
                return work;
            }
        }

        public static long Progress {
            get {
                lock (ProgressGate) { return ProgressCount; }
            }
        }
        public static bool WaitForProgress(long since, TimeSpan timeout) {
            lock (ProgressGate) {
                if (ProgressCount != since) { return true; }

                return (Monitor.Wait(obj: ProgressGate, timeout: timeout) && (ProgressCount != since));
            }
        }

        public static (int Queued, int Answers, int Running, int Idle, int Workers) Read() {
            lock (WorkGate) { return (WorkQueue.Count, AnswerQueue.Count, RunningItems, IdleWorkers, Workers); }
        }

        public static void DropRetired() {
            lock (WorkGate) { DropRetiredUnderGate(); }
        }

        private static void DropRetiredUnderGate() =>
            _ = WorkQueue.RemoveAll(match: static item => { if (!item.Group.Retired) { return false; } item.Group.EndWork(); return true; });
    }
}
