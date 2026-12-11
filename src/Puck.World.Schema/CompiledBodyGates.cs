using Puck.Maths;
using Puck.Physics.Motion;
using Puck.State.Rules;

namespace Puck.World;

/// <summary>One compiled trigger channel: the flattened conjunction gate, the press latch in engine ticks, and the
/// fixed-point effects in authored order.</summary>
public sealed record CompiledTrigger(CompiledGate Gate, ulong LatchTicks, CompiledBodyInstruction[] Effects);
/// <summary>One compiled fact trigger: the engine fact, the flattened additional gate, the edge/level mode, and the
/// effects a fire applies in order.</summary>
/// <param name="Fact">The engine fact.</param>
/// <param name="Gate">The flattened additional conjunction, empty when none is authored.</param>
/// <param name="Mode">Whether the trigger is level- or edge-fired (see <see cref="ActionTriggerMode"/>).</param>
/// <param name="Effects">The compiled effects, in authored order.</param>
public readonly record struct CompiledFactTrigger(ActionFact Fact, CompiledGate Gate, ActionTriggerMode Mode, CompiledBodyInstruction[] Effects);
/// <summary>A lane binding compiled once before simulation: both trigger channels plus the recency-clock table (one
/// slot per authored <c>recently</c> instance across both gates — the per-tick clock updater walks it) and the strike
/// table its <see cref="BodyMotionOp.Strike"/> instructions index (<see cref="CompiledBodyInstruction.Strike"/>).</summary>
public sealed record CompiledActionSpec(CompiledTrigger[] OnPress, CompiledTrigger? OnRelease, CompiledFactTrigger[] OnFact, ActionFact[] RecencyFacts, ulong[] RecencyWindows, FixedStrike[] Strikes) {
    /// <summary>Gets the longest latch among the press alternatives, in engine ticks: how long the lane's one press
    /// clock runs. An alternative with a shorter latch is armed only while the clock still reads above the
    /// difference.</summary>
    public ulong PressLatchTicks { get; } = ((OnPress.Length == 0) ? 0UL : OnPress.Max(selector: static trigger => trigger.LatchTicks));
}
/// <summary>One compiled row of a kit's <c>shaping</c> table — the unified velocity-shaping law
/// <see cref="BodyMotionOp.ShapeVelocity"/> reads. The first row whose <see cref="When"/> gate opens governs the
/// whole tick; a row carries exactly one of <see cref="Along"/> (used alone for the whole-vector response law, or
/// paired with <see cref="Across"/> for the drive decomposition) or <see cref="Dynamics"/> (the second-order
/// follower alternative).</summary>
/// <param name="When">The flattened gate, empty for the unconditional row.</param>
/// <param name="Along">The along-the-target/along-the-heading facet, or <see langword="null"/> for a
/// <see cref="Dynamics"/> row.</param>
/// <param name="Across">The across-the-heading facet selecting the drive decomposition, or <see langword="null"/>
/// for a row that shapes the whole vector.</param>
/// <param name="Dynamics">The second-order follower this row names, or <see langword="null"/> for an
/// <see cref="Along"/> row.</param>
/// <param name="TurnScale">The steering-authority multiplier while this row governs.</param>
public readonly record struct FixedBodyShaping(
    CompiledGate When,
    FixedShapingAlong? Along,
    FixedShapingAcross? Across,
    FixedMotionDynamics? Dynamics,
    FixedQ4816 TurnScale
);
/// <summary>The fixed-point compilation of a <see cref="WorldFacing"/>.</summary>
/// <param name="Rate">The fastest the heading turns toward the travel, radians per second; zero sets no limit.</param>
/// <param name="HalfLifeTicks">The engine ticks in which the angle to the travel halves; zero closes it at once.</param>
/// <param name="AtOnceBelow">The planar speed, world units per second, below which it turns at once.</param>
/// <param name="TurnAround">The turn-around, or <see langword="null"/> for none.</param>
public readonly record struct FixedFacing(FixedQ4816 Rate, ulong HalfLifeTicks, FixedQ4816 AtOnceBelow, FixedTurnAround? TurnAround = null);
/// <summary>The fixed-point compilation of a <see cref="WorldSlope"/>.</summary>
/// <param name="Climb">The share of its walk a body keeps travelling straight up.</param>
/// <param name="Descend">The share of its walk a body keeps travelling straight down.</param>
public readonly record struct FixedSlope(FixedQ4816 Climb, FixedQ4816 Descend);
/// <summary>The fixed-point compilation of a <see cref="WorldTurnAround"/>.</summary>
/// <param name="TimerSlot">The ordinal of the body timer register the move runs on.</param>
/// <param name="Beyond">The angle, radians, between push and heading past which a push turns the body round.</param>
/// <param name="Above">The planar speed, world units per second before the body's speed factor, at or above which it
/// does.</param>
/// <param name="SkidTicks">How long the body brakes holding its heading, engine ticks.</param>
/// <param name="PivotTicks">How long the heading takes to swing to the push, engine ticks: the timer's span after the
/// skid.</param>
public readonly record struct FixedTurnAround(int TimerSlot, FixedQ4816 Beyond, FixedQ4816 Above, ulong SkidTicks, ulong PivotTicks);
/// <summary>The compiled plane a body's motion is held to (<see cref="WorldMotionPlane"/>): the points <c>p</c> where
/// <c>dot(p, Normal) = Offset</c>.</summary>
/// <param name="Normal">The plane's unit normal in the world's frame.</param>
/// <param name="Offset">Where the plane stands along <paramref name="Normal"/> from the origin, metres.</param>
public readonly record struct FixedMotionPlane(FixedVector3 Normal, FixedQ4816 Offset) {
    /// <summary>Sets a place onto the plane and removes a velocity's part across it.</summary>
    /// <param name="position">The place, moved along the normal onto the plane.</param>
    /// <param name="velocity">The velocity, left with its part in the plane.</param>
    public void Hold(ref FixedVector3 position, ref FixedVector3 velocity) {
        position -= (Normal * (FixedVector3.Dot(left: position, right: Normal) - Offset));
        velocity = velocity.RejectFrom(unitAxis: Normal);
    }
}
/// <summary>Each input reads unity (0), admitted size (-1), or the body counter at index minus one.</summary>
public readonly record struct MotionFactorInputs(int Speed, int Launch, int Gravity, int Caps, int Medium, int Reach);
/// <summary>The one-time fixed-point compilation of an authored grounded motion row. Runtime simulation reads only
/// this form.</summary>
/// <remarks><see cref="Shaping"/> is simulation-affecting: it selects the slice of the tuning the velocity-shaping
/// stage reads. <see cref="ShapingRecencyFacts"/>/<see cref="ShapingRecencyWindows"/> are the shared recency-clock
/// table across every row's <c>recently</c> gate, and the per-tick clock updater walks it. <see cref="HoldGates"/>
/// holds one flattened <c>when</c> gate per row of the kit's hold list, in list order and empty for a row with no
/// condition, and <see cref="HoldRestoreGates"/> the same for each row's <c>restore.when</c>; their <c>recently</c>
/// gates share the same clock table.</remarks>
public readonly record struct FixedMotionTuning(
    FixedSpeed Speed,
    FixedTurn Turn,
    FixedBodyShaping[] Shaping,
    ActionFact[] ShapingRecencyFacts,
    ulong[] ShapingRecencyWindows,
    CompiledGate[] HoldGates,
    CompiledGate[] HoldRestoreGates,
    MotionMoveFrame MoveFrame,
    FixedFacing? Facing,
    FixedUpTurnRates UpTurn,
    FixedObstructionLatch Obstruction,
    FixedQ4816 GroundSnap,
    FixedQ4816 StepHeight,
    FixedQ4816 EmbedEscape,
    MotionFactorInputs Factors = default,
    FixedSlope? Slope = null,
    FixedMotionPlane? Plane = null
) {
    /// <summary>Gets a value indicating whether any shaping row names a second-order follower — whether the body's
    /// planar/vertical follower state is live and needs carrying across an up-axis transport.</summary>
    public bool HasDynamics {
        get {
            foreach (var row in Shaping) {
                if (row.Dynamics is not null) {
                    return true;
                }
            }

            return false;
        }
    }
    /// <summary>Gets the number of recency clocks the shaping table's recency gates share.</summary>
    public int RecencySlots => ShapingRecencyFacts.Length;
}
