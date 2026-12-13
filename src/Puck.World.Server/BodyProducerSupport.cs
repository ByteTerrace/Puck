using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Latest deterministic workload of authored non-human update cadences.</summary>
public readonly record struct WorldAutonomyStatistics(int MotionUpdates, int MotionDeferred, int SteeringUpdates);

internal readonly record struct BodySensorTarget(int Index, FixedVector3 Position, FixedQ4816 DistanceSquared) {
    public bool Exists => ((Index >= 0) || (Index == WorldTargetDesignation.PointIndex));
    public static BodySensorTarget None => new(
        Index: -1,
        Position: default,
        DistanceSquared: FixedQ4816.MaxValue
    );

    // A designated world-space point ridden by the same sensor-target shape a body target uses: FaceSensorTarget
    // and ProduceSteeringIntent's approach shape read only Position/DistanceSquared, so a point steers identically.
    // The index sentinel
    // keeps AcquiredTarget's body-index reads (>= 0 guarded) treating it as no acquired body.
    public static BodySensorTarget Point(FixedVector3 position, FixedQ4816 distanceSquared) => new(
        DistanceSquared: distanceSquared,
        Index: WorldTargetDesignation.PointIndex,
        Position: position
    );
}
internal readonly record struct BodyProducerSensors(BodySensorTarget Candidate, BodySensorTarget CurrentTarget, FixedVector3 FlockDesired = default);
internal struct BodyProducerState : Puck.State.IVersionedSection, IEquatable<BodyProducerState> {
    // A slot's state before anything is admitted to it: no target, no curve, no navigation domain, every oscillator at
    // zero. Every admission starts from this, so nothing an earlier occupant left reaches the next.
    public static BodyProducerState Fresh => new() {
        AcquiredTarget = -1,
        ActiveProducerCurveIndex = -1,
        ActiveProducerNavigationDomainIndex = -1,
    };

    // Why the producer stands down, or None while it runs. Set and cleared through WorldPopulation.SetProducerStandDown
    // and WorldPopulation.SyncPossession; a slot's new occupant starts with None.
    public BodyProducerStandDown StandDown;
    public int AcquiredTarget;
    public FixedQ4816 ActivityPhase;
    // The FixedRateAccumulator remainders (over the engine tick base) the two oscillators carry between refreshes;
    // assigning a phase outside the integration clears its remainder.
    public long ActivityPhaseRemainder;
    public FixedQ4816 ActivityRate;
    public FixedQ4816 Phase;
    public long PhaseRemainder;
    public FixedQ4816 PreferredAltitude;
    public FixedQ4816 WeaveFrequency;
    // Q32 raw — a curve-follow target's travelled arc length, wrapped/clamped to the compiled curve's own
    // TotalLengthRaw every advance. Held at the compiled solve's own scale, so it is read straight into
    // CompiledCurvatureSpline.EvaluateRaw and set from NearestStationRaw, never narrowed.
    public long CurveArcRaw;
    // The FixedRateAccumulator remainder (over the engine tick base) of the curve's arc rate, so a step covering any
    // number of engine ticks advances the station by exactly the rate's share of them. Cleared whenever CurveArcRaw is
    // assigned rather than advanced.
    public long CurveArcRemainder;
    // The (producer name, compiled curve index) CurveArcRaw was last advanced under. Selecting a producer starts
    // it: WorldPopulation.StageProducer sets CurveArcRaw to the curve's station nearest the body
    // (CompiledCurvatureSpline.NearestStationRaw) whenever either differs from this tick's
    // resolved producer, which covers a plain producer switch, a same-name kit retune onto a different curve row,
    // and switching away and back (the prior selection is never matched again, since re-selecting it is itself a
    // transition). ActiveProducerCurveIndex is -1 while the active producer is not a curve-follow source.
    public string? ActiveProducerName;
    public int ActiveProducerCurveIndex;
    // The navigation domain the active producer resolves through, or -1. Kept beside the curve index so a live
    // same-name producer retune invalidates its cached route before the next sensor read.
    public int ActiveProducerNavigationDomainIndex;
    public bool FlockSeeded;
    public int FlockGeneration;
    // Cached, UNCLAMPED neighbor contribution (magnitude <= 3). Goal/heading/frame are blended afresh each step.
    public FixedVector3 FlockDesired;
    public ulong FlockRemainingTicks;
    public ulong FlockSampleOrdinal;
    // Last actually perceived target, not a live read of the target body's current pose.
    public WorldFlockObservation? FlockTarget;

    /// <inheritdoc/>
    public readonly bool Equals(BodyProducerState other) => ((StandDown == other.StandDown) && ProgressEquals(before: in other));
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyProducerState other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(AcquiredTarget, Phase, CurveArcRaw, FlockGeneration);

    // Whether everything a producer run can move stands as in `before`: the selection, the oscillators, the curve
    // station, the acquired target and the flock's cached perception. StandDown is not a run's to move.
    public readonly bool ProgressEquals(in BodyProducerState before) => (
        (AcquiredTarget == before.AcquiredTarget) &&
        (ActivityPhase == before.ActivityPhase) && (ActivityPhaseRemainder == before.ActivityPhaseRemainder) && (ActivityRate == before.ActivityRate) &&
        (Phase == before.Phase) && (PhaseRemainder == before.PhaseRemainder) &&
        (PreferredAltitude == before.PreferredAltitude) && (WeaveFrequency == before.WeaveFrequency) &&
        (CurveArcRaw == before.CurveArcRaw) && (CurveArcRemainder == before.CurveArcRemainder) &&
        ReferenceEquals(objA: ActiveProducerName, objB: before.ActiveProducerName) &&
        (ActiveProducerCurveIndex == before.ActiveProducerCurveIndex) && (ActiveProducerNavigationDomainIndex == before.ActiveProducerNavigationDomainIndex) &&
        (FlockSeeded == before.FlockSeeded) && (FlockGeneration == before.FlockGeneration) && (FlockDesired == before.FlockDesired) &&
        (FlockRemainingTicks == before.FlockRemainingTicks) && (FlockSampleOrdinal == before.FlockSampleOrdinal) && (FlockTarget == before.FlockTarget)
    );
}
// A body's motion and steering cadences, each in the body's local engine ticks, kept as deadlines rather than counted
// down: running, a cadence holds the world engine tick its batch began and the one it comes due at, under the local
// time rate both were taken at (CadenceRate), plus the local ticks a rate change or a freeze carried into the batch
// (its base). Frozen, while the body is not planned (asleep, paused, held by a continuum), the due field holds the
// local ticks left until the cadence comes due and the base the batch so far. A planned body writes its cadences only
// when one comes due, its rate changes, or it freezes or thaws.
internal struct BodyAutonomyState : Puck.State.IVersionedSection {
    public ulong MotionPeriodTicks;
    public ulong MotionBatchStartEngineTick;
    public ulong MotionDueEngineTick;
    public ulong MotionBatchBaseTicks;
    public ulong SteeringPeriodTicks;
    public ulong SteeringBatchStartEngineTick;
    public ulong SteeringDueEngineTick;
    public ulong SteeringBatchBaseTicks;
    public FixedQ4816 CadenceRate;
    public bool CadenceFrozen;
    public PlayerIntent SteeringIntent;
    public bool SteeringSeeded;

    public void Clear() => this = default;
}
