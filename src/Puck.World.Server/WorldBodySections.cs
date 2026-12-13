using System.Collections.Immutable;
using Puck.Commands;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>Where a body is and how it stands: the state a moving body changes on every tick it moves. A body keeps it
/// behind a <see cref="Versioned{T}"/>, its one store of these values.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyPoseSection : IContinuationSection<BodyPoseSection>, IEquatable<BodyPoseSection> {
    /// <summary>The simulation position.</summary>
    [WireSent] public FixedVector3 Position;
    /// <summary>The stored heading scalar. A program that integrates the full attitude leaves it inert, and it is
    /// carried as stored either way: the heading a reader is answered is a function of this, the orientation and the
    /// program.</summary>
    [WireSent] public FixedQ4816 Yaw;
    /// <summary>The full attitude.</summary>
    [WireSent] public FixedQuaternion Orientation;
    /// <summary>The up axis the body's gravity opposes.</summary>
    [WireSent] public FixedVector3 Up;
    /// <summary>The position at the top of the most recently completed advance.</summary>
    [WireSent] public FixedVector3 PreviousPosition;
    /// <summary>The body's scale.</summary>
    [WireSent] public FixedQ4816 Scale;

    /// <summary>Gets the pose of a body before anything places it: at the origin, upright, unit scale.</summary>
    public static BodyPoseSection Initial => new() {
        Orientation = FixedQuaternion.Identity,
        Scale = FixedQ4816.One,
        Up = FixedVector3.UnitY,
    };
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Pose;

    /// <inheritdoc/>
    public readonly bool Equals(BodyPoseSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyPoseSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(Position, Yaw, Orientation, Up, PreviousPosition, Scale);
}
/// <summary>How a body moves: its velocities, the integration remainders and followers that carry them from step to
/// step, and the support, hold, tether, carry and medium state its next step reads. A body keeps it behind a
/// <see cref="VersionedRecord{T}"/> (its strike holds an immutable table), its one store of these values.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyMotionSection : IContinuationSection<BodyMotionSection>, IEquatable<BodyMotionSection> {
    /// <summary>The ramped horizontal velocity.</summary>
    [WireSent] public FixedVector3 PlanarVelocity;
    /// <summary>The vertical velocity.</summary>
    [WireSent] public FixedQ4816 VerticalVelocity;
    /// <summary>The airborne ballistic velocity across the body's up.</summary>
    [WireSent] public FixedVector3 BallisticTangent;
    /// <summary>The ballistic tangent's integrator.</summary>
    [WireSent] public FixedVector3RateAccumulator BallisticTangentAccumulator;
    /// <summary>The drive frame's climb attitude scalar.</summary>
    [WireSent] public FixedQ4816 DrivePitch;
    /// <summary>The timed impulse overlay's world-space velocity.</summary>
    [WireSent] public FixedVector3 OverlayVelocity;
    /// <summary>The active authored displacement and yaw, with their progress.</summary>
    [WireSent] public WorldTimedBodyMove TimedMove;
    /// <summary>A rigid kit's linear velocity.</summary>
    [WireSent] public FixedVector3 RigidVelocity;
    /// <summary>A rigid kit's angular velocity.</summary>
    [WireSent] public FixedVector3 RigidAngularVelocity;
    /// <summary>A rigid kit's resting latch.</summary>
    [WireSent] public bool RigidResting;
    /// <summary>Whether the last contact solve found support.</summary>
    [WireSent] public bool Grounded;
    /// <summary>Whether the medium hold's last evaluation found the body below the free surface.</summary>
    [WireSent] public bool InMedium;
    /// <summary>Whether that evaluation found the body inside the equilibrium band.</summary>
    [WireSent] public bool AtMediumBand;
    /// <summary>The body that applied the latest targeted effect, or -1.</summary>
    [WireSent] public int AffectingSubject;
    /// <summary>The position the body was activated at.</summary>
    [WireSent] public FixedVector3 Home;
    /// <summary>The population index of the body this one carries, or -1.</summary>
    [WireSent] public int Carrying;
    /// <summary>The population index of the body carrying this one, or -1.</summary>
    [WireSent] public int CarriedBy;
    /// <summary>The position integrator.</summary>
    [WireSent] public FixedVector3RateAccumulator PositionAccumulator;
    /// <summary>The rotation integrator.</summary>
    [WireSent] public FixedVector3RateAccumulator RotationAccumulator;
    /// <summary>The vertical velocity integrator.</summary>
    [WireSent] public FixedRateAccumulator VerticalVelocityAccumulator;
    /// <summary>The vertical velocity the last step's own thrust drove directly, outside the ballistic channel.</summary>
    [WireSent] public FixedQ4816 DirectVerticalVelocity;
    /// <summary>The whole-vector shaping ramp's integrator.</summary>
    [WireSent] public FixedRateAccumulator PlanarRampAccumulator;
    /// <summary>The anisotropic row's longitudinal integrator.</summary>
    [WireSent] public FixedRateAccumulator DriveLongAccumulator;
    /// <summary>The anisotropic row's lateral integrator.</summary>
    [WireSent] public FixedRateAccumulator DriveLatAccumulator;
    /// <summary>The anisotropic row's residual integrator.</summary>
    [WireSent] public FixedRateAccumulator DriveResidualAccumulator;
    /// <summary>The medium law's thrust ramp integrator.</summary>
    [WireSent] public FixedRateAccumulator MediumThrustRampAccumulator;
    /// <summary>The overlay integrator.</summary>
    [WireSent] public FixedVector3RateAccumulator OverlayAccumulator;
    /// <summary>The hold spend integrator.</summary>
    [WireSent] public FixedRateAccumulator HoldSpendAccumulator;
    /// <summary>The hold restore integrator.</summary>
    [WireSent] public FixedRateAccumulator HoldRestoreAccumulator;
    /// <summary>How long, in engine ticks, the body has driven into a face it has not taken.</summary>
    [WireSent] public ulong HoldDriveDwellTicks;
    /// <summary>The drawn-axis turn integrator.</summary>
    [WireSent] public FixedRateAccumulator AttitudeTurnAccumulator;
    /// <summary>The planar dynamics follower's state.</summary>
    [WireSent] public SecondOrderState3 PlanarFollower;
    /// <summary>The target the planar follower last saw.</summary>
    [WireSent] public FixedVector3 PlanarFollowerPreviousTarget;
    /// <summary>Whether the planar follower has consumed its first target.</summary>
    [WireSent] public bool PlanarFollowerSeeded;
    /// <summary>The vertical dynamics follower's state.</summary>
    [WireSent] public SecondOrderState VerticalFollower;
    /// <summary>The target the vertical follower last saw.</summary>
    [WireSent] public FixedQ4816 VerticalFollowerPreviousTarget;
    /// <summary>Whether the vertical follower has consumed its first target.</summary>
    [WireSent] public bool VerticalFollowerSeeded;
    /// <summary>The index of the held row in the kit's hold list, or -1.</summary>
    [WireSent] public int HoldIndex;
    /// <summary>The held surface point.</summary>
    [WireSent] public FixedVector3 HoldAnchor;
    /// <summary>The held surface's unit normal.</summary>
    [WireSent] public FixedVector3 HoldNormal;
    /// <summary>The axis the body is drawn standing on.</summary>
    [WireSent] public FixedVector3 AttitudeUp;
    /// <summary>Whether a surface hold has leaned the drawn axis.</summary>
    [WireSent] public bool AttitudeLeaned;
    /// <summary>The attach channel's previous threshold-crossing bit.</summary>
    [WireSent] public bool AttachPreviousBit;
    /// <summary>The detach channel's previous threshold-crossing bit.</summary>
    [WireSent] public bool DetachPreviousBit;
    /// <summary>The rope constraint, or <see langword="null"/> when none is attached.</summary>
    [WireSent] public FixedTetherConstraint? Tether;
    /// <summary>The anchor body's index, or -1 for a world-point tether.</summary>
    [WireSent] public int TetherAnchorBodyIndex;
    /// <summary>The world point or the body-local anchor offset.</summary>
    [WireSent] public FixedVector3 TetherAnchorPointOrLocalOffset;
    /// <summary>What the body's contact phase decided over its life.</summary>
    [WireSent] public BodyKinematicsWitness Kinematics;
    /// <summary>The unit normal of the walkable ground the body stood on when its last contact phase ended, or zero
    /// when it stood on none.</summary>
    [WireSent] public FixedVector3 GroundNormal;
    /// <summary>The line the body is drawn along over a run of steps.</summary>
    [WireSent] public BodyGroundLine GroundLine;
    /// <summary>The strike the body holds, with its serial, its clock and the bodies it has met.</summary>
    [WireSent] public WorldBodyStrike Strike;

    /// <summary>Gets the motion of a body before it has moved: every integrator bound to the engine tick and nothing
    /// held, carried, tethered or affecting it.</summary>
    public static BodyMotionSection Initial => new() {
        AffectingSubject = -1,
        AttitudeTurnAccumulator = BodySectionTime.Scalar(),
        BallisticTangentAccumulator = BodySectionTime.Vector(),
        CarriedBy = -1,
        Carrying = -1,
        DriveLatAccumulator = BodySectionTime.Scalar(),
        DriveLongAccumulator = BodySectionTime.Scalar(),
        DriveResidualAccumulator = BodySectionTime.Scalar(),
        HoldIndex = -1,
        HoldRestoreAccumulator = BodySectionTime.Scalar(),
        HoldSpendAccumulator = BodySectionTime.Scalar(),
        MediumThrustRampAccumulator = BodySectionTime.Scalar(),
        OverlayAccumulator = BodySectionTime.Vector(),
        PlanarRampAccumulator = BodySectionTime.Scalar(),
        PositionAccumulator = BodySectionTime.Vector(),
        RotationAccumulator = BodySectionTime.Vector(),
        TetherAnchorBodyIndex = -1,
        VerticalVelocityAccumulator = BodySectionTime.Scalar(),
    };
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Motion;

    /// <inheritdoc/>
    public readonly bool Equals(BodyMotionSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyMotionSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(PlanarVelocity, VerticalVelocity, RigidVelocity, Home, HoldIndex, Strike);
    /// <summary>Returns the section as a client's prediction compares it: its strike without the met set, which only
    /// the strike stage (<see cref="WorldPopulation.ResolveStrikes"/>) reads and writes.</summary>
    /// <param name="value">The section.</param>
    /// <returns>The section as compared.</returns>
    public static BodyMotionSection Predicted(in BodyMotionSection value) => (value.Strike.MetWords.IsEmpty ? value : (value with { Strike = value.Strike.WithoutMet() }));
}
/// <summary>The counts and frames that tick or settle while a body idles: the up-turn carry, the sleep floor, island
/// membership, the advance latch and the timed windows still running. A body keeps it behind a
/// <see cref="Versioned{T}"/>, its one store of these values.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyClocksSection : IContinuationSection<BodyClocksSection>, IEquatable<BodyClocksSection> {
    /// <summary>The carried rotation from world +Y into the body's up.</summary>
    [WireSent] public FixedQuaternion Frame;
    /// <summary>Whether the next solved gravity direction reseats the up axis.</summary>
    [WireSent] public bool UpNeedsReseat;
    /// <summary>The solved-field up-turn integrator.</summary>
    [WireSent] public FixedRateAccumulator UpTurnAccumulator;
    /// <summary>The contact-normal up-turn integrator.</summary>
    [WireSent] public FixedRateAccumulator ContactUpTurnAccumulator;
    /// <summary>The acceleration a sleeping kit last observed, or null for ordinary kit gravity.</summary>
    [WireSent] public FixedVector3? IdleSleepGravity;
    /// <summary>The simulation tick the body fell asleep at, or 0 while awake.</summary>
    [WireSent] public ulong AsleepSinceTick;
    /// <summary>The body's local idle engine ticks accrued toward the sleep floor before the current idle span: what a
    /// change of the body's local time rate carried forward.</summary>
    [WireSent] public ulong SleepIdleBaseTicks;
    /// <summary>One plus the engine tick the current idle span began at, or 0 while the body is not idle. The idle
    /// time is read, never counted: the base plus the span's engine ticks at <see cref="SleepIdleRate"/>.</summary>
    [WireSent] public ulong SleepIdleSincePlusOne;
    /// <summary>The body's local time rate over the current idle span.</summary>
    [WireSent] public FixedQ4816 SleepIdleRate;
    /// <summary>Zero while awake; otherwise one plus the root slot of the parked island.</summary>
    [WireSent] public int RigidSleepRootPlusOne;
    /// <summary>Whether the body's most recent step advanced under the ordinary path.</summary>
    [WireSent] public bool OrdinaryAdvanceAdmitted;
    /// <summary>The engine-time boundary already consumed from an inbound continuum trajectory, or
    /// <see langword="null"/> when none is in flight.</summary>
    [WireSent] public ulong? ContinuumConsumedThroughEngineTick;
    /// <summary>The engine ticks left on the live impulse overlay.</summary>
    [WireSent] public ulong OverlayRemainingTicks;
    /// <summary>A rigid kit's engine ticks under the resting thresholds so far.</summary>
    [WireSent] public ulong RigidRestingHoldTicks;
    /// <summary>Whether the body's producer was found at rest at its last run with no wake since.</summary>
    [WireSent] public bool ProducerRests;
    /// <summary>The unspent Q16 fraction of a local engine tick.</summary>
    [WireSent] public ushort LocalTimeFraction;

    /// <summary>Gets the clocks of a body that has not stepped: upright frame, integrators bound to the engine tick.</summary>
    public static BodyClocksSection Initial => new() {
        ContactUpTurnAccumulator = BodySectionTime.Scalar(),
        Frame = FixedQuaternion.Identity,
        UpTurnAccumulator = BodySectionTime.Scalar(),
    };
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Clocks;

    /// <inheritdoc/>
    public readonly bool Equals(BodyClocksSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyClocksSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(Frame, AsleepSinceTick, SleepIdleSincePlusOne, RigidSleepRootPlusOne, OverlayRemainingTicks, RigidRestingHoldTicks);
}
/// <summary>The time base every integrator a body section holds is bound to: the engine tick.</summary>
internal static class BodySectionTime {
    /// <summary>The engine ticks in one second.</summary>
    internal const long TicksPerSecond = ((long)FixedTickConversion.TicksPerSecond);

    /// <summary>Returns a scalar integrator bound to the engine tick, holding no remainder.</summary>
    /// <returns>The integrator.</returns>
    internal static FixedRateAccumulator Scalar() => new(ticksPerSecond: TicksPerSecond);
    /// <summary>Returns a vector integrator bound to the engine tick, holding no remainder.</summary>
    /// <returns>The integrator.</returns>
    internal static FixedVector3RateAccumulator Vector() => new(ticksPerSecond: TicksPerSecond);
}
/// <summary>The configuration a body's contact phase and facts read: what its kit and the population set it, never
/// what a step writes. A body keeps it behind a <see cref="Versioned{T}"/> so a view derived from it (the facts) is
/// derived again only when it moves. It is not continuation: the kit and the document derive it again.</summary>
internal struct BodyContactConfiguration : IVersionedSection {
    /// <summary>How the body's up follows gravity.</summary>
    public WorldBodyUpPolicy UpPolicy;
    /// <summary>The steepest slope the body stands on, as the cosine its ground normal must reach.</summary>
    public FixedQ4816 WalkableThreshold;
    /// <summary>The contact skin.</summary>
    public FixedQ4816 ContactSkin;

    /// <summary>Gets the configuration of a body no kit configured: every slope walkable.</summary>
    public static BodyContactConfiguration Initial => new() { WalkableThreshold = FixedQ4816.One };
}
/// <summary>The motion program's Recently-gate clocks, one per gate of the kit's shaping table.</summary>
/// <param name="Clocks">The clocks, in the table's slot order.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyMotionRecencySection(
    [WireSent(Cap = BodyActionSpecFactory.MaxRecencySlots)] ReadOnlyMemory<ulong> Clocks
) : IContinuationTableSection<BodyMotionRecencySection, ulong> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.MotionRecency;
}
/// <summary>The input images that arrive at a body and the routing they arrive under: one-tick publications the next
/// advance consumes, the held image a restore keeps, and the source, engagement and mapping that say what fills the
/// intent and where it goes. The source can name a producer, so the section holds a reference and a body keeps it
/// behind a <see cref="VersionedRecord{T}"/>.</summary>
[WireRecord(Deltas = true)]
public partial record struct BodyInputImagesSection : IContinuationSection<BodyInputImagesSection> {
    /// <summary>The live stream's submitted image.</summary>
    [WireSent] public PlayerIntent Submitted;
    /// <summary>Whether a submission is staged for the next advance.</summary>
    [WireSent] public bool HasSubmitted;
    /// <summary>The live-held device image.</summary>
    [WireSent] public PlayerIntent Held;
    /// <summary>The server-side producer's staged image.</summary>
    [WireSent] public PlayerIntent Producer;
    /// <summary>Whether a producer image is staged for the next advance.</summary>
    [WireSent] public bool HasProducer;
    /// <summary>The held image a restore keeps until the next input publication.</summary>
    [WireSent] public PlayerIntent TransferHeld;
    /// <summary>Whether <see cref="TransferHeld"/> is live.</summary>
    [WireSent] public bool HasTransferHeld;
    /// <summary>What fills the intent between tape segments.</summary>
    [WireSent] public IntentSource Source;
    /// <summary>Whether the resolved intent is diverted from the avatar.</summary>
    [WireSent] public bool Engaged;
    /// <summary>The compiled input mapping the images are addressed in.</summary>
    [WireSent] public ushort Mapping;
    /// <summary>The input epoch the mapping was selected at.</summary>
    [WireSent] public ulong Epoch;
    /// <summary>The tick, plus one, of the earliest press the staged submission carries on each channel, zero for none
    /// (<see cref="WorldAcceptedInput.Presses"/>).</summary>
    [WireSent] public PerChannel<ulong> PressTicks;
    /// <summary>That press's seconds into its tick.</summary>
    [WireSent] public PerChannel<FixedQ4816> PressOffsets;

    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.InputImages;
}
/// <summary>The images the last advance resolved, kept for what reads them afterwards: the intent an engaged body
/// diverts, the held, composed and scalar read-backs rules and commands answer from, and the relative input's
/// fractions below scalar precision. The section holds no reference, so a body keeps it behind a
/// <see cref="Versioned{T}"/>.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyInputReadbacksSection : IContinuationSection<BodyInputReadbacksSection>, IEquatable<BodyInputReadbacksSection> {
    /// <summary>The intent resolved on the most recent advance.</summary>
    [WireSent] public PlayerIntent EngagedIntent;
    /// <summary>The held overlay the last advance admitted.</summary>
    [WireSent] public PlayerIntent ReadHeld;
    /// <summary>The intent after the held overlay composed with the movement tier.</summary>
    [WireSent] public PlayerIntent ReadComposed;
    /// <summary>The step's scalar projection.</summary>
    [WireSent] public PlayerIntent ReadScalar;
    /// <summary>The conserved Q32.32 fractions, one per axis, inline; zeros for a body with no relative channel.</summary>
    [WireSent] public ChannelAxes RelativeRemainders;

    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.InputReadbacks;

    /// <inheritdoc/>
    public readonly bool Equals(BodyInputReadbacksSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyInputReadbacksSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(EngagedIntent, ReadHeld, ReadComposed, ReadScalar, RelativeRemainders);
}
/// <summary>One value per channel ordinal, stored inline: a table of <see cref="ChannelLimits.MaxChannels"/> elements
/// that is part of the value that holds it, so a section made of them holds no reference.</summary>
/// <typeparam name="T">The element type.</typeparam>
[System.Runtime.CompilerServices.InlineArray(length: ChannelLimits.MaxChannels)]
public struct PerChannel<T> : IEquatable<PerChannel<T>> where T : unmanaged {
    private T m_element;

    /// <inheritdoc/>
    public readonly bool Equals(PerChannel<T> other) =>
        System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: ((ReadOnlySpan<T>)this)).SequenceEqual(other: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: ((ReadOnlySpan<T>)other)));
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is PerChannel<T> other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() {
        var hash = default(HashCode);

        hash.AddBytes(value: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: ((ReadOnlySpan<T>)this)));
        return hash.ToHashCode();
    }
}
/// <summary>The action track: per channel, a timed press and its value, the previous threshold-crossing bit and a
/// pending tap; per lane, the press latch and the fact-edge memory. Every table holds one element per channel
/// ordinal, inline, so the section holds no reference and a body keeps it behind a <see cref="Versioned{T}"/>.</summary>
/// <remarks>The timed presses are deadlines read from a span, never counted down: each press's local ticks left are its
/// base less the local ticks the timer span has read since it began, and the span reads them from the world engine
/// ticks at the body's local time rate, carrying the fraction of a tick the body's own conversion carries, so it reads
/// exactly the local ticks the body's steps advanced. A body whose presses stand writes nothing: the section is written
/// when a press is set, when the span begins, when the body's rate changes, when a press runs out, and when the body
/// takes no step that would have counted the presses (a refusal, a deferral, a sleep, a carry), which stops the span.</remarks>
[WireRecord(Deltas = true)]
public partial struct BodyActionSection : IContinuationSection<BodyActionSection>, IEquatable<BodyActionSection> {
    /// <summary>Each channel's timed press: its local ticks left as of the timer span's start
    /// (<see cref="TimerSincePlusOne"/>), or, while no span runs, its local ticks left; zero for a channel no timed press
    /// holds. A press is live exactly while this is not zero: one that runs out is zeroed by the step it runs out in.</summary>
    [WireSent] public PerChannel<ulong> TimerBaseTicks;
    /// <summary>One plus the world engine tick the timer span began at, or zero while no span runs (the bases are then
    /// the local ticks left).</summary>
    [WireSent] public ulong TimerSincePlusOne;
    /// <summary>The body's local time rate over the timer span.</summary>
    [WireSent] public FixedQ4816 TimerRate;
    /// <summary>The fraction of a local tick the body's conversion carried when the timer span began.</summary>
    [WireSent] public ushort TimerFraction;
    /// <summary>The value each timed press holds while live.</summary>
    [WireSent] public PerChannel<FixedQ4816> TimerValues;
    /// <summary>Each channel's previous threshold-crossing bit.</summary>
    [WireSent] public PerChannel<bool> PreviousBit;
    /// <summary>Whether a tap is staged on each channel and not yet a timer.</summary>
    [WireSent] public PerChannel<bool> PendingPress;
    /// <summary>The value each staged tap holds.</summary>
    [WireSent] public PerChannel<FixedQ4816> PendingValue;
    /// <summary>Each lane's press latch.</summary>
    [WireSent] public PerChannel<ulong> LaneLatch;
    /// <summary>Each lane's previous-evaluation fact bits.</summary>
    [WireSent] public PerChannel<ulong> LaneFactHeld;
    /// <summary>The authority tick each lane's press action last fired in, plus one; zero for a lane that has not fired.</summary>
    [WireSent] public PerChannel<ulong> LaneFiredTick;
    /// <summary>The fraction of that tick each lane's press action fired at: its press's admitted instant inside the
    /// tick, in <c>[0, 1)</c>, or zero for a press with no instant of its own.</summary>
    [WireSent] public PerChannel<FixedQ4816> LaneFiredTime;

    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Action;

    /// <inheritdoc/>
    public readonly bool Equals(BodyActionSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyActionSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(HashCode.Combine(TimerBaseTicks, TimerValues, PreviousBit, PendingPress, PendingValue, LaneLatch, LaneFactHeld), LaneFiredTick, LaneFiredTime, TimerSincePlusOne, TimerRate, TimerFraction);
}
/// <summary>The action lanes' Recently-gate clocks, every lane's in lane order. Which lane owns which clocks is the
/// kit's compiled bindings to say, so the table carries the clocks alone.</summary>
/// <param name="Clocks">The clocks, lane by lane.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyLaneRecencySection(
    [WireSent(Cap = (ChannelLimits.MaxChannels * BodyActionSpecFactory.MaxRecencySlots))] ReadOnlyMemory<ulong> Clocks
) : IContinuationTableSection<BodyLaneRecencySection, ulong> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.LaneRecency;
}
/// <summary>One register's staged durable write.</summary>
/// <param name="Dirty">Whether a write is staged for the register.</param>
/// <param name="Kind">The staged write's kind.</param>
/// <param name="Operand">The staged write's operand.</param>
[WireRecord]
public readonly partial record struct WorldRegisterWriteImage([WireSent] bool Dirty, [WireSent] WorldDocumentWriteKind Kind, [WireSent] FixedQ4816 Operand);
/// <summary>The durable register writes staged for the profile and not yet drained, one row per register of the kit's
/// register file.</summary>
/// <param name="Rows">The rows, in register order.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyRegisterWritesSection(
    [WireSent(Cap = Puck.State.StateCapacity.MaxBodySlots)] ReadOnlyMemory<WorldRegisterWriteImage> Rows
) : IContinuationTableSection<BodyRegisterWritesSection, WorldRegisterWriteImage> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.RegisterWrites;
}
/// <summary>One register's staged incoming durable write.</summary>
/// <param name="Present">Whether a value is staged for the register.</param>
/// <param name="Value">The staged value.</param>
/// <param name="Timer">The staged timer ticks.</param>
/// <param name="Writer">The staged writer id.</param>
[WireRecord]
public readonly partial record struct WorldDurableInputImage([WireSent] bool Present, [WireSent] FixedQ4816 Value, [WireSent] ulong Timer, [WireSent(Cap = WireLimits.MaxStringBytes)] string Writer);
/// <summary>An incoming durable register write staged for a tick and not yet applied, one row per register of the
/// kit's register file. A row names its writer, so the table is immutable and a change replaces it: a body keeps the
/// section behind a <see cref="VersionedRecord{T}"/>.</summary>
/// <param name="Tick">The simulation tick the staged input targets.</param>
/// <param name="Rows">The rows, in register order.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyDurableInputSection(
    [WireSent] ulong Tick,
    [WireSent(Cap = Puck.State.StateCapacity.MaxBodySlots)] ImmutableArray<WorldDurableInputImage> Rows
) : IContinuationSection<BodyDurableInputSection> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.DurableInput;

    /// <summary>A register with nothing staged: no writer (the empty name, which is what the wire reads back for one).</summary>
    public static WorldDurableInputImage Unstaged { get; } = new(Present: false, Timer: 0UL, Value: FixedQ4816.Zero, Writer: string.Empty);

    /// <summary>Returns the section of a body with the given number of registers and nothing staged.</summary>
    /// <param name="registers">The number of registers.</param>
    /// <returns>The section.</returns>
    public static BodyDurableInputSection Empty(int registers) {
        if (registers == 0) {
            return new(Rows: [], Tick: 0UL);
        }

        var rows = new WorldDurableInputImage[registers];

        Array.Fill(array: rows, value: Unstaged);
        return new(Rows: ImmutableArray.Create(items: rows), Tick: 0UL);
    }
}
/// <summary>Who authorized each channel's scripted input: the actor of its timed press and of its pending tap, one
/// per channel ordinal. The tape's actors travel with its segments (<see cref="BodyTapeSection"/>). The tables are
/// immutable: a change replaces a table, so a body keeps the section behind a <see cref="VersionedRecord{T}"/>.</summary>
/// <param name="Timers">The actor of each channel's timed press.</param>
/// <param name="Pending">The actor of each channel's pending tap.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyScriptActorsSection(
    [WireSent(Count = ChannelLimits.MaxChannels)] ImmutableArray<Principal> Timers,
    [WireSent(Count = ChannelLimits.MaxChannels)] ImmutableArray<Principal> Pending
) : IContinuationSection<BodyScriptActorsSection> {
    /// <summary>Gets the section of a body with no scripted input: one unset actor per channel in both tables.</summary>
    public static BodyScriptActorsSection Empty { get; } = new(
        Pending: ImmutableArray.Create(items: new Principal[ChannelLimits.MaxChannels]),
        Timers: ImmutableArray.Create(items: new Principal[ChannelLimits.MaxChannels])
    );

    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.ScriptActors;

    /// <summary>Returns a table holding the given actors in its first ordinals and unset actors after them: the
    /// present table when it already does, so a write that changes nothing replaces nothing.</summary>
    /// <param name="current">The present table.</param>
    /// <param name="actors">The actors, by channel ordinal; ordinals past the channel count are dropped.</param>
    /// <returns>The table.</returns>
    public static ImmutableArray<Principal> Table(ImmutableArray<Principal> current, ReadOnlySpan<Principal> actors) {
        var count = Math.Min(val1: actors.Length, val2: ChannelLimits.MaxChannels);
        var table = (current.IsDefault ? default : current.AsSpan());

        if ((table.Length == ChannelLimits.MaxChannels) && table[..count].SequenceEqual(other: actors[..count]) && (table[count..].IndexOfAnyExcept(value: default(Principal)) < 0)) {
            return current;
        }

        var replaced = new Principal[ChannelLimits.MaxChannels];

        actors[..count].CopyTo(destination: replaced);
        return ImmutableArray.Create(items: replaced);
    }
}
/// <summary>One segment of a body's scripted tape.</summary>
/// <param name="Intent">The intent the segment holds while live.</param>
/// <param name="RemainingTicks">The engine ticks the segment held when it was enqueued.</param>
/// <param name="Actor">The actor who authorized the segment.</param>
[WireRecord]
public readonly partial record struct WorldTapeSegmentImage([WireSent] PlayerIntent Intent, [WireSent] ulong RemainingTicks, [WireSent] Principal Actor);
/// <summary>The scripted tape: its live segments, oldest first, and how far the front one has run. The table changes
/// only when a segment is enqueued, dequeued or first consumed; a tick of a running segment moves the front's spent
/// ticks alone. A body keeps the section behind a <see cref="VersionedRecord{T}"/>.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyTapeSection : IContinuationSection<BodyTapeSection>, IEquatable<BodyTapeSection> {
    /// <summary>The segments, in dequeue order.</summary>
    [WireSent(Cap = WorldBody.MaxTapeSegments)] public ImmutableArray<WorldTapeSegmentImage> Segments;
    /// <summary>The engine ticks the front segment has run.</summary>
    [WireSent] public ulong FrontSpentTicks;

    /// <summary>Gets the tape of a body with no segment.</summary>
    public static BodyTapeSection Empty => new() { Segments = [] };
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Tape;

    /// <summary>Gets the number of live segments.</summary>
    public readonly int Count => (Segments.IsDefault ? 0 : Segments.Length);
    /// <summary>Returns the engine ticks a segment has left: the front one's less what it has run.</summary>
    /// <param name="index">The segment's place in dequeue order.</param>
    /// <returns>The ticks left.</returns>
    public readonly ulong Remaining(int index) => ((index == 0)
        ? Segments[0].RemainingTicks.SubtractSaturating(right: FrontSpentTicks)
        : Segments[index].RemainingTicks
    );

    /// <inheritdoc/>
    public readonly bool Equals(BodyTapeSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyTapeSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(Count, FrontSpentTicks);
}
/// <summary>The motion program a body executes, by name, and the adjacency segment it has yet to resolve. A body keeps
/// it behind a <see cref="VersionedRecord{T}"/>.</summary>
[WireRecord(Deltas = true)]
public partial struct BodyProgramSection : IContinuationSection<BodyProgramSection>, IEquatable<BodyProgramSection> {
    /// <summary>The live motion program's name.</summary>
    [WireSent(Cap = WireLimits.MaxStringBytes)] public string BodyMotionProgramName;
    /// <summary>The already-evaluated adjacency segment awaiting ownership resolution, or <see langword="null"/> when
    /// the body may advance normally.</summary>
    [WireSent] public WorldContinuumTrajectory? PendingContinuum;

    /// <summary>Gets the program section of a body no program was selected for.</summary>
    public static BodyProgramSection Initial => new() { BodyMotionProgramName = string.Empty };
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Program;

    /// <inheritdoc/>
    public readonly bool Equals(BodyProgramSection other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is BodyProgramSection other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(BodyMotionProgramName, PendingContinuum);
}
/// <summary>The contacts a rigid body owns: every occupied manifold slot, in contact then slot order. They carry the
/// warm-start impulses the next rigid step solves from and the edges a sleeping island wakes along.</summary>
/// <param name="Slots">The occupied slots.</param>
[WireRecord(Deltas = true)]
public readonly partial record struct BodyContactsSection(
    [WireSent(Cap = WorldPopulation.MaximumRigidContactSlotsPerBody)] ReadOnlyMemory<WorldRigidContactSlot> Slots
) : IContinuationTableSection<BodyContactsSection, WorldRigidContactSlot> {
    /// <inheritdoc/>
    public static WorldContinuationSectionKind Section => WorldContinuationSectionKind.Contacts;
}
/// <summary>The sections a body owns of its slot's continuation, as one capture
/// (<see cref="WorldBody.CaptureSections"/>). Its fields, in order, are those sections' place in the continuation
/// (<see cref="WorldPopulationEntryCheckpoint.Walk"/>).</summary>
[WireRecord(Deltas = true)]
public partial struct WorldBodySections : IEquatable<WorldBodySections> {
    /// <inheritdoc/>
    public readonly bool Equals(WorldBodySections other) => WireEquals(left: in this, right: in other);
    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => ((obj is WorldBodySections other) && Equals(other: other));
    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(Pose, Clocks);

    /// <summary>Where the body is and how it stands.</summary>
    [WireSent] public BodyPoseSection Pose;
    /// <summary>How the body moves.</summary>
    [WireSent] public BodyMotionSection Motion;
    /// <summary>The counts and frames that tick while the body idles.</summary>
    [WireSent] public BodyClocksSection Clocks;
    /// <summary>The motion program's Recently-gate clocks.</summary>
    [WireSent] public BodyMotionRecencySection MotionRecency;
    /// <summary>The input images that arrive and their routing.</summary>
    [WireSent] public BodyInputImagesSection InputImages;
    /// <summary>The images the last advance resolved.</summary>
    [WireSent] public BodyInputReadbacksSection InputReadbacks;
    /// <summary>The action track.</summary>
    [WireSent] public BodyActionSection Action;
    /// <summary>The action lanes' Recently-gate clocks.</summary>
    [WireSent] public BodyLaneRecencySection LaneRecency;
    /// <summary>The staged durable register writes.</summary>
    [WireSent] public BodyRegisterWritesSection RegisterWrites;
    /// <summary>The staged incoming durable write.</summary>
    [WireSent] public BodyDurableInputSection DurableInput;
    /// <summary>The actors of the channels' scripted input.</summary>
    [WireSent] public BodyScriptActorsSection ScriptActors;
    /// <summary>The scripted tape.</summary>
    [WireSent] public BodyTapeSection Tape;
    /// <summary>The motion program and the pending adjacency segment.</summary>
    [WireSent] public BodyProgramSection Program;
    /// <summary>The owned rigid contacts.</summary>
    [WireSent] public BodyContactsSection Contacts;
}
