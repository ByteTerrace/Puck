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
    /// <summary>Process totals; read twice to measure a window. Posed, retained and the visited share of rate-held
    /// partition visited registrations; the bodies and placements among the posed and held count in
    /// <see cref="Puck.SdfVm.SdfUpdateRateCounts"/>.</summary>
    public static WorkCounterSet ProcessWork { get; } = new(name: "sdf.creations", kinds: [Visited, Posed, Forked, Retained, RateHeld, SlotsPosed, SlotsRetained, DriverInitializations, DriverEvaluations, DriverIntegrations, DriverPhaseChanges, DriverContinuations, TermsEvaluated, StillShapesSpared, EffectorSolves, StaticTemplates, StaticCopies, StaticReconciles, StaticCopiesRebuilt, Packs, ReconcilesWhole, ReconcilesBodies, ReconciledPlacements, ReconciledBodies, ReconciledRegistrations, ReconciledTemplates]);
}
