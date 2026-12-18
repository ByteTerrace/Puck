using Puck.Hosting.Jobs;
using Puck.SignedDistance;
namespace Puck.SdfVm;

// What the bake does about a rung of a group's tier ladder its library's store lacks (SdfMeshCachePolicy).
//
// Invariant, under SdfMeshCachePolicy.Stored: a group arriving draws a stored rung of its shape before anything bakes,
// whenever the store holds one, and a rung the store lacks bakes only through a tier decision, so under the budget. Two
// doors lead a group to a lattice, and each asks the store first: Place, for a group arriving with a plan (StoredRung
// puts the nearest stored rung in its place), and StartReplacement, for a group drawing one tier and asked another
// (DemandRung takes a stored rung that answers the tier asked; past it, a rung missed is counted and bakes). Begin and
// Load count every group that reaches a lattice past them (SdfMeshCache.GroupsBaked), and CountRungMissed every rung a
// shipped cache lacked, so what the cache did not carry shows in the counts.
// Live geometry (Group.Live: a group that reads an operand, or planned again as a sampled field it reads moved) is
// made as the world runs: it bakes under every policy and is counted apart.
//
// Invariant, under SdfMeshCachePolicy.Ladder: the bake's detail is not settled (DetailSettled) while any geometry a
// listed group draws has a reachable rung that the store lacks. FillLadders is the one
// place a ladder advances, and Retier, the one writer of the settle count, asks it at every decision.
//
// A group that arrives when no rung of its shape is held waits its turn to bake, drawing nothing, and a finer rung of
// the same shape can land meanwhile: a far copy of a body queues behind everything near while the near copy's mesh
// stands. Invariant: a listed group that has dispatched nothing and draws nothing takes, at the first frame after it
// lands, the nearest finer rung of its shape a group of this bake landed, as an arrival takes a finer stored rung at its
// plan (DemandRung). Draw, the one door a group's own product arrives by, queues each landed rung, and TakeLandedRungs,
// run at every prepared frame, is the one place it is taken; the tier decisions then bring the group the tier its demand
// asks, under the budget, as they do any group drawing finer than it asks. Where it stops: a rung another residency's
// bake landed is found only at the group's own plan, and a group already sampling keeps its own bake.
public sealed partial class SdfMeshPathBake {
    // The plan distance of the latest prepared frame (SdfFrame.PlanDistance), which every group the bake holds was planned
    // at (PrepareFrame restarts the bake when it moves) and a rung planned outside a frame's own call is clamped by.
    private float m_planDistance;

    /// <summary>Gets the far distance, in world units, every group the bake holds is planned at: the latest prepared
    /// frame's <see cref="SdfFrame.PlanDistance"/>. Read on the frame's thread.</summary>
    internal float PlanDistance => m_planDistance;

    // The rungs landed since TakeLandedRungs last ran, by shape and tier (Draw queues them, under the gate, on whichever
    // thread finished the group), and each shape's tiers among them, one bit a tier, while a scan reads them.
    private readonly List<(UInt128 Shape, int Tier)> m_landedRungs = [];
    private readonly Dictionary<UInt128, uint> m_landedTiers = [];

    // Puts the nearest finer rung of its shape landed since the last frame in the place of each listed group that still
    // waits to bake with nothing to draw (above). A frame with no landing costs one read of the queue; one with any
    // walks the group list once. Under the gate, on the frame's thread.
    private void TakeLandedRungs(SdfFrame frame) {
        if (m_landedRungs.Count == 0) { return; }

        var landed = m_landedTiers;

        landed.Clear();
        foreach (var rung in m_landedRungs) {
            ref var tiers = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary: landed, exists: out _, key: rung.Shape);

            tiers |= (1u << Math.Clamp(max: SdfMeshTier.Last, min: 0, value: rung.Tier));
        }
        m_landedRungs.Clear();
        // The rungs a ladder bake fills land in the store alone, and a bake of selected groups draws what it was asked.
        if ((Library.Policy == SdfMeshCachePolicy.Ladder) || (Selection is not null)) { return; }

        var identity = Identity.Value;
        var restarted = System.Diagnostics.Stopwatch.GetTimestamp();
        var started = new PlaceCounts();
        Dictionary<SdfMeshGeometry, Group>? leaders = null;

        for (var index = 0; (index < m_groups.Count); index++) {
            var group = m_groups[index];

            if (group.Done || group.Retired || group.Live || group.Fill || (group.Replaces is not null) || (group.Shown is not null) ||
                group.InFlight || group.Contouring || (group.TakenSamples != 0L) || !landed.TryGetValue(key: group.Shape, value: out var held)) { continue; }

            // The landed tiers finer than the group's own, the nearest first: the highest bit under its tier's.
            var finer = held & ((1u << Math.Clamp(value: group.Tier, min: 0, max: SdfMeshTier.Last)) - 1u);
            Group? taken = null;

            while ((finer != 0u) && (taken is null)) {
                var tier = System.Numerics.BitOperations.Log2(value: finer);

                finer &= ~(1u << tier);
                if (tier < group.FinestTier) { break; }
                taken = StoredRungAt(identity: identity, planned: group, tier: tier);
            }
            if (taken is null) { continue; }
            Library.Cache.Count(kind: SdfMeshCache.RungsShared);
            _ = Place(group: taken, identity: identity, index: index, leaders: (leaders ??= Leaders(indices: null)), old: group, started: ref started);
            if (!ReferenceEquals(objA: m_groups[index], objB: group)) {
                m_retiredGroups.Add(item: group);
                group.Retired = true;
            }
        }
        if (leaders is null) { return; }
        // A group that waited on one of the groups replaced starts its geometry itself.
        BeginOrphans(indices: null, started: ref started);
        BeginAccounts(cause: "rung", fresh: false, instances: frame.Program.Instances.Count, restarted: restarted, started: started);
    }

    // How far a ladder bake has filled the other rungs of one geometry its groups draw: the next tier to look at,
    // counting down from the coarsest, and the rung in flight. Every group drawing the geometry shares the entry, so a
    // geometry a thousand copies draw is walked once.
    private sealed class Ladder(int coarsest) {
        public int Next { get; private set; } = coarsest;

        public Group? Filling;

        public string? Failure { get; private set; }

        private int m_failures;

        // Whether the rung in hand waits for the host room its fill was refused (AwaitRoom): no attempt is spent on it, and
        // the ladder is asked again once the room returns.
        public bool WaitsForRoom { get; private set; }
        public bool BeyondCapacity { get; set; }

        public void AwaitRoom() => WaitsForRoom = true;
        public void RoomReturned() => WaitsForRoom = BeyondCapacity = false;
        // Each rung has exactly one initial attempt and one retry. A gap stays visible and owed.
        public void Miss(Group group, string reason) {
            if (++m_failures != 2) { return; }
            Failure = $"group={group.Selector} tier={Next} {reason}";
            Puck.Abstractions.EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[sdf.mesh-bake] ladder incomplete {Failure}");
        }
        public bool Advance(SdfMeshPathBake bake, Group group, SdfProductOutcome outcome) {
            if (outcome is SdfProductOutcome.Failed or SdfProductOutcome.ShapeRefused) { return false; }
            var empty = ((group.Tier == Next) && (outcome == SdfProductOutcome.Empty));

            if (!empty && bake.OwnRung(group: group, tier: Next) && !bake.LadderStores(group: group, tier: Next)) { return false; }
            Next--;
            m_failures = 0;
            Failure = null;
            return true;
        }
    }

    // Ladder builds prepare another process's store. A resident play copy alone cannot satisfy one.
    private bool LadderStores(Group group, int tier) {
        if (Library.Disk is not { } disk) { return (StoresRung(planned: group, tier: tier, identity: group.Identity) == true); }
        if ((group.SealedAt(tier: tier) is { } geometry) && disk.Holds(identity: group.Identity, geometry: geometry)) { return true; }
        return (group.Dynamic && disk.Holds(identity: group.Identity, geometry: SdfMeshLibrary.FormGeometry(form: group.FormAt(tier: tier, transforms: m_slotPoses))));
    }

    private long m_fillsStarted;
    // Whether the latest tier decision left a ladder unfinished, and when that decision was made.
    private int m_filling;
    private long m_decidedAt;

    /// <summary>The longest a bake's frames may pause before its unfinished ladders stop counting as being filled
    /// (<see cref="Filling"/>): a residency no view draws decides no tier and fills nothing.</summary>
    public static TimeSpan FillingPatience { get; } = TimeSpan.FromSeconds(seconds: 3);
    /// <summary>Gets whether a <see cref="SdfMeshCachePolicy.Ladder"/> bake is still filling the ladders of the
    /// geometries it draws: its latest tier decision left one unfinished, and its frames still come
    /// (<see cref="FillingPatience"/>). A wait on the bakes of a residency besides the world's own holds on it, since
    /// such a bake is between rungs, not done, whenever no rung happens to be in flight. A residency whose views stopped
    /// drawing reads <see langword="false"/> with ladders unfinished, so nothing waits on frames that never come. Read
    /// from any thread.</summary>
    public bool Filling => ((Volatile.Read(location: ref m_filling) != 0) && (System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: Volatile.Read(location: ref m_decidedAt)) < FillingPatience));

    // Declined reads, their backoff timers, and the workspace and planes the account must admit.
    // Blocked records the first observed lack of room after the read released its scratch. Under the gate.
    private readonly record struct PendingLoad(Group Group, long At, long Due, long Room, SdfMeshReadShortfall Shortfall, bool Blocked = false);

    private readonly List<PendingLoad> m_reloads = [];

    // With no observed change in affordability, double the wait from one second to half a minute.
    // A change in MemoryAccount.RoomEpoch shortens this wait to a second.
    private const int MostReloadSeconds = 32;
    private const int LeastReloadSeconds = 1;

    // Hold the group without offering a lattice until ResumeReloads sees room or settles its refusal. On the pool.
    private void Reload(Group group, SdfMeshReadShortfall shortfall) {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var epoch = Library.Account.RoomEpoch;

        Publish(group: group, site: SdfMeshBakeReport.Gate.Load, apply: () => {
            if (group.Retired || !GroupList.Holds(group: group)) { return; }

            var seconds = Math.Min(val1: MostReloadSeconds, val2: (1 << Math.Min(val1: group.LoadRetries, val2: 5)));

            // A store worker can finish before the plan opens its counters. Publish the decline
            // with the held load under the same gate, after BeginAccounts has cleared the old bake.
            m_accounts.LoadsDeclined++;
            group.LoadRetries++;
            m_reloads.Add(item: new(group, now, (now + (seconds * System.Diagnostics.Stopwatch.Frequency)), epoch, shortfall));
        });
    }
    // Gives a replacement's place back to the group it stood in for, which drew throughout, and lets the replacement
    // go with the claims it took. Under the gate, on the frame's thread.
    private void GiveBack(Group replacement, Group replaced, int index) {
        Replace(group: replaced, index: index);
        // Cleared first: a retired group retires the group it replaces.
        replacement.Replaces = null;
        m_retiredGroups.Add(item: replacement);
        replacement.Retired = true;
    }
    // A read that released its own scratch can advance the room epoch without leaving any space
    // for its planes. Check both before reissuing it. A real change from blocked to affordable
    // bypasses the timer. Offline builds keep the original backoff and never substitute a tier.
    private long ResumeReloads() {
        if (m_reloads.Count == 0) { return 0; }

        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        var account = Library.Account;
        var room = account.RoomEpoch;
        var least = (LeastReloadSeconds * System.Diagnostics.Stopwatch.Frequency);
        var host = account.ReadHostRoom();
        var request = 0L;
        var started = 0;

        for (var at = (m_reloads.Count - 1); (at >= 0); at--) {
            var load = m_reloads[at];
            var group = load.Group;

            if (group.Retired || !GroupList.Holds(group: group)) {
                m_reloads.RemoveAt(index: at);
                continue;
            }
            var (workspace, destination) = load.Shortfall;
            if (LandsAhead && !host.CanRead(elastic: destination, workspace: workspace)) {
                if (++group.RefusedFrames < MostAheadFrames) {
                    request = Math.Max(val1: request, val2: (workspace + destination));
                    if (!load.Blocked) { m_reloads[at] = load with { Blocked = true }; }
                    continue;
                }
                m_reloads.RemoveAt(index: at);
                m_loadsDone++;
                m_loadLast = now;
                group.LoadsRung = null;
                group.LoadsForm = false;
                RefuseHostProduct(group: group, room: new(workspace, group.Tier, SdfHostRequest.StoredRead, Destination: destination));
                continue;
            }

            if (!load.Blocked && (now < load.Due) && ((room == load.Room) || ((now - load.At) < least))) { continue; }
            if (LandsAhead && (started >= SdfMeshTier.FirstsPerFrame)) { continue; }
            m_reloads.RemoveAt(index: at);
            ScheduleLoad(group: group);
            started++;
        }
        return request;
    }
    // Whether the library or its store holds a planned group's mesh: of its geometry, or for a dynamic group of its
    // form, baked at another pose.
    private bool Stores(Group group, UInt128 identity) => (Library.Holds(geometry: group.Sealed, identity: identity) || (group.Dynamic && Library.HoldsForm(form: group.Form, identity: identity)));
    // Whether the store holds a mesh of a dynamic group's form under the group's identity, which loads in place of its
    // own geometry's (Begin).
    private bool HoldsForm(Group group) => (group.Dynamic && (Library.Disk?.Holds(geometry: SdfMeshLibrary.FormGeometry(form: group.Form), identity: group.Identity) ?? false));

    // What a static plan's rung at one tier is keyed by in the store, or that no rung stands there (nothing rides its slot).
    private readonly record struct RungKey(bool Known, bool Exists, SdfMeshGeometry Sealed);
    // The rung keys, at every tier, of a static shape that reads an operand (StoresRung), and the inputs they were planned
    // under: the far distance and, for a shape whose geometry reads sampled fields, the sampled set. Every retier asks
    // through a freshly planned group, so the memo is the bake's, by shape, and outlives a program change that keeps the
    // shape; Restart forgets the shapes no listed group holds once it has placed its groups (ForgetRungKeys).
    private sealed class RungKeys(float far, SdfSampledSet? sampled) {
        public RungKey[] Keys { get; } = new RungKey[(SdfMeshTier.Last + 1)];
        public float Far { get; } = far;
        public SdfSampledSet? Sampled { get; } = sampled;
    }

    private readonly Dictionary<UInt128, RungKeys> m_rungKeys = [];
    // How many listed groups hold each shape, moved by Group.Listed alone: the memo above keeps a shape exactly while one
    // does (ForgetRungKeys). Under the gate, as the group list is.
    private readonly Dictionary<UInt128, int> m_listedShapes = [];

    private void ListShape(UInt128 shape, int by) {
        ref var count = ref System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(dictionary: m_listedShapes, exists: out _, key: shape);

        count += by;
        if (count <= 0) { _ = m_listedShapes.Remove(key: shape); }
    }
    // Forgets the rung keys of every shape no listed group holds (m_listedShapes), after a restart has placed its groups:
    // with `retired`, the groups a restart that keeps the rest retired, the shapes of those alone, which a group it left
    // standing may still hold; without, every shape the memo holds.
    private void ForgetRungKeys(List<Group>? retired) {
        if (m_rungKeys.Count == 0) { return; }
        if (retired is not null) {
            foreach (var group in retired) {
                if (!m_listedShapes.ContainsKey(key: group.Shape)) { _ = m_rungKeys.Remove(key: group.Shape); }
            }
            return;
        }
        foreach (var shape in m_rungKeys.Keys) {
            if (!m_listedShapes.ContainsKey(key: shape)) { _ = m_rungKeys.Remove(key: shape); }
        }
    }
    // Whether the store holds a planned group's rung at a tier. A tier decision asks this of every rung it passes over on
    // the way to the one it takes, on the frame's thread, so the answer hashes no instruction: a dynamic group's rung is
    // asked by its form at that tier (SdfMeshBakeGroup.FormAt), which every dynamic mesh is held under whatever pose
    // baked it, and a static group's by its geometry at that tier (SdfMeshBakeGroup.SealedAt). Only a static group that
    // reads an operand, whose snapped pose moves with the tier's cell, plans the rung in full (RungOf), once a tier, and
    // keeps the key in its memo. Null when nothing rides the slot at that tier, which only that planning finds.
    private bool? StoresRung(Group planned, int tier, UInt128 identity) {
        if (planned.Dynamic) { return Library.HoldsForm(form: planned.FormAt(tier: tier, transforms: m_slotPoses), identity: identity); }
        if (planned.SealedAt(tier: tier) is { } sealedAt) { return Library.Holds(geometry: sealedAt, identity: identity); }
        if (((uint)tier) > ((uint)SdfMeshTier.Last)) {
            if (RungOf(group: planned, tier: tier) is not { } clamped) { return null; }
            clamped.Retired = true;
            return Stores(group: clamped, identity: identity);
        }
        var readsSampled = (planned.SampledSnapshots.Length > 0);

        if (!m_rungKeys.TryGetValue(key: planned.Shape, value: out var keys) || (keys.Far != m_planDistance) || (readsSampled && !ReferenceEquals(objA: keys.Sampled, objB: m_sampled))) {
            m_rungKeys[planned.Shape] = keys = new RungKeys(far: m_planDistance, sampled: (readsSampled ? m_sampled : null));
        }
        ref var key = ref keys.Keys[tier];

        if (!key.Known) {
            if (RungOf(group: planned, tier: tier) is { } rung) {
                rung.Retired = true;
                key = new RungKey(Known: true, Exists: true, Sealed: rung.Sealed);
            } else {
                key = new RungKey(Exists: false, Known: true, Sealed: default);
            }
        }
        return (key.Exists ? Library.Holds(geometry: key.Sealed, identity: identity) : null);
    }
    // A planned group planned again at another tier, as Plan would plan it at the latest prepared frame; null when
    // nothing rides its slot any more.
    private Group? RungOf(Group group, int tier) {
        if (m_program is not { } program) { return null; }

        var plans = new List<Group> { group };

        _ = SdfMeshBakeGroup.Refresh(
            create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
            farDistance: m_planDistance,
            groups: plans,
            program: program,
            sampled: m_sampled,
            stale: static _ => true,
            tier: _ => tier,
            transforms: m_slotPoses
        );

        return (ReferenceEquals(objA: plans[0], objB: group) ? null : plans[0]);
    }
    // The nearest rung of a planned group's ladder the store holds, coarser first, for a bake that starts from its stored
    // rungs and a group whose own rung the store lacks; null for any other bake, a group whose rung is held, or a shape
    // the store holds no rung of, which bakes. The rung answered draws at once, a warm start, and the tier decisions then
    // ask the plan's tier as they ask any group's demand (Retier), baking it under the budget if the store lacks it.
    private Group? StoredRung(Group planned, UInt128 identity) {
        if ((Library.Policy != SdfMeshCachePolicy.Stored) || planned.Live || Stores(group: planned, identity: identity)) { return null; }
        for (var step = 1; (step <= SdfMeshTier.Last); step++) {
            var coarser = (planned.Tier + step);
            var finer = (planned.Tier - step);

            if ((coarser > planned.CoarsestTier) && (finer < planned.FinestTier)) { break; }
            foreach (var tier in ((ReadOnlySpan<int>)[coarser, finer])) {
                if ((tier > planned.CoarsestTier) || (tier < planned.FinestTier) || (StoresRung(identity: identity, planned: planned, tier: tier) != true) ||
                    (RungOf(group: planned, tier: tier) is not { } rung)) { continue; }
                CountRungMissed(asked: planned, drawn: rung.Tier, why: "plan");
                rung.FirstDetailOwed = planned.FirstDetailOwed;
                rung.DemandPixel = planned.DemandPixel;
                return rung;
            }
        }
        return null;
    }
    // The stored rung a bake that bakes what its demand asks (SdfMeshCachePolicy.Demand, and Stored past its warm start)
    // takes in place of a tier the library and the store lack, so a boot over a store an earlier run warmed bakes only
    // what no rung of the shape answers. For a finer tier (a retier, a first detail, an arrival, drawn being int.MaxValue
    // for one drawing nothing) it is the nearest stored rung finer still, which shows every detail the demand asks. A
    // first detail with none takes the stored rung nearest the tier asked between it and the floor it raises: the first
    // detail is the arrival's own step, outside the budget, so whatever it would bake past the store is left to the
    // tier decisions, which ask the rest as an owed finer tier under the budget. For a coarser tier (a spare tier given
    // back, or one followed) it is the nearest stored rung between the tier drawn and the one asked; where the region's
    // budget presses for the bytes (`pressed`), else the nearest coarser than the one asked, since any stored rung
    // coarser than the tier drawn frees them without a bake. Nothing else lands past the tier asked: the group would owe
    // the finer tier back at once, and the decisions would cycle between the two rungs. Null for live geometry, a tier
    // the store holds, a ladder bake, or a shape the store holds no such rung of, which bakes.
    private Group? DemandRung(Group planned, UInt128 identity, int drawn, bool pressed = false) {
        if ((Library.Policy == SdfMeshCachePolicy.Ladder) || planned.Live || (Library.Disk is not { } disk) || Stores(group: planned, identity: identity) ||
            (planned.Dynamic && disk.Holds(geometry: SdfMeshLibrary.FormGeometry(form: planned.Form), identity: identity))) { return null; }

        var finer = (planned.Tier < drawn);

        for (var tier = (planned.Tier - 1); (tier >= (finer ? planned.FinestTier : (drawn + 1))); tier--) {
            if (StoredRungAt(identity: identity, planned: planned, tier: tier) is { } rung) { return rung; }
        }
        if (finer) {
            if (!planned.FirstDetail) { return null; }
            for (var tier = (planned.Tier + 1); (tier < drawn); tier++) {
                if (StoredRungAt(identity: identity, planned: planned, tier: tier) is { } rung) { return rung; }
            }
            return null;
        }
        if (!pressed) { return null; }
        for (var tier = (planned.Tier + 1); (tier <= planned.CoarsestTier); tier++) {
            if (StoredRungAt(identity: identity, planned: planned, tier: tier) is { } rung) { return rung; }
        }
        return null;
    }
    // A planned group planned again at another tier when the library or the store holds that rung, carrying the plan's
    // demand; null otherwise.
    private Group? StoredRungAt(Group planned, int tier, UInt128 identity) {
        if ((StoresRung(identity: identity, planned: planned, tier: tier) != true) || (RungOf(group: planned, tier: tier) is not { } rung)) { return null; }
        Library.Cache.Count(kind: SdfMeshCache.RungsTaken);
        rung.FirstDetailOwed = planned.FirstDetailOwed;
        rung.DemandPixel = planned.DemandPixel;
        rung.DemandedTier = planned.DemandedTier;
        return rung;
    }

    // What keeps a ladder bake's ladders from full, as its latest tier decision found it (FillLadders): the rungs in
    // flight, the ladders with a rung still to bake, the groups not yet drawing their own tier (still landing, or a
    // replacement or first detail standing in their place), and the first group that holds, by its state.
    private readonly record struct LadderHold(int InFlight, int Owed, int Waiting, string? First) {
        public bool Holds => ((InFlight > 0) || (Owed > 0) || (Waiting > 0));

        public override string ToString() => string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{InFlight} rung(s) in flight, {Owed} ladder(s) with a rung to bake, {Waiting} group(s) not yet drawing their own tier{((First is null) ? string.Empty : $"; first: {First}")}");
    }

    // The rungs a stored-only bake missed for each geometry of a sampled field's reader, with the geometry that hashed
    // the snapshots, until the field moves past them (ReclassifyReaderMisses). Under the gate.
    private readonly Dictionary<SdfMeshGeometry, (SdfMeshGeometryBuilder Geometry, int Misses)> m_readerMisses = [];

    // Counts and reports a rung a stored-only bake asked that the store lacked, which the drawn tier stands in for: the one
    // place RungsMissed is counted, so every miss of a sampled field's reader is on the record its field's move reads.
    // Under the gate.
    private void CountRungMissed(Group asked, int drawn, string why) {
        Library.Cache.Count(kind: SdfMeshCache.RungsMissed);
        SdfMeshBakeReport.RungMissed(drawn: drawn, group: asked, residency: Residency, why: why);
        if (!asked.Geometry.ReadsSampled) { return; }
        m_readerMisses[asked.Sealed] = (asked.Geometry, (m_readerMisses.TryGetValue(key: asked.Sealed, value: out var held) ? (held.Misses + 1) : 1));
    }
    // Moves to RungsMissedLive the misses of every reader geometry whose snapshots the frame's sampled set no longer holds:
    // the world moved the field past the state they were planned at, which makes that geometry live. Under the gate, on
    // the frame's thread, when the sampled set moved (Revisit).
    private void ReclassifyReaderMisses(Puck.SignedDistance.SdfSampledSet sampled) {
        if (m_readerMisses.Count == 0) { return; }

        List<SdfMeshGeometry>? moved = null;

        foreach (var (geometry, (builder, misses)) in m_readerMisses) {
            if (builder.SampledMatches(sampled: sampled)) { continue; }
            Library.Cache.Add(amount: misses, kind: SdfMeshCache.RungsMissedLive);
            SdfMeshBakeReport.RungsMissedLive(geometry: geometry, misses: misses, residency: Residency);
            (moved ??= []).Add(item: geometry);
        }
        foreach (var geometry in (moved ?? [])) { _ = m_readerMisses.Remove(key: geometry); }
    }
    // Starts, for each geometry a done group draws, the next rung of its ladder the store lacks, coarsest first, at most
    // SdfMeshTier.MaxInFlight at once, and answers what still holds the ladders. A rung bakes in its group's place as a
    // tier's replacement does, drawing the group's mesh meanwhile, and gives the place back when it is done
    // (FinishFill); one that left the list unfinished is let go and its rung looked at again. Under the gate, on the
    // frame's thread, at a tier decision.
    private LadderHold FillLadders(int fills) {
        var owed = 0;
        var waiting = 0;
        string? first = null;

        for (var index = 0; (index < m_groups.Count); index++) {
            var group = m_groups[index];

            // Live geometry takes another shape at each step of its input, so its other rungs are no later boot's to find.
            // A rung being filled stands in its group's place and is counted among the fills.
            if (group.Retired || group.Live || group.Fill || (Selection is not null)) { continue; }
            // A group still landing, or one a replacement stands in for, is walked once it draws its own tier.
            if (!group.Done || group.RetryPending || (group.Replaces is not null) || group.Ahead || group.FirstDetailOwed) {
                waiting++;
                first ??= group.State();
                continue;
            }
            var ladders = group.Generation.Ladders;
            var key = (group.LadderKey ?? group.Sealed);

            if (!ladders.TryGetValue(key: key, value: out var ladder)) { ladders.Add(key: key, value: ladder = new Ladder(coarsest: group.CoarsestTier)); }
            if ((ladder.Next < group.FinestTier) || (ladder.Filling is not null)) { continue; }
            if (ladder.WaitsForRoom) {
                // Even an empty host cannot finish this upgrade under the current profile. Leave it
                // parked for a profile change. A temporary shortfall still holds the release open.
                if (group.DrawsOwn && ladder.BeyondCapacity) { continue; }
                owed++;
                first ??= $"group={group.Selector} tier={ladder.Next} waits for host room";
                continue;
            }
            if (fills >= SdfMeshTier.MaxInFlight) {
                owed++;
                first ??= group.State();
                continue;
            }
            while (ladder.Next >= group.FinestTier) {
                var tier = ladder.Next;

                if (ladder.Advance(bake: this, group: group, outcome: (group.EmptyResult ? SdfProductOutcome.Empty : SdfProductOutcome.Pending))) { continue; }
                if ((ladder.Failure is not null) || (RungOf(group: group, tier: tier) is not { } rung)) {
                    if (ladder.Failure is null) { ladder.Miss(group: group, reason: "no plan"); }
                    owed++;
                    first ??= (ladder.Failure ?? group.State());
                    break;
                }
                rung.Filling = ladder;
                ladder.Filling = rung;
                m_fillsStarted++;
                fills++;
                _ = StartReplacement(group: rung, index: index, old: group);
                break;
            }
        }
        return new LadderHold(First: first, InFlight: fills, Owed: owed, Waiting: waiting);
    }
    private void WriteFill(Group group, SdfMeshStore disk, SdfMesh mesh, int[] materials) {
        if (!group.QueueWork()) { mesh.Release(); return; }
        group.Contouring = true;
        var peak = (group.Memory.Bytes + SdfMeshStoreCodec.PayloadSize(mesh, exact: false).Peak);

        EnqueueStage(group, urgent: true, admission: new JobAdmission(memory: group.Memory, peak: peak), dropped: () => mesh.Release(), work: () => {
            var written = false;
            var lost = false;
            var deferred = false;

            try {
                if (!group.Retired && StageCodeCurrent(group: group)) {
                    // The library claim keeps the payload alive but its planes may have gone
                    // idle since the take. Restore and pin them before opening a new entry.
                    using var held = mesh.Hold();

                    lost = mesh.Lost;
                    deferred = (!held.Readable && !lost);
                    if (held.Readable) {
                        var key = (group.Dynamic ? SdfMeshLibrary.FormGeometry(form: group.Form) : group.Sealed);

                        written = disk.Write(group.Identity, key, mesh, materials, workspace: group.Memory);
                    }
                }
            } catch {
                mesh.Release();
                throw;
            }
            // The stage's claim on the mesh passes to its publication, which lets it go once the draw is decided.
            Publish(group: group, site: SdfMeshBakeReport.Gate.Land, apply: () => {
                try {
                    group.Contouring = false;
                    if (GroupList.Holds(group: group)) {
                        // A failed restore invalidated the library take. Start as a miss, just
                        // as if it had failed before StartReplacement took the mesh.
                        if (deferred) { WriteFill(group: group, disk: disk, mesh: mesh.Acquire(), materials: materials); return; }
                        if (lost) { CountStarted(how: Start(group: group)); return; }
                        if (!group.Fill) { CompleteDraw(group, SdfProductOutcome.Ready, mesh.Acquire(), numbering: new SdfMeshNumbering(materials, Closed: false)); } else { CompleteDraw(group, (written ? SdfProductOutcome.Ready : SdfProductOutcome.Failed), reason: (written ? null : "store write failed")); }
                    }
                } finally {
                    mesh.Release();
                }
            });
        });
    }
    // A completed worker may have failed or released its product without a store entry.
    private void FinishFill(Group fill, Group replaced, int index) {
        var ladder = fill.Filling!;

        fill.LeaveLadder();
        if ((fill.Generation == m_generation) && (fill.Tier == ladder.Next)) {
            if (ladder.Advance(bake: this, group: fill, outcome: fill.CpuOutcome)) {
                Library.Cache.Count(kind: SdfMeshCache.RungsFilled);
            } else if (fill.Room.Refused) {
                // A rung the host refused room for is no attempt: the ladder holds it until the room returns.
                ladder.AwaitRoom();
                AwaitRoom(holder: replaced, ladder: ladder, room: fill.Room, resume: RoomResume.Ladder);
            } else {
                ladder.Miss(group: fill, reason: (fill.Outcome ?? $"{fill.CpuOutcome} without a stored result"));
            }
        }
        GiveBack(index: index, replaced: replaced, replacement: fill);
    }
}
