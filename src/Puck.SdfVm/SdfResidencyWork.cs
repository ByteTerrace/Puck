using Puck.Abstractions.Counting;

namespace Puck.SdfVm;

/// <summary>
/// The work a residency's frame thread does to keep its meshes' detail, its motion scopes and its figures current,
/// process-wide: the groups and boxes the detail demand measures (<see cref="SdfMeshPathBake"/>), the groups its tier
/// decisions read, the rows and slot readers a staging judges against the motion scopes
/// (<see cref="SdfWorldTables"/>), and the walks behind the residency's reports. Each should follow what changed, not
/// what exists: divided by <see cref="Prepared"/>, a still scene reads near zero. Counts of work, never compared with a
/// wall clock.
/// </summary>
public static class SdfResidencyWork {
    /// <summary>Counts the frames residencies' bakes prepared, one per residency per frame: what the others are read
    /// against.</summary>
    public static readonly WorkKind Prepared = new(name: "sdf.residency.prepared", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts the groups whose demand the bakes measured again (<see cref="SdfMeshDemand.PixelAt(System.Numerics.Vector3, System.Numerics.Vector3)"/>).</summary>
    public static readonly WorkKind DemandGroups = new(name: "sdf.residency.demand.groups", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the boxes those measures read: one a group, or each copy of a shared geometry.</summary>
    public static readonly WorkKind DemandBoxes = new(name: "sdf.residency.demand.boxes", unit: "boxes", workClass: WorkClass.Pacing);
    /// <summary>Counts the demand points those measures read their boxes against, one a point and box, its eye and
    /// frustum together.</summary>
    public static readonly WorkKind DemandViews = new(name: "sdf.residency.demand.views", unit: "views", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures the demand points' movement made due, a part of <see cref="DemandGroups"/>: a clock's
    /// (<see cref="DemandDueTravel"/>, <see cref="DemandDueScale"/>) or a frustum's (<see cref="DemandFramed"/>).</summary>
    public static readonly WorkKind DemandDue = new(name: "sdf.residency.demand.due", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures the points' travel made due (<see cref="SdfMeshDemand.Travel"/>).</summary>
    public static readonly WorkKind DemandDueTravel = new(name: "sdf.residency.demand.due.travel", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures the points' change of scale made due (<see cref="SdfMeshDemand.Scale"/>).</summary>
    public static readonly WorkKind DemandDueScale = new(name: "sdf.residency.demand.due.scale", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts group bounds compared with the scene's accumulated frustum motion.</summary>
    public static readonly WorkKind DemandWatched = new(name: "sdf.residency.demand.watched", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures a watched frustum's move made, a part of <see cref="DemandDue"/>.</summary>
    public static readonly WorkKind DemandFramed = new(name: "sdf.residency.demand.framed", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the moved slots the bakes looked up groups under, each a frame it moved.</summary>
    public static readonly WorkKind DemandSlots = new(name: "sdf.residency.demand.slots", unit: "slots", workClass: WorkClass.Pacing);
    /// <summary>Counts the groups whose slot moved by less than their tier band leaves, so the bakes measured nothing for
    /// them.</summary>
    public static readonly WorkKind DemandStood = new(name: "sdf.residency.demand.stood", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures a moved slot made: its group's box moved by as much as its tier band leaves, a part of
    /// <see cref="DemandGroups"/>.</summary>
    public static readonly WorkKind DemandMoved = new(name: "sdf.residency.demand.moved", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures a moved copy made, a part of <see cref="DemandGroups"/>.</summary>
    public static readonly WorkKind DemandCopied = new(name: "sdf.residency.demand.copied", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the demand points' changes no clock bounds (a point came, went, jumped or changed kind), each of
    /// which has every group read whether the point's distance could reach under its band
    /// (<see cref="DemandReached"/>).</summary>
    public static readonly WorkKind DemandChanges = new(name: "sdf.residency.demand.changes", unit: "changes", workClass: WorkClass.Pacing);
    /// <summary>Counts the groups the points' changes were read against, at one distance a change point and box.</summary>
    public static readonly WorkKind DemandReached = new(name: "sdf.residency.demand.reached", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the measures the points' changes made, a part of <see cref="DemandGroups"/>.</summary>
    public static readonly WorkKind DemandChanged = new(name: "sdf.residency.demand.changed", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the changes of the detail bias, each of which recomputes every group's bands from the pixel it
    /// holds, measuring none.</summary>
    public static readonly WorkKind DemandRebiased = new(name: "sdf.residency.demand.rebiased", unit: "changes", workClass: WorkClass.Pacing);
    /// <summary>Counts the resets that measure every group again over <see cref="SdfMeshTier.MeasureFrames"/> frames: the
    /// first frame, and a frame whose points changed more than their list keeps
    /// (<see cref="SdfMeshDemand.MostChanges"/>).</summary>
    public static readonly WorkKind DemandResets = new(name: "sdf.residency.demand.resets", unit: "resets", workClass: WorkClass.Pacing);
    /// <summary>Counts the frames whose bake found the demand measure the frame before posted still running when it
    /// joined it, so the joining thread waited: zero while the measure ends inside the frame it runs beside.</summary>
    public static readonly WorkKind DemandJoinWaits = new(name: "sdf.residency.demand.join-waits", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts the frames whose bake found the demand measure still running and, rather than wait for it, dressed
    /// the meshes it holds from the latest completed measure, deciding no tier and posting no measure until the running
    /// one completes.</summary>
    public static readonly WorkKind DemandFramesStood = new(name: "sdf.residency.demand.frames-stood", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts the dresses that found the bake's gate held by its workers, or its demand measure still running,
    /// and rather than wait posed the host's draws and moved slots over the groups' and copies' rows as the latest full
    /// dress left them, the bake's preparation of the frame waiting for a later one.</summary>
    public static readonly WorkKind DressesHeldOver = new(name: "sdf.residency.dress.held-over", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts the observations of the demand points held while a measure read the points, each applied once
    /// that measure completed.</summary>
    public static readonly WorkKind DemandObservationsHeld = new(name: "sdf.residency.demand.observations-held", unit: "observations", workClass: WorkClass.Pacing);
    /// <summary>Counts the groups the tier decisions read.</summary>
    public static readonly WorkKind TierGroups = new(name: "sdf.residency.tiers.groups", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the tier decisions run.</summary>
    public static readonly WorkKind TierDecisions = new(name: "sdf.residency.tiers.decisions", unit: "decisions", workClass: WorkClass.Pacing);
    /// <summary>Counts the replacements the tier decisions started (a finer or coarser tier, or a floor's first detail).</summary>
    public static readonly WorkKind TierStarts = new(name: "sdf.residency.tiers.started", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts replacements started for groups whose last measure found no demand point. Includes a coarser
    /// replacement that releases detail as well as one that has to bake.</summary>
    public static readonly WorkKind TierStartsWithoutDemand = new(name: "sdf.residency.tiers.started-without-demand", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts replacement jobs requiring a load or bake after memory reuse for a group with no display demand.</summary>
    public static readonly WorkKind TierJobsWithoutDemand = new(name: "sdf.residency.tiers.jobs-without-demand", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Replacement jobs outside display demand that were needed to evict resident detail.</summary>
    public static readonly WorkKind UnseenEvictionJobs = new(name: "sdf.residency.tiers.unseen-eviction-jobs", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Replacement jobs outside display demand that an explicit cache fill asked for.</summary>
    public static readonly WorkKind UnseenFillJobs = new(name: "sdf.residency.tiers.unseen-fill-jobs", unit: "groups", workClass: WorkClass.Pacing);
    /// <summary>Counts the rows a staging judged because the slot they ride moved.</summary>
    public static readonly WorkKind MotionRows = new(name: "sdf.residency.motion.rows", unit: "rows", workClass: WorkClass.Pacing);
    /// <summary>Counts the moved rigid slots a staging left unplaced: every motion scope was met, and the pose change
    /// bounded the slot's box's displacement from the box the shadows last judged it by under their finest texel.</summary>
    public static readonly WorkKind MotionRowsSpared = new(name: "sdf.residency.motion.rows-spared", unit: "rows", workClass: WorkClass.Pacing);
    /// <summary>Counts the slot readers (lights, media, paints) a staging judged because their slot moved, each slot's
    /// readers of one kind judged once, as the box that holds them all.</summary>
    public static readonly WorkKind MotionReaders = new(name: "sdf.residency.motion.readers", unit: "readers", workClass: WorkClass.Pacing);
    /// <summary>Counts the placed meshes the unselected-bytes report walked.</summary>
    public static readonly WorkKind MarkMeshes = new(name: "sdf.residency.marks.meshes", unit: "meshes", workClass: WorkClass.Pacing);

    /// <summary>Counts completed portal sight passes.</summary>
    public static readonly WorkKind SightPasses = new(name: "sdf.residency.sight.passes", unit: "passes", workClass: WorkClass.Pacing);
    /// <summary>Counts glass slabs tested by completed passes.</summary>
    public static readonly WorkKind SightQueries = new(name: "sdf.residency.sight.queries", unit: "slabs", workClass: WorkClass.Pacing);
    /// <summary>Counts tested slabs proved hidden from the recorded camera.</summary>
    public static readonly WorkKind SightHidden = new(name: "sdf.residency.sight.hidden", unit: "slabs", workClass: WorkClass.Pacing);
    /// <summary>Counts completed sight passes without a slab for their camera.</summary>
    public static readonly WorkKind SightEmpty = new(name: "sdf.residency.sight.empty", unit: "passes", workClass: WorkClass.Pacing);
    /// <summary>Counts bytes written to the nearest-depth pyramid when no slab needed it.</summary>
    public static readonly WorkKind SightEmptyDepthBytes = new(name: "sdf.residency.sight.empty-depth", unit: "bytes", workClass: WorkClass.Pacing);
    /// <summary>Counts bytes copied to the host solely for a sight pass that tested no slab.</summary>
    public static readonly WorkKind SightEmptyReadbackBytes = new(name: "sdf.residency.sight.empty-readback", unit: "bytes", workClass: WorkClass.Pacing);

    /// <summary>Counts the packs whose sky the environment map lights by (an ambient, reflection, haze, sky-coloured fog
    /// or physical consumer), each deciding whether the map owes a render: what the other sky kinds are read against.</summary>
    public static readonly WorkKind SkyDecisions = new(name: "sdf.residency.sky.decisions", unit: "packs", workClass: WorkClass.Pacing);
    /// <summary>Counts the candidate maps the device rendered and reduced for the host's decision, each submitted by the
    /// environment producer's graph (<see cref="Puck.SignedDistance.SdfSkyEnvironmentRefresh"/>); the host renders none. A
    /// drifting sky takes at most one in <see cref="Puck.SignedDistance.SdfSkyEnvironmentRefresh.DriftFrames"/> of
    /// <see cref="SkyDecisions"/>.</summary>
    public static readonly WorkKind SkyCandidates = new(name: "sdf.residency.sky.candidates", unit: "candidates", workClass: WorkClass.Pacing);
    /// <summary>Counts the candidates whose coefficients stayed within one display code of the published sky's, so nothing
    /// was published, a part of <see cref="SkyCandidates"/>.</summary>
    public static readonly WorkKind SkySkipped = new(name: "sdf.residency.sky.skipped", unit: "candidates", workClass: WorkClass.Pacing);
    /// <summary>Counts the publications submitted: a decided candidate copied into the map the views read, or a candidate
    /// published in the frame it rendered (a first render, a forgotten publication, a panorama).</summary>
    public static readonly WorkKind SkyPublished = new(name: "sdf.residency.sky.published", unit: "publications", workClass: WorkClass.Pacing);
    /// <summary>Counts the packs whose sky drifted with the same kinds of lit layers inside its drift frames, so the
    /// standing candidate stood for it and no candidate was taken.</summary>
    public static readonly WorkKind SkyHeld = new(name: "sdf.residency.sky.held", unit: "packs", workClass: WorkClass.Pacing);
    /// <summary>Counts the indirect commands views' mesh rasters drew on the frames whose selection marks they read back,
    /// both entry phases together (<see cref="SdfMeshOcclusion"/>).</summary>
    public static readonly WorkKind MeshCommands = new(name: "sdf.residency.mesh.commands", unit: "commands", workClass: WorkClass.Pacing);
    /// <summary>Counts the commands those rasters' instanced commands folded: the draws of a run of one mesh level, adjacent
    /// in staged order, that drew as instances of the run's first draw's command rather than as commands of their
    /// own.</summary>
    public static readonly WorkKind MeshFolded = new(name: "sdf.residency.mesh.folded", unit: "commands", workClass: WorkClass.Pacing);

    /// <summary>Counts the prepared frames whose views ran an active shading program on the interpreter, its published unit
    /// lacking the views kernel of the frame's binning, with the automatic tier selected (<c>world.shaders.tier</c>).</summary>
    public static readonly WorkKind ShadeInterpretedFrames = new(name: "sdf.residency.shade.interpreted.frames", unit: "frames", workClass: WorkClass.Pacing);
    /// <summary>Counts those frames' interpreted programs, one a program a frame.</summary>
    public static readonly WorkKind ShadeInterpretedPrograms = new(name: "sdf.residency.shade.interpreted.programs", unit: "programs", workClass: WorkClass.Pacing);
    /// <summary>Counts the part of <see cref="ShadeInterpretedPrograms"/> whose program had a published unit before under the
    /// running kernels: zero while every change of what a frame proves finds a unit that serves it.</summary>
    public static readonly WorkKind ShadeInterpretedHeld = new(name: "sdf.residency.shade.interpreted.held", unit: "programs", workClass: WorkClass.Pacing);
    /// <summary>Counts the successors planned: a program's exact unit, building behind a unit that stands in for it (a boot
    /// unit, or a unit whose variant or kernels the frame no longer asks for exactly).</summary>
    public static readonly WorkKind ShadeSuccessors = new(name: "sdf.residency.shade.successors", unit: "builds", workClass: WorkClass.Pacing);
    /// <summary>Counts the reserves planned: a unit without the play proofs its program's exact unit omits
    /// (<see cref="SdfShadeKernels.PlayProofs"/>), parked once built.</summary>
    public static readonly WorkKind ShadeReserves = new(name: "sdf.residency.shade.reserves", unit: "builds", workClass: WorkClass.Pacing);
    /// <summary>Counts the published units dropped because the frame no longer proves an omission they compiled
    /// (<see cref="SdfShadeKernels.Serves"/>).</summary>
    public static readonly WorkKind ShadeDropped = new(name: "sdf.residency.shade.dropped", unit: "units", workClass: WorkClass.Pacing);
    /// <summary>Gets one kind a flag of <see cref="SdfShadeVariant"/>, indexed by the flag's bit
    /// (<c>sdf.residency.shade.moved.untiled</c> for <see cref="SdfShadeVariant.Untiled"/>): each counts the published units
    /// whose variant that flag moved, as a successor planned behind a unit that still serves or as a unit dropped.</summary>
    public static IReadOnlyList<WorkKind> ShadeMoved { get; } = [.. Enum.GetValues<SdfShadeVariant>().Where(predicate: static flag => (flag != SdfShadeVariant.Full))
        .Select(selector: static flag => new WorkKind(name: $"sdf.residency.shade.moved.{System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(name: flag.ToString())}", unit: "units", workClass: WorkClass.Pacing))];

    /// <summary>Counts each flag of <paramref name="moved"/> on its <see cref="ShadeMoved"/> kind.</summary>
    /// <param name="moved">The flags that moved.</param>
    public static void CountShadeMoved(SdfShadeVariant moved) {
        for (var bits = (uint)moved; (bits != 0u); bits &= (bits - 1u)) {
            ProcessWork.Count(kind: ShadeMoved[System.Numerics.BitOperations.TrailingZeroCount(value: bits)]);
        }
    }

    /// <summary>Gets the process's residency counts.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.residency", kinds: [Prepared, DemandGroups, DemandBoxes, DemandViews, DemandDue, DemandDueTravel, DemandDueScale, DemandWatched, DemandFramed, DemandSlots, DemandStood, DemandMoved, DemandCopied, DemandChanges, DemandReached, DemandChanged, DemandRebiased, DemandResets, DemandJoinWaits, DemandFramesStood, DressesHeldOver, DemandObservationsHeld, TierGroups, TierDecisions, TierStarts, MotionRows, MotionRowsSpared, MotionReaders, MarkMeshes,
        TierJobsWithoutDemand, UnseenEvictionJobs, UnseenFillJobs, TierStartsWithoutDemand, SightPasses, SightQueries, SightHidden, SightEmpty, SightEmptyDepthBytes, SightEmptyReadbackBytes,
        SkyDecisions, SkyCandidates, SkySkipped, SkyPublished, SkyHeld, MeshCommands, MeshFolded,
        ShadeInterpretedFrames, ShadeInterpretedPrograms, ShadeInterpretedHeld, ShadeSuccessors, ShadeReserves, ShadeDropped, .. ShadeMoved]);
}
