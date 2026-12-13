using System.Diagnostics;

using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

// THE RIGID ADVANCE SPLIT. A tick's rigid step (WorldPopulation.Rigid.cs) is a serial spine with three partitioned
// phases. The bodies the step integrates (the roster, ascending by entity index) fall in fixed partitions of
// RigidPartitionSlots consecutive entity indices, whichever thread runs one:
// - The probe phase: each body's contact generation against the static field (WorldBody.ProbeRigidSurface, one exact
//   query per surface within reach or one certified sweep of its predicted motion) and its surface manifold, loaded from
//   the body's own stored slots and associated with the probe's candidates.
// - The solve, split by island (FixedRigidIslands): one Gauss-Seidel sweep over every manifold, in which two manifolds
//   sharing a dynamic body each read what the other wrote, is the same sweep run island by island, since manifolds that
//   share no dynamic body never read each other's writes (a static side, the floor or a kit body, is only read).
// - The settle phase, after the solve: each body's commit (the solved motion, and the guard sweep that re-certifies one
//   that left the motion its probe certified) and its finish (support, rest hold and rest latch). A body's finish reads
//   its own commit and the step's contact table, never another body's commit, so each body settles whole.
// Serial on the forking thread: the roster and the late PrepareRigidStep of a body the tick's contacts woke (its action
// state writes the arena's register lanes, which one thread writes), the body pairs' manifolds (each reads two bodies
// and writes the shared partner index), the solve's opening and close (FixedRigidWorld.BeginStep resets every body's
// step accumulators, which other islands read on a static body; EndStep publishes the counts), and the store and
// release of every touched contact.
//
// The islands' order. The manifolds are staged in the one sweep's order (AddRigidStepManifolds: every body contact, then
// every surface contact, each run by owner then partner), each with its sides as roster ordinals of dynamic bodies. The
// islands are a function of those sides alone: numbered by their lowest roster ordinal, each holding its bodies in
// roster order and its manifolds in the staged order filtered to it (a stable counting sort), so a manifold's place in
// its island's sweep is its place in the one sweep. A body belongs to one island a step. Each island's solve writes only
// its dynamic bodies' solver views, its manifolds and its own tally; the tallies add in island order at the join. So
// every body, manifold and count is bit-identical to the one sweep at any worker count, and a step whose manifold names
// a dynamic view of a body the roster does not hold (which the split cannot place) solves as one island.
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

    // The step's islands, and its solver views laid out island by island (its manifolds are m_stepManifolds).
    private readonly FixedRigidIslands m_rigidIslands = new();
    private FixedRigidBody[] m_islandBodies = [];
    private RigidIslandRun? m_rigidIslandRun;
    // Each entity index's roster ordinal while the step's manifolds are staged, -1 otherwise (MapRigidRoster).
    private int[] m_rigidRosterOrdinals = [];
    // Whether a staged manifold named a dynamic solver view outside the roster, which the split cannot place.
    private bool m_rigidIslandsWhole;
    // What the latest island fork measured: the Stopwatch ticks its jobs took and the bodies and manifolds they solved,
    // which the next fork weighs its islands by. A scheduling reading only.
    private long m_rigidIslandTicks;
    private long m_rigidIslandUnits;

    // One partition's share of a rigid step: its run of the roster, and what each of its bodies' phases produced, by the
    // body's place in the run. Retained from step to step, so a warm step allocates nothing.
    private sealed class RigidPartition {
        // The run of the roster the partition holds: ordinals [Start, Start + Count).
        public int Start;
        public int Count;
        public readonly RigidSurface[] Surfaces = new RigidSurface[WorldCollider.MaxVolumes * WorldBody.MaximumRigidSurfaces];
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
        WorldBodyWork.Process.Add(amount: m_activeRigidPartitions.Count, kind: WorldBodyWork.RigidPartitions);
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
                WorldBodyWork.Process.Add(amount: 1L, kind: WorldBodyWork.RigidSerial);
            } else {
                jobs.Fork(body: run, jobClass: JobClass.Tick, partitions: run.Jobs.Count);
                WorldBodyWork.Process.Add(amount: 1L, kind: WorldBodyWork.RigidForks);
                WorldBodyWork.Process.Add(amount: m_rigidRoster.Count, kind: WorldBodyWork.RigidForkedBodies);
            }
        } finally {
            m_partitioned = false;
        }
    }
    // The probe phase of one partition: each body's surface contacts, and its surface manifold when it has any.
    private void ProbeRigidPartition(RigidPartition partition) {
        var candidates = partition.Candidates;
        Span<FixedVector3> sweepAnchors = stackalloc FixedVector3[FixedRigidWitness.MaximumSupportPoints];
        Span<int> sweepFeatures = stackalloc int[FixedRigidWitness.MaximumSupportPoints];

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

                var volumeCount = body.RigidVolumeCount;

                if (volumeCount <= 1) {
                    var shape = body.RigidContactShape(id: index);

                    for (var surface = 0; (surface < probe.Count); surface++) {
                        _ = FixedRigidContacts.AppendSurface(body: in shape, candidates: candidates, normal: partition.Surfaces[surface].Normal,
                            separation: partition.Surfaces[surface].Separation, sourceId: partition.Surfaces[surface].SourceId, surfaceId: WorldRigidContacts.Surface);
                    }
                } else {
                    for (var surface = 0; (surface < probe.Count); surface++) {
                        ref readonly var s = ref partition.Surfaces[surface];

                        if (s.VolumeIndex >= 0) {
                            var shape = body.RigidContactShape(id: index, volumeIndex: s.VolumeIndex);
                            var sourceId = ((s.VolumeIndex == 0) ? s.SourceId : (s.SourceId ^ ((s.VolumeIndex + 1) * 0x10000)));

                            _ = FixedRigidContacts.AppendSurface(
                                body: in shape,
                                candidates: candidates,
                                featureOffset: (s.VolumeIndex * 64),
                                normal: s.Normal,
                                separation: s.Separation,
                                sourceId: sourceId,
                                surfaceId: WorldRigidContacts.Surface
                            );
                        } else {
                            // Whole-body swept plane: rebase every volume's anchors against the deepest point of the whole compound body.
                            var bodyDeepest = FixedQ4816.MaxValue;
                            var offset = body.RigidCenterOffset;
                            var orientation = body.FixedOrientation;

                            for (var v = 0; (v < volumeCount); v++) {
                                var shape = body.RigidContactShape(id: index, volumeIndex: v);
                                var count = FixedRigidWitness.SupportManifold(
                                    anchors: sweepAnchors,
                                    centerOffset: offset,
                                    features: sweepFeatures,
                                    normal: s.Normal,
                                    orientation: orientation,
                                    volume: shape.Volume
                                );
                                var radiusB = FixedRigidWitness.CoreRadius(volume: shape.Volume);

                                for (var pt = 0; (pt < count); pt++) {
                                    bodyDeepest = FixedQ4816.Min(x: bodyDeepest, y: (FixedVector3.Dot(left: sweepAnchors[pt], right: s.Normal) - radiusB));
                                }
                            }

                            for (var v = 0; (v < volumeCount); v++) {
                                var shape = body.RigidContactShape(id: index, volumeIndex: v);
                                var count = FixedRigidWitness.SupportManifold(
                                    anchors: sweepAnchors,
                                    centerOffset: offset,
                                    features: sweepFeatures,
                                    normal: s.Normal,
                                    orientation: orientation,
                                    volume: shape.Volume
                                );
                                var radiusB = FixedRigidWitness.CoreRadius(volume: shape.Volume);
                                var sourceId = ((v == 0) ? s.SourceId : (s.SourceId ^ ((v + 1) * 0x10000)));
                                var featureOffset = (v * 64);

                                for (var pt = 0; (pt < count); pt++) {
                                    candidates.Add(item: new FixedTwoBodyContact(
                                        AnchorA: FixedVector3.Zero,
                                        AnchorB: sweepAnchors[pt],
                                        BodyIdA: WorldRigidContacts.Surface,
                                        BodyIdB: index,
                                        FeatureId: (sweepFeatures[pt] + featureOffset),
                                        Normal: s.Normal,
                                        Separation: (s.Separation + ((FixedVector3.Dot(left: sweepAnchors[pt], right: s.Normal) - radiusB) - bodyDeepest)),
                                        SourceId: sourceId,
                                        RadiusA: FixedQ4816.Zero,
                                        RadiusB: radiusB
                                    ));
                                }
                            }
                        }
                    }

                    TrimRigidCandidates(candidates: candidates, limit: FixedPairManifoldSlotTable.Capacity);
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

    // The work of one island fork: the solver, the jobs it hands out (each a run of consecutive islands), and each
    // island's tally and each job's measured ticks. Which job solves an island changes nothing the island writes.
    private sealed class RigidIslandRun(WorldPopulation owner) : IJobPartitions {
        public FixedRigidWorld? World;
        public readonly PartitionJobs Jobs = new();
        public FixedRigidStepTally[] Tallies = [];
        public long[] Ticks = [];

        public void Run(int partition) {
            var islands = owner.m_rigidIslands;
            var started = Stopwatch.GetTimestamp();

            for (var island = Jobs.Start(job: partition); (island < Jobs.End(job: partition)); island++) {
                var bodyStart = islands.BodyStart(island: island);
                var manifoldStart = islands.ManifoldStart(island: island);

                Tallies[island] = World!.SolveIsland(
                    bodies: owner.m_islandBodies.AsSpan(start: bodyStart, length: (islands.BodyEnd(island: island) - bodyStart)),
                    manifolds: owner.m_stepManifolds.AsSpan(start: manifoldStart, length: (islands.ManifoldEnd(island: island) - manifoldStart))
                );
            }
            Ticks[partition] = (Stopwatch.GetTimestamp() - started);
        }
        // Cuts the islands into jobs by their bodies and manifolds, priced at what the latest fork measured each of them
        // at; answers how many.
        public int PlanByCost(int jobs) {
            var islands = owner.m_rigidIslands;
            var weights = Jobs.Weights(partitions: islands.Count);
            var units = owner.m_rigidIslandUnits;

            for (var island = 0; (island < islands.Count); island++) {
                var held = ((islands.BodyEnd(island: island) - islands.BodyStart(island: island)) +
                    (islands.ManifoldEnd(island: island) - islands.ManifoldStart(island: island)));

                weights[island] = ((units > 0L) ? ((held * owner.m_rigidIslandTicks) / units) : 0L);
            }
            return Jobs.Cut(jobs: jobs, partitions: islands.Count);
        }
        // Holds the tally of every island and the ticks of every job of a fork.
        public void Size(int islands, int jobs) {
            if (Tallies.Length < islands) { Tallies = new FixedRigidStepTally[islands]; }
            if (Ticks.Length < jobs) { Ticks = new long[jobs]; }
        }
    }

    // Maps each roster body's entity index to its roster ordinal while the step's manifolds are staged, and back to -1
    // after, so the map never describes another step's roster.
    private void MapRigidRoster(bool mapped) {
        if (m_rigidRosterOrdinals.Length != Capacity) {
            m_rigidRosterOrdinals = new int[Capacity];
            Array.Fill(array: m_rigidRosterOrdinals, value: -1);
        }
        if (mapped) { m_rigidIslandsWhole = false; }
        for (var ordinal = 0; (ordinal < m_rigidRoster.Count); ordinal++) {
            m_rigidRosterOrdinals[m_rigidRoster[ordinal]] = (mapped ? ordinal : -1);
        }
    }
    // A staged manifold's side as the island split reads it: the body's roster ordinal when its solver view is dynamic,
    // -1 when it is static (it is only read). A dynamic view outside the roster cannot be placed, so the step solves
    // whole.
    private int RigidIslandSide(FixedRigidBody handle, int index) {
        if (!handle.IsDynamic) {
            return -1;
        }

        var ordinal = m_rigidRosterOrdinals[index];

        if (ordinal < 0) { m_rigidIslandsWhole = true; }
        return ordinal;
    }
    // Splits the staged manifolds into islands and lays the solver views and manifolds out island by island: each
    // island's bodies in roster order, its manifolds in the staged order, filtered.
    private void PlanRigidIslands(int solved) {
        var bodies = m_rigidStepBodies.Count;
        var islands = m_rigidIslands;

        if (m_rigidIslandsWhole) {
            islands.Whole(bodies: bodies, manifolds: solved);
        } else {
            islands.Build(bodies: bodies, sideA: m_stepManifoldSideA.AsSpan(start: 0, length: solved), sideB: m_stepManifoldSideB.AsSpan(start: 0, length: solved));
        }
        ArrayCapacity.EnsureLength(ref m_islandBodies, bodies);
        ArrayCapacity.EnsureLength(ref m_stepManifolds, solved);
        ArrayCapacity.EnsureLength(ref m_islandContacts, solved);

        var bodyOrder = islands.BodyOrder;

        for (var position = 0; (position < bodies); position++) {
            m_islandBodies[position] = m_rigidStepBodies[bodyOrder[position]];
        }

        var manifoldOrder = islands.ManifoldOrder;

        for (var position = 0; (position < solved); position++) {
            var at = m_stepManifoldContacts[manifoldOrder[position]];

            m_islandContacts[position] = at;
            m_stepManifolds[position] = m_stepContacts[at].Manifold;
        }
    }
    // The solve of the staged manifolds: opened on this thread, each island solved once in a job of consecutive islands,
    // then closed with the islands' tallies added in island order. With no pool, a serial one, one island, or measured
    // islands that do not pay for a second job, every island runs here in order. Either way each island runs once and
    // writes only what it owns, so the choice is a scheduling one and reads the wall clock freely.
    private void SolveRigidIslands(JobPool? jobs, FixedRigidWorld world, int solved) {
        PlanRigidIslands(solved: solved);

        var islands = m_rigidIslands;
        var run = (m_rigidIslandRun ??= new RigidIslandRun(owner: this));

        world.BeginStep(bodies: m_islandBodies.AsSpan(start: 0, length: m_rigidStepBodies.Count), manifolds: m_stepManifolds.AsSpan(start: 0, length: solved));
        run.World = world;
        m_partitioned = true;
        try {
            if ((jobs is null) || jobs.Serial || (islands.Count <= 1) || (run.PlanByCost(jobs: (jobs.Workers.Count * KitJobsPerWorker)) <= 1)) {
                run.Jobs.Whole(partitions: islands.Count);
                run.Size(islands: islands.Count, jobs: 1);
                run.Run(partition: 0);
                WorldBodyWork.Process.Add(amount: 1L, kind: WorldBodyWork.RigidIslandSerial);
            } else {
                run.Size(islands: islands.Count, jobs: run.Jobs.Count);
                jobs.Fork(body: run, jobClass: JobClass.Tick, partitions: run.Jobs.Count);
                WorldBodyWork.Process.Add(amount: 1L, kind: WorldBodyWork.RigidIslandForks);
                WorldBodyWork.Process.Add(amount: m_rigidStepBodies.Count, kind: WorldBodyWork.RigidIslandForkedBodies);
            }
        } finally {
            m_partitioned = false;
            run.World = null;
        }

        var tally = default(FixedRigidStepTally);
        var largest = 0;

        for (var island = 0; (island < islands.Count); island++) {
            tally = tally.Add(other: run.Tallies[island]);
            largest = Math.Max(val1: largest, val2: (islands.BodyEnd(island: island) - islands.BodyStart(island: island)));
        }
        m_rigidIslandTicks = 0L;
        for (var job = 0; (job < run.Jobs.Count); job++) { m_rigidIslandTicks += run.Ticks[job]; }
        m_rigidIslandUnits = (m_rigidStepBodies.Count + solved);
        world.EndStep(tally: tally);
        WorldBodyWork.Process.Add(amount: islands.Count, kind: WorldBodyWork.RigidIslands);
        WorldBodyWork.Process.Raise(kind: WorldBodyWork.RigidIslandPeak, value: largest);
        WorldBodyWork.Process.Add(amount: (m_rigidIslandsWhole ? 1L : 0L), kind: WorldBodyWork.RigidIslandWhole);
    }
}
