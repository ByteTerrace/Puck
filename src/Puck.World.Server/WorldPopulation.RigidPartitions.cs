using System.Diagnostics;

using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

// THE RIGID ADVANCE SPLIT. A tick's rigid step (WorldPopulation.Rigid.cs) is a serial spine with two partitioned phases.
// The bodies the step integrates (the roster, ascending by entity index) fall in fixed partitions of RigidPartitionSlots
// consecutive entity indices, whichever thread runs one:
// - The probe phase: each body's contact generation against the static field (WorldBody.ProbeRigidSurface, one exact
//   query per surface within reach or one certified sweep of its predicted motion) and its surface manifold, loaded from
//   the body's own stored slots and associated with the probe's candidates.
// - The settle phase, after the solve: each body's commit (the solved motion, and the guard sweep that re-certifies one
//   that left the motion its probe certified) and its finish (support, rest hold and rest latch). A body's finish reads
//   its own commit and the step's contact table, never another body's commit, so each body settles whole.
// Serial on the forking thread: the roster and the late PrepareRigidStep of a body the tick's contacts woke (its action
// state writes the arena's register lanes, which one thread writes), the body pairs' manifolds (each reads two bodies
// and writes the shared partner index), the one FixedRigidWorld step (one Gauss-Seidel sweep over every manifold in
// canonical order, in which two manifolds sharing a body each read what the other wrote, and a pile of bodies is one
// island), and the store and release of every touched contact.
//
// The invariant: every body, stored contact, slot note and count after the step is the same at any worker count, and
// the same as one thread running the partitions in order. What enforces it:
// - Declared reads. Both phases read the contact field: the static colliders, and the attached and scatter colliders
//   RefreshAttached published before any body advanced this tick, which read no body's live pose. No pass, side or ride
//   mask is open on the set while the contacts resolve, and a rigid body holds none (WorldPopulation.Passes.cs), so its
//   queries are pure reads; the seam's ownership faces are derived before a fork starts (OwnershipFaces). The probe
//   phase reads each body's own pose, motion and stored contacts; the settle phase each body's own solver view, the
//   roster's solver views and the step's contact table and partner index, which only the forking thread writes, before
//   the fork.
// - Partition-owned writes. A partition writes its own bodies (pose, motion, clocks, diagnostics, refusal), their own
//   adjacency correction budgets (AdmitAdjacencyResponse admits only the body its thread is stepping, MovingBody), and its
//   own surfaces, candidates, probes, manifolds, guard count and WorldBodyStepLog, and its contact queries borrow only
//   from the partition's own ScratchContext (bound to each body it steps, WorldBody.BindScratch). Each body's slot notes append to its
//   own partition's list, assigned on the forking thread first (SlotNotes.Assign). The shared mutators throw while a
//   fork runs (m_partitioned, ThrowIfPartitioned), so a step that reached one fails at one worker as at many.
// - A fixed commit order. The partitions are a function of the roster alone; at each join their logs, surface contacts
//   and counts merge in ascending partition order, which is the roster's order: the order one thread probing and
//   settling the roster makes them in.
public sealed partial class WorldPopulation {
    /// <summary>The entity indices one rigid partition spans: the bodies of a rigid step whose index falls in one run of
    /// this many consecutive slots, which is also the slot-notes partition their writes append to.</summary>
    public const int RigidPartitionSlots = HashSegmentSlots;

    private RigidPartition?[] m_rigidPartitions = [];
    // The partitions holding at least one of the step's bodies, in ascending order.
    private readonly List<RigidPartition> m_activeRigidPartitions = [];
    private RigidPartitionRun? m_rigidRun;

    // One partition's share of a rigid step: its run of the roster, and what each of its bodies' phases produced, by the
    // body's place in the run. Retained from step to step, so a warm step allocates nothing.
    private sealed class RigidPartition {
        // The run of the roster the partition holds: ordinals [Start, Start + Count).
        public int Start;
        public int Count;
        public readonly RigidSurface[] Surfaces = new RigidSurface[WorldBody.MaximumRigidSurfaces];
        public readonly List<FixedTwoBodyContact> Candidates = [];
        public readonly RigidSurfaceProbe[] Probes = new RigidSurfaceProbe[RigidPartitionSlots];
        // Each body's surface manifold, and whether its probe produced the candidates of one.
        public readonly FixedRigidManifold[] SurfaceManifolds = new FixedRigidManifold[RigidPartitionSlots];
        public readonly bool[] Touched = new bool[RigidPartitionSlots];
        public int GuardSweeps;
        public readonly WorldBodyStepLog Log = new();
        // The context the partition's bodies' contact queries borrow from (WorldBody.BindScratch): their candidate lists
        // and the scatter compositions they reach.
        public readonly ScratchContext Scratch = new();
        // The Stopwatch ticks the partition's latest run of each phase took: what the next fork of that phase cuts its
        // jobs by. A scheduling reading only: a fork and a serial pass run the same partitions alike.
        public long ProbeTicks;
        public long SettleTicks;
    }
    // The two partitioned phases of a rigid step.
    private enum RigidPhase : byte {
        Probe,
        Settle,
    }

    // The work of one fork: which phase runs, and the jobs it hands out. A job is a run of consecutive active partitions
    // of about equal measured weight, so a fork costs a few wakes, not one a partition; which job runs a partition
    // changes nothing it writes.
    private sealed class RigidPartitionRun(WorldPopulation owner) : IJobPartitions {
        public RigidPhase Phase;
        public readonly PartitionJobs Jobs = new();

        public void Run(int partition) {
            var partitions = owner.m_activeRigidPartitions;

            for (var at = Jobs.Start(job: partition); (at < Jobs.End(job: partition)); at++) {
                var rigid = partitions[at];
                var started = Stopwatch.GetTimestamp();

                if (Phase == RigidPhase.Probe) {
                    owner.ProbeRigidPartition(partition: rigid);
                    rigid.ProbeTicks = (Stopwatch.GetTimestamp() - started);
                } else {
                    owner.SettleRigidPartition(partition: rigid);
                    rigid.SettleTicks = (Stopwatch.GetTimestamp() - started);
                }
            }
        }
        // Cuts the active partitions into jobs by each one's latest measured run of the phase; answers how many.
        public int PlanByCost(int jobs) {
            var partitions = owner.m_activeRigidPartitions;
            var weights = Jobs.Weights(partitions: partitions.Count);

            for (var at = 0; (at < partitions.Count); at++) {
                weights[at] = ((Phase == RigidPhase.Probe) ? partitions[at].ProbeTicks : partitions[at].SettleTicks);
            }
            return Jobs.Cut(jobs: jobs, partitions: partitions.Count);
        }
    }

    // Cuts the roster into its partitions and assigns each body's slot notes to its partition's list, on the forking
    // thread before any phase forks.
    private void PlanRigidPartitions() {
        var partitionCount = Capacity.CeilingDivide(divisor: RigidPartitionSlots);

        if (m_rigidPartitions.Length != partitionCount) { m_rigidPartitions = new RigidPartition?[partitionCount]; }
        m_activeRigidPartitions.Clear();

        var current = default(RigidPartition);
        var currentOrdinal = -1;

        for (var at = 0; (at < m_rigidRoster.Count); at++) {
            var index = m_rigidRoster[at];
            var ordinal = (index / RigidPartitionSlots);

            if (ordinal != currentOrdinal) {
                // The roster is the awake set's order, ascending, so each partition's bodies are one run of it.
                if (ordinal < currentOrdinal) {
                    throw new InvalidOperationException(message: "a rigid step's roster is not in ascending entity order.");
                }
                current = (m_rigidPartitions[ordinal] ??= new RigidPartition());
                current.Start = at;
                current.Count = 0;
                currentOrdinal = ordinal;
                m_activeRigidPartitions.Add(item: current);
            }
            current!.Count++;
            m_slotNotes.Assign(partition: ordinal, slot: index);
        }
    }
    // One fork of a phase over the active partitions, cut into a few jobs; with no pool, a serial one, or measured
    // partitions that do not pay for a second job, every partition runs here in order. Either way each partition runs
    // once and writes only what it owns, so the choice is a scheduling one and reads the wall clock freely.
    private void ForkRigidPartitions(JobPool? jobs, RigidPhase phase) {
        if (m_activeRigidPartitions.Count == 0) {
            return;
        }
        // What a sweep through the seam's contact field reads of the ownership is derived here, where one thread runs.
        _ = OwnershipFaces();

        var run = (m_rigidRun ??= new RigidPartitionRun(owner: this));

        run.Phase = phase;
        m_partitioned = true;
        try {
            if ((jobs is null) || jobs.Serial || (run.PlanByCost(jobs: (jobs.Workers.Count * KitJobsPerWorker)) <= 1)) {
                run.Jobs.Whole(partitions: m_activeRigidPartitions.Count);
                run.Run(partition: 0);
            } else {
                jobs.Fork(body: run, jobClass: JobClass.Tick, partitions: run.Jobs.Count);
            }
        } finally {
            m_partitioned = false;
        }
    }
    // The probe phase of one partition: each body's surface contacts, and its surface manifold when it has any.
    private void ProbeRigidPartition(RigidPartition partition) {
        var candidates = partition.Candidates;

        for (var member = 0; (member < partition.Count); member++) {
            var index = m_rigidRoster[(partition.Start + member)];
            var body = m_entries[index].Body!;

            partition.Touched[member] = false;
            body.BindStepLog(log: partition.Log);
            body.BindScratch(scratch: partition.Scratch);
            MovingBody = body;
            try {
                var probe = body.ProbeRigidSurface(reach: m_contactReach, surfaces: partition.Surfaces);

                partition.Probes[member] = probe;
                if (probe.Refused) {
                    continue;
                }
                candidates.Clear();

                var shape = body.RigidContactShape(id: index);

                for (var surface = 0; (surface < probe.Count); surface++) {
                    _ = FixedRigidContacts.AppendSurface(body: in shape, candidates: candidates, normal: partition.Surfaces[surface].Normal,
                        separation: partition.Surfaces[surface].Separation, sourceId: partition.Surfaces[surface].SourceId, surfaceId: WorldRigidContacts.Surface);
                }
                if (candidates.Count == 0) {
                    continue;
                }
                ThrowIfManifoldOverflows(candidates: candidates.Count);

                // The surface contact is the step's first touch of the pair: its manifold loads from the body's stored
                // slots, as Associate loads a contact it opens.
                ref var manifold = ref partition.SurfaceManifolds[member];

                manifold = default;
                body.LoadRigidContact(manifold: ref manifold, partner: WorldRigidContacts.Surface);
                manifold.Associate(candidates: candidates);
                partition.Touched[member] = true;
            } finally {
                MovingBody = null;
                body.BindScratch(scratch: null);
                body.BindStepLog(log: null);
            }
        }
    }
    // The settle phase of one partition: each body's commit of the solve, then its finish.
    private void SettleRigidPartition(RigidPartition partition) {
        partition.GuardSweeps = 0;
        for (var member = 0; (member < partition.Count); member++) {
            var ordinal = (partition.Start + member);
            var index = m_rigidRoster[ordinal];
            var body = m_entries[index].Body!;

            body.BindStepLog(log: partition.Log);
            body.BindScratch(scratch: partition.Scratch);
            MovingBody = body;
            try {
                if (
                    !partition.Probes[member].Refused &&
                    body.CommitRigidStep(handle: m_rigidStepBodies[ordinal], policy: m_rigidContactPolicy, probedRoot: partition.Probes[member].ResolvedRoot)
                ) {
                    partition.GuardSweeps++;
                }
                body.FinishRigidStep(
                    loadedPoint: LoadedSurfacePoint(index: index),
                    policy: m_rigidContactPolicy,
                    supported: RigidSupported(index: index)
                );
            } finally {
                MovingBody = null;
                body.BindScratch(scratch: null);
                body.BindStepLog(log: null);
            }
        }
    }
}
