using System.Numerics;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics.Navigation;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Who occupies a slot and under what admission: how the occupant was admitted, its kit, its mobility
/// identity, its park state, where it spawns, and the grants a remote occupant holds.</summary>
/// <param name="Facts">How the occupant was admitted: its generation, kind flags, placement, accumulated turn, and
/// verified identity, trust and tier.</param>
/// <param name="KitIndex">The kit row the assignment policy resolved for the slot.</param>
/// <param name="SelectedKit">The kit row the body's own selector cell picks, or -1.</param>
/// <param name="Mobility">The occupant's cross-authority incarnation and epoch.</param>
/// <param name="MobilityGeneration">The local generation whose occupant owns <paramref name="Mobility"/>.</param>
/// <param name="Parked">Whether the occupant is parked awaiting a reconnect.</param>
/// <param name="ParkedUntilTick">The tick the park expires at, or <see langword="null"/> for a park with no expiry.</param>
/// <param name="Titled">Whether the occupant was spawned as an owned traveller.</param>
/// <param name="SpawnPosition">The position a fresh activation places the body at.</param>
/// <param name="SpawnYaw">The heading a fresh activation faces the body toward.</param>
/// <param name="InstalledGrantTemplates">The admission templates that reached the live grant table.</param>
/// <param name="RevokedKeys">The explicit runtime revocations, ascending by capability then subject.</param>
/// <param name="ParkStands">Whether the park's grace ran out and left the body standing with no deadline.</param>
/// <param name="ParkedGrants">The rows a parked generation held at its disconnect, kept to be granted again when it
/// resumes.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryAdmissionSection(
    [WireSent] WorldAdmissionFacts Facts,
    [WireSent] byte KitIndex,
    [WireSent] int SelectedKit,
    [WireSent] WorldMobilityIdentity? Mobility,
    [WireSent] int MobilityGeneration,
    [WireSent] bool Parked,
    [WireSent] long? ParkedUntilTick,
    [WireSent] bool Titled,
    [WireSent] FixedVector3 SpawnPosition,
    [WireSent] FixedQ4816 SpawnYaw,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldAdmissionGrant> InstalledGrantTemplates,
    [WireSent(Cap = WorldAuthorityCheckpointCodec.MaxSectionElements)] IReadOnlyList<(WorldCapability Capability, GrantSubject Subject)> RevokedKeys,
    [WireSent] bool ParkStands,
    [WireSent(Cap = WorldGrantsCheckpoint.MaxRows)] IReadOnlyList<WorldAdmissionGrant> ParkedGrants
) : IContinuationSection<EntryAdmissionSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Admission;
}
/// <summary>The targets a slot's occupant has designated, one per designation register.</summary>
/// <param name="Targets">The designations, in register order.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryDesignationsSection(
    [WireSent(Cap = WorldTargetRegisterTable.MaxRegisters)] ReadOnlyMemory<WorldTargetDesignation> Targets
) : IContinuationTableSection<EntryDesignationsSection, WorldTargetDesignation> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Designations;
}
/// <summary>How a slot's occupant is drawn. A checkpoint captures and restores it; it is no part of the simulation
/// continuation, so no digest folds it.</summary>
/// <param name="SelectedLook">The look row the body's own selector cell picks, or -1.</param>
/// <param name="BodyColor">The rendered body colour.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryLookSection(
    [WireSent] int SelectedLook,
    [WireSent] Vector3 BodyColor
) : IContinuationSection<EntryLookSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Look;
    /// <inheritdoc/>
    public static bool Folded => false;
}
/// <summary>A slot's producer and flock runtime: the active producer's phases, curve progress and bindings, and the
/// cached neighbour perception a flocking producer steers by.</summary>
/// <param name="AcquiredTarget">The population index of the acquired target, or -1.</param>
/// <param name="ActivityPhase">The activity oscillator's phase.</param>
/// <param name="ActivityPhaseRemainder">The activity phase's integration remainder over the engine tick base.</param>
/// <param name="ActivityRate">The activity oscillator's rate.</param>
/// <param name="Phase">The producer's own phase.</param>
/// <param name="PhaseRemainder">The producer phase's integration remainder over the engine tick base.</param>
/// <param name="PreferredAltitude">The altitude the producer holds.</param>
/// <param name="WeaveFrequency">The weave oscillator's frequency.</param>
/// <param name="CurveArcRaw">A curve-follow target's travelled arc length, a Q32 raw.</param>
/// <param name="CurveArcRemainder">The arc rate's integration remainder over the engine tick base.</param>
/// <param name="ActiveName">The producer the curve progress was last advanced under.</param>
/// <param name="ActiveCurveIndex">That producer's compiled curve, or -1 when it follows none.</param>
/// <param name="ActiveNavigationDomainIndex">The navigation domain that producer resolves through, or -1.</param>
/// <param name="Flock">The cached perception, its cadence and its attention stream.</param>
/// <param name="StandDown">Why the producer stands down, or <see cref="BodyProducerStandDown.None"/> while it runs.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryProducerSection(
    [WireSent] int AcquiredTarget,
    [WireSent] FixedQ4816 ActivityPhase,
    [WireSent] long ActivityPhaseRemainder,
    [WireSent] FixedQ4816 ActivityRate,
    [WireSent] FixedQ4816 Phase,
    [WireSent] long PhaseRemainder,
    [WireSent] FixedQ4816 PreferredAltitude,
    [WireSent] FixedQ4816 WeaveFrequency,
    [WireSent] long CurveArcRaw,
    [WireSent] long CurveArcRemainder,
    [WireSent(Cap = WireLimits.MaxStringBytes)] string? ActiveName,
    [WireSent] int ActiveCurveIndex,
    [WireSent] int ActiveNavigationDomainIndex,
    [WireSent] WorldPopulationFlockCheckpoint Flock,
    [WireSent] BodyProducerStandDown StandDown = BodyProducerStandDown.None
) : IContinuationSection<EntryProducerSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Producer;
}
/// <summary>A non-human body's reusable steering image: the producer intent its steering cadence last computed.</summary>
/// <param name="Intent">The cached steering intent.</param>
/// <param name="Seeded">Whether <paramref name="Intent"/> has been computed.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntrySteeringSection([WireSent] PlayerIntent Intent, [WireSent] bool Seeded) : IContinuationSection<EntrySteeringSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Steering;
}
/// <summary>A non-human body's phased motion and steering cadence, as deadlines (BodyAutonomyState): periods in the
/// body's local engine ticks; running, a batch's start and due in world engine ticks under <paramref name="Rate"/>;
/// frozen, the due field the local ticks left and the base the batch so far.</summary>
/// <param name="MotionPeriodTicks">The motion cadence's period, or 0 when the kit authors none.</param>
/// <param name="MotionBatchStartEngineTick">The world engine tick the running motion batch began at.</param>
/// <param name="MotionDueEngineTick">The world engine tick the motion cadence comes due at; frozen, the local ticks left.</param>
/// <param name="MotionBatchBaseTicks">The local ticks the motion batch carried in before its start.</param>
/// <param name="SteeringPeriodTicks">The steering cadence's period, or 0 when the kit authors none.</param>
/// <param name="SteeringBatchStartEngineTick">The world engine tick the running steering batch began at.</param>
/// <param name="SteeringDueEngineTick">The world engine tick the steering cadence comes due at; frozen, the local ticks left.</param>
/// <param name="SteeringBatchBaseTicks">The local ticks the steering batch carried in before its start.</param>
/// <param name="Rate">The local time rate the running deadlines were taken at.</param>
/// <param name="Frozen">Whether the cadences are frozen.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryCadenceSection(
    [WireSent] ulong MotionPeriodTicks,
    [WireSent] ulong MotionBatchStartEngineTick,
    [WireSent] ulong MotionDueEngineTick,
    [WireSent] ulong MotionBatchBaseTicks,
    [WireSent] ulong SteeringPeriodTicks,
    [WireSent] ulong SteeringBatchStartEngineTick,
    [WireSent] ulong SteeringDueEngineTick,
    [WireSent] ulong SteeringBatchBaseTicks,
    [WireSent] FixedQ4816 Rate,
    [WireSent] bool Frozen
) : IContinuationSection<EntryCadenceSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Cadence;
}
/// <summary>A body's cached route, without its path (<see cref="EntryRouteSection"/>).</summary>
/// <param name="DomainIndex">The navigation domain the route was searched in, or -1.</param>
/// <param name="GoalCell">The route's goal cell, or -1.</param>
/// <param name="Waypoint">The next path node the body steers toward.</param>
/// <param name="ExpandedLast">The nodes the last search expanded.</param>
/// <param name="Status">The route's status.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryNavigationSection(
    [WireSent] int DomainIndex,
    [WireSent] int GoalCell,
    [WireSent] int Waypoint,
    [WireSent] int ExpandedLast,
    [WireSent] NavigationStatus Status
) : IContinuationSection<EntryNavigationSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Navigation;
}
/// <summary>A cached route's path.</summary>
/// <param name="Path">The path's cells, from the start to the goal.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct EntryRouteSection(
    [WireSent(Cap = WorldNavigationCapacity.MaxPathNodes)] ReadOnlyMemory<int> Path
) : IContinuationTableSection<EntryRouteSection, int> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Route;
}
