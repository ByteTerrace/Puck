using System.Globalization;
using System.Text;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;

using Puck.Abstractions;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

// The floor: each group's mesh at its floor tier (SdfMeshTier.Floor), which a group arriving with nothing to draw
// plans first (Tiers, Arrives) and keeps with its own claim while a finer tier draws (Group.KeptFloor), named ahead of
// the draws so its words stay in the mesh region (ServeAhead). A finer tier the region refuses under its limit is
// evicted to that floor at once (Evict), which then takes its detail back only through the budget. A group whose
// demand asks a tier past its floor (SdfMeshBakeGroup.AtFloor) draws that coarser lattice and keeps no floor beside
// it: its own product is the coarsest thing it shows.
//
// A group in reach draws a standing mesh, keeps its last complete view, or lies behind the first landing's haze. The one
// door every drawn mesh passes is Group.Shown, read by the dresser through FrameAccess.MeshOf; the floor reaches it as
// the arrival's own product, as the replaced group's shown mesh while a finer tier lands ahead (ShowReplaced, the one
// place a replacement keeps its predecessor's floor), and as the product an eviction puts in a refused group's place.
// A library hit or replan may supply detail first. FillFloors restores its floor behind demand. A failed display
// comparison keeps the finer product as the display floor independently of the lighting verdict.
//
// The floor is also the mesh the irradiance volume traces in the group's place (Group.Trace, read by the dresser through
// FrameAccess.TraceOf into SdfMeshDraw.Trace): the plan alone chooses it, so a view's retier or the budget's bias leaves
// the trace scene standing. A kept floor is traced until the trace judge (SdfMeshTraceJudge, run by JudgeFloors on one
// pool thread) holds it to the group's first finer product and declines it. A static group can then keep a separately
// checked probe tier (FillTraceTiers). An emitting group always traces what it draws (SdfMeshPathBake.Emitting).
public sealed partial class SdfMeshPathBake {
    // The groups ObserveResidency found drawing a refused finer tier over a standing kept floor, which the next prepared
    // frame evicts; the evictions made and the bytes of the finer tiers they let go; the groups in reach that drew no
    // standing mesh at the latest frame, and the frames that had any.
    private readonly List<Group> m_evictions = [];
    private long m_unstoredEvicted;
    private long m_evicted;
    private long m_evictedBytes;
    private int m_waitingFloors;
    private long m_hazeFrames;
    private int m_holes;
    private long m_holeFrames;

    // The groups that keep a floor (Group.KeptFloor), the only groups an eviction or a verdict can concern, and the only
    // non-retired ones whose floors the mesh region keeps named ahead of the draws (ServeAhead). Invariant: every group
    // standing in the list that holds a kept floor is here, which KeepFloorOf, the one place a floor is kept, enforces
    // through Keep and Restart rebuilds from the list (ListKeepers); a retired group is dropped where the list is walked
    // whole (ServeAhead). The cursor is where the eviction sweep (CollectEvictions) resumes. Under the gate.
    private readonly MarkedGroups m_keepers = new(mark: GroupMarks.Keeping);
    private int m_evictAt;

    private void Keep(Group group) => _ = m_keepers.Add(group: group);
    // Lists again the groups that keep a floor, for the program a restart plans: the groups it kept from the one before
    // hold theirs.
    private void ListKeepers() {
        m_keepers.Clear();
        m_missingFloors.Clear();
        m_traceRequests.Clear();
        foreach (var group in m_groups) {
            if (group.KeptFloor is not null || group.ProbeCandidate is not null) { Keep(group: group); }
            QueueFloor(group);
            group.TraceQueued = false;
            QueueTrace(group);
        }
    }

    // A ready detail can arrive straight from the library or survive a replan.
    // Give it a floor through the existing replacement pipeline. Its detail keeps
    // the draws, even when sampling or restoring the candidate fails.
    private readonly Queue<Group> m_missingFloors = new();

    private void QueueFloor(Group group) {
        if (LandsAhead && Selection is null && group.NeedsFloor) { m_missingFloors.Enqueue(group); }
    }

    private void FillFloors(int active) {
        var left = Math.Min(m_missingFloors.Count, SdfMeshTier.EvictionPieces);
        while (left-- > 0 && active < SdfMeshTier.MaxInFlight) {
            var drawing = m_missingFloors.Dequeue();
            if (!drawing.NeedsFloor || !GroupList.Holds(drawing)) { continue; }
            if (drawing.Ahead || drawing.Replaces is not null) { m_missingFloors.Enqueue(drawing); continue; }
            if (RungOf(drawing, drawing.FloorTier) is not { } floor) {
                drawing.FloorOutcome = SdfProductOutcome.ShapeRefused;
                continue;
            }
            floor.FillingFloor = true;
            floor.InView = false;
            _ = StartReplacement(group: floor, old: drawing, index: drawing.Index);
            active++;
        }
    }
    // Only the cheapest prefix is consumed. Heapify the offers in one pass
    // and validate the page generations only for the candidates reached.
    private readonly List<(Group Element, (float Rank, int Order) Priority)> m_detailOffers = [];
    private readonly PriorityQueue<Group, (float Rank, int Order)> m_lowest = new();

    private void OfferDetail(SdfWorldTables tables) {
        var grant = tables.Grant;
        var selector = grant.Selector;
        var host = selector.HostShortfall;
        var device = selector.DetailShortfall - tables.PendingRetiredBytes;
        var needed = host > 0 ? host : Math.Max(device, selector.SpeculativeShortfall);
        if (needed <= 0) { selector.EndPressure(); return; }
        var weight = Weight;
        m_detailOffers.Clear();
        for (var index = 0; index < m_keepers.Count; index++) {
            var group = m_keepers[index];
            if (!CanEvict(group) || group.SharedMinimum || group.Live || !group.DrawsOwn ||
                ReferenceEquals(group.Mesh, group.KeptFloor)) { continue; }
            if (host > 0 && group.Mesh!.UnstoredBytes == 0) { continue; }
            var unused = UnusedDetail(group, tables);
            if (host == 0 && device <= 0 && !unused) { continue; }
            var rank = DisplayRankOf(group, weight);
            // Normal ranks start at -1. Keep both the offscreen and visible order within
            // the lower range so another world's observed offer always wins protection.
            if (unused) { rank = rank < 0f ? rank - 3f : -2f - 1f / (1f + rank); }
            m_detailOffers.Add((group, (rank, -group.Index)));
        }
        m_lowest.EnqueueRange(m_detailOffers);
        m_detailOffers.Clear();
        var offered = false;
        var next = float.PositiveInfinity;
        while (needed > 0 && m_evictions.Count < SdfMeshTier.MaxInFlight &&
            m_lowest.TryDequeue(out var group, out var priority) && priority.Rank <= next) {
            if (AnyPiece(group.KeptFloor!, tables, static (region, piece) => !region.MeshStands(piece)) ||
                (host == 0 && AnyPiece(group.Mesh!, tables, static (region, piece) => !region.MeshStands(piece)))) { continue; }
            if (!offered) {
                offered = true;
                if (!selector.Offer(grant, priority.Rank, out next)) { break; }
            }
            if (host == 0 && device <= 0 && priority.Rank >= -1f) { break; }
            m_evictions.Add(group);
            device -= group.PlacedBytes;
            needed -= host > 0 ? group.Mesh!.UnstoredBytes : group.PlacedBytes;
        }
        m_lowest.Clear();
        if (!offered) { _ = selector.Offer(grant, float.PositiveInfinity, out _); }
    }

    private static bool CanEvict(Group group) => !group.Retired && group.Listed && group.Done && group.Replaces is null &&
        !group.Ahead && group.FloorDrawable && group.KeptFloor is not null && group.Mesh is not null;

    // A refused placement cannot wait for global ranking. Visit at most
    // one sweep of keepers, in shares of EvictionPieces each frame.
    private void CollectEvictions(SdfWorldTables tables) {
        var count = m_keepers.Count;

        if (count == 0) { return; }

        var at = ((m_evictAt < count) ? m_evictAt : 0);
        var spent = 0;

        for (var visited = 0; ((visited < count) && (spent < SdfMeshTier.EvictionPieces)); visited++) {
            var group = m_keepers[at];

            if (++at == count) { at = 0; }
            spent++;
            if (!CanEvict(group)) { continue; }
            var mesh = group.Mesh!;
            var floor = group.KeptFloor!;
            spent += (mesh.PieceCount + floor.PieceCount);
            if (!AnyPiece(mesh: mesh, tables: tables, test: static (region, piece) => region.RefusesMesh(mesh: piece)) || AnyPiece(mesh: floor, tables: tables, test: static (region, piece) => !region.MeshStands(mesh: piece))) { continue; }
            m_evictions.Add(item: group);
        }
        m_evictAt = at;
    }
    // Puts each collected group's floor in its place: a group planned at its coarsest tier, drawing the floor the group
    // kept where that floor was baked from the geometry the plan reads, and otherwise baking it as a coarser replacement
    // while the refused tier waits out of the frame. The floor takes its detail back only through the budget
    // (Group.Evicted). Under the gate, on the frame's thread.
    private void Evict(SdfFrame frame) {
        if (m_evictions.Count == 0) { return; }
        foreach (var group in m_evictions) {
            // A group's place is the list's record of it, which a restart since the collection may have moved.
            var index = group.Index;

            if (!GroupList.Holds(group: group) || group.Retired || (group.Replaces is not null) || group.Ahead ||
                (group.KeptFloor is null) || (group.Mesh is not { } detail)) { continue; }

            var plans = new List<Group> { group };

            _ = SdfMeshBakeGroup.Refresh(
                create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
                farDistance: frame.PlanDistance,
                groups: plans,
                program: frame.Program,
                sampled: m_sampled,
                stale: static _ => true,
                tier: _ => group.KeptFloorTier,
                transforms: frame.DynamicTransforms
            );

            var floor = plans[0];

            if (ReferenceEquals(objA: floor, objB: group)) { continue; }

            var bytes = SdfMeshRegion.PlacedBytesOf(mesh: detail);
            if (m_observedTables is { } tables && UnusedDetail(group, tables)) {
                group.DetailHistory.Reclaim(bytes, tables.SelectionSerial, tables.Grant.Demand.CameraRevision);
                m_speculativeEvictions++;
            }

            floor.Evicted = true;
            floor.DeclinedTier = TierDecline.Evicted;
            floor.DemandedTier = group.DemandedTier;
            floor.DemandPixel = group.DemandPixel;
            floor.RetierDeltaBytes = -bytes;
            // A disk shortfall leaves the cache owning the entire host payload. Drop that claim
            // only after the replacement has acquired the floor. Draw and transfer leases still
            // protect readers of the old surface until submission and retirement.
            var unstored = detail.UnstoredBytes;
            if (StartReplacement(group: floor, index: index, old: group) != TierStart.None && unstored > 0) {
                Library.YieldUnstored(group.Sealed, group.Identity);
                m_unstoredEvicted += unstored;
            }
        }
        m_evictions.Clear();
    }
    // What the trace judge said of a kept floor (Group.FloorVerdict): its state, written by the judgement's job, and
    // whether the floor is declined as the frames see it, which only JudgeFloors sets, under the gate on the frame's
    // thread, when the bake's channel hands it the judgement (DrainJobs) and touches the groups for
    // it in the same step. Group.Trace, which the dresser's looks carry (FrameAccess.TraceOf), reads Declined alone, so a
    // verdict the judge gives mid-frame changes no look until a frame that touches the groups reading it: a look read
    // twice in one frame (a dress and its row checks) reads one trace.
    private sealed class TraceVerdict {
        public const int Unjudged = 0;
        public const int Judging = 1;
        public const int Admitted = 2;
        public const int Refused = 3;

        private int m_state;

        public int State { get => Volatile.Read(location: ref m_state); set => Volatile.Write(location: ref m_state, value: value); }
        public bool Declined { get; set; }
        public float DisplayReach { get; set; }
        public int FinerTier { get; set; }
        public bool TestsLighting { get; set; }
        public bool TraceOnly { get; init; }
        public bool Accepted { get; set; }
        // The worker publishes through the result channel. Only the frame
        // thread changes the visibility of a floor already held by a dress.
        public bool Covers { get; set; }
        public bool Drawable { get; set; }
        public int DisplayLimit { get; set; } = SdfMeshTier.Last;
    }

    // The judgement queued last, which the next runs after, so the judge takes one floor after another and its work never
    // takes more than a worker; and the verdicts given. Written on the frame's thread under the gate (JudgeFloors).
    private FloorJudgement? m_lastJudgement;
    private long m_admittedFloors;
    private long m_promotedFloors;
    private long m_declinedFloors;
    // The verdicts the library or its store already held, which cost no judging.
    private long m_keptVerdicts;

    // The groups that may newly owe the judge a verdict (Group.OwesVerdict), which JudgeFloors reads in place of every
    // group. Invariant: a group whose kept floor, done state or product changes is queued here, by Judgeable, which
    // Group.KeepFloorOf, Group.Done and Group.Mesh, the setters of what OwesVerdict reads, call; a group queued is read
    // once and queued again by the next such change. A verdict a failed judge returned to unjudged is not queued again.
    private readonly System.Collections.Concurrent.ConcurrentQueue<Group> m_judgeable = new();

    private void Judgeable(Group group) {
        if ((group.KeptFloor is not null || group.ProbeCandidate is not null) && group.TryQueueJudging()) { m_judgeable.Enqueue(item: group); }
    }
    // Takes what the bake's jobs settled since the frame before (DrainJobs), marking every floor changed when a judgement
    // among them declined one, so the dresser hands its draws the drawn mesh to trace in its place (FrameAccess.TraceOf);
    // then queues a judgement of each queued group whose kept floor owes the trace judge a verdict (Group.OwesVerdict),
    // each run after the one queued before it. Under the gate, on the frame's thread.
    private void JudgeFloors() {
        if (DrainJobs()) {
            ReviewTraceTiers();
            TouchAll();
        }

        while (m_judgeable.TryDequeue(result: out var group)) {
            group.ClearJudging();
            if (group.Retired) { continue; }
            JudgeTrace(group);
            QueueTrace(group);
            if (!group.OwesVerdict) { continue; }
            var verdict = group.FloorVerdict!;
            verdict.State = TraceVerdict.Judging;
            verdict.FinerTier = group.Tier;
            // At the nearest distance at which this rung is drawable its cell
            // spans half a display pixel. The draw tolerates twice that error.
            verdict.DisplayReach = 2f * SdfMeshTier.Cell(group.KeptFloorTier);
            verdict.TestsLighting = !group.Glass && !group.Dynamic && !Emits(group);
            // The pair's verdict is the library's to keep where both meshes are named by a geometry under one bake
            // identity: the floor's, which a floor carried across a replan no longer has, and the group's own.
            (UInt128 Bake, SdfMeshGeometry Floor, SdfMeshGeometry Finer)? key = (((group.FloorGeometry is { } floorGeometry) && (group.Identity == Identity.Value))
                ? (Identity.Value, floorGeometry, group.Sealed)
                : null);

            QueueJudgement(finer: group.JudgedAgainst!.Acquire(), floor: group.CurrentFloor!.Acquire(), key: key, verdict: verdict);
        }
    }
    // Queues the judgement of one floor against the finer product it is held to, both claimed until judged, as a job of
    // the judge's owner that runs after the one queued before it. Its own method, so a frame that queues none allocates no
    // closure.
    private void QueueJudgement(SdfMesh floor, SdfMesh finer, TraceVerdict verdict, (UInt128 Bake, SdfMeshGeometry Floor, SdfMeshGeometry Finer)? key) {
        var judgement = new FloorJudgement(judging: new FloorJudging(bake: this, finer: finer, floor: floor, key: key, verdict: verdict), verdict: verdict);
        var after = m_lastJudgement;

        m_lastJudgement = judgement;
        SubmitJob(admission: default, after: after, job: judgement, judge: true);
    }

    // One floor's judgement, on a worker, as resumable work run across its job's units: a pair the library or its store
    // holds a verdict on is not judged again (SdfMeshLibrary.TraceVerdict), since the verdict is a function of the two
    // meshes and the judge, so one run's judging serves every residency and every later run; any other pair is checked by
    // the trace judge from its resume points (SdfMeshTraceJudge.Judging), and its verdict kept. Both meshes stay claimed
    // until the judgement ends, or until the pool discards it (Dispose), which leaves the floor unjudged and traced.
    private sealed class FloorJudging(SdfMeshPathBake bake, SdfMesh floor, SdfMesh finer, TraceVerdict verdict, (UInt128 Bake, SdfMeshGeometry Floor, SdfMeshGeometry Finer)? key) : Puck.Abstractions.Jobs.IResumableWork, IDisposable {
        private SdfMeshTraceJudge.Judging? m_check;
        private bool? m_coverage;
        private bool m_ended;

        public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
            if (m_ended) { return true; }
            try {
                m_coverage ??= Check(verdict.DisplayReach, budget);
                if (m_coverage is not { } covers) { return false; }
                verdict.Covers = covers;
                if (verdict.TestsLighting && verdict.DisplayReach != SdfMeshTraceJudge.Tolerance) {
                    if (Check(SdfMeshTraceJudge.Tolerance, budget) is not { } admitted) { return false; }
                    End(admitted);
                } else {
                    End(covers);
                }
            } catch (Exception exception) {
                // A floor the judge cannot read stays unjudged and traced; the failure is reported, never thrown at a frame.
                verdict.State = verdict.TraceOnly ? TraceVerdict.Refused : TraceVerdict.Unjudged;
                Finish();
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[sdf.mesh-bake] trace judge failed: {exception}");
            }
            return true;
        }
        private bool? Check(float reach, Puck.Abstractions.Jobs.WorkBudget budget) {
            if (m_check is null) {
                if (key is { } known && bake.Library?.TraceVerdict(known.Bake, known.Floor, known.Finer, reach) is { } kept) {
                    if (reach == SdfMeshTraceJudge.Tolerance && verdict.TestsLighting) {
                        Interlocked.Increment(ref bake.m_keptVerdicts);
                    }
                    return kept;
                }
                m_check = new SdfMeshTraceJudge.Judging(floor, finer) { Reach = reach };
            }
            if (!m_check.Advance(budget)) { return null; }
            var admitted = m_check.Admitted;
            m_check.Dispose();
            m_check = null;
            if (key is { } judged) { bake.Library?.KeepTraceVerdict(judged.Bake, judged.Floor, judged.Finer, reach, admitted); }
            return admitted;
        }

        // Lets go of a floor the pool discarded before it was judged: it stays unjudged and traced.
        public void Dispose() {
            if (m_ended) { return; }
            verdict.State = TraceVerdict.Unjudged;
            Finish();
        }

        private void End(bool admitted) {
            verdict.State = (admitted ? TraceVerdict.Admitted : TraceVerdict.Refused);
            if (verdict.TraceOnly) {
                if (admitted) { Interlocked.Increment(ref bake.m_traceAdmitted); }
                else { Interlocked.Increment(ref bake.m_traceDeclined); }
            } else if (verdict.TestsLighting) {
                if (admitted) { Interlocked.Increment(ref bake.m_admittedFloors); }
                else { Interlocked.Increment(ref bake.m_declinedFloors); }
            }
            Finish();
        }
        private void Finish() {
            m_ended = true;
            m_check?.Dispose();
            m_check = null;
            floor.Release();
            finer.Release();
        }
    }

    // One floor's judgement on the pool (QueueJudgement): its bake's resumable judging, run as far as each unit's bound
    // allows, and the verdict whose refusal the bake's channel hands the frame (DrainJobs).
    [CodeIdentityBoundary]
    private sealed class FloorJudgement(FloorJudging judging, TraceVerdict verdict) : BakeJob(kind: BakeJob.Kind.Judge) {
        public TraceVerdict Verdict { get; } = verdict;

        protected override JobStep Run(JobUnit unit) => (judging.Advance(budget: unit.Budget) ? JobStep.Done : JobStep.Continue);
        protected override void Drop() => judging.Dispose();
    }
    // Whether a test holds of any piece of a mesh. A static test and its tables as an argument allocate no delegate or
    // closure per call, which a frame makes for every group it holds.
    private static bool AnyPiece(SdfMesh mesh, SdfWorldTables tables, Func<SdfWorldTables, SdfMesh, bool> test) {
        for (var piece = 0; (piece < mesh.PieceCount); piece++) { if (test(arg1: tables, arg2: mesh.Piece(index: piece))) { return true; } }
        return false;
    }

    // The classes a floor's bytes are reported by, in the order a group is classed.
    private enum FloorClass { Glass, Lettering, Skinned, Dynamic, Chunked, Static }

    private static FloorClass ClassOf(Group group, SdfMesh floor) =>
        (group.Glass ? FloorClass.Glass
            : (group.Geometry.ContainsGlyph ? FloorClass.Lettering
                : ((!floor.VertexMembers.IsEmpty) ? FloorClass.Skinned
                    : (group.Dynamic ? FloorClass.Dynamic
                        : ((floor.Chunks.Count > 0) ? FloorClass.Chunked : FloorClass.Static)))));

    /// <summary>Describes the residency's floors: the groups drawing their floor, and of those the ones whose demand
    /// asks a finer tier (floors on screen past their demand, with the worst one's cell in display pixels), still
    /// bringing it, whose floor meshed nothing or failed, drawing a finer tier with a floor a coarser view can draw and
    /// with none; the floors planned on arrival that still
    /// owe their demanded tier and the first details landed; the evictions to a floor and the bytes they let go; the
    /// groups in reach that drew no standing mesh at the latest frame and the frames that had any; and the floors' bytes
    /// in the mesh region by class (glass, lettering, skinned, dynamic, chunked, static), each floor once, logical words
    /// rather than the region's blocks; and the static groups whose placements the irradiance volume traces at their floor
    /// and at their drawn mesh, the floors the trace judge admitted and declined, and those it still owes.</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribeFloors() {
        m_measure.JoinMeasure();
        using (EnterGate(site: BakeGate.Read)) {
            int shown = 0, owed = 0, pending = 0, empty = 0, refused = 0, failed = 0, kept = 0, none = 0;
            int notReady = 0, bakeFailed = 0, evicted = 0;
            var owedError = 0f;
            Span<long> bytes = stackalloc long[6];
            Span<int> floors = stackalloc int[6];
            var counted = new HashSet<SdfMesh>(comparer: ReferenceEqualityComparer.Instance);

            foreach (var group in m_groups) {
                if (group.Retired) { continue; }

                var atFloor = group.AtFloor;

                if (group.Shown is not null) {
                    var showing = (group.Replaces ?? group);

                    if (showing.AtDisplayFloor) {
                        shown++;
                        // A floor a view reads whose demand asks a finer tier: facets on screen, whatever the tier
                        // decisions owe.
                        if (float.IsFinite(f: group.DemandPixel) && (group.DemandPixel > 0f) && (DemandedTierOf(group: group, pixel: group.DemandPixel) < showing.Tier)) {
                            owed++;
                            owedError = MathF.Max(x: owedError, y: (SdfMeshTier.Cell(tier: showing.Tier) / group.DemandPixel));
                        }
                    } else if (group.DrawableFloor is not null) {
                        kept++;
                    } else {
                        none++;
                    }
                } else if (atFloor) {
                    switch (group.CpuOutcome) {
                        case SdfProductOutcome.Pending: pending++; break;
                        case SdfProductOutcome.Failed: failed++; break;
                        case SdfProductOutcome.ShapeRefused: refused++; break;
                        case SdfProductOutcome.Empty: empty++; break;
                    }
                }
                // Count groups before de-duplicating the storage they share. An
                // intentionally empty field owes no surface.
                if (group.Floor is not { } floor) {
                    if ((atFloor ? group.CpuOutcome : group.FloorOutcome) is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused) { bakeFailed++; }
                    else if (group.CpuOutcome != SdfProductOutcome.Empty) { notReady++; }
                    continue;
                }
                if (m_observedTables is not { } tables) { notReady++; }
                else {
                    switch (PlacementOf(tables, floor)) {
                        case AheadState.Landing: notReady++; break;
                        case AheadState.Refused: evicted++; break;
                    }
                }
                if (!counted.Add(item: floor)) { continue; }

                var kind = ((int)ClassOf(floor: floor, group: group));

                bytes[kind] += SdfMeshRegion.PlacedBytesOf(mesh: floor);
                floors[kind]++;
            }

            var line = new StringBuilder();

            int traced = 0, drawn = 0, judging, alternatives = 0, tracePending = 0, traceRefused = 0;
            var traceBytes = 0L;
            counted.Clear();

            foreach (var group in m_groups) {
                if (group.Retired || group.Dynamic || group.Glass || (group.Shown is null)) { continue; }
                if (group.TraceQueued || group.FillingTrace || group.ProbeCandidate is { Verdict.Accepted: false }) { tracePending++; }
                if (TraceOf(group: group) is null) { drawn++; }
                else if (group.ProbeTrace is { } probe) {
                    if (m_observedTables is { } tables && PlacementOf(tables, probe.Mesh) is var state && state != AheadState.Stands) {
                        if (state == AheadState.Refused) { traceRefused++; } else { tracePending++; }
                        drawn++;
                        continue;
                    }
                    alternatives++;
                    if (counted.Add(probe.Mesh)) { traceBytes += SdfMeshRegion.PlacedBytesOf(probe.Mesh); }
                } else { traced++; }
            }
            judging = (Volatile.Read(location: ref m_judgeOwner)?.Unsettled ?? 0);
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $"floor-shown={shown} floor-not-ready={notReady} floor-bake-failed={bakeFailed} floor-evicted={evicted} floor-promoted={Interlocked.Read(ref m_promotedFloors)} floor-owed={owed} floor-owed-error={owedError:0.00}px floor-pending={pending} floor-empty={empty} floor-refused={refused} floor-failed={failed} floor-kept={kept} floorless={none} first-details-owed={m_firstDetailsOwed} floors-raised={m_floorsRaised} evicted={m_evicted} evicted-bytes={m_evictedBytes}B evicted-unstored={m_unstoredEvicted}B floor-missing={m_waitingFloors} haze-frames={m_hazeFrames} holes={m_holes} hole-frames={m_holeFrames}");
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" trace-floor={traced} trace-drawn={drawn} trace-admitted={Interlocked.Read(location: ref m_admittedFloors)} trace-declined={Interlocked.Read(location: ref m_declinedFloors)} trace-kept={Interlocked.Read(location: ref m_keptVerdicts)} trace-judging={judging}");
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" trace-tier-b={alternatives} trace-tier-b-pending={tracePending} trace-tier-b-refused={traceRefused} trace-tier-b-bytes={traceBytes}B trace-tier-b-admitted={Interlocked.Read(ref m_traceAdmitted)} trace-tier-b-declined={Interlocked.Read(ref m_traceDeclined)} trace-tier-b-unavailable={m_traceUnavailable}");
            for (var kind = 0; (kind < bytes.Length); kind++) {
                var name = ((FloorClass)kind).ToString().ToLowerInvariant();

                _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" floor-bytes.{name}={bytes[kind]}B/{floors[kind]}");
            }

            return line.ToString();
        }
    }
}
