using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Maths;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;
using BakeStage = Puck.SdfVm.SdfMeshBakeReport.Stage;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    /// <summary>Gets the demand points the bake measures its groups by: the residency's, which it observes from each frame
    /// before dressing it. A bake no residency observes for has none, and keeps its plan's order.</summary>
    public SdfMeshDemand Demand { get; init; } = new();

    /// <summary>Gets or sets what the done line reports of the dispatches that answered the bake (the residency's
    /// background GPU work, <see cref="SdfGpuWork.Describe"/>), or <see langword="null"/> for nothing. It only reports:
    /// no mesh depends on it.</summary>
    public Func<string>? DispatchReport { get; set; }
    /// <summary>Gets or sets what the bake calls, on a worker, when work of its pool has finished since its last take, so
    /// a lattice may wait to be taken: the residency's background GPU work's wake (<see cref="SdfGpuWork.Wake"/>), which
    /// takes it then rather than at the next frame. Called at most once between two takes; <see langword="null"/> for
    /// nothing, and a lattice is then taken at the next pump.</summary>
    public Action? Offered { get; set; }

    // Whether work of the bake finished since its last take: set by a worker, which then calls Offered, and cleared by
    // the take.
    private int m_offered;

    private void Offer() {
        if (Interlocked.Exchange(location1: ref m_offered, value: 1) == 0) { Offered?.Invoke(); }
    }

    // When the latest bake that baked or loaded a group started (a Stopwatch timestamp; zero before one).
    private long m_bakeStarted;
    // When the residency's first such bake started, which no restart, resample or promotion moves: what the near groups'
    // landing is read from, since a group that landed before the latest bake began would read as landing at its start.
    private long m_firstBakeStarted;
    // The groups the latest bake began as bakes, its start line's and every joining restart's (SdfMeshBakeReport.Grow).
    private int m_bakingBegun;
    // The store loads the latest bake queued and finished, and when its first began and last ended.
    private int m_loadsQueued;
    private int m_loadsDone;
    private long m_loadFirst;
    private long m_loadLast;
    // How long the latest plan made on a build's thread, and the latest restart on the frame's, took.
    private double m_planMilliseconds;
    private double m_restartMilliseconds;
    // Whether the frame thread has seen every group resident since the groups or a mesh last changed.
    private bool m_allResident;
    private SdfWorldTables? m_observedTables;

    // A parked presentation has no pump to complete a lattice. Keeping an admission open
    // here can exhaust the host account and prevent another residency from restoring.
    // Keep completed groups and the last complete draw of any unfinished replacement.
    // A retired group's workers and outstanding GPU tickets own its storage until they
    // finish. The first frame after a wake replans the missing places.
    internal void ParkWorkspace() {
        JoinDemandMeasure();
        using (EnterGate(site: BakeGate.Observe)) {
            if (HasSharedDemand) { return; }
            var interrupted = false;
            for (var index = m_groups.Count - 1; index >= 0; index--) {
                var group = m_groups[index];
                if (group.Done) { continue; }
                interrupted = true;
                if (group.Replaces is { Done: true } previous) {
                    GiveBack(group, previous, index);
                    continue;
                }
                DropSuccessor(group);
                CountHoles(group, listed: false);
                _ = m_groups.RemoveAt(index);
                m_retiredGroups.Add(group);
                group.Retired = true;
            }
            if (!interrupted) { return; }
            Volatile.Write(ref m_unattended, true);
            m_reloads.Clear();
            DropWaitingStages();
            foreach (var (_, _, room, _) in m_parked) { room.Dispose(); }
            m_parked.Clear();
            if (m_detail is { } grant) { Volatile.Write(ref grant.HostCopyRequest, 0L); }
            m_doneThrough = m_stillThrough = 0;
        }
    }

    // A landing time belongs to one device. CPU products can outlive its tables.
    private void ResetPlacements(SdfWorldTables? tables) {
        if (m_detail is { } grant) { Volatile.Write(ref grant.HostCopyRequest, 0L); }
        m_observedTables = tables;
        m_allResident = false;
        m_regionNamedBytes = 0;
        m_pricedSelection = default;
        m_speculativeBytes = 0;
        m_regionRefused = 0;
        m_refusedAhead = 0;
        m_evictions.Clear();
        foreach (var group in m_groups) { group.ResidentAt = 0; }
    }

    // The cut can be shown once its first complete set of draws stands.
    // An optional finer replacement does not hold a view with a usable floor.
    internal bool MissingVisibleMeshes => m_waitingFloors > 0 || Volatile.Read(ref m_unshown) > 0;

    internal void ForgetTables(SdfWorldTables tables) {
        using (EnterGate(site: BakeGate.Observe)) {
            if (ReferenceEquals(m_aheadTables, tables)) { m_aheadTables = null; }
            if (ReferenceEquals(m_observedTables, tables)) {
                tables.Grant.Selector.ForgetDemand(tables.Grant);
                ResetPlacements(null);
            }
        }
    }
    // The listed groups that have landed and whose mesh has not yet stood in the mesh region, which ObserveResidency walks
    // in place of the whole list: a group joins through Group.AwaitResidency, queued by whichever thread changed it and
    // taken into the set under the gate, and leaves once it stands, is unlisted or is drawn again. The invariant, that
    // every listed done group with no ResidentAt is here or queued, rests on that one door; the groups that have not
    // landed are the take's (m_tally) and the hole count's (m_unshown).
    private readonly System.Collections.Concurrent.ConcurrentQueue<Group> m_landed = new();
    private readonly List<Group> m_unresident = [];
    // The counts of the groups still baking that each take reads.
    private readonly GroupTally m_tally = new();
    // The groups still baking that have nothing to draw, are demanded past a pixel and are not retired, as the latest
    // Prioritize measured them. ObserveResidency also checks meshes with transfers outstanding.
    private int m_unshown;

    // What the bake counts for its done line, and what that line says (SdfMeshBakeReport, outside the bake's code identity):
    // the stage ticks, the samples of each kind, the takes made while a group still owed a lattice and what ended each
    // take's batch, the groups waiting on a dispatch, in flight and on the workers, and the frame thread's waits on the
    // bake's gate, which show another of the threads that take it (the demand measure's lane, the pack lane, a verb)
    // holding it as frame time; no pool worker takes it (ApplyPublications).
    private readonly SdfMeshBakeReport.Accounts m_accounts = new();
    // How deep the thread holding the gate has entered it (the gate is reentrant). Read and written only under the gate.
    private int m_gateDepth;

    // Takes the gate on the frame thread, counting the wait.
    private GateScope EnterFrameGate(SdfMeshBakeReport.Gate site) {
        var scope = EnterGate(site: site);

        m_accounts.FrameGateWaited(waited: scope.Waited);

        return scope;
    }
    // Takes the gate, timing the wait for it and the hold, which the done line reports by site. The one door to m_gate:
    // a section that publishes a group's step names where it holds the gate.
    private GateScope EnterGate(SdfMeshBakeReport.Gate site) {
        var asked = Stopwatch.GetTimestamp();

        m_gate.Enter();

        var waited = (Stopwatch.GetTimestamp() - asked);

        if ((waited >= LongGateWait) && (m_gateDepth == 0)) { NoteGateWait(asked: asked, site: site, waited: waited); }
        return new GateScope(owner: this, site: site, waited: waited);
    }
    // Takes the gate on the frame thread only when no other thread holds it, never waiting: false leaves the caller's
    // work for a later frame. A refused entry is owed back: the holder that releases the gate next offers the bake's work
    // again (Offered, m_deferredEntry), so a take the frame deferred is asked for again however the pump is woken.
    private bool TryEnterFrameGate(SdfMeshBakeReport.Gate site, out GateScope scope) {
        if (!m_gate.TryEnter()) {
            Volatile.Write(location: ref m_deferredEntry, value: 1);
            // The holder may have released between the refusal and the mark, and then owes nothing: the mark is taken
            // back here when the gate is free again, and the caller defers to the next pump all the same.
            if (m_gate.TryEnter()) {
                scope = new GateScope(owner: this, site: site, waited: 0L);
                return true;
            }
            m_accounts.FrameGateDeferred();
            scope = default;
            return false;
        }
        scope = new GateScope(owner: this, site: site, waited: 0L);
        return true;
    }
    // Whether a frame-thread entry found the gate held since its last release (TryEnterFrameGate), so the release owes the
    // bake's work an offer.
    private int m_deferredEntry;

    // Takes the gate for a frame's step that a later frame may do in its place (ObserveResidency, ExchangeAhead): at once
    // when no other thread holds it; otherwise false, deferring the step, unless the step has been deferred MostDeferred
    // frames in a row, when it waits for the gate. So the frame waits behind another thread's hold (the demand measure's
    // lane, the pack lane, a verb) at most one frame in MostDeferred + 1 for each such step, and the step is never put
    // off for good.
    private bool EnterGateOrDefer(SdfMeshBakeReport.Gate site, ref int deferred, out GateScope scope) {
        if (TryEnterGateNow(scope: out scope, site: site)) {
            deferred = 0;
            return true;
        }
        if (deferred < MostDeferred) {
            deferred++;
            m_accounts.FrameGateDeferred();
            return false;
        }
        deferred = 0;
        scope = EnterGate(site: site);
        return true;
    }
    // The frames in a row a frame's step may defer for a held gate (EnterGateOrDefer).
    private const int MostDeferred = 3;
    // The frames in a row ObserveResidency and ExchangeAhead have deferred. Read and written on the thread that runs the
    // step, one at a time.
    private int m_observeDeferred;
    private int m_exchangeDeferred;

    // The outermost holds of the gate most lately released, each with the site it ended at, its thread and its span.
    // A hold writes its own as it leaves and an entry that waited reads them as it enters, both under the gate, so a
    // long wait names the holds it stood behind.
    private readonly (SdfMeshBakeReport.Gate Site, string Thread, long Began, long Ended)[] m_gateHolds = new (SdfMeshBakeReport.Gate, string, long, long)[8];
    private int m_gateHoldNext;
    private long m_gateHeldSince;
    private static readonly long LongGateWait = (Stopwatch.Frequency / 100L);

    private void NoteGateWait(SdfMeshBakeReport.Gate site, long asked, long waited) {
        var line = new System.Text.StringBuilder(value: string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"[sdf.bake] long gate wait {Stopwatch.GetElapsedTime(startingTimestamp: 0L, endingTimestamp: waited).TotalMilliseconds:0.0}ms at={site} on={(Thread.CurrentThread.Name ?? "unnamed")} behind"));

        for (var back = 1; (back <= m_gateHolds.Length); back++) {
            var hold = m_gateHolds[(((m_gateHoldNext - back) % m_gateHolds.Length) + m_gateHolds.Length) % m_gateHolds.Length];

            if ((hold.Thread is null) || (hold.Ended < asked)) { break; }
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" {hold.Site}/{hold.Thread}/{Stopwatch.GetElapsedTime(startingTimestamp: hold.Began, endingTimestamp: hold.Ended).TotalMilliseconds:0.0}");
        }
        Puck.Abstractions.EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: line.ToString());
    }

    // A hold of the bake's gate, which counts its wait and hold into the bake's accounts as it leaves the gate.
    internal ref struct GateScope {
        private readonly SdfMeshPathBake m_owner;

        private SdfMeshBakeReport.Gate m_site;
        private long m_entered;
        private long m_nested;

        // Holds the gate its caller has entered. The outermost entry first applies what the workers published since the
        // gate was last held (ApplyPublications), so the hold reads the bake as they left it.
        public GateScope(SdfMeshPathBake owner, SdfMeshBakeReport.Gate site, long waited) {
            m_owner = owner;
            m_site = site;
            m_entered = Stopwatch.GetTimestamp();
            m_nested = owner.m_accounts.GateNestedTicks;
            Waited = waited;
            SdfMeshBakeReport.GateEntered();
            if (owner.m_gateDepth++ == 0) {
                owner.m_gateHeldSince = m_entered;
                owner.ApplyPublications();
            }
        }

        // The Stopwatch ticks the entry waited for the gate.
        public long Waited { get; private set; }

        // Counts the hold so far under its site and the rest under another, still holding the gate: one entry that does
        // several things in turn reads each apart.
        public void Continue(SdfMeshBakeReport.Gate site) {
            var now = Stopwatch.GetTimestamp();

            m_owner.m_accounts.GateHeld(held: HeldAt(now: now), site: m_site, waited: Waited);
            (m_site, m_entered, m_nested, Waited) = (site, now, m_owner.m_accounts.GateNestedTicks, 0L);
        }
        public void Dispose() {
            m_owner.m_accounts.GateHeld(held: HeldAt(now: Stopwatch.GetTimestamp()), site: m_site, waited: Waited);
            // Only the outermost hold applies what the workers published meanwhile and settles: a nested entry (a property
            // read inside a restart) leaves while the section that holds the gate may still be rebuilding the group list.
            if (m_owner.m_gateDepth == 1) { m_owner.ApplyPublications(); }
            if (--m_owner.m_gateDepth == 0) { m_owner.SettleCompletion(); }
            m_owner.PublishOwing();
            if (m_owner.m_gateDepth == 0) {
                m_owner.m_gateHolds[m_owner.m_gateHoldNext] = (m_site, (Thread.CurrentThread.Name ?? "unnamed"), m_owner.m_gateHeldSince, Stopwatch.GetTimestamp());
                m_owner.m_gateHoldNext = ((m_owner.m_gateHoldNext + 1) % m_owner.m_gateHolds.Length);
            }

            var outermost = (m_owner.m_gateDepth == 0);

            m_owner.m_gate.Exit();
            SdfMeshBakeReport.GateLeft();
            // A parked or retired bake has no next frame to drain a late publication.
            if (outermost && Volatile.Read(location: ref m_owner.m_unattended) && !m_owner.m_publications.IsEmpty) { m_owner.ApplyUnattended(); }
            // A frame-thread entry this hold refused is owed its offer, made outside the gate as every offer is.
            if (outermost && (Interlocked.Exchange(location1: ref m_owner.m_deferredEntry, value: 0) != 0)) { m_owner.Offered?.Invoke(); }
        }
        // The ticks held by `now`, less the sections counted under a site of their own meanwhile (a new bake's accounts
        // start at none, which leaves nothing to take out).
        private readonly long HeldAt(long now) => Math.Max(val1: 0L, val2: ((now - m_entered) - Math.Max(val1: 0L, val2: (m_owner.m_accounts.GateNestedTicks - m_nested))));
    }
    // Adds a stage that began on this thread to its account; the report names a stage that held one group's worker for
    // seconds, so the bake's long poles can be found, and the stage whose group held most past its slot, so an
    // estimate's error is found at the stage that made it (a group's stages run one at a time, so the most its owner held
    // past its slot since its last stage ended is this stage's).
    // A stage that took its group's span itself (the contour, which measures its own peak) passes what it held past its slot.
    private long Account(BakeStage stage, SdfMeshBakeReport.StageStart since, Group? group = null, SdfMeshBakeReport.Detail detail = default, long? overrun = null) {
        var ticks = m_accounts.Add(since: since, stage: stage);

        if (group is not null) {
            SdfMeshBakeReport.Slow(detail: detail, dynamic: group.Dynamic, instances: group.Instances, residency: Residency, selector: group.Selector, stage: stage, ticks: ticks);
            m_accounts.Overran(bytes: (overrun ?? group.Memory.TakeSpanPeaks().PastReservation), selector: group.Selector, stage: stage);
        }
        return ticks;
    }
    // The measure of every group still baking by its demand box, spread over SdfMeshTier.MeasureFrames frames
    // (Prioritize), and the epoch the groups' recorded holes are counted in (CountHoles).
    private GroupSweep m_prioritySweep;
    private int m_holeEpoch;

    // Measures a frame's share of the groups still owing a mesh by their demand boxes at the demand points, from the
    // group the last frame's share ended at, and every group when `whole`: a restart ranks the groups it plans before
    // its first take. With no demand point the priorities stand as they were and the plan's order decides. A priority
    // only orders work, never changes a mesh, so one up to a sweep old, or one a worker reads mid-measure, orders no mesh
    // differently. A frame's share runs on the measure's lane (DemandMeasure) and a restart's whole measure on the frame's
    // thread, both with the gate open: only PrepareFrame, which joins the lane first, replaces the group list and
    // the copy index (Restart, Revisit, IndexCopies). Also marks each group in view (Group.InView: SdfMeshDemand.Sees,
    // which takes every box with no demand point) and keeps the count of the groups that owe the frame (OwesFrame), which
    // the bake's owed takes read (OwedGroups), and of those still bringing a first mesh (m_unshown), by the visits.
    private void Prioritize(bool whole = false) {
        // With every group done there is nothing to order: the done cursor makes this check constant once the bake ends.
        // The frame's share runs on the measure's lane while the frame dresses under the gate, and the next frame joins
        // the measure before it prepares: a share that waited for the gate here would have that frame wait for its own
        // dress. So a share finding the gate held skips the check and orders the groups as a share that found some not
        // done does, with the gate open; the next share checks again. A restart's whole measure takes the gate.
        var gated = false;
        GateScope scope = default;

        if (whole) {
            scope = EnterGate(site: BakeGate.Prioritize);
            gated = true;
        } else {
            gated = TryEnterGateNow(scope: out scope, site: BakeGate.Prioritize);
        }
        if (gated) {
            try {
                while ((m_doneThrough < m_groups.Count) && m_groups[m_doneThrough].Done) { m_doneThrough++; }
                if (m_doneThrough >= m_groups.Count) {
                    m_holeEpoch++;
                    Volatile.Write(location: ref m_owedGroups, value: 0);
                    Volatile.Write(location: ref m_unshown, value: 0);
                    Volatile.Write(location: ref m_finishedOnce, value: true);
                    EndAwaited();
                    return;
                }
            } finally { scope.Dispose(); }
        }

        var count = m_groups.Count;
        var measured = (Demand.Count > 0);
        var share = (whole ? long.MaxValue : m_prioritySweep.Share);
        var at = (whole ? 0 : m_prioritySweep.Start(count: count));
        var spent = 0L;

        // A whole measure counts the holes again from none: the groups' records are of an epoch that has passed.
        if (whole) {
            m_holeEpoch++;
            Volatile.Write(location: ref m_owedGroups, value: 0);
            Volatile.Write(location: ref m_unshown, value: 0);
        }
        for (var visited = 0; ((visited < count) && (spent < share)); visited++) {
            var boxes = Prioritized(group: m_groups[at], measured: measured);

            spent += boxes;
            at = m_prioritySweep.Visited(at: at, boxes: boxes, count: count);
        }
        if (!whole) { m_prioritySweep.Stop(at: at); }
        // The ranks the sweep moved reorder the stages the pool holds for the bake.
        RerankJobs();
        // The edit's groups owe the views nothing more once the count holds none (it counts every group whatever share
        // of them this sweep measured, Prioritized's CountHoles keeping each one's part) and no first detail is owed.
        if ((Volatile.Read(location: ref m_owedGroups) == 0) && (Volatile.Read(location: ref m_firstDetailsOwed) == 0)) { EndAwaited(); }
    }
    // Ends the awaited share of the bake's owed work: the edit's or reload's groups have landed (Awaited).
    private void EndAwaited() => Volatile.Write(location: ref m_awaiting, value: 0);
    // Measures one group, and returns the boxes it read, at least one. A group baking geometry other groups wait on ranks
    // as the most wanted of them, and is in view where any of them is: this bake's followers, then the waiters of any
    // bake holding the library, each of which publishes its own priority for its leader to read.
    private int Prioritized(Group group, bool measured) {
        var boxes = 1;

        if (!group.Done) {
            // Built aside and published once, so a take reading the group meanwhile sees the last rank or the new one.
            var priority = group.Priority;
            var inView = group.InView;
            var far = NeedsFarProduct(group);

            if (group.HasDemandBox) {
                boxes = Math.Max(val1: 1, val2: (CopiesOf(group: group)?.Count ?? 1));
                inView = MeasureSees(group: group);
                if (measured) { priority = MeasureDemand(group, priority: true); }
            }
            if (group.Followers is { } followers) {
                // By index: the list only grows, and only on this thread, but a worker may hand it over (TakeFollowers).
                for (var at = 0; (at < followers.Count); at++) {
                    var follower = followers[at];

                    if (!follower.Follows(leader: group)) { continue; }
                    priority = MathF.Max(x: priority, y: follower.Priority);
                    inView |= follower.InView;
                    far |= NeedsFarProduct(follower);
                }
            }
            // A template a copy has moved to, which the copy waits on while it still draws the one before (StandIns),
            // bakes ahead of everything else.
            if (AwaitedByStandIn(group: group)) {
                priority = float.MaxValue;
                inView = true;
            }
            // A bake without an eye sees every box in an offline run. A routed scene
            // passes its actual readers to the producer, including a pending sky product.
            inView = !group.Fill && inView && (!LandsAhead || Demand.Count != 0);
            group.FarMinimum = far;
            if (group.Waiter is { } waiter) {
                waiter.Priority = priority;
                waiter.NeedsCoverage = far || (inView && (group.Shown is null || priority == float.MaxValue));
            }
            group.SharedMinimum = false;
            if (group.Share is { HasWaiters: true } share) {
                var demand = Library.MostWanted(share);
                priority = MathF.Max(priority, demand.Priority);
                group.SharedMinimum = demand.Minimum;
            }
            group.Priority = priority;
            group.InView = inView;
        }
        CountHoles(group: group, listed: true);

        return boxes;
    }
    // Moves the counts of the groups that owe the frame and of those still bringing a first mesh to what a group's state
    // is now, or to none for one leaving the list: the group records what it last added in the epoch it was counted in,
    // so a count never holds a contribution that nothing can take back. On the frame's thread.
    private void CountHoles(Group group, bool listed) {
        var before = ((group.HoleEpoch == m_holeEpoch) ? group.HoleBits : 0);
        var now = ((listed && OwesFrame(group: group)) ? 1 : 0) | ((listed && !group.Done && !group.Retired && group.InView && !Dormant(group: group) && group.HasDemandBox && (group.Shown is null) && (group.Priority > 1f)) ? 2 : 0);

        group.HoleBits = now;
        group.HoleEpoch = m_holeEpoch;
        if (now == before) { return; }
        Volatile.Write(location: ref m_owedGroups, value: (m_owedGroups + ((now & 1) - (before & 1))));
        Volatile.Write(location: ref m_unshown, value: (m_unshown + ((now >> 1) - (before >> 1))));
    }
    // The leaders done since Follow last ran that groups follow (Group.Done enqueues them), under the gate.
    private readonly List<Group> m_followable = [];

    // Finishes every group waiting on a group that has finished baking the same geometry (Group.Leader): it takes the
    // mesh the library now holds, renumbered for its own materials, or the leader's empty outcome; one whose mesh the
    // library no longer holds bakes it itself. It visits only the followers of the leaders done since it last ran, which
    // each leader lists as its followers name it. Runs under the gate.
    private void Follow() {
        for (var at = 0; (at < m_followable.Count); at++) {
            var leader = m_followable[at];

            foreach (var group in leader.TakeFollowers()) { FollowDone(group: group, leader: leader); }
        }
        m_followable.Clear();
    }
    // Finishes one follower of a leader that is done, unless it no longer waits on that leader.
    private void FollowDone(Group group, Group leader) {
        if (!group.Follows(leader: leader)) { return; }
        group.Leader = null;
        if (leader.CpuOutcome is SdfProductOutcome.Empty or SdfProductOutcome.ShapeRefused or SdfProductOutcome.Failed) {
            // A leader the host refused room for leaves its followers waiting for the same room, each for its own rung.
            group.Room = leader.Room;
            CompleteDraw(group, leader.CpuOutcome, reason: leader.Outcome);
            if (group.Room.Refused) { AwaitRefusedRoom(group); }
            return;
        }
        // Renumbering the mesh for the follower's materials copies arrays as large as the mesh, so it runs on the
        // workers, outside the gate the frame takes.
        group.Contouring = true;
        ScheduleFollowed(group: group);
    }
    // The closure lives here so that Follow's visit of a follower allocates none unless it schedules.
    private void ScheduleFollowed(Group group, bool form = false) => ScheduleStage(group: group, work: () => TakeLanded(form: form, group: group, share: null));
    // Queues the take of a waiter whose share resolved, on the pool, off the leader's gate; false for a waiter retired since.
    private bool ScheduleJoined(Group group, SdfMeshBakeShare share) => ScheduleStage(group: group, work: () => TakeLanded(group: group, share: share));
    // Takes the mesh another group of the group's geometry landed, renumbered for the group's materials, or the empty
    // result it found: a follower's leader in this bake (no share), or the leader of the share the group waits on. A group
    // whose leader left nothing in the library (it retired or failed, or the library let its mesh go) starts its geometry
    // again (Start), waiting on another group that started it meanwhile or leading it itself. With `form` it takes the
    // latest mesh of the group's form, as the frame's own take found the library to hold it (TakeFor). On the pool.
    private void TakeLanded(Group group, SdfMeshBakeShare? share, bool form = false) {
        // A take that renumbers the leader's mesh copies arrays as large as its triangles: resumable work
        // (SdfMeshLibrary.Taking) run from resume points across the stage's units (Advance).
        var taking = (form
            ? Library.BeginTakeForm(form: group.Form, identity: group.Identity, materials: group.MaterialOrder)
            : Library.BeginTake(geometry: group.Sealed, identity: group.Identity, materials: group.MaterialOrder));

        Advance(dropped: taking.Dispose, work: taking, then: () => {
            var taken = taking.TryTake(mesh: out var mesh);
            var refused = taking.Refused;

            taking.Dispose();
            // A take that renumbers the leader's mesh copies its materials into the library under the account; one it has
            // no room for waits parked rather than baking the geometry again (Park).
            if (refused is not null) {
                Park(bytes: refused.Bytes, group: group, refused: refused, work: () => TakeLanded(form: form, group: group, share: share));
                return;
            }

            Publish(group: group, site: BakeGate.Taken, apply: () => Took(group: group, mesh: mesh, share: share, taken: taken));
        });
    }
    // Under the gate: the group takes what TakeLanded found, or starts its geometry again.
    private void Took(Group group, SdfMeshBakeShare? share, SdfMesh? mesh, bool taken) {
        // A waiter that already took, deserted or retired is no longer this share's to finish.
        if (!GroupList.Holds(group: group) || ((share is not null) && (!ReferenceEquals(objA: group.Joined, objB: share) || group.Done || group.Retired))) { mesh?.Release(); return; }
        group.Contouring = false;
        group.Joined = null;
        group.Waiter = null;
        if (!taken && share?.Outcome is SdfProductOutcome.ShapeRefused or SdfProductOutcome.Failed) {
            // A share whose leader the host refused room for leaves each waiter waiting for the same room.
            group.Room = share.Room;
            CompleteDraw(group, share.Outcome, reason: $"shared bake: {share.Outcome}");
            if (group.Room.Refused) { AwaitRefusedRoom(group); }
            return;
        }
        var empty = (!taken && Library.HoldsEmpty(geometry: group.Sealed, identity: group.Identity));

        if (taken || empty) {
            if (empty) { group.FoundNoSurface(how: ", as another group baked it"); }
            group.Stored = taken;
            CompleteDraw(group, mesh is null ? SdfProductOutcome.Empty : SdfProductOutcome.Ready, mesh);
            if (share is not null) {
                Library.Shares.Count(kind: SdfMeshBakeShare.Landed);
                m_accounts.JoinedLanded++;
                if (taken) {
                    Library.Shares.Add(amount: share.Samples, kind: SdfMeshBakeShare.SamplesSaved);
                    m_accounts.SamplesSaved += share.Samples;
                }
            }
            return;
        }
        if (share is not null) {
            Library.Shares.Count(kind: SdfMeshBakeShare.Abandoned);
            m_accounts.JoinedAbandoned++;
        }
        CountStarted(how: Start(group: group));
    }
    // How a group the library held no mesh of began (Start): a bake, a load from the store, or a wait on another group's
    // bake of its geometry through the library (SdfMeshLibrary.Share).
    private enum Started : byte { Baking, Loading, Joined }

    // A display can ask for a mesh whose ticket another scene currently drives.
    private int m_sharedDemand;
    internal bool HasSharedDemand => Volatile.Read(ref m_sharedDemand) > 0;
    internal void ChangeSharedDemand(int delta) => Interlocked.Add(ref m_sharedDemand, delta);

    // Begins a group the library holds no mesh of: it waits on the bake of its geometry another group of any bake holding
    // the library already runs, or begins that bake itself (Begin) and names it in the library for later groups to wait
    // on. The one door a group starts its geometry by. Under the gate.
    private Started Start(Group group) {
        group.FarMinimum = NeedsFarProduct(group);
        var share = Library.Share(bake: this, geometry: group.Sealed, group: group, identity: group.Identity, landed: out var landed, waiter: out var waiter);

        if (waiter is null) {
            group.Share = share;

            var began = Stopwatch.GetTimestamp();
            var loading = Begin(group: group);

            m_accounts.GateNested(held: (Stopwatch.GetTimestamp() - began), site: BakeGate.Begin);

            return (loading ? Started.Loading : Started.Baking);
        }
        group.Joined = share;
        group.Waiter = waiter;
        waiter.Priority = group.Priority;
        waiter.NeedsCoverage = group.FarMinimum || (group.InView && NeedsCoverage(group));
        Library.Shares.Count(kind: SdfMeshBakeShare.Joined);
        // A share that landed between the group's library miss and its start has no leader to hand it back.
        if (landed) { _ = ScheduleJoined(group: group, share: share); }
        return Started.Joined;
    }
    // Counts a start outside a restart's, resample's or promotion's own counts (PlaceCounts) into the bake's done line.
    private void CountStarted(Started how) {
        if (how == Started.Joined) { m_accounts.Joined++; }
    }

    // A worker reports the failed stage and hands its outcome to the draw decision, published to the gate's holder.
    private void Fail(Group group, Exception exception) {
        ReportFailure(exception: exception, group: group);
        Publish(group: group, site: BakeGate.Fail, apply: () => EndFailed(exception: exception, group: group));
    }
    // A section published under the gate that threw (ApplyPublications): reported, and its group's outcome decided there.
    private void FailUnderGate(Group group, Exception exception) {
        ReportFailure(exception: exception, group: group);
        EndFailed(exception: exception, group: group);
    }
    private void ReportFailure(Group group, Exception exception) =>
        SdfMeshBakeReport.Failed(
            exception: exception,
            geometry: group.Sealed,
            high: group.High,
            lattice: ((group.Final is { } final) ? (final.Lattice, FactorOf(final: final).Split) : null),
            low: group.Low,
            refinements: group.Refinements,
            residency: Residency,
            selector: group.Selector
        );
    // Under the gate: a failed group ends failed, unless it is done or the bake no longer lists it.
    private void EndFailed(Group group, Exception exception) {
        group.Contouring = false;
        group.InFlight = false;
        if (group.Done || !GroupList.Holds(group: group)) { return; }
        CompleteDraw(group, SdfProductOutcome.Failed, reason: $"failed: {exception.GetType().Name}");
    }
    /// <summary>Gets a count that advances each time a pool worker finishes a unit of any bake's job. Read it before
    /// asking the bake what it owes, then pass it to <see cref="WaitForProgress"/>, so a completion between the read and
    /// the wait is never missed.</summary>
    public static long Progress => BakeProgress.Read();

    /// <summary>Sleeps until a pool worker has finished a unit of a bake's job since <paramref name="since"/>, or the
    /// timeout elapses.</summary>
    /// <param name="since">The <see cref="Progress"/> the caller read before it last looked at the bake.</param>
    /// <param name="timeout">The longest time to wait.</param>
    /// <returns><see langword="true"/> when work finished since <paramref name="since"/>; <see langword="false"/> on
    /// timeout.</returns>
    public static bool WaitForProgress(long since, TimeSpan timeout) => BakeProgress.WaitSince(since: since, timeout: timeout);

    /// <summary>Waits for reports already queued by completed bakes. An offline command calls this before
    /// closing its output. A frame never waits for the report writer.</summary>
    public static void FlushReports() => SdfMeshBakeReport.Flush();

    // Whether the bake's residency is letting it go (EndReports, Retire): its groups end from then on because they were
    // let go, so the bake reports no done line (SettleCompletion). Under the gate.
    private bool m_retiring;

    /// <summary>Marks the bake as being let go by its residency, before anything it holds is released: from then on no
    /// group's ending, whatever path ends it, reports the bake done. <see cref="Retire"/> follows once the residency's
    /// device objects go.</summary>
    public void EndReports() {
        using (EnterGate(site: BakeGate.Read)) { m_retiring = true; }
    }
    /// <summary>Retires every group of the bake, for a residency released, without waiting for any of them: the bake's
    /// jobs on the pool are cancelled, each not yet run dropped with what it holds and each running one ending with its
    /// unit, a stage running for a group queues no further stage, an answer arriving for one is dropped, and each group
    /// frees its workspace when its last running job ends.</summary>
    public void Retire() {
        m_measure.Retire();
        using (EnterGate(site: BakeGate.Read)) {
            m_retiring = true;
            Volatile.Write(location: ref m_unattended, value: true);
            foreach (var group in m_groups.Concat(second: m_retiredGroups)) {
                group.Retired = true;
                group.InFlight = false;
            }
            foreach (var (_, _, room, _) in m_parked) { room.Dispose(); }
            m_parked.Clear();
            DropWaitingStages();
            m_drawRetries.Clear();
            m_roomWaits.Clear();
            m_roomArrivals = 0;
            m_reloads.Clear();
            if (m_detail is { } grant) { Volatile.Write(ref grant.HostCopyRequest, 0L); }
            // Pool work still reading the program holds a claim of its own (ClaimProgram).
            Puck.SignedDistance.SdfProgram.Exchange(held: ref m_program, next: null);
            RetireReadback();
        }
        CloseJobs();
    }

    // The residency's display share, which orders the bake's stages against other residencies' and the bake's work line
    // reports. The account decides room in bytes.
    private double m_weight = 1.0;

    /// <summary>Gets or sets the weight of the residency's views on the display, between
    /// <see cref="SdfGpuWorkBudget.LeastWeight"/> and one, set each prepared frame and reported on the bake's work line
    /// (<see cref="DescribeWork"/>). The bake's jobs run under an owner of its own, whose next stage the pool ranks against
    /// every other residency's bake by its rank on the display (<see cref="Puck.Hosting.Jobs.JobPeers"/>): a group in view
    /// in a residency the display shows first, then by its priority times this weight.</summary>
    internal double Weight {
        get => Volatile.Read(location: ref m_weight);
        set => Volatile.Write(location: ref m_weight, value: SdfGpuWorkBudget.WeightOf(share: value));
    }

    // A group's demand box in world space: a dynamic group's carried out of its slot's frame by the slot's transform, as
    // the world-axis box about the turned one.
    private (Vector3 Center, Vector3 Half) WorldBox(Group group) {
        if (!group.Dynamic || (group.Slot >= m_slotPoses.Length)) { return (group.DemandCenter, group.DemandHalf); }
        var box = SdfMeshBox.Carried(center: group.DemandCenter, half: group.DemandHalf, transform: m_slotPoses[group.Slot]);

        return (box.Center, box.AxisHalf);
    }
    private static (Vector3 Center, Vector3 Half) TransformDemandBox(Group group, Matrix4x4 matrix) => TransformBox(center: group.DemandCenter, half: group.DemandHalf, matrix: matrix);
    // The world-axis box about a box carried through a matrix.
    private static (Vector3 Center, Vector3 Half) TransformBox(Vector3 center, Vector3 half, Matrix4x4 matrix) {
        return (Vector3.Transform(matrix: matrix, position: center), VectorFunctions.OrientedHalfExtent(halfExtent: half, matrix: in matrix));
    }
    // A shared geometry is wanted where its actual occurrences stand. Never union distant occurrence boxes:
    // the empty space between them is neither visible demand nor a nearby surface.
    // Whether some view may see a group: one of a shared geometry's occurrences, or its box (SdfMeshDemand.Sees).
    private bool MeasureSees(Group group) {
        if (CopiesOf(group: group) is { } copies) { return CopiesSeen(center: group.DemandCenter, copies: copies, half: group.DemandHalf); }

        var (center, half) = WorldBox(group: group);

        return Demand.Sees(center: center, half: half);
    }
    private float MeasureDemand(Group group, bool priority) {
        if (CopiesOf(group: group) is not { } copies) {
            var (center, half) = WorldBox(group: group);
            return (priority ? Demand.Priority(center: center, half: half) : Demand.DistanceFrom(center: center, half: half, index: 0));
        }
        var result = (priority ? 0f : float.PositiveInfinity);

        for (var at = 0; at < copies.Count; at++) {
            var index = copies[at];
            var (center, half) = TransformDemandBox(group: group, matrix: m_copyPoses[index].Matrix);
            var value = (priority ? Demand.Priority(center: center, half: half) : Demand.DistanceFrom(center: center, half: half, index: 0));

            result = (priority ? MathF.Max(x: result, y: value) : MathF.Min(x: result, y: value));
        }
        return result;
    }

    // Only the presented cameras set the haze limit. A leader may have several distant copies.
    // Keep the demand and the selector's grant intact so the hidden geometry keeps loading.
    private float FloorDistance(Group group) {
        if (CopiesOf(group) is not { } copies) {
            var (center, half) = WorldBox(group);
            return Demand.Display.DistanceTo(center, half);
        }
        var nearest = float.PositiveInfinity;
        for (var at = 0; at < copies.Count; at++) {
            var (center, half) = TransformDemandBox(group, m_copyPoses[copies[at]].Matrix);
            nearest = MathF.Min(nearest, Demand.Display.DistanceTo(center, half));
        }
        return nearest;
    }

    private void SetLandingCoverage(SdfWorldTables tables, int missing, float nearest) {
        m_waitingFloors = missing;
        tables.LandingReach = missing == 0 ? null : float.IsFinite(nearest) ? nearest : 0f;
    }

    internal void ObserveCoverage(float? landingReach, bool withheld) {
        m_holes = 0;
        if (withheld || Demand.Display.RenderedCount == 0 || !MissingVisibleMeshes) { return; }
        if (landingReach is >= 0f && float.IsFinite(landingReach.Value)) { m_hazeFrames++; return; }
        m_holes = Math.Max(m_waitingFloors, Volatile.Read(ref m_unshown));
        m_holeFrames++;
    }

    /// <summary>Stamps, on the frame's thread after the frame's mesh region is staged, each group the bake has finished and
    /// each whose mesh's words the region holds, which <see cref="DescribeResidency"/> times from the bake's start,
    /// reads what the frame's draws ask of the region and the meshes it refuses, which the next frame's tiers are
    /// budgeted by (the region's limit reaches the budget through the grant, <see cref="SdfResidencyGrant.Budget"/>),
    /// names the tables the products that wait ahead of the draws (<see cref="SdfWorldTables.NameMeshesAhead"/>), and
    /// hands the draws to each whose words stand in the region (<see cref="SdfWorldTables.MeshStands"/>).</summary>
    /// <param name="tables">The residency's tables, whose mesh region owes a mesh's words or not
    /// (<see cref="SdfWorldTables.OwesMesh"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="tables"/> is <see langword="null"/>.</exception>
    public void ObserveResidency(SdfWorldTables tables) {
        ArgumentNullException.ThrowIfNull(argument: tables);

        // A mutable local, not a using variable, which reads each part of the hold under its own site (Continue). A gate
        // another thread holds defers the observation to a later frame rather than hold the frame behind it.
        if (!EnterGateOrDefer(site: BakeGate.Observe, deferred: ref m_observeDeferred, scope: out var scope)) {
            if (MissingVisibleMeshes || tables.DrawsAwaitMeshes) { tables.LandingReach = 0f; }
            return;
        }

        try {
            if (!ReferenceEquals(m_observedTables, tables)) {
                ResetPlacements(tables);
            }
            // The grant is the tables', read once: its budget and bias are the selector's from then on (Retier).
            if (!ReferenceEquals(objA: m_detail, objB: tables.Grant)) {
                m_detail = tables.Grant;
                Volatile.Write(location: ref m_bias, value: m_detail.Bias);
            }
            // The region's account is read every frame: the next frame's tiers are budgeted by it (Retier).
            m_regionNamedBytes = ((long)tables.MeshRegionNamedBytes);
            ServeAhead(tables: tables);
            var refused = tables.MeshRegionRefused;
            m_regionRefused = refused + m_refusedAhead;
            DecideForms(tables: tables);
            if (refused > 0) {
                scope.Continue(site: BakeGate.Evict);
                CollectEvictions(tables: tables);
                scope.Continue(site: BakeGate.Observe);
            }
            if (m_evictions.Count == 0) { OfferDetail(tables); }
            if (m_allResident && m_landed.IsEmpty) {
                SetLandingCoverage(tables, 0, float.PositiveInfinity);
                return;
            }
            // The groups that landed or were drawn again since the last frame join the set walked here.
            while (m_landed.TryDequeue(result: out var landed)) { m_unresident.Add(item: landed); }

            var now = Stopwatch.GetTimestamp();
            var dressed = m_dressedRevision == m_productRevision && tables.MeshReadiness.Outcome != SdfProductOutcome.Pending;
            var missing = Volatile.Read(ref m_unshown);
            var nearest = float.PositiveInfinity;
            if (missing > 0) {
                foreach (var group in m_groups) {
                    if (group.HoleEpoch != m_holeEpoch || (group.HoleBits & 2) == 0) { continue; }
                    nearest = MathF.Min(nearest, FloorDistance(group));
                    if (nearest == 0f) { break; }
                }
            }

            for (var at = (m_unresident.Count - 1); (at >= 0); at--) {
                var group = m_unresident[at];

                if (!group.Listed || group.Retired || group.CpuOutcome is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused || (group.ResidentAt != 0)) {
                    DropUnresident(at: at);
                    continue;
                }
                if (group.LandedAt == 0) { group.LandedAt = now; }
                var owesMesh = group.Mesh is { } mesh && AnyPiece(mesh, tables, static (region, piece) => region.OwesMesh(piece));
                // Test the displayed mesh before placement can defer or refuse the incoming product.
                // A standing predecessor covers the whole exchange, even while its successor owes words.
                if (group.InView && group.HasDemandBox && group.Priority > 1f && !Dormant(group) &&
                    group.Shown is { } shown && AnyPiece(shown, tables, static (region, piece) => region.OwesMesh(piece))) {
                    missing++;
                    nearest = MathF.Min(nearest, FloorDistance(group));
                }
                var awaited = AwaitedByStandIn(group);
                if (!group.NamesAhead && group.CpuOutcome == SdfProductOutcome.Ready && group.Mesh is { } product &&
                    (awaited || ((refused > 0 || owesMesh || group.RefusedFrames > 0) && DressedCopiesOf(group) is not { Count: 0 }))) {
                    var state = PlacementOf(tables, product);
                    if (!(state == AheadState.Refused && HeldForm(group) && PacksFormExchange(tables, group))) {
                        ObservePlacement(group, state, tables);
                    }
                    if (state == AheadState.Refused || (awaited && state == AheadState.Landing)) { continue; }
                }
                // A mesh is resident once the frame's draws name it and the region owes none of its words; one the
                // current draws do not name (a template no copy draws) costs the region nothing and counts too.
                if (!group.PlacementRefused && group.Mesh is not null && (!dressed || owesMesh)) { continue; }
                group.ResidentAt = now;
                DropUnresident(at: at);
            }
            SetLandingCoverage(tables, missing, nearest);
            m_allResident = ((m_unresident.Count == 0) && (DoneThrough() >= m_groups.Count));
        } finally {
            scope.Dispose();
        }
    }
    // Takes a group out of the set ObserveResidency walks, which a later change to it hands back through
    // Group.AwaitResidency. Under the gate, as every change that hands a group over is (Listed, ResidentAt, Draw).
    private void DropUnresident(int at) {
        var group = m_unresident[at];
        var last = (m_unresident.Count - 1);

        m_unresident[at] = m_unresident[last];
        m_unresident.RemoveAt(index: last);
        group.StoodOrLeft();
    }

    // Names the tables the products that wait ahead of the draws, then hands the draws to those whose every piece
    // stands in the mesh region through Group.SetDraw.
    // The standing products take the draws together, once none is still landing or one has waited
    // SdfMeshTier.HandFrames: each hand-over moves the draws every view renders from, so a wave moves them once.
    // A product handed its draws stays named ahead until the next frame's draws name it, so the region keeps its
    // words between the two. A refused product has a bounded exchange window, then yields to a coarser tier.
    // Under the gate, on the frame's thread.
    // The floors each group keeps while a finer tier draws (Group.KeptFloor) are named ahead with them, so their words
    // stay where a fallen-back draw reads them; the set is named again when a kept floor or the group list changes
    // (m_floorRevision).
    private const int MostAheadFrames = 4 * SdfMeshTier.HandFrames;
    private long m_exchanged;

    private readonly List<SdfMeshRegionStore.ExchangeRelease> m_exchangeReleases = [];
    private readonly List<SdfMesh> m_exchangeSuccessors = [];

    internal void JoinDemandMeasure() => m_measure.JoinMeasure();

    internal bool ExchangeAhead(SdfWorldTables tables, SdfMeshDresser dresser) {
        // A gate another thread holds defers the exchange to a later frame, which then dresses it.
        if (!EnterGateOrDefer(site: BakeGate.Observe, deferred: ref m_exchangeDeferred, scope: out var entered)) { return false; }
        using (entered) {
            foreach (var group in m_ahead) {
                if (!group.Done || !group.Listed || group.Retired || !group.Ahead || group.RetryPending ||
                    group.Shown is not { } previous || group.Mesh is not { } next ||
                    PlacementOf(tables, next) != AheadState.Refused) { continue; }

                var entries = dresser.EntriesFor(group, previous);
                if (entries.Count == 0) { continue; }
                var givesFloor = ReferenceEquals(group.KeptFloor, previous) &&
                    !m_groups.Any(other => !ReferenceEquals(other, group) && other.Listed && !other.Retired &&
                        ReferenceEquals(other.KeptFloor, previous));
                m_exchangeReleases.Add(new(previous, entries, givesFloor));
                m_exchangeSuccessors.Add(next);
                if (!TryExchange(tables, group, next)) { continue; }
                if (givesFloor) { group.ReleaseKeptFloor(); }
                if (!group.SetDraw(DrawChange.Publish, tables: tables)) {
                    throw new InvalidOperationException("A committed mesh exchange must publish its candidate.");
                }
                m_ahead.Remove(group);
                group.AheadListed = false;
                m_aheadRevision++;
                m_handed++;
                m_exchanged++;
                return true;
            }
            if (!ExchangeFormAhead(tables, dresser)) { return false; }
            m_exchanged++;
            return true;
        }
    }

    private bool TryExchange(SdfWorldTables tables, object previous, object next) {
        try { return tables.TryExchangeMeshes(previous, next, m_exchangeReleases, m_exchangeSuccessors); }
        finally {
            m_exchangeReleases.Clear();
            m_exchangeSuccessors.Clear();
        }
    }

    private readonly List<(Group Group, long Due, int Tier)> m_drawRetries = [];

    private void QueueDrawRetry(Group group, long due, int? tier = null) {
        group.RetryPending = true;
        m_drawRetries.Add((group, due, tier ?? (group.Failed ? group.Tier : group.Tier + 1)));
    }

    private void RetryDraws(SdfFrame frame) {
        var request = ResumeReloads();
        if (!LandsAhead) { return; }
        request = Math.Max(request, ResumeStages());
        if (m_detail is { } grant) { ObserveCopies(grant, request); }
        ResumeRoomWaits();
        var started = 0;
        for (var at = m_drawRetries.Count - 1; at >= 0 && started < SdfMeshTier.FirstsPerFrame; at--) {
            var (group, due, tier) = m_drawRetries[at];
            var listed = GroupList.Holds(group) && !group.Retired;
            if (listed && m_preparedFrames < due) { continue; }
            m_drawRetries.RemoveAt(at);
            group.RetryPending = false;
            if (!listed) { continue; }
            if (Retier(frame, group.Index, group, tier, delta: 0L, retry: true) != TierStart.None) {
                started++;
            } else if (group.Room.Refused) {
                // A slot no instance rides any more plans nothing (TierDecline.NoPlan): the next program drops the group.
            } else if (!group.Failed) {
                group.SetDraw(DrawChange.RefusePlacement);
            } else if (group.Replaces is not { DrawsOwn: true, Shown: not null }) {
                group.SetDraw(DrawChange.Clear);
            }
        }
    }

    private static AheadState PlacementOf(SdfWorldTables tables, SdfMesh mesh) {
        var state = AheadState.Stands;
        for (var piece = 0; piece < mesh.PieceCount; piece++) {
            var part = mesh.Piece(piece);
            if (tables.MeshStands(part)) { continue; }
            if (!tables.RefusesAhead(part)) { return AheadState.Landing; }
            state = AheadState.Refused;
        }
        return state;
    }

    // A handoff waits for its current products. Terminal groups contribute no surface.
    private static SdfProductOutcome DrawOutcome(Group group, SdfWorldTables? tables) {
        if (group.RetryPending) { return SdfProductOutcome.Pending; }
        if (group.Replaces is not null && !group.Ahead) { return SdfProductOutcome.Pending; }
        if (group.PlacementRefused) { return SdfProductOutcome.Empty; }
        var outcome = group.CpuOutcome;
        if (outcome is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused) { return SdfProductOutcome.Empty; }
        if (group.Ahead || group.FirstDetailOwed) { return SdfProductOutcome.Pending; }
        if (outcome != SdfProductOutcome.Ready || tables is null || group.Shown is not { } mesh) { return outcome; }
        return PlacementOf(tables, mesh) switch {
            AheadState.Stands => SdfProductOutcome.Ready,
            AheadState.Refused => SdfProductOutcome.Refused,
            _ => SdfProductOutcome.Pending,
        };
    }

    // The ahead and unresident walks call this for their own products. A pack in progress pauses the refusal count.
    private void ObservePlacement(Group group, AheadState state, SdfWorldTables tables) {
        if (group.PlacementRefused || group.RetryPending || !group.Done) { return; }
        group.RefusedFrames = state == AheadState.Refused ? group.RefusedFrames + 1 : 0;
        if (group.RefusedFrames < MostAheadFrames) { return; }
        // Even a coarser product needs the same minimum staging word. Keep an arrival
        // named for the region to land in place. A standing predecessor can take the
        // draws back, but its replacement must be requested again when staging fits.
        var staging = tables.MeshStore.HostLandingRequest;
        if (LandsAhead && staging > 0 && group.Mesh is { } mesh &&
            AnyPiece(mesh, tables, static (region, piece) => region.MeshStore.WaitsForStaging(piece))) {
            group.Room = new(staging, group.Tier, SdfHostRequest.Landing);
            NoteRoomRefusal(group, "host refused mesh staging");
            group.SetDraw(DrawChange.RefusePlacement);
            if (group.Replaces is not { DrawsOwn: true, Shown: { } prior } || PlacementOf(tables, prior) != AheadState.Stands) {
                AwaitRoom(group, group.Room, RoomResume.Landing);
            }
            return;
        }
        if (LandsAhead && group.Tier < group.CoarsestTier && !(group.Replaces is { DrawsOwn: true, Shown: { } previous } &&
            PlacementOf(tables, previous) == AheadState.Stands)) {
            QueueDrawRetry(group, m_preparedFrames);
        } else {
            group.SetDraw(DrawChange.RefusePlacement);
        }
    }

    private void NameAwaitedMeshes(HashSet<int> keys, bool dynamic, List<SdfMesh> meshes) {
        foreach (var key in keys) {
            for (var at = m_groups.FirstOf(dynamic, key); at >= 0; at = m_groups.NextOf(at)) {
                var group = m_groups[at];
                if (group.Retired || group.Shown is not { } mesh) { continue; }
                group.ResidentAt = 0;
                for (var piece = 0; piece < mesh.PieceCount; piece++) { meshes.Add(mesh.Piece(piece)); }
            }
        }
    }

    private long m_awaitedNamedProduct = -1L;
    private float m_namedReach = float.PositiveInfinity;
    private long m_reachRevision;

    // A template gives back detail only after its last active copy has
    // returned to the reserve. Copies on the field keep their own demand.
    private bool InReserve(Group group) {
        if (!Demand.HasAreas || !group.HasDemandBox) { return false; }
        if (CopiesOf(group) is not { } copies) {
            var (center, half) = WorldBox(group);
            return Demand.AreaOf(center, half) == SdfAreaUse.Reserve;
        }
        for (var i = 0; i < copies.Count; i++) {
            var (center, half, _) = CopyBox(group.DemandCenter, group.DemandHalf, copies[i]);
            if (Demand.AreaOf(center, half) != SdfAreaUse.Reserve) { return false; }
        }
        return copies.Count != 0;
    }

    // A shared template can have copies on both sides of the haze.
    // Hold its floor if any copy can still be drawn by a rendered eye.
    private bool BeyondReach(Group group, SdfResidencyGrant grant) =>
        float.IsFinite(grant.ResidentReach) && !HeldForm(group) && Beyond(group, grant.Demand, grant.ResidentReach);

    private bool Beyond(Group group, SdfDisplayDemand demand, float reach) {
        if (!group.HasDemandBox) { return false; }
        if (CopiesOf(group) is not { } copies) {
            var (center, half) = WorldBox(group);
            return demand.DistanceTo(center, half) > reach;
        }
        for (var i = 0; i < copies.Count; i++) {
            var (center, half, _) = CopyBox(group.DemandCenter, group.DemandHalf, copies[i]);
            if (demand.DistanceTo(center, half) <= reach) { return false; }
        }
        return true;
    }

    private void ServeAhead(SdfWorldTables tables) {
        var grant = tables.Grant;
        var floorsMoved = m_floorsNamed != m_floorRevision || m_namedReach != grant.ResidentReach ||
            (float.IsFinite(grant.ResidentReach) && m_reachRevision != grant.Demand.CameraRevision);
        var dormantMoved = DormantNamesMoved();
        var standInsMoved = m_standInsNamed != m_standInsRevision ||
            (m_awaitedInstances.Count > 0 && m_awaitedNamedProduct != m_productRevision);

        if ((m_ahead.Count == 0) && !floorsMoved && !dormantMoved && !standInsMoved && (m_aheadNamed == m_aheadRevision) && ReferenceEquals(objA: tables, objB: m_aheadTables)) { return; }
        for (var at = (m_ahead.Count - 1); (at >= 0); at--) {
            var group = m_ahead[at];

            if (group.Listed && !group.Retired && group.Ahead &&
                ((Dormant(group) && !HeldForm(group)) || BeyondReach(group, grant))) {
                group.SetDraw(DrawChange.Publish, tables: tables);
            }
            // A group retired, or whose product was replaced by none, waits on nothing.
            if (!group.Listed || group.Retired || !group.NamesAhead || (group.Mesh is null)) {
                m_ahead.RemoveAt(index: at);
                group.AheadListed = false;
                m_aheadRevision++;
            }
        }
        if ((m_aheadNamed != m_aheadRevision) || floorsMoved || dormantMoved || standInsMoved || !ReferenceEquals(objA: tables, objB: m_aheadTables)) {
            m_aheadMeshes.Clear();
            foreach (var group in m_ahead) {
                if ((Dormant(group) && !HeldForm(group)) || BeyondReach(group, grant)) { continue; }
                var mesh = group.Mesh!;

                for (var piece = 0; (piece < mesh.PieceCount); piece++) { m_aheadMeshes.Add(item: mesh.Piece(index: piece)); }
            }
            // The products come first, then the held forms' meshes (Forms), which the region gives back first when its
            // share of the pool falls or a draw needs their words; the kept floors after them keep their words. Only the
            // groups that keep a floor hold one, and the walk drops the retired ones from that list, in order.
            NameAwaitedMeshes(m_heldSlots, dynamic: true, m_aheadMeshes);
            NameAwaitedMeshes(m_awaitedInstances, dynamic: false, m_aheadMeshes);
            // A probe alternative is useful only while it fits beside the draw. Its placement gives way before
            // an ordinary floor. TraceCasters falls back to the drawn mesh if even one of its pieces is absent.
            for (var index = 0; index < m_keepers.Count; index++) {
                var group = m_keepers[index];
                if (group.Retired || !group.Listed || group.ProbeTrace is not { } product ||
                    ReferenceEquals(group.Shown, product.Mesh) || ReferenceEquals(group.KeptFloor, product.Mesh) ||
                    Emits(group) || BeyondReach(group, grant)) { continue; }
                var mesh = product.Mesh;
                for (var piece = 0; piece < mesh.PieceCount; piece++) { m_aheadMeshes.Add(mesh.Piece(piece)); }
            }
            m_dormantNamed = m_dormantRevision;
            m_standInsNamed = m_standInsRevision;
            m_awaitedNamedProduct = m_productRevision;
            var products = m_aheadMeshes.Count;
            var kept = 0;

            for (var at = 0; (at < m_keepers.Count); at++) {
                var group = m_keepers[at];

                if (group.Retired || (group.KeptFloor is null && group.ProbeCandidate is null)) {
                    m_keepers.Drop(group: group);
                    continue;
                }
                m_keepers.Keep(at: kept++, group: group);
                if (group.KeptFloor is not { } floor) { continue; }
                if (BeyondReach(group, grant)) { continue; }
                // A dormant form's floor waits in the library with its detail, as the form does, until a look names it.
                if (Dormant(group: group) && !HeldForm(group: group)) { continue; }
                for (var piece = 0; (piece < floor.PieceCount); piece++) { m_aheadMeshes.Add(item: floor.Piece(index: piece)); }
            }
            m_keepers.Truncate(count: kept);
            tables.NameMeshesAhead(meshes: m_aheadMeshes, products: products);
            m_aheadNamed = m_aheadRevision;
            m_floorsNamed = m_floorRevision;
            m_namedReach = grant.ResidentReach;
            m_reachRevision = grant.Demand.CameraRevision;
            m_aheadTables = tables;
        }
        var landing = false;
        var waited = 0;
        var refused = 0;

        m_aheadStates.Clear();
        foreach (var group in m_ahead) {
            if ((Dormant(group) && !HeldForm(group)) || BeyondReach(group, grant)) {
                m_aheadStates.Add(AheadState.Landing);
                continue;
            }
            var mesh = group.Mesh!;
            var state = PlacementOf(tables, mesh);
            if (state == AheadState.Refused && tables.MeshStore.PacksExchange(tables, group, mesh)) {
                state = AheadState.Landing;
            } else {
                ObservePlacement(group, state, tables);
            }
            group.AheadFrames = state == AheadState.Stands ? group.AheadFrames + 1 : 0;
            if (state == AheadState.Landing && !group.PlacementRefused) { landing = true; }
            if (state == AheadState.Stands) { waited = Math.Max(val1: waited, val2: group.AheadFrames); }
            if (state == AheadState.Refused && !group.PlacementRefused) { refused++; }
            m_aheadStates.Add(item: state);
        }
        Volatile.Write(ref m_refusedAhead, refused);
        var hand = !landing || waited >= SdfMeshTier.HandFrames;
        for (var at = (m_ahead.Count - 1); (at >= 0); at--) {
            var state = m_aheadStates[at];

            var group = m_ahead[at];
            if (Dormant(group) && !HeldForm(group)) { continue; }
            if (state == AheadState.Stands && (hand || group.PlacementRefused) && !group.RetryPending && group.SetDraw(DrawChange.Publish, tables: tables)) {
                m_handed++;
            } else {
                continue;
            }
            m_ahead.RemoveAt(index: at);
            group.AheadListed = false;
            m_aheadRevision++;
        }
    }

    // Counts the measured groups whose held pixel demands another tier than a fresh measure would: coarser and finer.
    // Under the gate.
    private (int Coarser, int Finer) DemandStale() {
        var (coarser, finer) = (0, 0);

        foreach (var group in m_groups) {
            if (!group.Listed || group.Retired || !group.HasDemandBox || !group.Watch.Measured) { continue; }

            var held = DemandedTierOf(group: group, pixel: group.DemandPixel);
            var fresh = DemandedTierOf(group: group, pixel: MeasurePixel(group: group, point: out _));

            if (held > fresh) { coarser++; } else if (held < fresh) { finer++; }
        }

        return (coarser, finer);
    }
    /// <summary>Describes where the resident triangles' detail is asked from: one line a demand point that sees some
    /// group finest (its eye, its pixels a metre at one metre, the groups and triangles whose tier it sets and the
    /// finest tier among them), then the groups holding the most triangles, each with its tier, the rungs that change
    /// its mesh, the pixel it is seen at and the point that sees it so.</summary>
    /// <param name="largest">How many of the largest groups to name.</param>
    /// <returns>The description, one part a line.</returns>
    public IReadOnlyList<string> DescribeDemand(int largest = 12) {
        m_measure.JoinMeasure();
        using (EnterGate(site: BakeGate.Read)) {
            var count = Demand.Count;
            var groups = new int[(count + 1)];
            var triangles = new long[(count + 1)];
            var finest = new int[(count + 1)];
            // The largest groups as the walk finds them, most triangles first; only these are spelled, since the read
            // holds the bake's gate and a world holds thousands of groups.
            var top = new (long Triangles, Group Group, int Tier, float Pixel, int Point)[Math.Max(val1: 0, val2: largest)];
            var topCount = 0;

            Array.Fill(array: finest, value: SdfMeshTier.Last);
            foreach (var group in m_groups) {
                if (group.Retired || (group.Mesh is not { } mesh)) { continue; }

                var point = -1;
                var pixel = (group.HasDemandBox ? MeasurePixel(group: group, point: out point) : float.PositiveInfinity);
                var slot = ((point < 0) ? count : point);
                var tier = (group.Replaces ?? group).Tier;

                groups[slot]++;
                triangles[slot] += mesh.TriangleCount;
                finest[slot] = Math.Min(val1: finest[slot], val2: tier);

                var at = topCount;

                while ((at > 0) && (top[(at - 1)].Triangles < mesh.TriangleCount)) { at--; }
                if (at >= top.Length) { continue; }
                Array.Copy(sourceArray: top, sourceIndex: at, destinationArray: top, destinationIndex: (at + 1), length: (Math.Min(val1: topCount, val2: (top.Length - 1)) - at));
                top[at] = (mesh.TriangleCount, group, tier, pixel, point);
                topCount = Math.Min(val1: (topCount + 1), val2: top.Length);
            }

            var lines = new List<string>();

            for (var index = 0; (index <= count); index++) {
                if (groups[index] == 0) { continue; }
                if (index == count) {
                    lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture, handler: $"demand-point=none groups={groups[index]} triangles={triangles[index]}"));
                    continue;
                }

                var eye = Demand.Point(index: index);

                lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture, handler: $"demand-point={index} eye={VectorText.Compact(decimals: 2, value: eye)} pixels-a-metre={Demand.PixelsPerMetre(index: index):0.#} within-view={(Demand.WithinView(index: index) ? 1 : 0)} groups={groups[index]} triangles={triangles[index]} finest-tier={finest[index]}"));
            }
            for (var index = 0; (index < topCount); index++) {
                var (groupTriangles, group, tier, pixel, point) = top[index];

                lines.Add(item: string.Create(provider: CultureInfo.InvariantCulture, handler: $"demand-group={group.Selector}{(group.Dynamic ? "/dynamic" : ((group.Instances > 1) ? $"/union{group.Instances}" : "/static"))} triangles={groupTriangles} tier={tier}@{(1000f * SdfMeshTier.Cell(tier: tier)):0.###}mm rungs={group.FinestTier}..{group.CoarsestTier} pixel={(1000f * pixel):0.###}mm point={point} box={new VectorText(decimals: 2, parenthesised: false, separator: "x", value: (group.High - group.Low))}"));
            }

            return lines;
        }
    }
    /// <summary>Lists the latest program's bake groups (<see cref="SdfMeshBakeGroup.Describe"/>) in plan order: every group
    /// on one line each, or, given a filter, each group it matches with its instruction listing. A filter matches the
    /// group whose selector it spells in decimal, a group whose shape or geometry key begins with it in hexadecimal, and a
    /// group whose host name (its placement or body and its creation) contains it, ignoring case. Reads change nothing
    /// the bake plans, keys or stores.</summary>
    /// <param name="filter">The filter, or <see langword="null"/> or empty to list every group without instructions.</param>
    /// <returns>The listing, beginning with a line naming the residency and how many groups it lists of how many; with
    /// no program yet, that line alone.</returns>
    public string ListGroups(string? filter) {
        m_measure.JoinMeasure();
        using (EnterGate(site: BakeGate.Read)) {
            var output = new StringBuilder();
            var picks = Volatile.Read(location: ref m_picks);
            var listed = 0;
            var all = string.IsNullOrWhiteSpace(value: filter);

            if (m_program is not { } program) {
                return string.Create(provider: CultureInfo.InvariantCulture, handler: $"residency={Residency} groups=0 program=none\n");
            }
            foreach (var group in m_groups) {
                var name = NameOf(group: group, picks: picks);

                if (!all && !Matches(group: group, name: name, filter: filter!.Trim())) { continue; }
                group.Describe(instructions: !all, name: name, output: output, program: program, standing: Standing(group: group));
                listed++;
            }

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"residency={Residency} listed={listed} groups={m_groups.Count}{(all ? string.Empty : $" filter={filter!.Trim()}")}\n{output}");
        }

        // Where the group's demand stands: the tier it asked at the latest decision, the pixel it was measured at, its
        // floor and planned box, the frames in a row it has owed a finer tier, and what holds a finer one back.
        string Standing(Group group) {
            var box = (group.High - group.Low);
            var middle = (0.5f * (group.High + group.Low));
            var held = string.Concat(values: new[] {
                (group.DeclinedTier != TierDecline.None ? $" retier-declined={group.DeclinedTier}" : null),
                (group.AtlasWaits ? " atlas-waits" : null),
                (group.Evicted ? " evicted" : null),
                (group.Failed ? " failed" : null),
                ((group.Replaces is not null) ? " replacing" : null),
                (group.Ahead && group.Mesh is { } next && m_observedTables is { } tables
                    ? $" ahead={PlacementOf(tables, next)} ahead-frames={group.AheadFrames}" : null),
                (group.InView ? null : " out-of-view"),
            }.Where(predicate: static fact => (fact is not null)));

            return string.Create(provider: CultureInfo.InvariantCulture, handler: $" demanded={group.DemandedTier} pixel={(1000f * group.DemandPixel):0.###}mm floor={group.FloorTier} owed-frames={group.OwedFrames} box={new VectorText(decimals: 2, parenthesised: false, separator: "x", value: box)} at={VectorText.Compact(decimals: 2, value: middle)}{held}");
        }
        static bool Matches(SdfMeshBakeGroup group, string? name, string filter) =>
            (filter.Equals(value: group.Selector.ToString(provider: CultureInfo.InvariantCulture), comparisonType: StringComparison.Ordinal) ||
            group.Shape.ToString(format: "x32", provider: CultureInfo.InvariantCulture).StartsWith(value: filter, comparisonType: StringComparison.OrdinalIgnoreCase) ||
            group.Sealed.Hash.ToString(format: "x32", provider: CultureInfo.InvariantCulture).StartsWith(value: filter, comparisonType: StringComparison.OrdinalIgnoreCase) ||
            ((name is not null) && name.Contains(value: filter, comparisonType: StringComparison.OrdinalIgnoreCase)));
    }
    /// <summary>Describes the latest bake's residency: its groups, when they landed (finished) and became resident (their
    /// words in the mesh region) counted from its start, those near the first demand point (the primary seat's eye)
    /// apart, with when half and nine tenths of those had landed and which landed last, its store loads, the time its
    /// plan and restart took, what moved programs and sampled fields cost the frame thread as counts (frames prepared,
    /// restarts and the groups they planned, resamples and the readers they walked, coalesced and promoted successors), and
    /// the resident meshes' region bytes by level of detail.</summary>
    /// <param name="radius">The distance, in metres, from the first demand point to a group's demand box within which
    /// the group counts as near.</param>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribeResidency(float radius) {
        m_measure.JoinMeasure();
        using (EnterGate(site: BakeGate.Read)) {
            var start = m_bakeStarted;
            var groups = m_groups.Count;
            int landed = 0, resident = 0, failed = 0, refused = 0, roomRefused = 0, near = 0, nearLanded = 0, nearResident = 0;
            long lastLanded = 0, lastResident = 0, nearLastLanded = 0, nearLastResident = 0;
            var vertexBytes = 0L;
            Span<long> levelBytes = stackalloc long[(1 + SdfMeshCollapse.CellShares.Length)];
            Span<long> levelTriangles = stackalloc long[(1 + SdfMeshCollapse.CellShares.Length)];
            Span<long> tierTriangles = stackalloc long[(SdfMeshTier.Last + 1)];
            var nearStamps = new List<long>();
            Group? lastNear = null;
            // What the residency holds, whatever it is named: equal digests are the same groups resident twice, and two
            // residencies' sketches estimate how many groups they share.
            var content = Puck.Maths.MultisetDigest.Empty;
            var sketch = new Puck.Maths.BottomKSketch();

            foreach (var group in m_groups) {
                // The group's geometry, which the library keys its mesh by; the bake identity is the same for every group.
                var element = unchecked((ulong)group.Sealed.Hash ^ (ulong)(group.Sealed.Hash >> 64));

                content = content.Add(element: element);
                sketch.Add(element: element);
                // A dormant form stands at its body but no view draws it, so it is not what the occupied area waits on.
                var isNear = (group.HasDemandBox && (Demand.Count > 0) && !Dormant(group: group) && (MeasureDemand(group, priority: false) <= radius));

                near += (isNear ? 1 : 0);
                if (group.Failed) { failed++; continue; }
                // A product the host refused room for waits for that room (AwaitRoom): it is no refusal of the shape's.
                if ((group.CpuOutcome == SdfProductOutcome.ShapeRefused) && group.Room.Refused) { roomRefused++; continue; }
                if (group.CpuOutcome == SdfProductOutcome.ShapeRefused || group.PlacementRefused) { refused++; continue; }
                if (group.Mesh is { } tiered) { tierTriangles[(group.Replaces ?? group).Tier] += tiered.TriangleCount; }
                if (group.LandedAt != 0) {
                    landed++;
                    lastLanded = Math.Max(val1: lastLanded, val2: group.LandedAt);
                    if (isNear) {
                        nearLanded++;
                        nearStamps.Add(item: group.LandedAt);
                        if (group.LandedAt >= nearLastLanded) {
                            nearLastLanded = group.LandedAt;
                            lastNear = group;
                        }
                    }
                }
                if (m_observedTables is not null && group.ResidentAt != 0) {
                    resident++;
                    lastResident = Math.Max(val1: lastResident, val2: group.ResidentAt);
                    if (isNear) {
                        nearResident++;
                        nearLastResident = Math.Max(val1: nearLastResident, val2: group.ResidentAt);
                    }
                }
                if (group.Mesh is not { } mesh) { continue; }
                foreach (var piece in ((mesh.Chunks.Count == 0) ? (IReadOnlyList<SdfMesh>)[mesh] : mesh.Chunks)) {
                    var perTriangle = ((3 + (piece.HasTriangleMaterials ? 1 : 0)) * sizeof(uint));

                    vertexBytes += (((long)SdfMeshRegion.VertexWordsOf(mesh: piece)) * sizeof(uint));
                    levelTriangles[0] += piece.TriangleCount;
                    levelBytes[0] += (((long)piece.TriangleCount) * perTriangle);
                    for (var level = 0; ((level < piece.Levels.Count) && (level < SdfMeshCollapse.CellShares.Length)); level++) {
                        levelTriangles[(level + 1)] += piece.Levels[level].TriangleCount;
                        levelBytes[(level + 1)] += (((long)piece.Levels[level].TriangleCount) * perTriangle);
                    }
                }
            }

            // Seconds from `from` (the latest bake's start unless named) to the stamp.
            string Since(long stamp, bool complete, long from = 0) {
                var origin = ((from == 0) ? start : from);

                return (!complete
                    ? "pending"
                    : ((origin == 0) ? "-" : string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Math.Max(val1: 0d, val2: Stopwatch.GetElapsedTime(endingTimestamp: stamp, startingTimestamp: origin).TotalSeconds):0.000}s")));
            }

            var line = new StringBuilder();
            var loadSpan = (((m_loadFirst != 0) && (m_loadLast != 0)) ? Stopwatch.GetElapsedTime(endingTimestamp: m_loadLast, startingTimestamp: m_loadFirst).TotalSeconds : 0d);

            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $"residency={Residency} residency-id={ResidencyId} content={content.Value:x16} sketch={string.Join(separator: '.', values: sketch.Values.ToArray().Select(selector: static value => value.ToString(format: "x16", provider: CultureInfo.InvariantCulture)))} demand-points={Demand.Count} groups={groups} landed={landed} resident={resident} failed={failed} refused={refused} room-refused={roomRefused} shape-refused={m_shapeRefusedProducts} placement-refused={m_placementRefusedProducts} all-landed={Since(complete: (landed == groups), stamp: lastLanded)} all-resident={Since(complete: m_observedTables is not null && resident == groups, stamp: lastResident)}");
            // When half and nine tenths of the near groups had landed, and which landed last: read from the residency's
            // first bake, since a restart since then began the latest bake after groups it kept had landed.
            nearStamps.Sort();
            var first = m_firstBakeStarted;
            string Share(float share) {
                var count = ((int)MathF.Ceiling(x: (share * near)));

                return Since(complete: ((count > 0) && (count <= nearStamps.Count)), from: first, stamp: (((count > 0) && (count <= nearStamps.Count)) ? nearStamps[(count - 1)] : 0));
            }
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" near-radius={radius:0.##}m near={near} near-landed={nearLanded} near-resident={nearResident} near-half-at={Share(share: 0.5f)} near-ninety-at={Share(share: 0.9f)} near-landed-at={Since(complete: (nearLanded == near), from: first, stamp: nearLastLanded)} near-resident-at={Since(complete: (nearResident == near), from: first, stamp: nearLastResident)}");
            if (lastNear is not null) {
                _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" near-last={lastNear.Selector}{(lastNear.Dynamic ? "/dynamic" : ((lastNear.Instances > 1) ? $"/union{lastNear.Instances}" : "/static"))}/{(lastNear.Mesh?.TriangleCount ?? 0)}tri");
            }
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" bake-age={((start == 0) ? 0d : Stopwatch.GetElapsedTime(startingTimestamp: start).TotalSeconds):0.000}s loads={m_loadsDone}/{m_loadsQueued} load-span={loadSpan:0.000}s plan-ms={m_planMilliseconds:0.0} restart-ms={m_restartMilliseconds:0.0}");
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" frames={m_preparedFrames} restarts={m_restarts} restart-groups={m_restartGroups} adoptions={m_adoptions} adopt-placed={m_adoptPlaced} adopt-kept={m_adoptKept} resamples={m_resamples} resample-groups={m_resampleGroups} input-readers={m_inputReaders.Count} operand-readers={m_operandReaders} operand-replans={m_operandReplans} coalesced={m_coalesced} promoted={m_promoted} successors={m_successors} ahead={m_ahead.Count} handed={m_handed} exchanged={m_exchanged}");
            DescribeForms(line: line);
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" vertex-bytes={vertexBytes}");
            for (var level = 0; (level < levelTriangles.Length); level++) {
                _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" level{level}={levelTriangles[level]}tri/{levelBytes[level]}B");
            }
            // The detail budget's debt (SdfMeshTier): the groups that still owe a finer tier, the worst
            // such group's cell in display pixels and the longest wait, now and since the bake started, the finer tiers
            // landed, and the resident triangles by the tier they were baked at.
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" copy-refusals={m_copyRefusals} parked-copies={m_parked.Count} workspace-refusals={m_workspaceRefusals} parked-stages={m_waitingStages.Count}");
            _ = line.Append(' ').Append(DescribeRoom(residency: true));
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" tiers-owed={m_tiersOwed} owed-error={m_owedError:0.00}px owed-frames={m_owedFrames} warmup-worst-owed-error={m_warmupWorstOwedError:0.00}px warmup-worst-owed-frames={m_warmupWorstOwedFrames} worst-owed-error={m_worstOwedError:0.00}px worst-owed-frames={m_worstOwedFrames} retiers={m_retiers} retiers-reused={m_retiersReused} watch-missed={m_watchMissed}");
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" tiers-dropped=[empty:{m_tiersDropped[(int)TierDecline.Empty]},failed:{m_tiersDropped[(int)TierDecline.Failed]},shape-refused:{m_tiersDropped[(int)TierDecline.ShapeRefused]},placement-refused:{m_tiersDropped[(int)TierDecline.PlacementRefused]},no-plan:{m_tiersDropped[(int)TierDecline.NoPlan]},evicted:{m_tiersDropped[(int)TierDecline.Evicted]},room:{m_tiersDropped[(int)TierDecline.Room]}]");
            // The residency's budget from its presentation's selector (Retier): the bytes the frame's draws name
            // against it, the meshes the region refuses, the groups drawing a finer tier than their demand asks, the
            // finer tiers the budget holds back, coarser tiers landed, unobserved detail returned to kept floors,
            // and the selector's bias in half rungs, with its steps up and down.
            // The demand watch (SdfMeshPathBake.Demand.cs): the groups the tier decisions read, those waiting on each of
            // the demand points' clocks, the boxes a whole reset sweep reads, the groups such a sweep still owes, and the
            // groups the watch measured since the bake began, by route.
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" demand-attended={m_attention.Count} demand-due={m_demandDue[0].Count}/{m_demandDue[1].Count} demand-sweep-boxes={m_demandSweep.Boxes} demand-sweep-left={m_demandSweepLeft} demand-measured={m_demandMeasured.Groups} demand-measured-moved={m_demandMeasured.Moved} demand-measured-due={m_demandMeasured.Due} demand-measured-framed={m_demandMeasured.Framed} demand-measured-changed={m_demandMeasured.Changed} demand-measured-copied={m_demandMeasured.Copied}");
            // The watch held to a fresh measure of every group it holds measured: those whose held pixel demands a
            // coarser tier than a measure now would (a miss, which the watch's bounds rule out), and a finer one (a
            // group a change could only coarsen, owed its measure a share a frame, or one a reset sweep has not reached).
            var (coarser, finer) = DemandStale();

            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" demand-stale-coarser={coarser} demand-stale-finer={finer}");
            DescribeWaits(line: line);
            _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" region-budget={m_regionBudgetBytes}B region-wanted={m_regionWantedBytes}B speculative-bytes={m_speculativeBytes}B speculative-evictions={m_speculativeEvictions} speculative-starts={m_speculativeStarts} speculative-returns={m_speculativeReturns} region-refused={m_regionRefused} tiers-spare={m_tiersSpare} spare-bytes={m_spareBytes}B/{m_decidedNamedBytes}B tiers-held-back={m_tiersHeldBack} coarsened={m_coarsened} spares-given={m_sparesGiven} retiers-after-settle=[moved:{m_retiersAfterSettle.Moved},bias:{m_retiersAfterSettle.Bias},still-finer:{m_retiersAfterSettle.StillFiner},still-coarser:{m_retiersAfterSettle.StillCoarser}] detail-bias={m_bias} bias-raised={(m_detail?.Selector.BiasSteps.Raised ?? 0)} bias-lowered={(m_detail?.Selector.BiasSteps.Lowered ?? 0)}");
            for (var tier = 0; (tier < tierTriangles.Length); tier++) {
                if (tierTriangles[tier] > 0) { _ = line.Append(provider: CultureInfo.InvariantCulture, handler: $" tier{tier}={tierTriangles[tier]}tri@{(1000f * SdfMeshTier.Cell(tier: tier)):0.###}mm"); }
            }

            return line.ToString();
        }
    }
}
