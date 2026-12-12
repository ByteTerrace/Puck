using Puck.Abstractions.Counting;

namespace Puck.World.Client;

/// <summary>Actual creation posing work across the composed World, including authored placements; their surface probes count in <see cref="WorldFieldQueryWork"/>.</summary>
public static class WorldCreationWork {
    /// <summary>Articulated pose packs, including packs retaining all their slots.</summary>
    public static WorkKind Packs { get; } = new(name: "sdf.creations.packs", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Live registrations a pose pack visited: those something woke, or every one on a pack that owes the whole
    /// table. A sleeping registration is not visited and counts here for nothing.</summary>
    public static WorkKind Visited { get; } = new(name: "sdf.creations.registrations.visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Registrations whose authored pose programs ran.</summary>
    public static WorkKind Posed { get; } = new(name: "sdf.creations.registrations.posed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Posed registrations whose pose ran in the pack's fork, one partition each; the rest of the posed are rigs
    /// that read another body, posed after the fork.</summary>
    public static WorkKind Forked { get; } = new(name: "sdf.creations.registrations.forked", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Incremental packs that did the rigid work between opening and joining the pose fork.</summary>
    public static WorkKind PacksOverlapped { get; } = new(name: "sdf.creations.packs.overlapped", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Registrations retaining their pose because no input or continuation owed work.</summary>
    public static WorkKind Retained { get; } = new(name: "sdf.creations.registrations.retained", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Registrations whose pose evaluation was held by the existing rate mechanism: those a pack visited and
    /// held, and those it held without visiting, out of every view's sight.</summary>
    public static WorkKind RateHeld { get; } = new(name: "sdf.creations.registrations.rate-held", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Transform slots owned by evaluated registrations.</summary>
    public static WorkKind SlotsPosed { get; } = new(name: "sdf.creations.slots.posed", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Transform slots retained without authored pose evaluation.</summary>
    public static WorkKind SlotsRetained { get; } = new(name: "sdf.creations.slots.retained", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>New driver state initializations.</summary>
    public static WorkKind DriverInitializations { get; } = new(name: "sdf.creations.drivers.initializations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Driver rows evaluated.</summary>
    public static WorkKind DriverEvaluations { get; } = new(name: "sdf.creations.drivers.evaluations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Positive-time nonzero-cadence driver integrations with positive weight.</summary>
    public static WorkKind DriverIntegrations { get; } = new(name: "sdf.creations.drivers.integrations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Driver integrations that actually changed their float phase.</summary>
    public static WorkKind DriverPhaseChanges { get; } = new(name: "sdf.creations.drivers.phase-changes", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Evaluated registrations with ongoing authored driver work.</summary>
    public static WorkKind DriverContinuations { get; } = new(name: "sdf.creations.drivers.continuations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Rig terms (swings and slides) evaluated: a term whose driver's weight is zero is skipped and not
    /// counted.</summary>
    public static WorkKind TermsEvaluated { get; } = new(name: "sdf.creations.terms.evaluated", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Still shapes (no driver term, part follower or driven parent) whose pose was not composed again because
    /// their root, scale, lanes and frame poses stood since the registration's last pack.</summary>
    public static WorkKind StillShapesSpared { get; } = new(name: "sdf.creations.shapes.still-spared", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Effector solves run: an effector whose applied weight is zero or which resolved no target is not
    /// counted.</summary>
    public static WorkKind EffectorSolves { get; } = new(name: "sdf.creations.effectors.solves", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Local static geometry variants emitted or replayed during a visual program build.</summary>
    public static WorkKind StaticTemplates { get; } = new(name: "sdf.creations.static.templates", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Moving placement roots read during a transform pack, including those that kept their poses.</summary>
    public static WorkKind RidingVisited { get; } = new(name: "sdf.creations.riding.visited", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Retained static occurrences published during a visual program build.</summary>
    public static WorkKind StaticCopies { get; } = new(name: "sdf.creations.static.copies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Static rosters reconciled against a new definition or row list.</summary>
    public static WorkKind StaticReconciles { get; } = new(name: "sdf.creations.static.reconciles", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Static occurrences a reconcile placed anew: those of rows it had not met, or whose compiled stamp or
    /// asset moved. A row met again with its stamp standing keeps its occurrences and counts none.</summary>
    public static WorkKind StaticCopiesRebuilt { get; } = new(name: "sdf.creations.static.copies-rebuilt", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Reconciles of every placement, body and registration, which a document delivery, another source or a
    /// journal that cannot name the bodies owes.</summary>
    public static WorkKind ReconcilesWhole { get; } = new(name: "sdf.creations.reconciles.whole", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Reconciles of the bodies something named alone (a body's look, cases, scale, occupant or activity, or its
    /// forms' drawn state), which visit no placement and no other body.</summary>
    public static WorkKind ReconcilesBodies { get; } = new(name: "sdf.creations.reconciles.bodies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Placement rows a reconcile visited: the static roster's and the pool's row-rooted registrations'.</summary>
    public static WorkKind ReconciledPlacements { get; } = new(name: "sdf.creations.reconciled.placements", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Bodies a reconcile resolved the stamp of, or reconciled the forms or rigid copy of.</summary>
    public static WorkKind ReconciledBodies { get; } = new(name: "sdf.creations.reconciled.bodies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Pool registrations a reconcile visited: those of the bodies and rows it reconciled, and their indexes.</summary>
    public static WorkKind ReconciledRegistrations { get; } = new(name: "sdf.creations.reconciled.registrations", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Rigid templates (creations the rigid catalogue may copy) a reconcile visited.</summary>
    public static WorkKind ReconciledTemplates { get; } = new(name: "sdf.creations.reconciled.templates", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Changes of the audience overlays alone, which reconcile the static copies and visit no body or
    /// registration (<see cref="WorldRigidAssets.PresentOverlays"/>).</summary>
    public static WorkKind ReconcilesOverlays { get; } = new(name: "sdf.creations.reconciles.overlays", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Static reconciles whose presentation rows stood (only the overlays or the previews moved), which kept
    /// those rows' pass in place of walking them.</summary>
    public static WorkKind StaticPresentationKept { get; } = new(name: "sdf.creations.static.presentation-kept", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Packs that visited every pool entry: the first, one after a whole reconcile or an emission that moved
    /// the scene, one owing the whole table, another source, door set or state mirror.</summary>
    public static WorkKind PacksWhole { get; } = new(name: "sdf.creations.packs.whole", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries a pack found awake before it collected anything: a continuation (restless slots, a driver or
    /// follower still settling), a cue fired, a reseed or a read of a held body's parts.</summary>
    public static WorkKind WokenCarried { get; } = new(name: "sdf.creations.woken.carried", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries a body's presented inputs woke through the source's journal (the body's own registration and
    /// the rows attached to it), or every body-bound entry for a source that keeps no journal.</summary>
    public static WorkKind WokenBodies { get; } = new(name: "sdf.creations.woken.bodies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries a state cell their lease holds woke through the mirror's change log.</summary>
    public static WorkKind WokenState { get; } = new(name: "sdf.creations.woken.state", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries every pack visits, since what they read is in no journal: a rig reading another body, a row
    /// riding a placement's or a cell's body, a turning row, a creation sized by a solid's sampled scale.</summary>
    public static WorkKind WokenEveryPack { get; } = new(name: "sdf.creations.woken.every-pack", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries of the bodies a rig reads, woken every pack so a read pose is at least as fresh as its reader.</summary>
    public static WorkKind WokenReadBodies { get; } = new(name: "sdf.creations.woken.read-bodies", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries whose replay cursor or cue came due on the pool's clock.</summary>
    public static WorkKind WokenDue { get; } = new(name: "sdf.creations.woken.due", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Entries holding a pose in a held cell a view or a shadow cascade may show.</summary>
    public static WorkKind WokenShown { get; } = new(name: "sdf.creations.woken.shown", unit: "count", workClass: WorkClass.Pacing);
    /// <summary>Process totals; read twice to measure a window. Posed, retained and the visited share of rate-held
    /// partition visited registrations; the bodies and placements among the posed and held count in
    /// <see cref="Puck.SdfVm.SdfUpdateRateCounts"/>.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.creations", kinds: [Visited, Posed, Forked, PacksOverlapped, Retained, RateHeld, SlotsPosed, SlotsRetained, DriverInitializations, DriverEvaluations, DriverIntegrations, DriverPhaseChanges, DriverContinuations, TermsEvaluated, StillShapesSpared, EffectorSolves, StaticTemplates, StaticCopies, RidingVisited, StaticReconciles, StaticCopiesRebuilt, Packs, ReconcilesWhole, ReconcilesBodies, ReconciledPlacements, ReconciledBodies, ReconciledRegistrations, ReconciledTemplates, ReconcilesOverlays, StaticPresentationKept, PacksWhole, WokenCarried, WokenBodies, WokenState, WokenEveryPack, WokenReadBodies, WokenDue, WokenShown]);
}
