using Puck.Maths;
using Puck.Networking;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The complete continuation of a body-relative move after its launch frame has been resolved.</summary>
/// <param name="Motion">The move's travel, yaw, duration, curve, arc and exclusivity.</param>
/// <param name="StartYaw">The body's yaw in the move's frame at the launch, in radians.</param>
/// <param name="ElapsedTicks">The engine ticks of the move already travelled.</param>
/// <param name="ExitVelocity">The planar velocity, in world units per second, an exclusive move hands the body on the
/// tick it ends; zero leaves it at rest.</param>
/// <param name="Owed">The travel, in world units, an exclusive move's earlier steps proposed and contact withheld,
/// proposed again with the next step's so the move still arrives where its path ends once the way clears.</param>
public readonly record struct WorldTimedBodyMove(FixedTimedMove Motion, FixedQ4816 StartYaw, ulong ElapsedTicks, FixedVector3 ExitVelocity = default,
    FixedVector3 Owed = default) {
    internal bool IsActive => (Motion.DurationTicks != 0);

    internal (FixedVector3 Displacement, FixedQ4816 RelativeYaw, ulong Elapsed) SampleStep(ulong stepTicks) {
        var end = ElapsedTicks + Math.Min(stepTicks, Motion.DurationTicks - ElapsedTicks);
        var next = Motion.Sample(end);
        return (next.Displacement - Motion.Sample(ElapsedTicks).Displacement, next.Yaw, end);
    }

    internal static void Write(WireWriter writer, in WorldTimedBodyMove move) {
        writer.WriteBoolean(value: move.IsActive);
        if (!move.IsActive) { return; }

        writer.WriteFixedVector(value: move.Motion.Displacement);
        writer.WriteFixed(value: move.Motion.Yaw);
        writer.WriteFixed(value: move.StartYaw);
        writer.WriteUInt64(value: move.Motion.DurationTicks);
        writer.WriteUInt64(value: move.ElapsedTicks);
        writer.WriteByte(value: (byte)move.Motion.Curve);
        writer.WriteFixedVector(value: move.Motion.Arc);
        writer.WriteBoolean(value: move.Motion.Exclusive);
        writer.WriteFixedVector(value: move.ExitVelocity);
        writer.WriteFixedVector(value: move.Owed);
    }

    // The bytes Write writes: the active flag, and an active move's lanes, ticks, curve and exclusivity.
    internal static int Size(in WorldTimedBodyMove move) => (move.IsActive ? (1 + ActiveBytes) : 1);
    private const int Vector = (3 * sizeof(long));
    private const int ActiveBytes = (Vector + sizeof(long) + sizeof(long) + sizeof(ulong) + sizeof(ulong) + 1 + Vector + 1 + Vector + Vector);

    internal static WorldTimedBodyMove Read(ref WireReader reader) {
        if (!reader.ReadBoolean()) { return default; }

        var displacement = reader.ReadFixedVector();
        var yaw = reader.ReadFixed();
        var startYaw = reader.ReadFixed();
        var duration = reader.ReadUInt64();
        var elapsed = reader.ReadUInt64();
        var curve = (BodyMotionCurve)reader.ReadByte();
        var arc = reader.ReadFixedVector();
        var exclusive = reader.ReadBoolean();
        var exitVelocity = reader.ReadFixedVector();
        var owed = reader.ReadFixedVector();
        if ((elapsed >= duration) || !Enum.IsDefined(curve)) {
            reader.Fail(detail: "invalid timed move continuation", refusal: WireRefusal.PayloadMalformed);
            return default;
        }
        return new(Motion: new(displacement, yaw, duration, curve, arc, exclusive), StartYaw: startYaw, ElapsedTicks: elapsed, ExitVelocity: exitVelocity,
            Owed: owed);
    }
}

public sealed partial class WorldBody {

    internal bool CanStartTimedMove => (m_rigid is null) && m_bodyMotionProgram.SupportsTimedMove;

    private bool HasTimedYaw => Motion.TimedMove.IsActive && (Motion.TimedMove.Motion.Yaw != FixedQ4816.Zero);

    private static bool TimedYawUsesTransport(FixedVector3 up, FixedVector3 attitudeUp) =>
        (up != FixedVector3.UnitY) && ((attitudeUp == up) || (attitudeUp == FixedVector3.Zero));

    private FixedQuaternion TimedYawFrame(FixedVector3 up, FixedVector3 attitudeUp) =>
        (TimedYawUsesTransport(up, attitudeUp)
            ? Clocks.Frame
            : FixedQuaternion.FromTo(from: FixedVector3.UnitY, to: (attitudeUp == FixedVector3.Zero ? up : attitudeUp)));

    internal bool CanPrepareTimedMove(in CompiledBodyInstruction instruction) =>
        TryPrepareTimedMove(in instruction, PoseSection.Orientation, PoseSection.Up, Motion.AttitudeUp, out _);

    private bool TryPrepareTimedMove(in CompiledBodyInstruction instruction, FixedQuaternion orientation, FixedVector3 up,
        FixedVector3 attitudeUp, out WorldTimedBodyMove move) {
        move = default;
        if (!CanStartTimedMove) { return false; }

        var right = orientation.Rotate(vector: FixedVector3.UnitX).RejectFrom(unitAxis: up);
        var back = orientation.Rotate(vector: FixedVector3.UnitZ).RejectFrom(unitAxis: up);
        FixedVector3 displacement;
        FixedVector3 arc;
        try {
            // A move toward a point carries the displacement its effect resolved in world axes; any other travels in
            // the body's own frame at the body's scale. The arc stands along the body's up either way.
            displacement = (instruction.WorldFrame
                ? instruction.Direction
                : checked((((right * instruction.Direction.X) + (back * instruction.Direction.Z)) + (up * instruction.Direction.Y)) * MotionFactor(m_tuning.Factors.Reach)));
            arc = checked((up * instruction.Arc) * MotionFactor(m_tuning.Factors.Reach));
        } catch (OverflowException) {
            return false;
        }

        var startYaw = (TimedYawFrame(up, attitudeUp).Conjugate() * orientation).Yaw();
        move = new(Motion: new(displacement, instruction.Value, instruction.DurationTicks, instruction.Curve, arc, instruction.Exclusive), StartYaw: startYaw, ElapsedTicks: 0);
        return true;
    }

    // This is still a proposal. Advance restores the whole move clock and pose when the contact phase refuses it.
    private bool ProposeTimedMove(ref BodyMotionScratch scratch) {
        if (!Motion.TimedMove.IsActive) { return true; }

        var sample = Motion.TimedMove.SampleStep(scratch.StepTicks);

        // An exclusive move owns the translation: the step starts from where the body stands, whatever its program
        // integrated, and the body carries no velocity out of the move but what it gains after it ends. It is off its
        // support for the move's whole length, so the ground snap never holds it to the surface it is leaving. The
        // contact resolve after this proposal writes the step's velocity back into the channels
        // (ResolveProgramContacts), so the step's velocity is the move's too: zero, or the exit velocity on its last
        // tick, never what the program integrated from the velocity the body held as the move began.
        if (Motion.TimedMove.Motion.Exclusive) {
            scratch.NextPosition = PoseSection.Position;
            scratch.Velocity = FixedVector3.Zero;
            MotionEdit.PlanarVelocity = FixedVector3.Zero;
            MotionEdit.VerticalVelocity = FixedQ4816.Zero;
            MotionEdit.VerticalVelocityAccumulator.Reset();
            ClearBallisticTangent();
            MotionEdit.Grounded = false;
        }
        var step = sample.Displacement;
        if (Motion.TimedMove.Motion.Exclusive && !FixedVector3.TryAdd(step, Motion.TimedMove.Owed, out step)) {
            NoteSweepRefusal(refusal: ContactRefusal.UnrepresentableSweep);
            return false;
        }
        if (!FixedVector3.TryAdd(scratch.NextPosition, step, out var nextPosition)
            || !FixedVector3.TrySubtract(nextPosition, PoseSection.Position, out _)) {
            NoteSweepRefusal(refusal: ContactRefusal.UnrepresentableSweep);
            return false;
        }
        scratch.NextPosition = nextPosition;

        if (HasTimedYaw) {
            var relative = FixedQ4816.WrapAngle(radians: sample.RelativeYaw);
            PoseEdit.Yaw = FixedQ4816.WrapAngle(radians: (Motion.TimedMove.StartYaw + relative));
            var rotation = FixedQuaternion.FromAxisAngle(angle: PoseSection.Yaw, axis: FixedVector3.UnitY);
            scratch.Orientation = TimedYawFrame(scratch.Up, scratch.AttitudeUp) * rotation;
        }
        if (sample.Elapsed == Motion.TimedMove.Motion.DurationTicks) {
            // An exclusive move ends at rest unless it hands the body on at a speed.
            if (Motion.TimedMove.Motion.Exclusive) {
                MotionEdit.PlanarVelocity = Motion.TimedMove.ExitVelocity;
                scratch.Velocity = Motion.TimedMove.ExitVelocity;
            }

            MotionEdit.TimedMove = default;
        } else {
            MotionEdit.TimedMove = Motion.TimedMove with { ElapsedTicks = sample.Elapsed };
        }
        return true;
    }

    // An exclusive move's step is the path's own travel plus what contact withheld before, so travel a face or an edge
    // stops (a mantle's arc meeting the top it pulls over) is owed until the way clears, and the move arrives where its
    // path ends, which its contact query proved can be stood on. Runs after the contact resolve, with the position the
    // proposal aimed at; a finished move owes nothing.
    private void SettleTimedMove(in FixedVector3 proposed, in FixedVector3 resolved) {
        if (!Motion.TimedMove.IsActive || !Motion.TimedMove.Motion.Exclusive) { return; }

        MotionEdit.TimedMove = Motion.TimedMove with { Owed = (proposed - resolved) };
    }
}
