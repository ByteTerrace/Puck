using System.Globalization;
using System.Numerics;
using Puck.Abstractions;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The replacements in flight: another tier (Retier), an evicted detail's floor (Evict) or a ladder's rung (FillLadders). The
    // replaced group draws until the replacement lands and its words stand in the mesh region (FinishReplacements).
    //
    // Invariant: a listed group with a group it replaces (Group.Replaces) is on this list. StartReplacement is the one
    // writer of Replaces and adds the group here; FinishReplacements finds each one at the place the group list records for
    // it (Group.Index), never at the index it was started at, since a restart that keeps a replacement mid-bake sets it at
    // its new program's index; one left standing off this list is finished by nothing and holds a ladder bake forever.
    private readonly List<Group> m_replacing = [];

    // The groups that still owe a finer tier, as of the latest decision, the worst owed error among
    // them in display pixels and the longest owed interval in frames; the worst of each before every group first landed
    // (the warm-up, NoteOwed) and since; and the finer tiers that landed, those the library already held among them.
    private int m_tiersOwed;
    private readonly int[] m_tiersDropped = new int[(int)TierDecline.Room + 1];
    private float m_owedError;
    private int m_owedFrames;
    private float m_warmupWorstOwedError;
    private int m_warmupWorstOwedFrames;
    private float m_worstOwedError;
    private int m_worstOwedFrames;
    // Whether every group has landed once: the reading's all-landed, after which the worst owed figures are the settled
    // scene's.
    private bool m_landedAll;
    private int m_retiers;
    private int m_retiersReused;

    private readonly List<(float Pixel, int Index, int Tier)> m_retierCandidates = [];
    // The floors planned on arrival that have landed, as the latest decision found them, finest demand first, which start
    // their demanded tier from that decision on (StartFirsts), and the next of them to start; how many such floors still
    // owe it, which the bake owes the frame (Owes); and the first details that landed.
    private readonly List<(float Pixel, int Index, Group Floor)> m_firstCandidates = [];
    private int m_firstNext;
    private int m_firstDetailsOwed;
    private int m_floorsRaised;

    // The frames since Retier last decided the tiers, which it does once a measure (SdfMeshTier.MeasureFrames).
    private int m_decideFrames;
    private long m_recoveryRevision;
    // The frames in a row Retier has left the detail alone, counted up to SdfMeshTier.SettleFrames; read off the
    // frame's thread (DetailSettled).
    private int m_detailQuiet;
    // The residency's mesh region as the frame's thread last read it (ObserveResidency): the bytes the frame's draws
    // name, and the meshes it refuses. Its limit bounds the budget through the grant (SdfResidencyGrant.Budget).
    private long m_regionNamedBytes;
    private int m_regionRefused;
    // The groups drawing a finer tier than their demand asks and the finer tiers the budget held back, as of the
    // latest frame; the coarser tiers landed; and the half rungs every demand is coarsened by (SdfMeshTier.Biased):
    // the presentation's one bias as the bake last read it from its grant, zero for a bake no residency observes.
    private int m_tiersSpare;
    // The bytes the draws named at the latest decision, and the bytes the spare groups would give back at their demanded
    // tiers (SdfMeshTier.BytesAt): what the draws hold past what the demand asks, which world.residency prints beside them.
    private long m_decidedNamedBytes;
    private long m_spareBytes;
    private int m_tiersHeldBack;
    private int m_coarsened;
    // Unobserved detail handed back to a kept floor without starting work.
    private int m_sparesGiven;
    private int m_bias;
    // The residency's part of its presentation's selector, from the tables that observe the bake (ObserveResidency):
    // the budget its meshes fill and the bias its demand is coarsened by. Null for a bake no residency observes, which
    // has no budget.
    private SdfResidencyGrant? m_detail;

    private readonly List<(long Saving, int Index, int Tier, bool Reserve)> m_spareCandidates = [];

    /// <summary>Gets whether the bake's meshes stand at the detail its demand asks and its mesh region's budget
    /// allows: for <see cref="SdfMeshTier.SettleFrames"/> prepared frames in a row no group was planned again at
    /// another tier, none was landing, none that owes a finer tier was waiting its hold
    /// (<see cref="SdfMeshTier.HoldFrames"/>), and the budget pressed on nothing it can still coarsen. A finer tier
    /// the budget holds back at the most bias, and the slow step that takes a half rung of bias back
    /// (<see cref="SdfMeshTier.BiasQuietFrames"/>), are where the detail rests, not a move still owed.
    /// <see cref="Pending"/> does not cover this: a bake with every group landed still owes the tiers its demand
    /// moved to. Read from any thread.</summary>
    public bool DetailSettled => (Volatile.Read(location: ref m_detailQuiet) >= SdfMeshTier.SettleFrames);

    // The bytes the bake's meshes may fill, as its grant last answered (Retier); no budget for a bake no residency
    // observes. The bytes the finer tiers that budget held back would add, which the next decision asks the selector's
    // room for (SdfResidencyGrant.Budget).
    private long m_regionBudgetBytes = long.MaxValue;
    private long m_regionWantedBytes;

    /// <summary>Returns the tier a plan bakes each group at: the coarsest whose cell stays under half a display pixel at
    /// the group's planned box from the nearest demand point (<see cref="SdfMeshTier.Of"/>, <see cref="SdfMeshDemand.PixelAt(SdfMeshBakeGroup, IReadOnlyList{DynamicTransform})"/>),
    /// a dynamic group's box carried into world space by its slot's transform among <paramref name="transforms"/> and
    /// its pixel read in the slot's units, and a shared geometry's box measured where its copies stand
    /// (<see cref="PlannedPixel"/>), as the frames after measure it (<see cref="Retier(SdfFrame)"/>), under the bias
    /// the mesh region's budget holds (<see cref="SdfMeshTier.Biased"/>). The plan holds the tier to the rungs that
    /// change the group's mesh.</summary>
    /// <param name="generation">The generation whose tier proofs the plan reads.</param>
    /// <param name="transforms">The dynamic transforms the plan is made at.</param>
    /// <param name="copies">Whether the copy index is the planned program's and this thread may read it: the frame's
    /// thread under the gate, once the frame's copies are indexed. A plan made on a build's thread passes
    /// <see langword="false"/> and measures every group by its planned box, and the restart that adopts it plans again
    /// each group whose tier the frame's demand moves; such a plan can also read a frame's demand points mid-update.</param>
    /// <param name="arrives">Whether a planned group arrives with nothing of its own to draw (<see cref="HeldTiers.PlansFloor"/>),
    /// which plans its floor first; <see langword="null"/> plans every group at its demanded tier.</param>
    /// <returns>The function a plan asks each group's tier of.</returns>
    private Func<SdfMeshBakeGroup, int> Tiers(BakeGeneration generation, IReadOnlyList<DynamicTransform> transforms, bool copies = true, Func<SdfMeshBakeGroup, bool>? arrives = null) {
        if (PlannedTier is { } planned) { return planned; }

        // A plan made before any view has been observed knows no demand: it asks each group's floor, never the rung past
        // it a missing demand point would read as, which the first observed frame would bake again finer, unless a far
        // product is owed, which asks the far tier and nothing finer (WithFarTier).
        Func<SdfMeshBakeGroup, int> demanded = (copies
            ? (group => ((Demand.Count == 0) ? Undemanded(group: group) : DemandedTierOf(generation: generation, group: group, pixel: PlannedPixel(group: group, transforms: transforms))))
            : (group => ((Demand.Count == 0) ? Undemanded(group: group) : DemandedTierOf(generation: generation, group: group, pixel: Demand.PixelAt(group: group, transforms: transforms)))));
        if (arrives is null) { return demanded; }
        // A group arriving with nothing of its own to draw plans its floor: its floor tier, or the tier its demand asks
        // where that is coarser still, which is then all it owes. It owes its demanded tier otherwise, which Retier
        // starts once the floor stands, and keeps the floor beside it (Group.KeepFloorOf), which every view far smaller
        // than the one the tier was demanded for draws in its place (SdfMeshBand). A group arriving out of view does the
        // same, ordered behind those in view (RankOf), since a view of it that turns up later small (a screen, a portal,
        // a distant shadow) draws the floor.
        return group => {
            var asked = demanded(arg: group);

            if (!arrives(arg: group) || (asked >= group.FloorTier)) { return asked; }
            ((Group)group).FirstDetailOwed = true;
            return group.FloorTier;
        };
    }
    // Takes an owed error and interval into the warm-up's worst until every group has landed once, and into the settled
    // worst after: a coarse floor drawing beside the camera while its first detail bakes says nothing of the scene once
    // it has landed. The scan runs only until the first time it finds every group landed.
    private void NoteOwed(float error, int frames) {
        if (!m_landedAll) {
            m_landedAll = true;
            foreach (var group in m_groups) {
                if (group.LandedAt == 0) {
                    m_landedAll = false;
                    break;
                }
            }
        }
        if (m_landedAll) {
            m_worstOwedError = MathF.Max(x: m_worstOwedError, y: error);
            m_worstOwedFrames = Math.Max(val1: m_worstOwedFrames, val2: frames);
        } else {
            m_warmupWorstOwedError = MathF.Max(x: m_warmupWorstOwedError, y: error);
            m_warmupWorstOwedFrames = Math.Max(val1: m_warmupWorstOwedFrames, val2: frames);
        }
    }
    // Take one step finer even at the nominal floor. An empty result below
    // that tier settles unless the view itself demands still more detail.
    private static bool MissedFloor(Group group) =>
        group.EmptyResult && group.Replaces is null && group.AtFloor && group.Tier > group.FinestTier;
    // Whether a group the bake held has nothing to draw: none, or one still bringing its floor with nothing shown yet. A
    // planned group whose shape only such groups held plans its floor first (Tiers, HeldTiers.PlansFloor).
    private static bool Arrives(Group? old) => ((old is null) || ((old.Shown is null) && old.AtFloor));

    // The tier a plan of a new program asks of each group: the tier a group the bake held with the planned group's shape
    // stands at, and otherwise what `demanded` asks. A new program moves no demand, so a restart keeps every tier and
    // leaves each move of detail to the tier decisions (Retier, StartFirsts), which keep a finer tier the demand no
    // longer asks while the budget allows and look in the store before they bake: a plan at each group's demanded tier
    // would ask, at every change of the program, whatever tier the demand named at that frame.
    private Func<SdfMeshBakeGroup, int> KeepingHeldTiers(Func<SdfMeshBakeGroup, int> demanded, HeldTiers held) {
        if (PlannedTier is { } planned) { return planned; }
        return group => {
            if (held.Of(group: group) is not { } standing) { return demanded(arg: group); }
            if (standing.FirstDetailOwed) { ((Group)group).FirstDetailOwed = true; }
            return standing.Tier;
        };
    }

    /// <summary>Gets the tier every plan of this bake asks for each group in place of the one its demand points ask
    /// (<see cref="SdfMeshTier"/>), held to the rungs that change the group's mesh; <see langword="null"/>, a residency's
    /// bake, plans by demand. An offline bake with no view (the mesh audit) sets it, since no demand point would plan
    /// every group at its coarsest tier.</summary>
    public Func<SdfMeshBakeGroup, int>? PlannedTier { get; init; }

    // Whether a planned group's tier differs from the one the demand now asks of it.
    private static bool Retiered(SdfMeshBakeGroup group, Func<SdfMeshBakeGroup, int> tiers) =>
        (SdfMeshTier.Clamp(coarsest: group.CoarsestTier, finest: group.FinestTier, tier: tiers(arg: group)) != group.Tier);
    // The metres one display pixel covers at a group's demand box, in the group's own units, from the demand point that
    // sees it finest: a shared geometry where its copies stand, as its priority is measured (MeasureDemand).
    private float MeasurePixel(Group group, out int point) => MeasurePixel(boxes: out _, group: group, point: out point, units: out _, box: out _);
    // The metres one display pixel covers at a group's planned box while a plan is choosing its tier, in the group's own
    // units: a shared geometry's where the frame's copies of it stand, and any other group's at its planned box. On the
    // frame's thread, with the copy index at the planned program's frame (PrepareFrame indexes before it plans).
    private float PlannedPixel(SdfMeshBakeGroup group, IReadOnlyList<DynamicTransform> transforms) => ((CopiesOf(group: group) is { } copies)
        ? CopiesPixel(center: ((group.Low + group.High) * 0.5f), copies: copies, half: Vector3.Abs(value: ((group.High - group.Low) * 0.5f)), point: out _, units: out _)
        : Demand.PixelAt(group: group, transforms: transforms));
    // Whether a view may see one of a shared geometry's copies, its box given in the geometry's own frame.
    private bool CopiesSeen(IReadOnlyList<int> copies, Vector3 center, Vector3 half) {
        for (var at = 0; at < copies.Count; at++) {
            var index = copies[at];
            var (boxCenter, boxHalf) = TransformBox(center: center, half: half, matrix: m_copyPoses[index].Matrix);

            if (Demand.Sees(center: boxCenter, half: boxHalf)) { return true; }
        }
        return false;
    }
    // MeasurePixel, the demand point that sees the group finest, -1 with none, the boxes the measure read (one, or a
    // shared geometry's copies), the fewest units any of them is measured in, which bounds how far the pixel moves as
    // the demand points travel (SdfMeshDemand.Travel), and the one world box it read; null for a shared geometry's.
    private float MeasurePixel(Group group, out int point, out int boxes, out float units, out (Vector3 Center, Vector3 Half)? box) {
        boxes = 1;
        if (CopiesOf(group: group) is not { } copies) {
            var (center, half) = WorldBox(group: group);

            units = UnitsOf(group: group);
            box = (center, half);

            return (Demand.PixelAt(center: center, half: half, point: out point) / units);
        }

        boxes = Math.Max(val1: 1, val2: copies.Count);
        box = null;
        return CopiesPixel(center: group.DemandCenter, copies: copies, half: group.DemandHalf, point: out point, units: out units);
    }
    // The units a group's lattice is in: its slot's for a dynamic group (SdfMeshGeometryBuilder.UnitsOf), metres for any
    // other.
    private float UnitsOf(SdfMeshBakeGroup group) {
        // Read once: a plan made on a build's thread asks a demanded tier while the frame's thread may replace the array.
        var poses = m_slotPoses;

        return ((group.Dynamic && ((uint)group.Slot < (uint)poses.Length)) ? SdfMeshGeometryBuilder.UnitsOf(transform: poses[group.Slot]) : 1f);
    }
    // The metres one display pixel covers at a shared geometry's box, given in the geometry's own frame, from the demand
    // point that sees one of its copies finest, in the geometry's units; infinity, and no point, with no copy. Also the
    // fewest units a copy is measured in.
    // Box queries share the demand's bounded projection cache, including the later bounds query for the selected tier.
    private float CopiesPixel(IReadOnlyList<int> copies, Vector3 center, Vector3 half, out int point, out float units) =>
        CopiesPixel(copies: copies, center: center, half: half, point: out point, units: out units, priority: out _);

    private float CopiesPixel(IReadOnlyList<int> copies, Vector3 center, Vector3 half, out int point, out float units, out float priority) {
        var finest = float.PositiveInfinity;

        point = -1;
        units = float.PositiveInfinity;
        priority = 0f;
        for (var at = 0; (at < copies.Count); at++) {
            var copy = copies[at];
            var (copyCenter, copyHalf, copyUnits) = CopyBox(center: center, copy: copy, half: half);
            var displayPixel = Demand.PixelAt(center: copyCenter, half: copyHalf, point: out var seen);
            var pixel = displayPixel / copyUnits;

            priority = MathF.Max(priority, Demand.RankPixel(displayPixel, copyCenter, copyHalf));
            units = MathF.Min(x: units, y: copyUnits);
            if (pixel < finest) {
                finest = pixel;
                point = seen;
            }
        }
        if (!float.IsFinite(f: units)) { units = 1f; }

        return finest;
    }
    // Reconciles group ownership after the draw decision. An unusable candidate gives the place back to the
    // predecessor. A ready one releases it only after it has the draws.
    private void FinishReplacements() {
        for (var at = (m_replacing.Count - 1); (at >= 0); at--) {
            var group = m_replacing[at];
            var index = group.Index;

            if (!GroupList.Holds(group: group) || (group.Replaces is not { } replaced)) {
                m_replacing.RemoveAt(index: at);
                continue;
            }
            if (group.Fill) {
                if (!group.Done) { continue; }
                m_replacing.RemoveAt(index: at);
                if (group.FillingFloor || group.FillingTrace) {
                    if (group.FillingTrace && replaced.ProbeCandidate is null) { m_traceUnavailable++; }
                    // A floor or a trace the host refused room for is asked again once the room returns.
                    if (group.Room.Refused) { AwaitRoom(holder: replaced, room: group.Room, resume: (group.FillingFloor ? RoomResume.Floor : RoomResume.Trace)); }
                    GiveBack(group, replaced, index);
                }
                else { FinishFill(fill: group, index: index, replaced: replaced); }
                continue;
            }
            if (!group.Done || group.RetryPending || group.Ahead) { continue; }
            m_replacing.RemoveAt(index: at);
            // A finer rung taken because the replaced one meshed nothing takes its place whatever it meshed, so the next
            // decision steps down from it (MissedFloor).
            var placementGiveBack = group.PlacementRefused && replaced.Shown is { } prior &&
                m_observedTables is { } tables && PlacementOf(tables, prior) == AheadState.Stands;
            if (((group.Failed || group.ShapeRefused || placementGiveBack || group.EmptyResult) &&
                replaced is { DrawsOwn: true, Shown: not null }) || (group.EmptyResult && group.Tier > replaced.Tier)) {
                // The replaced group keeps drawing, and a finer tier is not tried until the demand asks another; the
                // replacement retires, letting go of the floor it kept.
                // One the host refused room for is declined until that room returns (AwaitRoom), the others until the
                // demand asks another tier.
                replaced.DeclinedTier = group.CpuOutcome switch {
                    SdfProductOutcome.Empty => TierDecline.Empty,
                    SdfProductOutcome.Failed => TierDecline.Failed,
                    _ when group.Room.Refused => TierDecline.Room,
                    SdfProductOutcome.ShapeRefused => TierDecline.ShapeRefused,
                    _ => TierDecline.PlacementRefused,
                };
                if (replaced.DeclinedTier == TierDecline.Room) { AwaitRoom(holder: replaced, room: group.Room, resume: RoomResume.Decline); }
                GiveBack(index: index, replaced: replaced, replacement: group);
                continue;
            }
            if (group.Shown is not null && replaced.EmptyResult && replaced.AtFloor && group.Tier < replaced.Tier) {
                Interlocked.Increment(ref m_promotedFloors);
            }
            // The landed mesh replaces the drawn one: the replaced group retires here, its one place, and releases its mesh
            // once its last work ends. The tier the group's draws carry is its own from now on (FrameAccess.TierOf), a
            // change of what the dresser reads, so the product revision moves.
            m_retiredGroups.Add(item: replaced);
            replaced.Retired = true;
            group.Replaces = null;
            Touch(group: group);
            if (group.Evicted) {
                if (group.Shown is not null) {
                    m_evicted++;
                    m_evictedBytes -= group.RetierDeltaBytes;
                }
            } else {
                if (group.FirstDetail) { m_floorsRaised++; } else if (group.Tier > replaced.Tier) { m_coarsened++; } else { m_retiers++; }
                if (group.Stored) { m_retiersReused++; }
            }
            group.FirstDetail = false;
            group.RetierDeltaBytes = 0L;
            NoteOwed(error: 0f, frames: group.OwedFrames);
            group.OwedFrames = 0;
        }
    }
    // Once every SdfMeshTier.MeasureFrames frames decides the tiers from the demand the frame before measured
    // (MeasureDemands, joined before this frame was prepared): every count of frames below then advances by the frames
    // since the last decision. A decision
    // reads the demanded tier of each group the demand watch attends (Attend), from the pixel its demand was last
    // measured at, against the one it draws, counts the debt, and plans again at the demanded tier each
    // landed group that has owed a finer one for SdfMeshTier.HoldFrames frames, the finest demand first, at most
    // SdfMeshTier.MaxInFlight at once: the replacement bakes (or lands from the library) while the coarser mesh draws.
    // Detail is budgeted by demand inside the budget the presentation's selector grants this residency
    // (SdfResidencyGrant.Budget): what its draws name, what its finer tiers in flight are expected to add, and its part
    // of the room every residency shares. A finer tier starts only while
    // the bytes the frame's draws name, with those the finer replacements in flight are expected to add, leave it room.
    // What a replacement adds is known once it lands, so the expectation is the surface's scaling
    // (SdfMeshTier.BytesAt) held to one part in SdfMeshTier.ReplacementShare of the budget, and the pressure below is
    // read from the bytes the draws name, never from an expectation. The budget presses while the draws name more than
    // it holds, or a finer tier waits and they name within one replacement of it: the groups drawing a finer tier than
    // their demand asks (spare) are then planned again at the demanded one, the largest saving first, until the draws
    // are expected two replacements under the budget. When it has pressed for SdfMeshTier.HoldFrames frames with no
    // spare group left, landing or waiting its hold, in this residency or any other, the demand itself is past the
    // budget and the selector coarsens every demand half a rung (SdfResidencySelector, read into m_bias) while a half rung
    // still moves some residency's demand (SdfDetailReport.Floored), which makes
    // the groups farthest past their rung spare. It takes the bias back half a rung once the bytes every residency's
    // draws would name with every demand half a rung finer and every spare group coarsened have stayed under that same
    // mark, with nothing owed or in flight, for the quiet wait. With room to spare, ordinary visible
    // meshes keep their finer tiers. Authored reserves release theirs even with room. Under the gate,
    // on the frame's thread.
    private void Retier(SdfFrame frame) {
        AttendFarDemand();
        if (++m_decideFrames < SdfMeshTier.MeasureFrames) {
            _ = StartFirsts(frame: frame, inFlight: out _);
            return;
        }

        var elapsed = m_decideFrames;

        m_decideFrames = 0;

        var speculative = Math.Min(m_regionNamedBytes, PriceSelection(frame));
        var named = m_regionNamedBytes - speculative;
        var recovery = m_detail?.Selector.RecoveryRevision ?? 0L;
        var recovered = m_recoveryRevision != recovery;
        m_recoveryRevision = recovery;
        var bias = m_bias;
        var inFlight = 0;
        // The replacements baked and landing ahead of the draws: they add no bake work, so they do not count
        // against the most in flight, and a wave the library holds starts whole and takes the draws together. A
        // replacement that took the library's mesh at its start (Group.Took) is not counted: it moves the detail
        // between meshes already held, which no bake has to settle, and takes the draws with its wave.
        var landing = 0;
        var coarsening = 0;
        // The bytes the draws name once every finer replacement in flight has landed, which another must fit beside,
        // and the bytes the coarser ones in flight free.
        var filled = named;
        var freed = 0L;

        // A floor's first detail is the arrival's own bake, as a first plan's is: its bytes are what its demand asks,
        // read from the draws once it lands, and it holds no budgeted replacement back.
        var firstsInFlight = 0;

        // The rungs a ladder bake fills are outside the budget and the draws: they land in the store alone.
        var fills = 0;

        foreach (var group in m_replacing) {
            if (group.Fill) {
                fills++;
                continue;
            }
            if (group.FirstDetail) {
                if (!group.Took) { firstsInFlight++; }
                continue;
            }
            if (!group.Done) { inFlight++; } else if (!group.Took) { landing++; }
            if (group.RetierDeltaBytes > 0L) {
                filled = filled.AddSaturating(right: group.RetierDeltaBytes);
            } else {
                coarsening++;
                freed -= group.RetierDeltaBytes;
            }
        }

        var budget = m_detail?.Budget(m_regionNamedBytes, filled.AddSaturating(speculative), m_regionWantedBytes, speculative) ?? long.MaxValue;
        var replacement = (budget / SdfMeshTier.ReplacementShare);
        var target = (budget - (2L * replacement));

        m_regionBudgetBytes = budget;

        var candidates = m_retierCandidates;
        var spare = m_spareCandidates;
        var owed = 0;
        var error = 0f;
        var frames = 0;
        var spares = 0;
        var sparesWaiting = 0;
        // The bytes every spare tier would give back at its demanded tier, those still waiting their hold included.
        var spareSaving = 0L;
        // The groups that owe a finer tier and wait their hold, and whether the budget presses on something it can
        // still coarsen: with a replacement started or in flight, what keeps the detail from settled.
        var owedWaiting = 0;
        var pressing = false;

        var firsts = m_firstCandidates;
        var firstsOwed = 0;

        candidates.Clear();
        spare.Clear();
        firsts.Clear();
        Array.Clear(m_tiersDropped);

        // Only the groups the demand watch measured or the list set since they last stood (Attend): every other group
        // demands the tier it draws, with nothing owed and nothing in flight, so it adds nothing below.
        var attention = m_attention;
        var kept = 0;

        SdfResidencyWork.ProcessWork.Add(kind: SdfResidencyWork.TierGroups, amount: attention.Count);
        for (var at = 0; (at < attention.Count); at++) {
            var group = attention[at];

            if (group.Retired || !group.Listed || !group.HasDemandBox) {
                attention.Drop(group: group);
                continue;
            }
            if (float.IsNaN(group.DemandPixel)) { group.DemandPixel = MeasurePixel(group, out _); }

            var index = group.Index;
            var pixel = group.DemandPixel;
            group.ViewTier = ViewTierOf(group, pixel, bias);
            var demanded = DemandedTierOf(group: group, pixel: pixel);
            // The tier a frame draws is the replaced group's while a replacement is still to land, read as the rung whose
            // mesh it is (CanonicalTier): a stored rung a coarser one equals owes and spares nothing against that one.
            var resident = CanonicalTier(group: group, tier: (group.Replaces ?? group).Tier);
            var reserve = demanded > resident && InReserve(group);
            if (demanded > resident && (reserve || float.IsPositiveInfinity(pixel))) {
                // An unseen reader can return on a cut. Prefer the exact held floor and avoid a
                // new bake unless an authored reserve explicitly asks to release the detail.
                if (group.FloorDrawable && !group.Live) {
                    demanded = Math.Clamp(group.KeptFloorTier, resident, demanded);
                } else if (!reserve) {
                    demanded = resident;
                }
            }

            // A reader needs a surface even if a coarse cell stepped over the
            // entire part. A missing floor with no reader waits for demand.
            if (!float.IsPositiveInfinity(pixel) && MissedFloor(group: group)) { demanded = Math.Min(val1: demanded, val2: (resident - 1)); }
            else if (group.CurrentFloor is not null && !group.FloorDrawable) { demanded = Math.Min(demanded, resident); }

            Decide(group: group, index: index, pixel: pixel, demanded: demanded, resident: resident, reserve: reserve);
            if ((demanded == resident) && !group.FirstDetailOwed && (group.Replaces is null)) {
                attention.Drop(group: group);
                continue;
            }
            attention.Keep(at: kept++, group: group);
        }
        attention.Truncate(count: kept);
        SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.TierDecisions);

        // Reads one group's demanded tier against the one it draws: a first detail it owes, a finer tier it owes or a
        // coarser one it could give back, each counted and, past its hold, a candidate.
        void Decide(Group group, int index, float pixel, int demanded, int resident, bool reserve) {
            group.FarHeldBack = false;
            if (demanded != group.DemandedTier || (recovered && group.DeclinedTier == TierDecline.Evicted)) {
                group.DemandedTier = demanded;
                group.DeclinedTier = TierDecline.None;
                group.OwedFrames = 0;
                group.SpareFrames = 0;
            }
            if (group.RetryPending || group.Failed || group.ShapeRefused || group.PlacementRefused) {
                if (!group.RetryPending) { group.FirstDetailOwed = false; }
                return;
            }
            // A floor planned on arrival starts its demanded tier once it has landed, with no hold, whatever the budget:
            // the arrival's detail is what a first plan at the demanded tier would have baked.
            if (group.FirstDetailOwed) {
                if (demanded >= group.Tier) {
                    group.FirstDetailOwed = false;
                } else {
                    firstsOwed++;
                    // A floor a copy waits on (StandIns) starts its detail ahead of every other.
                    if (group.Done && (group.Replaces is null) && !group.Ahead) { firsts.Add(item: ((AwaitedByStandIn(group: group) ? float.NegativeInfinity : pixel), index, group)); }
                    return;
                }
            }
            if (demanded >= resident) {
                group.OwedFrames = 0;
                if ((demanded == resident) || (group.Mesh is null)) {
                    group.SpareFrames = 0;
                    return;
                }
                spares++;
                group.SpareFrames += elapsed;
                if (!group.Done || (group.Replaces is not null) || group.DeclinedTier != TierDecline.None || group.Ahead) { return; }

                var bytes = group.PlacedBytes;
                var saving = (bytes - SdfMeshTier.BytesAt(bytes: bytes, from: resident, to: demanded));

                // Counted whether or not the group has waited its hold: what every spare tier would give back.
                spareSaving = spareSaving.AddSaturating(right: saving);
                if (!StoodHold(frames: group.SpareFrames, elapsed: elapsed)) {
                    sparesWaiting++;
                    return;
                }
                spare.Add(item: (saving, index, demanded, reserve));
                return;
            }
            group.SpareFrames = 0;
            // A group whose product at its tier has not landed draws nothing at that tier: it waits as an arrival (a hole,
            // which the floor line counts), not as a tier owed, so its hold starts once it lands. The debt is a mesh a
            // frame draws coarser than its demand: a group that meshed nothing owes its finer rung but adds no error.
            var drawing = (group.Replaces ?? group);

            // A terminal attempt leaves its predecessor drawing. This demand has an answer until it asks another
            // tier, so it contributes to the declined count instead of keeping the debt clock running.
            if (group.DeclinedTier is TierDecline.None or TierDecline.Evicted && drawing.Done &&
                OptionalUpgrade(group) && (group.DeclinedTier == TierDecline.None || group.DetailHistory.Waiting)) {
                group.OwedFrames = 0;
                m_optionalCandidates.Add((pixel, index, demanded));
                return;
            }
            var declined = group.DeclinedTier;
            if (declined != TierDecline.None) { m_tiersDropped[(int)declined]++; }
            if (!drawing.Done || declined != TierDecline.None) {
                group.OwedFrames = 0;
                return;
            }
            group.OwedFrames += elapsed;
            owed++;
            if (drawing is { DrawsOwn: true, Shown: not null }) {
                error = MathF.Max(x: error, y: (SdfMeshTier.Cell(tier: resident) / pixel));
                frames = Math.Max(val1: frames, val2: group.OwedFrames);
            }
            // A group that meshed nothing owes its finer tier like any other: a finer lattice may find the surface its
            // cells stepped over, and one that finds none takes its place and owes nothing more.
            if (!group.Done || (group.Replaces is not null) || group.Ahead) { return; }
            if (!StoodHold(frames: group.OwedFrames, elapsed: elapsed)) {
                owedWaiting++;
                return;
            }
            candidates.Add(item: (pixel, index, demanded));
        }
        m_tiersOwed = owed;
        m_owedError = error;
        m_owedFrames = frames;
        NoteOwed(error: error, frames: frames);
        m_tiersSpare = spares;
        m_decidedNamedBytes = named;
        m_spareBytes = spareSaving;
        candidates.Sort(comparison: static (left, right) => ((left.Pixel.CompareTo(value: right.Pixel) is var order and not 0) ? order : left.Index.CompareTo(value: right.Index)));

        var replaced = false;
        var heldBack = 0;
        var wanted = 0L;

        firsts.Sort(comparison: static (left, right) => ((left.Pixel.CompareTo(value: right.Pixel) is var order and not 0) ? order : left.Index.CompareTo(value: right.Index)));
        m_firstNext = 0;
        m_firstDetailsOwed = firstsOwed;
        // A replacement keeps the detail unsettled only when it starts a bake or load; one that took the library's mesh at
        // once moves the detail between meshes already held (Group.Took).
        _ = StartFirsts(frame: frame, inFlight: out var firstsStarted);
        replaced = (firstsStarted > 0);
        firstsInFlight += firstsStarted;
        firstsOwed = m_firstDetailsOwed;

        foreach (var (_, index, tier) in candidates) {
            var old = m_groups[index];
            var bytes = old.PlacedBytes;
            var delta = Math.Min(val1: replacement, val2: (SdfMeshTier.BytesAt(bytes: bytes, from: old.Tier, to: tier) - bytes));

            // A finer tier the budget has no room for waits, the finest demand first in line for what is freed, and what
            // it would add is asked of the room the other residencies leave.
            if ((heldBack > 0) || (delta > (budget - filled - speculative))) {
                old.FarHeldBack = true;
                heldBack++;
                wanted = wanted.AddSaturating(right: delta);
                continue;
            }
            if (inFlight >= SdfMeshTier.MaxInFlight) { break; }

            var started = Retier(delta: delta, frame: frame, index: index, old: old, tier: tier);

            if (started == TierStart.None) { continue; }
            if (started == TierStart.Baking) {
                inFlight++;
                replaced = true;
            }
            // One the library held has landed, and the next frame's draws name it.
            filled = filled.AddSaturating(right: delta);
        }
        m_tiersHeldBack = heldBack;
        m_regionWantedBytes = wanted;

        // A mesh the region refuses presses whatever the bytes say: the arena's free runs, not the sum, decide a place.
        var over = ((named > budget) || ((heldBack > 0) && (named > (budget - replacement))) || (m_regionRefused > 0));
        var reclaiming = m_detail?.Selector.HasOffers == true;
        var anySpare = reclaiming;
        // Whether another half rung of bias would relieve nothing this bake draws, which the selector reads as this
        // residency's part in whether a rise could relieve any budget. The walk stops at the first group a rise relieves.
        var floored = ((bias >= SdfMeshTier.MaxBias) || (((m_detail is not null) || over) && !BiasRelieves(bias: bias)));

        if (reclaiming) {
            pressing = true;
        } else if (over) {
            var expected = (named - freed);

            spare.Sort(comparison: static (left, right) =>
                left.Reserve != right.Reserve ? right.Reserve.CompareTo(left.Reserve) :
                right.Saving.CompareTo(left.Saving) is var order and not 0 ? order : left.Index.CompareTo(right.Index));
            foreach (var (saving, index, tier, _) in spare) {
                if ((inFlight >= SdfMeshTier.MaxInFlight) || (expected <= target)) { break; }

                var started = Retier(delta: -saving, frame: frame, index: index, old: m_groups[index], pressed: true, tier: tier);

                if (started == TierStart.None) { continue; }
                if (started == TierStart.Baking) {
                    inFlight++;
                    replaced = true;
                }
                // One the library held has landed, and its saving shows in the next frame's draws.
                coarsening++;
                expected -= saving;
            }
            // Spare tiers hold the bias only while giving them all back could bring the draws under the budget. A backlog
            // that could not is more than spare detail explains: the demand itself is past the budget, and waiting for
            // the last spare to bake coarser would leave the pool over its limit for as long as that takes.
            anySpare = (((spare.Count > 0) || (sparesWaiting > 0) || (coarsening > 0)) && (((named - freed) - spareSaving) <= budget));
            // The budget presses only on what it can still coarsen: spare tiers, or a demand another half rung of bias
            // would coarsen. Once every group stands at its floor the bias moves no tier, and the detail rests over its
            // budget rather than waiting on steps that change nothing.
            pressing = (anySpare || (spare.Count > 0) || (coarsening > 0) || !floored);
        } else {
            // A reserve may need a new coarse product. Other spares can only use a kept floor.
            foreach (var (saving, index, tier, reserve) in spare) {
                var old = m_groups[index];
                if (reserve) {
                    if (inFlight >= SdfMeshTier.MaxInFlight) { continue; }
                } else if (!float.IsPositiveInfinity(old.DemandPixel) || old.CurrentFloor is null || tier != old.KeptFloorTier) { continue; }

                var started = Retier(delta: -saving, frame: frame, index: index, old: old, tier: tier, pressed: reserve);

                if (started == TierStart.None) { continue; }
                m_sparesGiven++;
                if (started == TierStart.Baking) {
                    inFlight++;
                    replaced = true;
                }
                coarsening++;
            }
        }
        // The selector moves the one bias on every residency's report; this bake coarsens its demand by what it answers.
        if (m_detail is { } detail) {
            var spareAfterDemand = detail.Selector.SpareForDetail(detail, filled.AddSaturating(speculative), wanted);
            if (m_optionalCandidates.Count != 0) {
                var room = !over && !reclaiming && heldBack == 0 && firstsInFlight == 0 && firstsOwed == 0 &&
                    owedWaiting == 0 && inFlight == 0 && landing == 0 && !replaced && detail.Selector.HostShortfall == 0
                    ? Math.Min(spareAfterDemand, budget - filled - speculative) : -1L;
                var before = filled;
                AdmitOptional(frame, elapsed, room, ref inFlight, ref replaced, ref filled);
                if (before != filled) { _ = detail.Selector.SpareForDetail(detail, filled.AddSaturating(speculative), wanted); }
            }
            Volatile.Write(location: ref m_bias, value: detail.Decide(report: new SdfDetailReport(
                AnySpare: anySpare,
                // The finer tiers in flight are counted at what they are expected to add, so a residency in motion, which
                // always owes some tier, can still give the bias back; an arrival's first details are unknown bytes and wait.
                CanLower: (!over && (firstsInFlight == 0) && (firstsOwed == 0) && ((bias == 0) || (FinerBytes(bias: bias).AddSaturating(right: (filled - named)) <= target))),
                Elapsed: elapsed,
                Floored: floored,
                Over: over,
                DemandRevision: Demand.Revision
            )));
        }
        if ((m_missingFloors.Count != 0 || m_traceRequests.Count != 0) && !over && OwedGroups == 0 && firstsOwed == 0 && firstsInFlight == 0 &&
            inFlight == 0 && landing == 0 && owedWaiting == 0 && !replaced && Library.Policy != SdfMeshCachePolicy.Ladder) {
            if (m_missingFloors.Count != 0) { FillFloors(fills); }
            else if (!reclaiming && heldBack == 0 && m_detail?.Selector.HostShortfall is not > 0) { FillTraceTiers(frame, fills); }
        }
        // A ladder bake's detail is settled once every drawn geometry's other rungs stand in the store too.
        var ladders = ((Library.Policy == SdfMeshCachePolicy.Ladder) ? FillLadders(fills: fills) : default);

        Volatile.Write(location: ref m_filling, value: (ladders.Holds ? 1 : 0));
        Volatile.Write(location: ref m_decidedAt, value: System.Diagnostics.Stopwatch.GetTimestamp());

        var hold = new DetailHold(
            Replaced: replaced,
            InFlight: inFlight,
            Landing: landing,
            OwedWaiting: owedWaiting,
            FirstsInFlight: firstsInFlight,
            FirstsOwed: firstsOwed,
            Pressing: pressing,
            Over: over,
            Spares: (spare.Count + sparesWaiting + coarsening),
            Bias: bias,
            Ladders: ladders,
            BiasFalls: ((m_detail?.Selector.FallPending ?? false) && FallReplans(bias: Volatile.Read(location: ref m_bias)))
        );
        var quiet = (hold.Holds ? 0 : Math.Min(val1: (m_detailQuiet + elapsed), val2: SdfMeshTier.SettleFrames));

        // The decision that would settle the detail first proves the attention list held every group it had to read.
        if ((quiet >= SdfMeshTier.SettleFrames) && (m_detailQuiet < SdfMeshTier.SettleFrames)) {
            if (AuditUnattended() is var missed and > 0) {
                hold = hold with { Missed = missed };
                quiet = 0;
            } else {
                m_settledRevision = Demand.Revision;
                m_settledBias = Volatile.Read(location: ref m_bias);
            }
        }
        m_detailHold = hold;
        Volatile.Write(location: ref m_detailQuiet, value: quiet);
    }
    // Whether a demand counted `frames` up to this decision has stood for the hold (SdfMeshTier.HoldFrames). A decision
    // runs once every SdfMeshTier.MeasureFrames frames and adds the frames since the one before, but the decision that first
    // sees a demand has no reading of it over those frames: the hold is counted from that decision, so a demanded tier must
    // be read at two decisions, a hold apart, before a group is planned again at it, and a demand that flips between two
    // rungs from one decision to the next re-plans nothing.
    private static bool StoodHold(int frames, int elapsed) => ((frames - elapsed) >= SdfMeshTier.HoldFrames);

    // Where the detail last settled: the demand points' revision (SdfMeshDemand.Revision) and the bias, or -1 before the
    // first settle; and the tiers started since, by what moved after it. A start with the demand and the bias where the
    // settle left them is a re-plan no reader asked for (still, split finer and coarser); a start after a bias step names
    // the budget (bias), and one after a reader moved names the demand (moved). world.residency reads them as
    // retiers-after-settle.
    private long m_settledRevision = -1L;
    private int m_settledBias;
    private (long Moved, long Bias, long StillFiner, long StillCoarser) m_retiersAfterSettle;

    // Counts a tier started (Retier) against the latest settle.
    private void NoteRetierAfterSettle(int tier, int from) {
        if (m_settledRevision < 0L) { return; }
        if (Demand.Revision != m_settledRevision) {
            m_retiersAfterSettle.Moved++;
        } else if (Volatile.Read(location: ref m_bias) != m_settledBias) {
            m_retiersAfterSettle.Bias++;
        } else if (tier < from) {
            m_retiersAfterSettle.StillFiner++;
        } else {
            m_retiersAfterSettle.StillCoarser++;
        }
    }
    // The groups the latest settle audits found the attention list missed (AuditUnattended), since the bake began.
    private long m_watchMissed;
    // Proves, where the detail is about to settle, the invariant the tier decisions rest on: a group off the attention
    // list demands the tier it draws (the demand watch's header). Measures every listed group off the list that draws a
    // mesh of its own afresh (MeasurePixel), and attends each whose demand asks a finer tier than it draws, with that
    // pixel, so the next decision owes it that tier and the detail stays unsettled until it lands; the first such group
    // is named on stderr. A group no observer demands owes no finer tier here. The audit runs at the settle edge,
    // under the gate, on the
    // frame's thread.
    private int AuditUnattended() {
        var missed = 0;

        foreach (var group in m_groups) {
            if (group.Retired || !group.Listed || !group.HasDemandBox || m_attention.Holds(group: group)) { continue; }

            var drawing = (group.Replaces ?? group);

            if (!drawing.Done || drawing.Failed || drawing.PlacementRefused || (drawing.Mesh is null)) { continue; }

            var stored = group.DemandPixel;
            var pixel = MeasurePixel(group: group, point: out _);
            var demanded = DemandedTierOf(group: group, pixel: pixel);

            if (!float.IsFinite(f: pixel) || (demanded >= drawing.Tier)) { continue; }
            if (missed++ == 0) {
                EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
                    handler: $"[sdf.mesh-bake] watch-missed residency={Residency} {group.State()} drawn-tier={drawing.Tier} demanded-tier={demanded} pixel={pixel:0.####} stored-pixel={stored:0.####} demanded-before={group.DemandedTier} measured-at={group.Watch.Stamp} plane-slack={group.Watch.PlaneSlack}"));
            }
            group.DemandPixel = pixel;
            Attend(group: group);
        }
        m_watchMissed += missed;
        return missed;
    }
    // Whether another half rung of bias would relieve the budget: some group drawing a mesh of its own would then demand a
    // coarser tier no finer than the one it draws, so it turns spare (given back coarser) or stops owing the finer tier it
    // waits on (held back). A demand that moves on a group drawing nothing (an arrival whose floor has not landed, a world
    // whose bake has not sampled) frees no byte, and neither does one that moves between two tiers both finer than the
    // drawn one: the bias stops where no rise moves a drawn tier (SdfMeshTier.Demanded never coarsens past the floor).
    private bool BiasRelieves(int bias) => BiasMovesDrawn(bias: bias, rise: true);
    // Whether the bias falling half a rung from `bias` would re-plan a tier this bake draws: some group drawing a mesh would
    // then demand a finer tier than both its present demand and the tier it draws. A pending fall holds the settle only
    // here, so a residency the fall leaves alone (one with no groups, or every group at its finest) settles.
    private bool FallReplans(int bias) => ((bias > 0) && BiasMovesDrawn(bias: bias, rise: false));
    // The one walk both read: whether a half rung of bias up (rise) or down from `bias` moves some drawn group's demand past
    // the tier it draws, in that direction.
    private bool BiasMovesDrawn(int bias, bool rise) {
        foreach (var group in m_groups) {
            if (group.Retired || !group.Listed || !group.HasDemandBox || float.IsNaN(f: group.DemandPixel)) { continue; }

            var drawn = (group.Replaces ?? group);

            if (!drawn.Done || drawn.PlacementRefused || drawn.Speculative || (drawn.Mesh is null)) { continue; }
            var now = CanonicalTier(group, ViewTierOf(group, group.DemandPixel, bias));
            var moved = CanonicalTier(group, ViewTierOf(group, group.DemandPixel, rise ? bias + 1 : bias - 1));

            if (rise ? ((moved > now) && (moved >= drawn.Tier)) : ((moved < now) && (moved < drawn.Tier))) { return true; }
        }
        return false;
    }
    // What the latest tier decision found keeping the detail from settled (DetailSettled), one count or flag a reason: a
    // tier started this decision, replacements still baking or landing ahead of the draws, owed finer tiers waiting their
    // hold, first details in flight or owed, a budget that presses on something it can still coarsen (over its budget,
    // with spare groups or the bias short of its most), and a ladder still being filled.
    private readonly record struct DetailHold(bool Replaced, int InFlight, int Landing, int OwedWaiting, int FirstsInFlight, int FirstsOwed, bool Pressing, bool Over, int Spares, int Bias, LadderHold Ladders, int Missed = 0, bool BiasFalls = false) {
        public bool Holds => (Replaced || (InFlight > 0) || (Landing > 0) || (OwedWaiting > 0) || (FirstsInFlight > 0) || (FirstsOwed > 0) || Pressing || Ladders.Holds || (Missed > 0) || BiasFalls);

        public override string ToString() {
            var parts = new List<string>();

            if (Replaced) { parts.Add(item: "a tier started"); }
            if (InFlight > 0) { parts.Add(item: $"{InFlight} tier(s) baking"); }
            if (Landing > 0) { parts.Add(item: $"{Landing} tier(s) landing ahead of the draws"); }
            if (OwedWaiting > 0) { parts.Add(item: $"{OwedWaiting} owed tier(s) waiting their hold"); }
            if (FirstsInFlight > 0) { parts.Add(item: $"{FirstsInFlight} first detail(s) in flight"); }
            if (FirstsOwed > 0) { parts.Add(item: $"{FirstsOwed} first detail(s) owed"); }
            if (Pressing) { parts.Add(item: $"the budget presses (over={(Over ? 1 : 0)} spares={Spares} bias={Bias}/{SdfMeshTier.MaxBias})"); }
            if (Ladders.Holds) { parts.Add(item: $"a ladder is still filling ({Ladders})"); }
            if (Missed > 0) { parts.Add(item: $"{Missed} group(s) owing a finer tier the demand watch missed"); }
            if (BiasFalls) { parts.Add(item: $"the bias falls from {Bias} once its quiet wait passes"); }
            return string.Join(separator: ", ", values: parts);
        }
    }

    // The latest tier decision's hold. Under the gate.
    private DetailHold m_detailHold;

    // The bytes the draws would name with every demand half a rung finer than the bias asks and every spare group
    // coarsened, and what it was summed at: the product revision (every change of a drawn mesh or its tier, Touch), the
    // demand revision of the finer tiers (MeasureDemands) and the bias.
    private (long Product, long Demand, int Bias, long Bytes) m_finer = (-1L, -1L, -1, 0L);

    // The bytes the draws would name half a rung finer (above), summed over every group with a drawn mesh only when an
    // input moved since the last sum. A floor that still owes its first detail adds nothing, as its decision reads none
    // of it. Under the gate.
    private long FinerBytes(int bias) {
        if ((m_finer.Product == m_productRevision) && (m_finer.Demand == m_finerDemandRevision) && (m_finer.Bias == bias)) { return m_finer.Bytes; }

        var finer = 0L;

        foreach (var group in m_groups) {
            if (group.Retired || !group.HasDemandBox || float.IsNaN(f: group.DemandPixel)) { continue; }

            var pixel = group.DemandPixel;

            if (group.FirstDetailOwed && (DemandedTierOf(group: group, pixel: pixel) < group.Tier)) { continue; }

            var shown = (group.Replaces ?? group);

            if (shown.Mesh is null) { continue; }
            if (shown.Speculative || shown.DetailHistory.Waiting) {
                finer = finer.AddSaturating(shown.DrawableFloor is { } floor ? SdfMeshRegion.PlacedBytesOf(floor) : shown.PlacedBytes);
                continue;
            }
            finer = finer.AddSaturating(right: SdfMeshTier.BytesAt(bytes: shown.PlacedBytes, from: shown.Tier, to: FinerTierOf(bias: bias, group: group, pixel: pixel)));
        }
        m_finer = (m_productRevision, m_finerDemandRevision, bias, finer);

        return finer;
    }
    // Starts the first details the latest decision found owed (m_firstCandidates), finest demand first, at most
    // SdfMeshTier.FirstsPerFrame a frame, so an arrival's wave of landed floors is replanned over a few frames rather than
    // in one frame holding the gate; a floor replaced, retired or no longer owing since the decision is passed over. Returns
    // how many started, and how many of those are still to land. Under the gate, on the frame's thread.
    private int StartFirsts(SdfFrame frame, out int inFlight) {
        var firsts = m_firstCandidates;
        var started = 0;

        inFlight = 0;
        while ((m_firstNext < firsts.Count) && (started < SdfMeshTier.FirstsPerFrame)) {
            var (_, _, floor) = firsts[m_firstNext++];
            // The floor's place is the list's record of it, which a restart since the decision may have moved.
            var index = floor.Index;

            if (!GroupList.Holds(group: floor) || !floor.FirstDetailOwed || floor.Retired || !floor.Done || (floor.Replaces is not null) ||
                floor.Ahead || floor.RetryPending || floor.Failed || floor.ShapeRefused || floor.PlacementRefused) { continue; }
            floor.FirstDetailOwed = false;
            m_firstDetailsOwed--;

            var tier = DemandedTierOf(floor, floor.DemandPixel);
            if (tier >= floor.Tier) { continue; }
            var start = Retier(delta: 0L, first: true, frame: frame, index: index, old: floor, tier: tier);

            if (start == TierStart.None) { continue; }
            started++;
            if (start == TierStart.Baking) { inFlight++; }
        }
        // The list holds its floors only while some may still start.
        if (m_firstNext >= firsts.Count) {
            firsts.Clear();
            m_firstNext = 0;
        }
        return started;
    }
    // How a tier's replacement started (StartReplacement): none started; the library's mesh landed at once;
    // or it bakes or loads while the
    // mesh it replaces keeps drawing. Only a replacement that bakes or loads keeps the detail unsettled: one the library
    // held moves the detail between meshes already held and settles nothing (Group.Took).
    private enum TierStart : byte { None, Landed, Baking }

    // A terminal answer for the group's current demanded tier. Retier clears it when the demand names a different rung, and
    // Room once the host's room holds the peak it was refused (ResumeRoomWaits).
    private enum TierDecline : byte { None, Empty, Failed, ShapeRefused, PlacementRefused, NoPlan, Evicted, Room }

    // Plans a group again at another tier, as Plan would plan it at this frame, and starts it in the group's place: the
    // library's mesh of that geometry lands at once, and otherwise the group bakes (or loads from the store) while the
    // mesh it replaces keeps drawing. The delta is the bytes of mesh region the replacement is expected to add; a first
    // detail replaces a floor planned on arrival, outside the budget. `pressed` lets a coarser tier land on a stored rung
    // coarser than the one asked, for a budget that presses for the bytes (DemandRung).
    private TierStart Retier(SdfFrame frame, int index, Group old, int tier, long delta, bool first = false, bool pressed = false, bool retry = false) {
        var plans = new List<Group> { old };

        _ = SdfMeshBakeGroup.Refresh(
            create: static (selector, dynamic) => new Group(dynamic: dynamic, selector: selector),
            farDistance: frame.PlanDistance,
            groups: plans,
            program: frame.Program,
            sampled: m_sampled,
            stale: static _ => true,
            tier: _ => tier,
            transforms: frame.DynamicTransforms
        );

        var group = plans[0];

        // A dynamic slot no active instance rides any more plans nothing, and the next program drops the group; until then
        // it is not asked this tier again, or every decision would ask it and the detail would never settle.
        if (ReferenceEquals(objA: group, objB: old)) {
            old.DeclinedTier = TierDecline.NoPlan;
            return TierStart.None;
        }
        group.FirstDetail = first || (retry && old.FirstDetail);
        group.FailureRetried = retry && old.Failed;
        group.FirstDetailOwed = group.FailureRetried && old.FirstDetailOwed;
        // A cheaper rung drawn for one the host refused room for declines the refused rung until that room returns; the
        // refused rung asked again declines nothing. A refused placement declines it until the demand moves.
        if (retry && !old.Failed) {
            group.DeclinedTier = (old.Room.Refused ? ((tier == old.Tier) ? TierDecline.None : TierDecline.Room) : TierDecline.PlacementRefused);
        }
        group.RetierDeltaBytes = delta;
        group.OwedFrames = old.OwedFrames;
        group.DemandedTier = old.DemandedTier;
        group.DemandPixel = old.DemandPixel;

        var started = StartReplacement(group: group, index: index, old: old, pressed: pressed, retry: retry);

        if (started != TierStart.None && tier != old.Tier) { NoteRetierAfterSettle(from: old.Tier, tier: tier); }
        if ((started != TierStart.None) && (group.DeclinedTier == TierDecline.Room)) { AwaitRoom(holder: group, room: old.Room, resume: RoomResume.Decline); }
        return started;
    }
    // Starts a replacement planned for a landed group in that group's place: the library's mesh of its geometry is its
    // product at once, and otherwise it bakes (or loads from the store); the mesh it replaces keeps drawing until the
    // product stands in the mesh region. FinishReplacements retires the replaced group once the product has the draws.
    // Under the gate. `pressed` as Retier takes it.
    private TierStart StartReplacement(Group group, Group old, int index, bool pressed = false, bool retry = false) {
        var eviction = group.Evicted;
        var fill = group.Fill;
        // A tier of a live group is live: its tiers bake as its steps do, and no cache holds them.
        group.InheritLive(from: old);
        // A bake that starts from a shipped cache counts each rung asked that the cache did not carry, before the stored
        // rung below or a bake answers it.
        if (!eviction && !retry && (Library.Policy == SdfMeshCachePolicy.Stored) && !group.Live && !Stores(group: group, identity: Identity.Value)) {
            CountRungMissed(asked: group, drawn: old.Tier, why: (group.FirstDetail ? "first-detail" : ((group.Tier < old.Tier) ? "finer" : "coarser")));
        }
        // A bake takes a stored rung that answers the tier asked before it bakes one the store lacks.
        var floor = old.AcquireFloorFor(planned: group);
        if (floor is null && !pressed && !retry && !eviction && !fill && group.Tier > old.Tier) {
            group.Retired = true;
            return TierStart.None;
        }
        if (!retry && !eviction && !fill && floor is null && DemandRung(drawn: old.Tier, identity: Identity.Value, planned: group, pressed: pressed) is { } rung) {
            rung.FirstDetail = group.FirstDetail;
            rung.RetierDeltaBytes = group.RetierDeltaBytes;
            rung.OwedFrames = group.OwedFrames;
            rung.InheritLive(from: old);
            group.Retired = true;
            group = rung;
        } else if (!retry && floor is null && group.FirstDetail && old.Stored && !group.Live && !Stores(group: group, identity: Identity.Value)) {
            // A first detail raising a floor the store brought, whose tier no stored rung answers, is no arrival's own
            // bake: the run that stored the floor held that tier back or never asked it. It is left to the tier
            // decisions as an owed finer tier, under the hold and the budget, rather than baked outside them.
            group.Retired = true;
            return TierStart.None;
        }
        group.Generation = m_plan!;
        var baked = floor;
        // A mesh the library holds for these materials, or under ids an offset carries onto them, is taken here. One it
        // holds under other material ids is renumbered, which copies arrays as large as the mesh, so even for eviction
        // that take runs on the workers (TakeLanded, as a follower's does) and the replacement lands from there.
        var renumbers = false;
        var takesForm = false;
        SdfMeshNumbering? numbering = null;
        var resident = baked is not null;

        if (!resident) {
            resident = TakeFor(copies: false, form: false, group: group, identity: group.Identity, mesh: out baked, numbering: out var carried, renumbers: out renumbers);
            if (!resident && !renumbers && group.Dynamic) {
                resident = TakeFor(copies: false, form: true, group: group, identity: group.Identity, mesh: out baked, numbering: out carried, renumbers: out renumbers);
                takesForm = renumbers;
            }
            if (resident) { numbering = carried; }
        }
        // An owed far product reads a group at its far tier whether or not a view does (FarDemand).
        var outside = (float.IsPositiveInfinity(old.DemandPixel) && !FarReads(group: group));
        if (outside && !resident && !renumbers && !eviction && !fill && !retry) {
            // The queued tier may have lost its reader since it was chosen. Leave the old draws in
            // place. A later demand can request the tier again, including at the same resolution.
            group.Retired = true;
            return TierStart.None;
        }
        if (!eviction && !group.FillingTrace && group.Tier != old.Tier) {
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.TierStarts);
            if (outside) { SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.TierStartsWithoutDemand); }
        }
        group.TakeDemandBox();
        group.DetailHistory = old.DetailHistory;
        group.Replaces = retry ? old.Replaces : old;
        if (retry) { old.Replaces = null; }
        Replace(group: group, index: index);
        if (group.Replaces is not null) { m_replacing.Add(item: group); }
        ShowReplaced(group: group, old: old);
        // Replace counted a bare group under the old priority. Publish the
        // stand-in in the same preparation, before the next priority sweep.
        CountHoles(group, listed: true);
        if (retry) {
            m_retiredGroups.Add(old);
            old.Retired = true;
        }
        // The mesh of the geometry, or for a dynamic group the latest of its form, baked at another pose, as an
        // arriving group takes one (Place).
        if (!resident && !renumbers && !fill && Library.HoldsEmpty(group.Sealed, group.Identity)) {
            group.FoundNoSurface(how: ", as baked before");
            CompleteDraw(group, SdfProductOutcome.Empty);
            group.Took = true;
            return TierStart.Landed;
        }
        if (resident && group.Filling is not null && Library.Disk is { } disk && baked is not null) {
            // The previous write may have failed after the mesh landed in memory. Retry the write on a worker.
            WriteFill(group, disk, baked, numbering?.Order ?? group.MaterialOrder);
            return TierStart.Baking;
        }
        if (resident) {
            // A kept floor already has a name in the region. On a return to that floor, check its
            // current pages now, as for an eviction. A view that no longer reads the detail may
            // never submit another upload. SetDraw still stages any piece that needs to land.
            var tables = eviction || floor is not null ? m_observedTables : null;
            CompleteDraw(group, SdfProductOutcome.Ready, baked, tables: tables, numbering: numbering);
            group.Stored = true;
            group.Took = true;
            return TierStart.Landed;
        }
        if (renumbers) {
            group.Contouring = true;
            ScheduleFollowed(form: takesForm, group: group);
            return TierStart.Baking;
        }

        if (outside) {
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.TierJobsWithoutDemand);
            SdfResidencyWork.ProcessWork.Count(kind: eviction ? SdfResidencyWork.UnseenEvictionJobs : SdfResidencyWork.UnseenFillJobs);
        }
        CountStarted(how: Start(group: group));

        return TierStart.Baking;
    }
}
