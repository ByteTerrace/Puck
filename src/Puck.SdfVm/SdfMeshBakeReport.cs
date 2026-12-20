using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// What a mesh bake says about itself: every <c>[sdf.mesh-bake]</c> line's text and its write to standard error, and the
/// counters those lines report. The bake hands this type values (counts, names, the groups' outcomes) and never builds,
/// formats or writes text itself, because the bake's code is the code half of its stored meshes' identity
/// (<see cref="SdfMeshBakeClosure"/>): a word changed in a log line would move that identity and bake the world again
/// from empty. The closure names this type as its boundary (<see cref="SdfMeshBakeClosure"/>'s stop types), so nothing
/// in it, its nested types included, is hashed, and an edit here, or a new counter, leaves every stored mesh as it was.
/// Nothing here may change what a bake produces: a value this reads or counts is never read back to decide a group's
/// geometry, its order or its mesh.
/// </summary>
internal static class SdfMeshBakeReport {
    /// <summary>The first groups a start line names.</summary>
    public const int NamedMost = 8;

    /// <summary>The elapsed seconds past which one group's stage is reported as slow.</summary>
    private const double SlowStageSeconds = 2.0;

    /// <summary>The bake's CPU stages, whose summed wall time and thread work the done line reports.</summary>
    public enum Stage {
        /// <summary>A lattice's blocks classified by the CPU field's bounds before it is sampled.</summary>
        Bound,
        /// <summary>A lattice's samples read back from the store in place of a dispatch.</summary>
        Load,
        Answer,
        Prepare,
        Crossings,
        Contour,
        Split,
        Cut,
        /// <summary>A landing mesh's coplanar triangles merged into the polygons they tile (<see cref="SdfMeshPlanarMerge"/>),
        /// and a large static mesh cut into the pieces its levels are made in.</summary>
        Merge,
        /// <summary>A landing mesh's coarser levels collapsed from its merged triangles (<see cref="SdfMeshCollapse"/>), a
        /// piece at a time for a mesh cut into pieces, and the pieces joined.</summary>
        Collapse,
        Store,
    }
    /// <summary>Where the bake's gate is taken: the frame thread's entries (its frame preparation and takes, its
    /// residency observation, the readers), and each worker stage that publishes its group's next step. The done line
    /// reports each site's entries, its waits for the gate and how long it held it, so whether the workers wait on the
    /// gate because a section holds it long, or because many sections take it, reads per site. A section the frame
    /// thread runs inside another's hold (<see cref="Gate.Begin"/>) is counted under its own site and out of the
    /// enclosing one.</summary>
    public enum Gate {
        Frame,
        Prioritize,
        Retier,
        Judge,
        Dress,
        Take,
        Observe,
        Evict,
        Begin,
        Read,
        Ticket,
        Slice,
        Refine,
        Slab,
        Prepare,
        Final,
        Crossings,
        Contour,
        Creases,
        Split,
        Points,
        Advance,
        Land,
        Load,
        Taken,
        Fail,
        Checkpoint,
    }
    /// <summary>One group a restart, resample or promotion began, as the start line names it.</summary>
    /// <param name="Selector">The group's selector.</param>
    /// <param name="Dynamic">Whether the group is a dynamic one.</param>
    /// <param name="Place">The dynamic group's slot, or a static group's instance count.</param>
    /// <param name="Loading">Whether the group began as a load from the store rather than a bake.</param>
    public readonly record struct Begun(int Selector, bool Dynamic, int Place, bool Loading);
    /// <summary>The numbers a slow stage reports beside its group; each stage reads the ones it measured.</summary>
    /// <param name="Dims">The final lattice's samples along each axis.</param>
    /// <param name="Factor">The lattice's refinement.</param>
    /// <param name="Measured">The cells its refinement measured.</param>
    /// <param name="Count">The points, quads or triangles the stage handled.</param>
    /// <param name="Kept">The triangles a landing kept.</param>
    public readonly record struct Detail((int X, int Y, int Z)? Dims = null, int? Factor = null, int? Measured = null, int? Count = null, int? Kept = null);
    /// <summary>One group of a finished bake: what the done line counts and names of it.</summary>
    /// <param name="Selector">The group's selector.</param>
    /// <param name="Mesh">The mesh it drew, or <see langword="null"/>.</param>
    /// <param name="Outcome">Why it holds no mesh, when it does not.</param>
    public readonly record struct Finished(int Selector, SdfMesh? Mesh, string? Outcome);
    /// <summary>Where one stage began on its clock (<see cref="StageClock"/>): the wall clock, the CPU time
    /// (<see cref="ThreadCycles"/>) and the managed bytes allocated, which <see cref="Accounts.Add"/> subtracts from the
    /// same clock's reading at the stage's end, and what the stages accounted on the clock had taken so far
    /// (<see cref="Nested"/>), so a stage accounted inside another (a final lattice's plan, which its last slab's answer
    /// runs) is counted once, in its own stage.</summary>
    /// <param name="Wall">The clock's <see cref="Stopwatch"/> ticks.</param>
    /// <param name="Cpu">The clock's CPU time, or null when unavailable.</param>
    /// <param name="Allocated">The clock's managed bytes (<see cref="GC.GetAllocatedBytesForCurrentThread"/>).</param>
    /// <param name="Nested">The clock's accounted stages' totals when the stage began.</param>
    /// <param name="Clock">The job's clock the reading was taken on, or <see langword="null"/> for the calling thread's
    /// own counters.</param>
    public readonly record struct StageStart(long Wall, TimeSpan? Cpu, long Allocated = 0L, StageTotals Nested = default, StageClock? Clock = null) {
        /// <summary>Returns where a stage beginning now on the calling thread begins: on the clock of the bake job whose
        /// unit the thread runs, or on the thread's own counters.</summary>
        /// <returns>The start.</returns>
        public static StageStart Now() => StageClock.Read();
    }
    /// <summary>What the stages accounted on one clock took, summed: an enclosing stage subtracts the part of it that fell
    /// within its own span (<see cref="Accounts.Add"/>).</summary>
    /// <param name="Wall">The Stopwatch ticks.</param>
    /// <param name="Cpu">The CPU time, in ticks of <see cref="TimeSpan"/>.</param>
    /// <param name="Allocated">The managed bytes.</param>
    public readonly record struct StageTotals(long Wall, long Cpu, long Allocated) {
        /// <summary>Returns these totals with a stage's measure added.</summary>
        /// <param name="wall">The stage's Stopwatch ticks.</param>
        /// <param name="cpu">The stage's CPU ticks.</param>
        /// <param name="allocated">The stage's managed bytes.</param>
        /// <returns>The sum.</returns>
        public StageTotals Plus(long wall, long cpu, long allocated) => new(Wall: (Wall + wall), Cpu: (Cpu + cpu), Allocated: (Allocated + allocated));
    }
    /// <summary>
    /// The clock a bake job's stages read their spans on (<see cref="StageStart.Now"/>, <see cref="Accounts.Add"/>): the
    /// job's units' own wall time, CPU time and managed allocation, each unit read on the worker that ran it from the
    /// unit's start (<see cref="Begin"/>) to its end (<see cref="End"/>) and the units summed. A stage a resume point
    /// carries to a later unit of its job begins on one worker and may end on another after waiting in its owner's queue;
    /// on this clock its span is its units' own work, where a thread's counters read at its start and another thread's at
    /// its end would differ by the two threads' whole lives, and the wall clock would count the wait between units. A
    /// thread no job's unit runs (the frame's, a tool's running a stage to its end) reads its own counters. One unit of a
    /// job runs at a time, so a clock is never read on two threads at once.
    /// </summary>
    public sealed class StageClock {
        // The clock of the unit the calling thread runs, or null; and the stages accounted on the thread outside any unit.
        [ThreadStatic] private static StageClock? Running;
        [ThreadStatic] private static StageTotals ThreadTotals;

        // The job's ended units, summed: wall ticks, CPU ticks and managed bytes, and whether a unit's CPU time could not
        // be read.
        private long m_wall;
        private long m_cpu;
        private long m_allocated;
        private bool m_cpuUnavailable;
        // The running unit's worker's readings at the unit's start.
        private long m_unitWall;
        private TimeSpan? m_unitCpu;
        private long m_unitAllocated;
        // What the stages accounted on the clock took, summed.
        private StageTotals m_nested;

        /// <summary>Starts one of the job's units on the calling thread: until <see cref="End"/>, the stages the thread
        /// accounts read this clock.</summary>
        /// <returns>The clock the thread read before, which <see cref="End"/> restores.</returns>
        public StageClock? Begin() {
            var outer = Running;

            m_unitWall = Stopwatch.GetTimestamp();
            m_unitCpu = ThreadCycles.CpuTime();
            m_unitAllocated = GC.GetAllocatedBytesForCurrentThread();
            Running = this;
            return outer;
        }
        /// <summary>Ends the unit <see cref="Begin"/> started on the calling thread, adding what the thread did meanwhile
        /// to the job's.</summary>
        /// <param name="outer">The clock <see cref="Begin"/> returned.</param>
        public void End(StageClock? outer) {
            var cpu = ThreadCycles.CpuTime();

            m_wall += (Stopwatch.GetTimestamp() - m_unitWall);
            m_allocated += (GC.GetAllocatedBytesForCurrentThread() - m_unitAllocated);
            if ((cpu is { } now) && (m_unitCpu is { } then)) {
                m_cpu += (now - then).Ticks;
            } else {
                m_cpuUnavailable = true;
            }
            Running = outer;
        }

        // The calling thread's reading: its running unit's clock, or its own counters.
        internal static StageStart Read() {
            var wall = Stopwatch.GetTimestamp();
            var cpu = ThreadCycles.CpuTime();
            var allocated = GC.GetAllocatedBytesForCurrentThread();

            if (Running is not { } clock) { return new(Allocated: allocated, Cpu: cpu, Nested: ThreadTotals, Wall: wall); }

            var clockCpu = ((!clock.m_cpuUnavailable && (cpu is { } now) && (clock.m_unitCpu is { } then)) ? (TimeSpan.FromTicks(value: clock.m_cpu) + (now - then)) : (TimeSpan?)null);

            return new(Allocated: (clock.m_allocated + (allocated - clock.m_unitAllocated)), Clock: clock, Cpu: clockCpu, Nested: clock.m_nested, Wall: (clock.m_wall + (wall - clock.m_unitWall)));
        }
        // Adds a stage's whole measure to the totals of the calling thread's clock.
        internal static void AddNested(long wall, long cpu, long allocated) {
            if (Running is { } clock) {
                clock.m_nested = clock.m_nested.Plus(allocated: allocated, cpu: cpu, wall: wall);
            } else {
                ThreadTotals = ThreadTotals.Plus(allocated: allocated, cpu: cpu, wall: wall);
            }
        }
    }
    /// <summary>The counters the done line reports. A bake clears them as a new bake starts; the threads that count
    /// into them each own a field, or add through <see cref="Interlocked"/> (the stage ticks).</summary>
    public sealed class Accounts {
        private readonly long[][] m_surfaceWork = [new long[4], new long[4], new long[4]];
        private readonly long[] m_surfaceBoxes = new long[Enum.GetValues<SdfBakeBoxSign>().Length];

        private long m_heightFunctions;

        // Crossings and contour wall time are apportioned by the rows and quads they produced. Work with no output
        // belongs to "other". Triangle counts are tallied on the landed mesh.
        internal void SurfaceWork(int column, long total, SdfMeshBakeSurface.Counts counts) {
            var values = m_surfaceWork[column];
            var weight = counts.Total;
            var assigned = 0L;

            for (var surface = 0; ((weight > 0) && (surface < (values.Length - 1))); surface++) {
                var share = ((column == 2) ? counts.At(surface: surface) : ((long)(total * (counts.At(surface: surface) / ((double)weight)))));

                assigned += share;
                _ = Interlocked.Add(location1: ref values[surface], value: share);
            }
            _ = Interlocked.Add(location1: ref values[^1], value: (total - assigned));
        }
        internal void SurfaceBox(SdfBakeBoxSign sign, bool heightFunction) {
            _ = Interlocked.Increment(location: ref m_surfaceBoxes[((int)sign)]);
            if (heightFunction) { _ = Interlocked.Increment(location: ref m_heightFunctions); }
        }
        internal string SurfaceFields() {
            string ClassOf(int at) => string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"{m_surfaceWork[2][at]},{((1e3 * m_surfaceWork[0][at]) / Stopwatch.Frequency):0.0000},{((1e3 * m_surfaceWork[1][at]) / Stopwatch.Frequency):0.0000}");

            return $"outer-ground={ClassOf(at: 0)} hollow={ClassOf(at: 1)} cut-faces={ClassOf(at: 2)} other={ClassOf(at: 3)} boxes-unknown={m_surfaceBoxes[((int)SdfBakeBoxSign.Unknown)]} boxes-undecided={m_surfaceBoxes[((int)SdfBakeBoxSign.MixedOrUndecided)]} boxes-empty={m_surfaceBoxes[((int)SdfBakeBoxSign.Empty)]} boxes-solid={m_surfaceBoxes[((int)SdfBakeBoxSign.Solid)]} boxes-solid-with-caps={m_surfaceBoxes[((int)SdfBakeBoxSign.SolidWithCaps)]} height-functions={m_heightFunctions}";
        }

        /// <summary>The samples answered by the lattices of each <see cref="Kind"/>, indexed by it.</summary>
        public readonly long[] KindSamples = new long[Enum.GetValues<Kind>().Length];
        /// <summary>Stopwatch ticks each stage spent on its clock (<see cref="StageClock"/>), summed over its runs: the wall
        /// time of the units it ran in, waits and preemption within them included, and the queue's wait between a carried
        /// stage's units left out.</summary>
        public readonly long[] StageTicks = new long[Enum.GetValues<Stage>().Length];

        // The CPU ticks each stage's units took on the workers that ran them, and whether a reading was unavailable.
        private readonly long[] m_stageCpuTicks = new long[Enum.GetValues<Stage>().Length];
        private readonly bool[] m_stageCpuUnavailable = new bool[Enum.GetValues<Stage>().Length];
        // The managed bytes each stage allocated on the workers that ran its units; work a stage forks to other threads (a
        // parallel loop's bodies) is not among them.
        private readonly long[] m_stageAllocated = new long[Enum.GetValues<Stage>().Length];
        // The times each stage ran, so its allocation reads per run; and the runs whose start was read on another clock
        // than their end, which add no measure (none should: a stage's start and end are one job's).
        private readonly long[] m_stageRuns = new long[Enum.GetValues<Stage>().Length];
        private readonly long[] m_stageUnmatched = new long[Enum.GetValues<Stage>().Length];

        /// <summary>Each gate site's entries, the Stopwatch ticks it waited for the gate and held it, and its longest
        /// hold; written under the gate.</summary>
        public readonly long[] GateEntries = new long[GateSites];
        public readonly long[] GateWaitTicks = new long[GateSites];
        public readonly long[] GateHoldTicks = new long[GateSites];
        public readonly long[] GateHoldMax = new long[GateSites];

        /// <summary>The Stopwatch ticks of sections counted under a site of their own inside another entry's hold
        /// (<see cref="GateNested"/>), which that entry leaves out of its own; written under the gate.</summary>
        public long GateNestedTicks;

        private static readonly int GateSites = Enum.GetValues<Gate>().Length;

        // The process's managed allocation, collector pause and collections when the bake started, of which the done
        // line reports the bake's window: every thread's, the bake's workers dominating it while they run.
        private long m_allocatedAtStart;
        private TimeSpan m_pausedAtStart;
        // The process's processor time on every thread when the bake started, the runtime thread pool's included, which the
        // stages' per-thread clocks never see (a fork's helpers).
        private TimeSpan m_processorAtStart;

        // The collapse's process-wide work (SdfMeshCollapse.ProcessWork) as the bake started, kind by kind, which the done
        // line subtracts so it reports this bake's levels and passes. Another bake collapsing at once counts in both.
        private readonly long[] m_collapseAtStart = new long[SdfMeshCollapse.ProcessWork.WorkKinds.Length];

        // The collapse's work since the bake started, each kind by its counter's name less the set's.
        private string DescribeCollapse() {
            var kinds = SdfMeshCollapse.ProcessWork.WorkKinds;
            var prefix = (SdfMeshCollapse.ProcessWork.Name.Length + 1);
            var text = new System.Text.StringBuilder();

            for (var kind = 0; (kind < kinds.Length); kind++) {
                if (kind > 0) { text.Append(value: ','); }
                text.Append(provider: CultureInfo.InvariantCulture, handler: $"{kinds[kind].Name[prefix..]}:{(SdfMeshCollapse.ProcessWork.Read(kind: kinds[kind]) - m_collapseAtStart[kind])}");
            }
            return text.ToString();
        }

        private int m_gen0AtStart;
        private int m_gen1AtStart;
        private int m_gen2AtStart;
        // The collector's latest collection index, and the process account's authoring reclaims, when the bake started.
        private long m_gcIndexAtStart;
        private long m_reclaimsAtStart;
        // The collector watch's reading when the bake started, which the done line reports the bake's part of.
        private CollectorReading m_collectorAtStart;

        public long Batches;
        // The grid lattices bounded before sampling (SdfMeshPathBake.Bounds.cs), those whose CPU field could not bound
        // them, those whose bounds stopped walking once the walks cost more than the sampling they saved, the interval walks
        // the bounds took and the samples they skipped.
        public long BoundLattices;
        public long BoundRefused;
        public long BoundPricedOut;
        public long BoundWalks;
        // The instructions those walks visited, the affine walks' included: what the bounds cost in counted work.
        public long BoundInstructions;
        // The box walks that asked the affine reading after the interval's left the box unsettled, and the boxes it settled.
        public long BoundAffineWalks;
        public long BoundAffineSettled;
        public long BoundSkipped;
        // The material cut's first-round points the groups' CPU fields decided without sampling (SdfMeshPathBake's
        // DecideMaterials), and the walks of the boxes they lie in.
        public long MaterialsDecided;
        public long MaterialWalks;
        // The samples of lattices handed back after the GPU sampled them (a group retired while its lattice flew, a
        // failed decode or readback), and of those handed back before it did (a deferred or abandoned job).
        public long Discarded;
        public long Returned;
        public long Dispatches;
        // The sample windows a lattice too large for one job was dispatched in (SdfMeshBakeGpuWork.Sampling), and their
        // samples: a dispatch so split counts once in Dispatches however many windows it takes. Added on the recording
        // thread (NoteWindow).
        public long Windows;
        public long WindowSamples;
        // The windows that dispatched no instance mask, their slot holding their lattice's already.
        public long MasksReused;
        // The GPU time the bake's dispatches measured on their timestamps, in microseconds (NoteGpu).
        public long GpuMicroseconds;

        /// <summary>Each part of the bake's jobs (<see cref="Kernel"/>), indexed by it: its GPU time on the jobs' timestamps,
        /// in microseconds, over the jobs measured; the rows the measured jobs gave its kernel (a lattice for the masks, a
        /// sample for the value and gradient kernels, a searched row for the surface kernel); and the field work they
        /// were priced at before any measurement, a walk of the field's instructions times the kernel's prior walks a row.
        /// Added with <see cref="Interlocked"/> on the threads that answer jobs.</summary>
        public readonly long[] KernelMicroseconds = new long[KernelNames.Length];
        public readonly long[] KernelRows = new long[KernelNames.Length];
        public readonly long[] KernelWork = new long[KernelNames.Length];

        /// <summary>The surface kernel's answered searches, read from each row's flags (<c>SdfEdgeRoot.WalkUnit</c>): the
        /// rows searched, the walks of the field their probes took, the most any row took, and the walks the kernel's
        /// threads stood for: each workgroup's rows' walks spread over its threads or its longest row's, whichever is
        /// more (<c>pulled</c>), and each wave's longest row had every thread searched one row to the end
        /// (<c>unpulled</c>), each times the wave's 64 threads. Added on the threads that read answers.</summary>
        public long SurfaceSearched;
        public long SurfaceWalks;
        public long SurfaceLongest;
        public long SurfacePulledWalks;
        public long SurfaceUnpulledWalks;
        // The store reads the account had no room for, each held and read again later (SdfMeshPathBake.Reload).
        public long LoadsDeclined;
        public long FlyingGroups;
        public long FrameGateWaitMax;
        public long FrameGateWaitsSlow;
        public long FrameGateWaitTotal;
        // The frame-thread takes that found the gate held and deferred to a later pump rather than wait
        // (SdfMeshPathBake.TryEnterFrameGate); counted outside the gate.
        public long FrameGateDeferrals;
        public long IdleTakes;
        public long Loaded;
        public long Merged;
        // The cells the final lattices of the landed groups measured at the fine spacing, each group's once, added where
        // Merged is (PublishMesh): a function of what landed, so two bakes of one identity count alike.
        public long RefinedCells;
        // The fine samples the refinements named, by why the cell that first named each was measured
        // (SdfSampledLattice.FineCauses): a thin sheet or gap, two patches, a region's detail, a gap region. Added with
        // Interlocked.
        public long FineThin;
        public long FinePatches;
        public long FineRegion;
        public long FineGap;
        // The sub-cells of the cells measured in two rounds (SdfSampledLattice.NearCells): those the second round measured,
        // those it left to interpolate their corners, and those of the latter whose measured values, once every round was
        // answered, held both signs. Added with Interlocked.
        public long NearMeasured;
        public long NearInterpolated;
        public long NearMissed;
        public long CertifiedFine;
        public long CertifiedSlab;
        public long CertifiedGradientCells;
        // The samples and taps of every lattice taken for dispatch, its retries and the lattices of groups later retired
        // included, after the bounds skipped what they could: attempts, never output. The bounds stop walking once their
        // walks' wall time passes what the skipped samples would have cost the GPU at its measured rate
        // (SdfMeshPathBake.Classify), so under other load the same bake dispatches other counts.
        public long Samples;
        // Each field window's actual sample rows, whether or not timestamps were available.
        public long FieldRows;
        public long SampleHits;
        public long SampleMisses;
        public long ContourHits;
        public long ContourMisses;
        public long SimplifyHits;
        public long SimplifyMisses;
        public long Softened;
        public long StopBatch;
        public long StopDrained;
        public long StopSamples;
        public long StopTaps;
        // The takes that stopped at a lattice the readback reservation had no room left for, the lattices the account had no
        // room to promise readback for, the refinements that waited at the head of the refinement queue for room for their
        // peak (SdfMeshPathBake.Refinements, written with Interlocked by whichever thread ran the queue's door), and the
        // copies into the library play's room deferred (SdfMeshPathBake.Refusals).
        public long StopReadback;
        public long ReadbackWaits;
        public long RefinementWaits;
        // The groups whose sampling job waited for a slot, and the Stopwatch ticks they waited from their first deferral to
        // their admission, summed: how long the bake's starts stood behind memory.
        public long Deferrals;
        public long AdmissionWaitTicks;
        public long CopyWaits;
        public long Takes;
        // Counted with Samples, and as load-dependent.
        public long Taps;
        public long WaitingGroups;
        public long WorkingGroups;
        public long CutEdges;
        /// <summary>The groups that waited through the library on another group's bake of their geometry
        /// (<see cref="SdfMeshBakeShare"/>); of them, those that took its mesh or empty result, those whose leader left
        /// nothing to take and started again, and those that deserted a leader no frame drives; and the samples the
        /// leaders of those that took a mesh dispatched for it.</summary>
        public long Joined;
        public long JoinedLanded;
        public long JoinedAbandoned;
        public long SamplesSaved;

        /// <summary>Clears every counter for a new bake.</summary>
        public void Clear() {
            Array.Clear(array: StageTicks);
            foreach (var column in m_surfaceWork) { Array.Clear(array: column); }
            Array.Clear(array: m_surfaceBoxes);
            m_heightFunctions = 0;
            Array.Clear(array: m_stageCpuTicks);
            Array.Clear(array: m_stageCpuUnavailable);
            Array.Clear(array: m_stageAllocated);
            Array.Clear(array: m_stageRuns);
            Array.Clear(array: m_stageUnmatched);
            Array.Clear(array: KindSamples);
            Array.Clear(array: KernelMicroseconds);
            Array.Clear(array: KernelRows);
            Array.Clear(array: KernelWork);
            SurfaceSearched = SurfaceWalks = SurfaceLongest = SurfacePulledWalks = SurfaceUnpulledWalks = 0;
            Takes = IdleTakes = Batches = StopTaps = StopSamples = StopBatch = StopDrained = StopReadback = 0;
            ReadbackWaits = RefinementWaits = CopyWaits = Deferrals = AdmissionWaitTicks = 0;
            lock (m_overrunGate) {
                (m_overrunStages, m_worstOverrun, m_contourCrossings, m_contourHeld, m_contourWorst) = (0L, default, 0L, 0L, default);
                m_overBoundSteps.Clear();
            }
            WaitingGroups = FlyingGroups = WorkingGroups = 0;
            FrameGateWaitMax = FrameGateWaitTotal = FrameGateWaitsSlow = 0;
            _ = Interlocked.Exchange(location1: ref FrameGateDeferrals, value: 0);
            Dispatches = Windows = WindowSamples = MasksReused = GpuMicroseconds = LoadsDeclined = FieldRows = Samples = Taps = Discarded = Returned = RefinedCells = FineThin = FinePatches = FineRegion = FineGap = CutEdges = Softened = Merged = Loaded = 0;
            NearMeasured = NearInterpolated = NearMissed = 0;
            CertifiedFine = CertifiedGradientCells = CertifiedSlab = 0;
            Joined = JoinedLanded = JoinedAbandoned = SamplesSaved = 0;
            BoundLattices = BoundRefused = BoundPricedOut = BoundWalks = BoundInstructions = BoundAffineWalks = BoundAffineSettled = BoundSkipped = MaterialsDecided = MaterialWalks = 0;
            Array.Clear(array: GateEntries);
            Array.Clear(array: GateWaitTicks);
            Array.Clear(array: GateHoldTicks);
            Array.Clear(array: GateHoldMax);
            GateNestedTicks = 0L;
            m_allocatedAtStart = GC.GetTotalAllocatedBytes(precise: false);
            m_pausedAtStart = GC.GetTotalPauseDuration();
            m_processorAtStart = Environment.CpuUsage.TotalTime;
            for (var kind = 0; (kind < m_collapseAtStart.Length); kind++) { m_collapseAtStart[kind] = SdfMeshCollapse.ProcessWork.Read(kind: SdfMeshCollapse.ProcessWork.WorkKinds[kind]); }
            m_gen0AtStart = GC.CollectionCount(generation: 0);
            m_gen1AtStart = GC.CollectionCount(generation: 1);
            m_gen2AtStart = GC.CollectionCount(generation: 2);
            m_gcIndexAtStart = GC.GetGCMemoryInfo(kind: GCKind.Any).Index;
            CollectorWatch.Start();
            m_collectorAtStart = CollectorWatch.Read();
            m_reclaimsAtStart = MemoryAccount.Shared.Reclaims;
            SampleHits = SampleMisses = ContourHits = ContourMisses = SimplifyHits = SimplifyMisses = 0;
        }
        /// <summary>Counts one entry of the bake's gate, under the gate as the entry leaves it.</summary>
        /// <param name="site">Where it was taken.</param>
        /// <param name="waited">The Stopwatch ticks the entry waited for the gate.</param>
        /// <param name="held">The Stopwatch ticks it held the gate.</param>
        public void GateHeld(Gate site, long waited, long held) {
            var index = ((int)site);

            GateEntries[index]++;
            GateWaitTicks[index] += waited;
            GateHoldTicks[index] += held;
            GateHoldMax[index] = Math.Max(val1: GateHoldMax[index], val2: held);
        }
        /// <summary>Counts a section run inside a hold of the gate under a site of its own, with no wait, and leaves its time
        /// out of the entry that encloses it.</summary>
        /// <param name="site">The section's site.</param>
        /// <param name="held">The Stopwatch ticks the section ran.</param>
        public void GateNested(Gate site, long held) {
            GateHeld(held: held, site: site, waited: 0L);
            GateNestedTicks += held;
        }
        /// <summary>Counts one wait for the bake's gate on the frame thread.</summary>
        /// <param name="waited">The wait, in Stopwatch ticks.</param>
        public void FrameGateWaited(long waited) {
            FrameGateWaitTotal += waited;
            FrameGateWaitMax = Math.Max(val1: FrameGateWaitMax, val2: waited);
            FrameGateWaitsSlow += ((waited > (Stopwatch.Frequency / 1000)) ? 1 : 0);
        }
        /// <summary>Counts one frame-thread take that found the bake's gate held and deferred rather than wait.</summary>
        public void FrameGateDeferred() => _ = Interlocked.Increment(location: ref FrameGateDeferrals);

        private readonly Lock m_overrunGate = new();

        private long m_overrunStages;
        private (long Bytes, int Selector, Stage Stage) m_worstOverrun;

        /// <summary>Counts a group's stage that held more than the group's slot of the authoring pool, keeping the stage
        /// that held most past it.</summary>
        /// <param name="bytes">The most bytes the group held past its slot during the stage; nothing is counted when zero
        /// or less.</param>
        /// <param name="selector">The group's selector.</param>
        /// <param name="stage">The stage.</param>
        public void Overran(long bytes, int selector, Stage stage) {
            if (bytes <= 0L) { return; }
            lock (m_overrunGate) {
                m_overrunStages++;
                if (bytes > m_worstOverrun.Bytes) { m_worstOverrun = (bytes, selector, stage); }
            }
        }
        /// <summary>Counts a stage's unit that held its worker past the pool's bound and its grace, under the step it
        /// ran: the work that does not yet stop at its resume points often enough, or that holds one long item.</summary>
        /// <param name="step">The step the unit ran, by the method that does its work.</param>
        /// <param name="ticks">The unit's Stopwatch ticks.</param>
        public void UnitOverBound(string step, long ticks) {
            lock (m_overrunGate) {
                var (count, longest) = m_overBoundSteps.GetValueOrDefault(key: step);

                m_overBoundSteps[step] = ((count + 1L), Math.Max(val1: longest, val2: ticks));
            }
        }

        // The steps whose units held their worker past the bound: how many did, and the longest.
        private readonly Dictionary<string, (long Count, long Longest)> m_overBoundSteps = new(comparer: StringComparer.Ordinal);

        // The five steps whose units held their worker longest past the bound, each with how many units did.
        private string DescribeOverBoundSteps() {
            lock (m_overrunGate) {
                if (m_overBoundSteps.Count == 0) { return string.Empty; }

                static string Describe(KeyValuePair<string, (long Count, long Longest)> pair) =>
                    string.Create(provider: CultureInfo.InvariantCulture, handler: $"{pair.Key}:{pair.Value.Count}/{((pair.Value.Longest * 1000d) / Stopwatch.Frequency):0.0}ms");

                var longest = m_overBoundSteps.OrderByDescending(keySelector: static pair => pair.Value.Longest).Take(count: 5).Select(selector: Describe);
                var most = m_overBoundSteps.OrderByDescending(keySelector: static pair => pair.Value.Count).Take(count: 5).Select(selector: Describe);

                return $" over-bound-steps=[{string.Join(separator: ',', values: longest)}] over-bound-most=[{string.Join(separator: ',', values: most)}]";
            }
        }

        // The contours' crossings, the bytes each held past what its group held before it, summed, and the contour that held
        // most past its estimate (SdfSampledLattice.ContourWorkspaceBytes): its crossings, bytes and estimate.
        private long m_contourCrossings;
        private long m_contourHeld;
        private (long Past, long Crossings, long Held, long Estimate) m_contourWorst;

        /// <summary>Counts a contour: what it held past what its group held before it, against its estimate.</summary>
        /// <param name="crossings">The lattice's crossing edges.</param>
        /// <param name="estimate">The bytes the contour's door reserved for it.</param>
        /// <param name="held">The most bytes the contour held at once past what its group held before it.</param>
        public void Contoured(int crossings, long estimate, long held) {
            lock (m_overrunGate) {
                m_contourCrossings += crossings;
                m_contourHeld += Math.Max(val1: 0L, val2: held);
                if ((held - estimate) > m_contourWorst.Past) { m_contourWorst = ((held - estimate), crossings, held, estimate); }
            }
        }

        // The overrun as a done-line field: the stages that held past their slot and the one that held most past it, then
        // the contours' bytes a crossing against the estimate and the one most past it.
        private string DescribeOverrun() {
            lock (m_overrunGate) {
                var perCrossing = ((m_contourCrossings > 0L) ? (m_contourHeld / m_contourCrossings) : 0L);

                return string.Create(provider: CultureInfo.InvariantCulture, handler: $"overrun=[stages:{m_overrunStages}{((m_worstOverrun.Bytes > 0L) ? $",worst:group-{m_worstOverrun.Selector}/{m_worstOverrun.Stage.ToString().ToLowerInvariant()}/{m_worstOverrun.Bytes}" : string.Empty)}]{DescribeOverBoundSteps()} contour-held=[per-crossing:{perCrossing},estimate:{Puck.SignedDistance.Baking.SdfSampledLattice.ContourBytesPerCrossing}{((m_contourWorst.Past > 0L) ? $",most-past:{m_contourWorst.Past}/crossings:{m_contourWorst.Crossings}/held:{m_contourWorst.Held}/estimate:{m_contourWorst.Estimate}" : string.Empty)}]");
            }
        }

        /// <summary>Adds a stage to its account: the wall time, CPU time and managed bytes its clock read since it began
        /// (<see cref="StageClock"/>: its job's units, or the calling thread), less what the stages accounted on the same
        /// clock within it took, which their own accounts hold.</summary>
        /// <param name="stage">The stage.</param>
        /// <param name="since">Where the stage began (<see cref="StageStart.Now"/>), on the clock the calling thread reads
        /// now.</param>
        /// <returns>The Stopwatch ticks the stage took on its clock, its nested stages' included.</returns>
        public long Add(Stage stage, StageStart since) {
            var now = StageClock.Read();
            var index = ((int)stage);

            _ = Interlocked.Increment(location: ref m_stageRuns[index]);
            if (!ReferenceEquals(objA: now.Clock, objB: since.Clock)) {
                // A start read on another job's clock or thread holds no span this clock can subtract it from.
                _ = Interlocked.Increment(location: ref m_stageUnmatched[index]);
                return 0L;
            }

            var cpu = (now.Cpu - since.Cpu);
            var ticks = (now.Wall - since.Wall);
            var allocated = Math.Max(val1: 0L, val2: (now.Allocated - since.Allocated));
            var nested = now.Nested;

            if (cpu is { } elapsed) {
                _ = Interlocked.Add(location1: ref m_stageCpuTicks[index], value: Math.Max(val1: 0L, val2: (elapsed.Ticks - (nested.Cpu - since.Nested.Cpu))));
            } else {
                Volatile.Write(location: ref m_stageCpuUnavailable[index], value: true);
            }
            _ = Interlocked.Add(location1: ref StageTicks[index], value: Math.Max(val1: 0L, val2: (ticks - (nested.Wall - since.Nested.Wall))));
            _ = Interlocked.Add(location1: ref m_stageAllocated[index], value: Math.Max(val1: 0L, val2: (allocated - (nested.Allocated - since.Nested.Allocated))));
            // The clock's totals take the stage whole: an enclosing stage subtracts it, nested stages and all.
            StageClock.AddNested(allocated: allocated, cpu: ((cpu is { } whole) ? whole.Ticks : 0L), wall: ticks);

            return ticks;
        }

        // The accounts as done-line fields: each stage's thread seconds, then the frames' use of their shares.
        internal string DescribeCheckpoints() => string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"checkpoints=[sampling:{SampleHits}/{SampleMisses},contouring:{ContourHits}/{ContourMisses},simplification:{SimplifyHits}/{SimplifyMisses}]");
        internal string Describe(Func<string>? dispatches) {
            // Pair each stage's elapsed and CPU seconds over the same work intervals, summed over workers.
            var stages = string.Join(separator: ",", values: Enum.GetValues<Stage>().Select(selector: stage => {
                var index = ((int)stage);
                var wall = (Interlocked.Read(location: ref StageTicks[index]) / ((double)Stopwatch.Frequency));
                var cpu = (Volatile.Read(location: ref m_stageCpuUnavailable[index])
                    ? "unavailable"
                    : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{TimeSpan.FromTicks(value: Interlocked.Read(location: ref m_stageCpuTicks[index])).TotalSeconds:0.00}s"));

                var unmatched = Interlocked.Read(location: ref m_stageUnmatched[index]);

                return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{stage.ToString().ToLowerInvariant()}:wall={wall:0.00}s/cpu={cpu}/alloc={(Interlocked.Read(location: ref m_stageAllocated[index]) / 1.0e6):0.0}MB/runs={Interlocked.Read(location: ref m_stageRuns[index])}{((unmatched > 0L) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"/unmatched={unmatched}") : string.Empty)}");
            }));
            var takes = Math.Max(val1: 1L, val2: Takes);
            var kinds = string.Join(separator: ",", values: Enumerable.Range(start: 0, count: KindNames.Length).Select(selector: kind => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{KindNames[kind]}:{KindSamples[kind]}")));

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $" joined=[groups:{Joined},landed:{JoinedLanded},abandoned:{JoinedAbandoned},samples-saved:{SamplesSaved}] {DescribeCheckpoints()} kinds=[{kinds}] fine-causes=[thin:{Interlocked.Read(location: ref FineThin)},patches:{Interlocked.Read(location: ref FinePatches)},region:{Interlocked.Read(location: ref FineRegion)},gap:{Interlocked.Read(location: ref FineGap)}] near=[measured:{Interlocked.Read(location: ref NearMeasured)},interpolated:{Interlocked.Read(location: ref NearInterpolated)},missed:{Interlocked.Read(location: ref NearMissed)}] certified=[fine:{Interlocked.Read(location: ref CertifiedFine)},gradient-cells:{Interlocked.Read(location: ref CertifiedGradientCells)},slab:{CertifiedSlab}] kernels=[{DescribeKernels()}] bound=[lattices:{BoundLattices},refused:{BoundRefused},priced-out:{BoundPricedOut},walks:{BoundWalks},instructions:{BoundInstructions},affine-walks:{BoundAffineWalks},affine-settled:{BoundAffineSettled},skipped:{BoundSkipped}] materials=[decided:{MaterialsDecided},walks:{MaterialWalks}] stages=[{stages}] collapse=[{DescribeCollapse()}] batches={Batches} takes={Takes} idle={IdleTakes} stop=[taps:{StopTaps},samples:{StopSamples},batch:{StopBatch},readback:{StopReadback},drained:{StopDrained}] host-refusals=[readback-waits:{ReadbackWaits},refine-waits:{Interlocked.Read(location: ref RefinementWaits)},copy-waits:{CopyWaits},deferred:{Deferrals},admission-wait:{(AdmissionWaitTicks / ((double)Stopwatch.Frequency)):0.0}s] {DescribeOverrun()} per-take=[waiting:{(WaitingGroups / ((double)takes)):0.0},flying:{(FlyingGroups / ((double)takes)):0.0},working:{(WorkingGroups / ((double)takes)):0.0}]{dispatches?.Invoke()} frame-gate=[max:{((FrameGateWaitMax * 1000d) / Stopwatch.Frequency):0.00}ms,total:{((FrameGateWaitTotal * 1000d) / Stopwatch.Frequency):0.0}ms,over-1ms:{FrameGateWaitsSlow},deferred:{Interlocked.Read(location: ref FrameGateDeferrals)}] gate=[{DescribeGate()}] managed=[{DescribeManaged()}] process-cpu={(Environment.CpuUsage.TotalTime - m_processorAtStart).TotalSeconds:0.0}s tail={PoolTailSeconds():0.0}s");
        }

        // Each part of the bake's measured jobs: its GPU milliseconds, rows and prior-priced work, the field work a row
        // took on the GPU for its milliseconds (nanoseconds a thousand units), and, for the surface kernel, its searches'
        // walks, longest row and the threads' walks with and without taking rows.
        private string DescribeKernels() {
            var parts = new string[KernelNames.Length];

            for (var kernel = 0; (kernel < parts.Length); kernel++) {
                var microseconds = Interlocked.Read(location: ref KernelMicroseconds[kernel]);
                var rows = Interlocked.Read(location: ref KernelRows[kernel]);
                var work = Interlocked.Read(location: ref KernelWork[kernel]);
                var rate = ((work > 0L) ? ((microseconds * 1e6) / work) : 0.0);

                parts[kernel] = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{KernelNames[kernel]}:gpu={(microseconds / 1e3):0.0}ms/rows={rows}/work={work}/ns-per-kilo={rate:0.00}");
            }

            var walks = Interlocked.Read(location: ref SurfaceWalks);
            var pulled = Interlocked.Read(location: ref SurfacePulledWalks);
            var unpulled = Interlocked.Read(location: ref SurfaceUnpulledWalks);

            parts[((int)Kernel.Surface)] += string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"/searched={Interlocked.Read(location: ref SurfaceSearched)}/walks={walks}/longest={Interlocked.Read(location: ref SurfaceLongest)}/lane-walks={pulled}/unpulled={unpulled}/busy={((pulled > 0L) ? (walks / ((double)pulled)) : 0.0):0.00}");
            return string.Join(separator: ";", value: parts);
        }
        // Each gate site entered: its entries, the milliseconds it waited and held in all, and its longest hold.
        private string DescribeGate() {
            static double Milliseconds(long ticks) => ((ticks * 1000d) / Stopwatch.Frequency);

            return string.Join(separator: ",", values: Enum.GetValues<Gate>().Where(predicate: site => (GateEntries[((int)site)] > 0)).Select(selector: site => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{site.ToString().ToLowerInvariant()}:{GateEntries[((int)site)]}/wait:{Milliseconds(ticks: GateWaitTicks[((int)site)]):0.0}ms/hold:{Milliseconds(ticks: GateHoldTicks[((int)site)]):0.0}ms/max:{Milliseconds(ticks: GateHoldMax[((int)site)]):0.00}ms")));
        }
        // The process's managed allocation, collector pause and collections by generation since the bake started; then
        // what says which collections paused: the latest full blocking collection when one ran in the bake (its pause,
        // whether it compacted, and the machine's memory load against the load at which the collector turns to full
        // compacting collections), the latest collection's load against the same mark, and the account's authoring
        // reclaims (MemoryAccount.Reclaims, each a forced full collection) in the bake.
        private string DescribeManaged() {
            var blocking = GC.GetGCMemoryInfo(kind: GCKind.FullBlocking);
            var latest = GC.GetGCMemoryInfo(kind: GCKind.Any);
            var full = ((blocking.Index > m_gcIndexAtStart)
                ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"full-blocking:[index:{(blocking.Index - m_gcIndexAtStart)},pause:{PauseOf(info: blocking):0.000}s,compacted:{(blocking.Compacted ? 1 : 0)},load:{LoadOf(info: blocking)}]")
                : "full-blocking:none");

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"allocated:{((GC.GetTotalAllocatedBytes(precise: false) - m_allocatedAtStart) / 1.0e9):0.00}GB,gc-pause:{(GC.GetTotalPauseDuration() - m_pausedAtStart).TotalSeconds:0.00}s,collections:{(GC.CollectionCount(generation: 0) - m_gen0AtStart)}/{(GC.CollectionCount(generation: 1) - m_gen1AtStart)}/{(GC.CollectionCount(generation: 2) - m_gen2AtStart)},{full},latest-load:{LoadOf(info: latest)},reclaims:{(MemoryAccount.Shared.Reclaims - m_reclaimsAtStart)},collector:[{CollectorWatch.Describe(since: in m_collectorAtStart)}]");

            static double PauseOf(GCMemoryInfo info) {
                var pause = TimeSpan.Zero;

                foreach (var span in info.PauseDurations) { pause += span; }
                return pause.TotalSeconds;
            }
            static string LoadOf(GCMemoryInfo info) => string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"{(info.MemoryLoadBytes / 1.0e9):0.00}/{(info.HighMemoryLoadThresholdBytes / 1.0e9):0.00}GB");
        }
    }

    // When the bake's pool last took work with more still queued behind every worker (PoolSaturated): the done line
    // reports the seconds from then to the bake's end, the serial tail in which the last groups finish alone.
    private static long PoolSaturatedAt;
    // The lines written while the calling thread holds a bake's gate, written once it lets the last one go: a write to a
    // piped standard error can block on its reader, and a frame thread blocked there under the gate holds every worker
    // waiting for it. The one door every line goes through (Say); a thread outside a gate writes at once.
    [ThreadStatic]
    private static int GatesHeld;
    [ThreadStatic]
    private static List<ReportLine>? HeldLines;

    private readonly record struct ReportLine(string? Text, Func<string>? Format = null) {
        public string Read() => (Text ?? Format!());
    }

    private static EngineDiagnostics.Destination? Output => EngineDiagnostics.For(source: "Puck.SdfVm");

    internal static bool ReadsSurfaces => (Output is not null);

    /// <summary>Notes that the calling thread took a bake's gate, so the lines it writes meanwhile wait for the gate's
    /// release (<see cref="GateLeft"/>).</summary>
    public static void GateEntered() => GatesHeld++;
    /// <summary>Notes that the calling thread let a bake's gate go, and writes the lines held for it once it holds no
    /// other: after the lock is released, never under it.</summary>
    public static void GateLeft() {
        if ((--GatesHeld > 0) || (HeldLines is not { Count: > 0 } held)) { return; }
        if (Output is not { } output) { held.Clear(); return; }

        var lines = held.ToArray();

        held.Clear();
        foreach (var line in lines) { output.WriteLine(value: line.Read()); }
    }

    private static void Say(EngineDiagnostics.Destination output, string line) =>
        Say(output: output, line: new ReportLine(Text: line));
    // A line whose text is read where it is written, so a line that samples the process (the memory account) reads it
    // outside the gate.
    private static void Say(EngineDiagnostics.Destination output, Func<string> line) =>
        Say(output: output, line: new ReportLine(Format: line, Text: null));
    private static void Say(EngineDiagnostics.Destination output, ReportLine line) {
        if (GatesHeld > 0) { (HeldLines ??= []).Add(item: line); return; }
        output.WriteLine(value: line.Read());
    }

    /// <summary>Records that the bake's pool took work with more still queued, so every worker was busy.</summary>
    public static void PoolSaturated() => Volatile.Write(location: ref PoolSaturatedAt, value: Stopwatch.GetTimestamp());

    // The seconds since the pool last had work queued behind every worker.
    private static double PoolTailSeconds() {
        var at = Volatile.Read(location: ref PoolSaturatedAt);

        return ((at == 0L) ? 0d : Stopwatch.GetElapsedTime(startingTimestamp: at).TotalSeconds);
    }

    /// <summary>The kinds of lattice whose answered samples the done line counts (<see cref="Accounts.KindSamples"/>).</summary>
    public enum Kind {
        /// <summary>A coarse or refining grid's samples.</summary>
        Refine,
        /// <summary>A final lattice's slab samples.</summary>
        Slab,
        /// <summary>A final lattice's fine samples.</summary>
        Fine,
        /// <summary>A final lattice's surface rows: its edges' root searches and the samples whose gradients the contour reads.</summary>
        Surface,
        /// <summary>The field check's vertices.</summary>
        Crease,
        /// <summary>The material cut's points.</summary>
        Material,
        /// <summary>The final welded fan's field probes, including the two sides of each centre.</summary>
        Fan,
    }

    // Each kind's name on the done line, in Kind's order.
    private static readonly string[] KindNames = ["refine", "slab", "fine", "surface", "crease", "material", "fan"];

    /// <summary>The parts of a bake job whose GPU time the done line reports apart (<see cref="Accounts.KernelMicroseconds"/>),
    /// in the order a job runs them.</summary>
    public enum Kernel {
        /// <summary>The instance masks: one workgroup a lattice, absent where the slot holds its lattice's mask.</summary>
        Mask,
        /// <summary>The value kernel: every sample of the lattices that ask no gradient.</summary>
        Value,
        /// <summary>The gradient kernel: every plain sample of the lattices that ask gradients.</summary>
        Gradient,
        /// <summary>The surface kernel: the rows a surface lattice searches along their edges.</summary>
        Surface,
        /// <summary>The samples' copy back to the host.</summary>
        Copy,
        /// <summary>Cell masks and owned edge starts.</summary>
        Crossings,
        /// <summary>The local dual solves of a geometry packet.</summary>
        Contour,
    }

    private static readonly string[] KernelNames = ["mask", "value", "gradient", "surface", "copy", "crossings", "contour"];

    /// <summary>Writes the line a restart, resample or promotion that began work opens its bake with, and has the store
    /// explain, off the calling thread, why it missed or record what it now holds.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="residencyId">The bake's own identifier.</param>
    /// <param name="groups">The groups the bake holds.</param>
    /// <param name="dynamic">How many of them are dynamic.</param>
    /// <param name="instances">The program's instances.</param>
    /// <param name="cause">What began the work: program, resample or promote.</param>
    /// <param name="baking">The groups begun as a bake.</param>
    /// <param name="loading">The groups begun as a load from the store.</param>
    /// <param name="shared">The groups waiting on another group of their geometry the same restart began.</param>
    /// <param name="joined">The groups waiting through the library on a bake of their geometry another group already
    /// runs, in this residency or another (<see cref="SdfMeshBakeShare"/>).</param>
    /// <param name="named">The first groups begun, at most <see cref="NamedMost"/>.</param>
    /// <param name="disk">The library's store, or <see langword="null"/>.</param>
    /// <param name="identity">The identity the bake began under.</param>
    /// <param name="stencil">The ops of the program whose gradient samples take the stencil's taps instead of one
    /// forward-mode walk, by name, or <c>none</c>.</param>
    public static void Start(string residency, string residencyId, int groups, int dynamic, int instances, string cause, int baking, int loading, int shared, int joined, IReadOnlyList<Begun>? named, SdfMeshStore? disk, SdfMeshBakeIdentity identity, string stencil) {
        if (Output is { } output) {
            var names = string.Join(separator: ',', values: (named ?? []).Select(selector: static group => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{group.Selector}/{(group.Dynamic ? $"slot{group.Place}" : $"union{group.Place}")}/{(group.Loading ? "load" : "bake")}")));

            Say(line: $"[sdf.mesh-bake] start residency={residency} residency-id={residencyId} groups={groups} baking={baking} loading={loading} shared={shared} joined={joined} dynamic={dynamic} instances={instances} cause={cause} begun=[{names}{(((baking + loading) > NamedMost) ? ",…" : "")}] stencil-ops=[{stencil}]", output: output);
        }
        // The store's account reads its directory, so it runs on the store's writer, off the frame's thread.
        if ((disk is not null) && ((baking == 0) || Output.HasValue)) {
            disk.OnWriter(work: () => {
                if (baking > 0) {
                    EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[sdf.mesh-bake] miss residency={residency} baking={baking}: {disk.ExplainMisses(identity: identity)}");
                } else {
                    disk.Record(identity: identity);
                }
            });
        }
    }
    /// <summary>Writes the line a restart, resample or promotion that began more work in a bake still running opens with: the
    /// bake's whole count of groups begun as a bake so far, not the work just added, so a reader replaces what the bake's start
    /// line (or its last grow line) said. The bake's one done line covers the joined work too.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="residencyId">The bake's own identifier, as its start line printed it.</param>
    /// <param name="groups">The groups the bake holds.</param>
    /// <param name="baking">The groups begun as a bake since the bake's start line, the added ones included.</param>
    /// <param name="added">The groups the joining work began as a bake.</param>
    /// <param name="cause">What began the joining work: resample, operand, rung or promote.</param>
    public static void Grow(string residency, string residencyId, int groups, int baking, int added, string cause) {
        if (Output is { } output) { Say(line: () => $"[sdf.mesh-bake] grow residency={residency} residency-id={residencyId} groups={groups} baking={baking} added={added} cause={cause}", output: output); }
    }

    // One wall clock, partitioned by what a take could find. Stage totals can overlap across workers.
    internal readonly record struct Wall(long Flying, long Ready, long First, long Working, long Other) {
        internal double Seconds => (((((Flying + Ready) + First) + Working) + Other) / ((double)Stopwatch.Frequency));

        public override string ToString() {
            var hz = ((double)Stopwatch.Frequency);

            return string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"wall=[flying:{(Flying / hz):0.000}s,ready:{(Ready / hz):0.000}s,first:{(First / hz):0.000}s,working:{(Working / hz):0.000}s,other:{(Other / hz):0.000}s]");
        }
    }

    /// <summary>Writes the done line of a bake whose last group finished.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="residencyId">The bake's own identifier.</param>
    /// <param name="groups">Each group's mesh and outcome.</param>
    /// <param name="accounts">The bake's counters.</param>
    /// <param name="wall">The bake's wall time.</param>
    /// <param name="dispatches">What the dispatches that answered the bake report, or <see langword="null"/>.</param>
    public static void Done(string residency, string residencyId, IReadOnlyList<Finished> groups, Accounts accounts, Wall wall, Func<string>? dispatches) {
        if (Output is not { } output) { return; }

        var meshes = groups.Count(predicate: static group => (group.Mesh is not null));
        var triangles = groups.Sum(selector: static group => ((long)(group.Mesh?.TriangleCount ?? 0)));
        var vertices = groups.Sum(selector: static group => ((long)(group.Mesh?.VertexCount ?? 0)));
        // The meshes some of whose vertices ride a member's slot rather than the group's.
        var skinned = groups.Count(predicate: static group => (group.Mesh is { VertexMembers.IsEmpty: false }));
        // The meshes with coarser levels, and the triangles every mesh draws at each coarser level (its coarsest where it
        // has fewer).
        var pieces = groups.Where(predicate: static group => (group.Mesh is not null)).SelectMany(selector: static group => ((group.Mesh!.Chunks.Count == 0) ? (IReadOnlyList<SdfMesh>)[group.Mesh!] : group.Mesh.Chunks)).ToArray();
        var levelled = pieces.Count(predicate: static mesh => (mesh.Levels.Count > 0));
        var deepest = ((pieces.Length == 0) ? 0 : pieces.Max(selector: static mesh => mesh.Levels.Count));
        var levels = string.Concat(values: Enumerable.Range(count: deepest, start: 1).Select(selector: level => $" level{level}={pieces.Sum(selector: mesh => ((long)mesh.LevelOf(level: level).TriangleCount))}"));
        // The groups that finished with no mesh, each with why: a group the bake drops renders nothing.
        var empty = string.Join(separator: "; ", values: groups.Where(predicate: static group => (group.Mesh is null)).Select(selector: static group => $"{group.Selector}: {group.Outcome}"));
        // The build, machine and foreign load over the bake's own seconds, whose quiet stamp heads the seconds: a bake has
        // nothing that settles, so a window no quiet reservation covered, or load past its limit, is what makes them no verdict.
        var seconds = wall.Seconds;
        var from = (Stopwatch.GetTimestamp() - ((long)(seconds * Stopwatch.Frequency)));
        var job = $"[sdf.mesh-bake] job residency-id={residencyId} kind=surface columns=triangles,crossings-estimate-ms,contour-estimate-ms {accounts.SurfaceFields()}";
        var head = $"[sdf.mesh-bake] done residency={residency} residency-id={residencyId} groups={groups.Count} meshes={meshes} dispatches={accounts.Dispatches} samples-dispatched={accounts.Samples} field-rows={Interlocked.Read(location: ref accounts.FieldRows)} windows={accounts.Windows}/{accounts.WindowSamples}/masks-reused:{accounts.MasksReused} dispatch-gpu={(accounts.GpuMicroseconds / 1e6):0.000}s loads-declined={accounts.LoadsDeclined} discarded={accounts.Discarded} returned={accounts.Returned} taps-dispatched={accounts.Taps} refined={accounts.RefinedCells} edges={accounts.CutEdges} softened={accounts.Softened} merged={accounts.Merged} loaded={accounts.Loaded} skinned={skinned} triangles={triangles} vertices={vertices} levelled={levelled}{levels} timing=[";
        var rest = ((($"] seconds={seconds:0.000} {wall}" + accounts.Describe(dispatches: dispatches)) + ((empty.Length > 0) ? $" empty=[{empty}]" : string.Empty)) + " provenance=[");

        // The caller holds its bake's gate and may be the frame thread, and the stamp reads the lease directory and the
        // process's ancestry from the file system: everything the lines say of the bake is read above, and the stamp is
        // read and the lines written on the report's own thread.
        Post(write: () => {
            var provenance = Puck.Hosting.ReadingProvenance.Since(from: from, settled: Puck.Hosting.SettledEnds.NotApplicable, timing: true);

            output.WriteLine(value: job);
            output.WriteLine(value: $"{head}{provenance.Quiet!.Stamp}{rest}{provenance}]");
        });
    }

    private static readonly Lock PostGate = new();
    private static System.Threading.Tasks.Task Posted = System.Threading.Tasks.Task.CompletedTask;

    // Writes a report off the calling thread, in the order posted.
    private static void Post(Action write) {
        lock (PostGate) {
            Posted = Posted.ContinueWith(continuationAction: static (_, state) => {
                try {
                    ((Action)state!)();
                } catch (Exception exception) {
                    Output?.WriteLine(value: $"[sdf.mesh-bake] report failed: {exception.GetType().Name}: {exception.Message}");
                }
            }, state: write, scheduler: System.Threading.Tasks.TaskScheduler.Default);
        }
    }

    /// <summary>Waits until every report posted so far is written: a reader of the bake's lines that has seen the bake
    /// finish calls it before it reads them.</summary>
    public static void Flush() {
        System.Threading.Tasks.Task posted;

        lock (PostGate) { posted = Posted; }
        // The reports are the reader's to read, written on the pool: the reader settles for them through the door.
        Puck.Abstractions.Waiting.HostWaits.Settle(reason: in FlushReason, source: "Puck.SdfVm", task: posted);
    }

    private static readonly Puck.Abstractions.Waiting.WaitReason FlushReason = new(Subsystem: "sdf", WaitsFor: "the mesh bake's posted reports to be written");

    /// <summary>Writes the line for one answered GPU job of a bake: the GPU time the background work charged it before it
    /// ran (its estimate, <see cref="SdfGpuWorkReadback"/>), the time its timestamps measured, whether the estimate came
    /// from the rate's prior because no job of the kind had been measured yet, and the operations its lattices' fields
    /// walk, each by its share of the job's walks (an operation's instructions times the walks the lattices take: a sample
    /// each, more for a gradient or a search), and the instructions its lattices' instance masks leave visible
    /// (<see cref="SdfMeshBakeBatch.CostFeatures"/>): <c>masked-instructions</c> sums each lattice's, and
    /// <c>masked-work</c> weights each by the lattice's samples and taps, the feature the bake's rate prices the
    /// instructions by. <c>puck bench startup --bake</c> reads these lines.</summary>
    /// <param name="residencyId">The bake's own identifier.</param>
    /// <param name="batch">The job's lattices.</param>
    /// <param name="program">The program the job sampled.</param>
    /// <param name="estimate">The GPU time the job was charged before it ran, in seconds.</param>
    /// <param name="gpu">The GPU time its timestamps measured, in seconds, or <see langword="null"/> where they measured
    /// none (a queue without timestamps, a reading the budget clamped).</param>
    /// <param name="pricedFromPrior">Whether the estimate came from the rate's prior.</param>
    public static void Job(string residencyId, SdfMeshBakeBatch batch, SignedDistance.SdfProgram program, double estimate, double? gpu, bool pricedFromPrior) {
        if (Output is not { } output) { return; }

        var ratio = (((gpu is { } measured) && (estimate > 0.0)) ? (measured / estimate) : (double?)null);
        var mix = OperationMix(batch: batch, program: program);
        var masked = 0L;

        foreach (var lattice in batch.Lattices) { masked += lattice.Instructions; }

        Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] job residency-id={residencyId} lattices={batch.Lattices.Length} samples={batch.Samples} work={batch.GpuWork} estimate-ms={(estimate * 1e3):0.0000} gpu-ms={((gpu is { } seconds) ? (seconds * 1e3).ToString(format: "0.0000", provider: CultureInfo.InvariantCulture) : "none")} priced={(pricedFromPrior ? "prior" : "measured")} ratio={((ratio is { } value) ? value.ToString(format: "G4", provider: CultureInfo.InvariantCulture) : "none")} masked-instructions={masked} masked-work={((long)batch.CostFeatures.MaskedWork)} ops=[{mix}]"));
    }

    // The operations a job's lattices walk, most walks first: each operation's share of the job's walks, the first
    // MixedMost named and the rest summed as other. A shape names its type, since one shape's distance costs many
    // another's.
    private static string OperationMix(SdfMeshBakeBatch batch, SignedDistance.SdfProgram program) {
        var walks = new Dictionary<(SignedDistance.SdfOp Op, int Shape), long>();
        var total = 0L;

        foreach (var lattice in batch.Lattices) {
            var weight = (((long)lattice.Samples) * lattice.GpuTapsPerSample);

            foreach (var (operation, count) in OperationsOf(lattice: in lattice, program: program)) {
                walks[operation] = (walks.GetValueOrDefault(key: operation) + (count * weight));
                total += (count * weight);
            }
        }
        if (total == 0L) { return string.Empty; }

        var ordered = walks.OrderByDescending(keySelector: static entry => entry.Value).ToArray();
        var named = ordered.Take(count: MixedMost).Select(selector: entry => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{OperationName(operation: entry.Key)}:{((100.0 * entry.Value) / total):0.0}"));
        var rest = ordered.Skip(count: MixedMost).Sum(selector: static entry => entry.Value);

        return string.Join(separator: ',', values: ((rest > 0L) ? named.Append(element: string.Create(provider: CultureInfo.InvariantCulture, handler: $"other:{((100.0 * rest) / total):0.0}")) : named));
    }

    // The operations a job line names before it sums the rest.
    private const int MixedMost = 8;

    private static string OperationName((SignedDistance.SdfOp Op, int Shape) operation) =>
        ((operation.Op == SignedDistance.SdfOp.ShapeBlend) ? $"shape-{((SignedDistance.SdfShapeType)operation.Shape)}" : operation.Op.ToString());

    // Each program's lattice fields by selector and selection, counted once. A lattice walks the field its group sealed
    // (SdfMeshBakeGroup.Seal's FieldInstructions): the world selector's, the instructions no instance owns; any other,
    // its selected instances', which are all the bake kernel's mask leaves it.
    private static readonly CodeDerivedTable<SignedDistance.SdfProgram, ConcurrentDictionary<(int Selector, SdfMeshBakeSelection Selection), Dictionary<(SignedDistance.SdfOp Op, int Shape), long>>> Fields = new();

    private static Dictionary<(SignedDistance.SdfOp Op, int Shape), long> OperationsOf(SignedDistance.SdfProgram program, in SdfMeshBakeRequest lattice) =>
        Fields.GetValue(key: program, derive: static _ => new()).GetOrAdd(key: (lattice.Selector, lattice.Selection), valueFactory: static (field, program) => CountOperations(program: program, selection: field.Selection, selector: field.Selector), factoryArgument: program);
    private static Dictionary<(SignedDistance.SdfOp Op, int Shape), long> CountOperations(SignedDistance.SdfProgram program, int selector, SdfMeshBakeSelection selection) {
        var instructions = program.Instructions;
        var instances = program.Instances;
        var counts = new Dictionary<(SignedDistance.SdfOp Op, int Shape), long>();

        void Add(int first, int end) {
            for (var index = first; (index < end); index++) {
                var instruction = instructions[index];
                var key = (instruction.Op, ((instruction.Op == SignedDistance.SdfOp.ShapeBlend) ? ((int)instruction.Shape) : -1));

                counts[key] = (counts.GetValueOrDefault(key: key) + 1L);
            }
        }

        if (selector == SdfMeshBakeGroup.WorldSelector) {
            var owned = new bool[instructions.Count];

            foreach (var instance in instances) { owned.AsSpan(start: instance.First, length: (instance.End - instance.First)).Fill(value: true); }
            var start = 0;

            for (var index = 0; (index <= owned.Length); index++) {
                if ((index == owned.Length) || owned[index]) {
                    Add(end: index, first: start);
                    start = (index + 1);
                }
            }
            return counts;
        }
        for (var run = 0; (run < selection.RunCount); run++) {
            var (first, count) = selection.RunAt(index: run);

            for (var instance = first; (instance < (first + count)); instance++) { Add(end: instances[instance].End, first: instances[instance].First); }
        }
        return counts;
    }

    /// <summary>Writes the line for a stage that held one group's worker past <see cref="SlowStageSeconds"/>, so the
    /// bake's long poles can be found; a faster stage writes nothing.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="dynamic">Whether the group is dynamic.</param>
    /// <param name="instances">The group's instance count.</param>
    /// <param name="stage">The stage.</param>
    /// <param name="ticks">The Stopwatch ticks the stage took.</param>
    /// <param name="detail">What the stage measured.</param>
    public static void Slow(string residency, int selector, bool dynamic, int instances, Stage stage, long ticks, in Detail detail) {
        if ((ticks <= (SlowStageSeconds * Stopwatch.Frequency)) || (Output is not { } output)) { return; }

        var text = stage switch {
            Stage.Prepare or Stage.Crossings => $"dims={detail.Dims} factor={detail.Factor} measured={detail.Measured} points={detail.Count}",
            Stage.Contour => $"factor={detail.Factor} measured={detail.Measured} quads={detail.Count}",
            Stage.Merge or Stage.Collapse => $"triangles={detail.Count} kept={detail.Kept}",
            _ => string.Empty,
        };

        Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] slow residency={residency} group={selector} {(dynamic ? "dynamic" : $"instances={instances}")} stage={stage.ToString().ToLowerInvariant()} seconds={(ticks / ((double)Stopwatch.Frequency)):0.00} {text}"));
    }

    // Read the pool's budget, slot counts, progress grants and overruns together.
    private static string AuthoringRoom(MemoryAccount account) {
        var host = account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host);

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"authoring={(host.AuthoringOnPlayBar ? "on-play-bar" : "apart")} budget={host.AuthoringBudget} slots=[{host.AuthoringSlots}] alone={host.Alone} overrun={host.Overrun} low-memory={(host.MachineLowMemory ? "yes" : "no")}");
    }

    /// <summary>Writes the line for a group the memory account could not admit beside the groups already admitted.</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="peak">The group's peak bytes.</param>
    /// <param name="admitted">The groups admitted this take.</param>
    public static void Deferred(MemoryAccount account, string residency, int selector, long peak, int admitted) {
        if (Output is { } output) { Say(output: output, line: () => $"[sdf.mesh-bake] deferred residency={residency} group={selector} peak={peak} admitted={admitted} {AuthoringRoom(account: account)}"); }
    }
    /// <summary>Writes the line for a bake whose take found no room to promise the readback that answers a lattice; the
    /// lattice waits for a later take.</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="residency">The residency's name.</param>
    /// <param name="bytes">The readback the bake would have promised, in bytes.</param>
    public static void ReadbackDeferred(MemoryAccount account, string residency, long bytes) {
        if (Output is { } output) { Say(output: output, line: () => $"[sdf.mesh-bake] readback deferred residency={residency} bytes={bytes} {AuthoringRoom(account: account)}"); }
    }
    /// <summary>Writes the line for a group whose refinement waits at the head of the refinement queue for room for its
    /// peak; no refinement queued behind it starts before it.</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="peak">The refinement's peak bytes.</param>
    /// <param name="waiting">The refinements queued, every bake's.</param>
    /// <param name="refining">The refinements holding their peak, every bake's.</param>
    /// <param name="held">The bytes the group holds while it waits.</param>
    /// <param name="claim">The workspace peak the group's attempt claimed for its rung's earlier refusal, or zero.</param>
    public static void RefinementDeferred(MemoryAccount account, string residency, int selector, long peak, int waiting, int refining, long held = 0L, long claim = 0L) {
        if (Output is { } output) { Say(output: output, line: () => $"[sdf.mesh-bake] refinement deferred residency={residency} group={selector} peak={peak} held={held} claim={claim} waiting={waiting} refining={refining} {AuthoringRoom(account: account)}"); }
    }
    /// <summary>Writes the line for a group whose copy into the mesh library (its published mesh, or its renumbered take
    /// of its leader's) the host memory account refused; it waits where it stands until the group can reserve the copy's
    /// bytes.</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="owner">The memory owner the account refused.</param>
    /// <param name="bytes">The bytes the copy waits for.</param>
    public static void CopyDeferred(MemoryAccount account, string residency, int selector, string owner, long bytes) {
        if (Output is { } output) { Say(output: output, line: () => $"[sdf.mesh-bake] copy deferred residency={residency} group={selector} owner={owner} bytes={bytes} room={account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host).Room}"); }
    }

    /// <summary>Writes the line for a group whose product the host refused room for: its work is given up and its rung
    /// waits until the account's room holds the peak (<see cref="RoomResumed"/>).</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="tier">The rung refused.</param>
    /// <param name="room">The room the product needed.</param>
    /// <param name="why">What the host refused.</param>
    internal static void RoomRefused(MemoryAccount account, string residency, int selector, int tier, SdfHostRoom room, string why) {
        if (Output is not { } output) { return; }
        var host = account.ReadHostRoom();
        var available = ((room.Allowance == MemoryAllowance.Authoring) ? host.Authoring : room.Available(in host, window: false));

        Say(output: output, line: () => $"[sdf.mesh-bake] room-refused residency={residency} group={selector} tier={tier} peak={room.Peak} allowance={room.Allowance} request={room.Request} why=\"{why}\" room={available} capacity={room.Capacity(host: in host)} {RoomLimit(account: account, room: room)}");
    }

    /// <summary>The peak at or past which a final lattice's workspace is written by its parts (<see cref="Workspace"/>).</summary>
    internal const long WorkspaceLineBytes = (1L << 30);

    /// <summary>Writes, for a final lattice whose workspace peak is at least <see cref="WorkspaceLineBytes"/>, what the peak
    /// holds: what the group held before its surface, the surface's answers and input window, what the surface returns
    /// before extraction, and extraction's contour workspace and geometry packet, with the crossing edges that price the
    /// contour and the causes its fine samples were named for.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="tier">The rung.</param>
    /// <param name="peak">The peak reserved.</param>
    /// <param name="held">The bytes the group held before the surface.</param>
    /// <param name="surface">The surface's bytes: its answers and one input window.</param>
    /// <param name="released">The bytes the surface returns before extraction.</param>
    /// <param name="contour">The contour's workspace estimate.</param>
    /// <param name="packet">The geometry packet's bytes.</param>
    /// <param name="lattice">The final lattice.</param>
    internal static void Workspace(string residency, int selector, int tier, long peak, long held, long surface, long released, long contour, long packet, Puck.SignedDistance.Baking.SdfSampledLattice lattice) {
        if ((peak < WorkspaceLineBytes) || (Output is not { } output)) { return; }
        var causes = lattice.FineCauses;

        Say(output: output, line: () => $"[sdf.mesh-bake] workspace residency={residency} group={selector} tier={tier} peak={peak} held={held} surface={surface} released={released} contour={contour} packet={packet} crossings={lattice.CrossingEdgeCount} fine={lattice.MostFineSamples} refined={lattice.RefinedCells} factor={lattice.Refinement} causes=thin:{causes.Thin},patches:{causes.Patches},region:{causes.Region},gap:{causes.Gap} contour-cell={lattice.ContourCell.X:0.####}");
    }
    /// <summary>Writes the line for a rung that waited for host room and starts again now the room holds its peak.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The selector of the group that waited.</param>
    /// <param name="tier">The group's rung.</param>
    /// <param name="waitedFor">The room it waited for.</param>
    /// <param name="room">The room the account read in that allowance.</param>
    /// <param name="waited">How long it waited.</param>
    /// <param name="what">What starts again.</param>
    internal static void RoomResumed(string residency, int selector, int tier, SdfHostRoom waitedFor, long room, TimeSpan waited, string what) {
        if (Output is { } output) { Say(output: output, line: () => string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] room-resumed residency={residency} group={selector} tier={tier} what={what} peak={waitedFor.Peak} allowance={waitedFor.Allowance} room={room} waited={waited.TotalSeconds:0.000}s")); }
    }
    /// <summary>Names what limits the room a bake's workspace reserves in: the machine's free memory (less the authoring
    /// margin apart from play), the authored host bar, or an operator's budget, with the figures the account read.</summary>
    /// <param name="account">The account the bake reserves in.</param>
    /// <param name="room">The request whose limit is being reported.</param>
    /// <returns>The words, such as <c>limit=machine machine-limit=2024100252 bar=8589934592 bar-held=4897824444</c>.</returns>
    internal static string RoomLimit(MemoryAccount account, SdfHostRoom room) {
        var host = account.ReadAdmission(pool: Puck.Abstractions.Memory.PhysicalMemory.Host);
        var machine = ((room.Request != SdfHostRequest.Publication) && (host.MachineLimit is { } machineLimit) &&
            (((room.Allowance == MemoryAllowance.Authoring) && !host.AuthoringOnPlayBar) || (host.Limit >= machineLimit)));

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"limit={(machine ? "machine" : ((host.Bar is null) ? "budget" : "bar"))} machine-limit={host.MachineLimit} low-memory={(host.MachineLowMemory ? "yes" : "no")} authoring={(host.AuthoringOnPlayBar ? "on-play-bar" : "apart")} bar={host.Bar} bar-held={host.BarHeld} play-beyond-held={host.PlayBeyondHeld}");
    }

    /// <summary>Writes the line for a group whose bake refused.</summary>
    /// <param name="selector">The group's selector.</param>
    /// <param name="refusal">Why.</param>
    public static void Refused(int selector, string refusal) {
        if (Output is { } output) { Say(line: $"[sdf.mesh-bake] group {selector} refused: {refusal}", output: output); }
    }
    /// <summary>Names a rest skin that fell back to rigid owner contours.</summary>
    public static void SkinSplit(int selector, SdfMeshGeometry geometry, string? reason) {
        if (Output is { } output) { Say(output: output, line: $"[sdf.mesh-bake] group {selector} geometry={geometry.Hash:x32} bakes as a crease: {reason}"); }
    }
    /// <summary>Writes the line for a tier a bake that starts from stored tiers asked and the store lacked
    /// (<see cref="SdfMeshCache.RungsMissed"/>), naming the group so the cache's producer can be asked why.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="group">The group as planned at the tier asked: its selector, shape (which every tier of it shares),
    /// geometry and the frame inputs that geometry reads.</param>
    /// <param name="drawn">The tier drawn in its place.</param>
    /// <param name="why">Why the tier was asked: <c>plan</c> (a plan's own tier, which a stored tier stands in for),
    /// <c>first-detail</c> (a floor's first detail), or <c>finer</c> or <c>coarser</c> than the tier drawn (a tier
    /// decision).</param>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static void RungMissed(string residency, SdfMeshBakeGroup group, int drawn, string why) {
        ArgumentNullException.ThrowIfNull(argument: group);
        if (Output is { } output) {
            Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] rung-missed residency={residency} group={group.Selector} {(group.Dynamic ? "dynamic" : "static")} {group.Keys} reads={group.Reads} {why} asked={group.Tier} drawn={drawn} tiers={group.FinestTier}-{group.CoarsestTier}"));
        }
    }
    /// <summary>Writes the line for a group that began baking because neither the library nor its store held its
    /// geometry (<see cref="SdfMeshCache.GroupsBaked"/>), naming why the bake asked for that tier, so a boot over a warm
    /// store can say which tiers it lacked.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="identity">The bake generation's store identity.</param>
    /// <param name="group">The group as planned: its selector, shape, geometry, tier and ladder.</param>
    /// <param name="why">Why the tier was asked: <c>arrival</c>, <c>first-detail</c>, <c>finer</c> or <c>coarser</c> than
    /// the tier the group drew (<paramref name="drawn"/>), <c>fill</c> or <c>evict</c>.</param>
    /// <param name="drawn">The tier the group drew while this one bakes, or -1 for an arrival.</param>
    /// <param name="loadMissed">Whether the store named the geometry but its read failed.</param>
    /// <param name="name">The host's name for the group's first instance (<see cref="ISdfPickMap.Name"/>: its placement
    /// or body and its creation), or <see langword="null"/> for a group the host names nothing of.</param>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static void BakeBegun(string residency, UInt128 identity, SdfMeshBakeGroup group, string why, int drawn, bool loadMissed, string? name) {
        ArgumentNullException.ThrowIfNull(argument: group);
        if (Output is { } output) {
            Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] bake-begun residency={residency} group={group.Selector} {(group.IsWorld ? "world" : (group.Dynamic ? "dynamic" : "static"))} {(string.IsNullOrEmpty(value: name) ? "unnamed" : name)} {group.Keys} identity={identity:x32} why={why} tier={group.Tier} drawn={drawn} tiers={group.FinestTier}-{group.CoarsestTier} floor={group.FloorTier}{(loadMissed ? " load-missed" : string.Empty)}"));
        }
    }

    // Only CountBaked starts an attempt. Cache hits and unchanged draws have no corresponding end.
    internal static void BakeEnded(string residency, UInt128 identity, SdfMeshBakeGroup group, SdfProductOutcome outcome) {
        if (Output is { } output) {
            Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"[sdf.mesh-bake] bake-ended residency={residency} group={group.Selector} {group.Keys} identity={identity:x32} tier={group.Tier} outcome={outcome}"));
        }
    }

    /// <summary>Writes the line for a group that began baking a tier whose mesh a stored rung of its geometry equals, found
    /// once its box settled, and loads that rung instead (<see cref="SdfMeshCache.RungsEqual"/>).</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="group">The group as planned.</param>
    /// <param name="tier">The stored rung's tier.</param>
    /// <param name="rungs">The tiers at and under the group's floor that mesh differently, one bit a tier.</param>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> is <see langword="null"/>.</exception>
    public static void RungEqual(string residency, SdfMeshBakeGroup group, int tier, uint rungs) {
        ArgumentNullException.ThrowIfNull(argument: group);
        if (Output is { } output) {
            Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] rung-equal residency={residency} group={group.Selector} {(group.Dynamic ? "dynamic" : "static")} {group.Keys} tier={group.Tier} takes={tier} rungs={rungs:x8} tiers={group.FinestTier}-{group.CoarsestTier} floor={group.FloorTier}"));
        }
    }
    /// <summary>Writes the line for the tiers missed of a sampled field's reader geometry that its field then moved past
    /// (<see cref="SdfMeshCache.RungsMissedLive"/>): its earlier <c>rung-missed</c> lines name live geometry.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="geometry">The reader's geometry, as its <c>rung-missed</c> lines name it.</param>
    /// <param name="misses">The tiers missed of it.</param>
    public static void RungsMissedLive(string residency, SdfMeshGeometry geometry, int misses) {
        if (Output is { } output) {
            Say(output: output, line: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[sdf.mesh-bake] rung-missed-live residency={residency} geometry={geometry.Hash:x32} misses={misses}"));
        }
    }
    /// <summary>Writes the line for a group whose store entry the store refused.</summary>
    /// <param name="selector">The group's selector.</param>
    /// <param name="refusal">Why.</param>
    public static void StoreRefused(int selector, string refusal) {
        if (Output is { } output) { Say(line: $"[sdf.mesh-bake] group {selector} store refused: {refusal}", output: output); }
    }
    /// <summary>Writes the lines for a group whose stage threw: the group's geometry, the box and lattice it had reached,
    /// and the exception with its stack, so the failure can be found again and baked alone.</summary>
    /// <param name="residency">The residency's name.</param>
    /// <param name="selector">The group's selector.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <param name="low">The low corner of the group's box.</param>
    /// <param name="high">The high corner of the group's box.</param>
    /// <param name="refinements">The narrowing passes the group had taken.</param>
    /// <param name="lattice">The group's final lattice and its refinement factor, once it has one.</param>
    /// <param name="exception">What was thrown.</param>
    public static void Failed(string residency, int selector, SdfMeshGeometry geometry, Vector3 low, Vector3 high, int refinements, (SdfMeshBakeRequest Request, int Factor)? lattice, Exception exception) {
        if (Output is not { } output) { return; }

        Say(output: output, line: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[sdf.mesh-bake] residency={residency} group={selector} geometry={geometry.Hash:x32} failed: {exception.GetType().Name}: {exception.Message} box=({low.X:R}, {low.Y:R}, {low.Z:R})..({high.X:R}, {high.Y:R}, {high.Z:R}) refinements={refinements} {((lattice is { } final) ? $"dims={final.Request.Dims} cell=({final.Request.Cell.X:R}, {final.Request.Cell.Y:R}, {final.Request.Cell.Z:R}) factor={final.Factor}" : "no final lattice")}\n{exception}"
        ));
    }
    /// <summary>Writes the line for a pool work item that threw past its own settling.</summary>
    /// <param name="exception">What was thrown.</param>
    public static void WorkFailed(Exception exception) {
        if (Output is { } output) { Say(line: $"[sdf.mesh-bake] work failed: {exception}", output: output); }
    }
}
