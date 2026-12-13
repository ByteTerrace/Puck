using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    // Distances in the launch frame. Clearance is the swept waypoint's offset from the launch point.
    private readonly record struct ContactDestination(FixedVector3 Travel, FixedVector3 Clearance, FixedVector3 Normal,
        FixedVector3 Anchor, FixedVector3 CommandVelocity);

    private bool TrySampleContact(FixedContactTarget query, ref BodyMotionScratch scratch, out ContactDestination destination) {
        destination = default;
        if (Motion.TimedMove.IsActive || !CanStartTimedMove || m_contactField is not { } field || m_collider is null) {
            return false;
        }

        var (forward, strafe) = PlanarIntent(in scratch.Intent);
        var scale = MotionFactor(m_tuning.Factors.Reach);
        var depth = query.Depth * scale;
        var direction = PlanarCommand(forward, strafe, scratch.Orientation).RejectFrom(scratch.Up);
        var commanded = direction.Length;
        if (query.Direction == BodyContactDirection.Command) {
            if (commanded <= FixedQ4816.Zero) { return false; }
            direction /= commanded;
            var start = PoseSection.Position;
            var ahead = start + direction * (query.Reach * scale);
            var still = FixedVector3.Zero;
            var step = ContactStep(field, ref scratch);
            var probe = step.Sweep(in start, ref ahead, ref still);
            if (probe.Unproved || probe.Refusal != ContactRefusal.None || probe.ObstructionNormal == FixedVector3.Zero ||
                FixedVector3.Dot(probe.ObstructionNormal, scratch.Up) >= Configuration.WalkableThreshold ||
                FixedVector3.Dot(probe.ObstructionNormal, direction) >= FixedQ4816.Zero) { return false; }
            // A face whose own top the body's step clears is a step, not a ledge, whatever lies past it: the walk's
            // step-up takes it, and a run of such faces (a stair) rising more than a step over the travel's depth is
            // still climbed a step at a time.
            if ((probe.RequiredStepHeight > FixedQ4816.Zero) && (probe.RequiredStepHeight <= StepHeight)) { return false; }
            depth += FixedQ4816.Max(FixedQ4816.Zero, FixedVector3.Dot(ahead - start, direction));
        } else {
            if (!HoldOwnsVerticalChannel) { return false; }
            var (along, across) = HeldMotionInput(ref scratch);
            var axis = query.Direction == BodyContactDirection.HeldUp ? scratch.Facing : scratch.Right;
            var input = query.Direction == BodyContactDirection.HeldUp ? along : across;
            if (input == FixedQ4816.Zero) { return false; }
            var tangent = input > FixedQ4816.Zero ? axis : -axis;
            if (query.Sample == BodyContactSample.Grip) {
                if (HeldRow.TrackAlignment == FixedQ4816.One || TryFaceBehind(in HeldRow, HoldProbeOrigin + tangent * HoldStandoff, Motion.HoldNormal, HoldGravityUp, out _)) { return false; }
                return TrySampleGrip(in HeldRow, HoldGravityUp, tangent, query.Reach * scale, depth, field, ref scratch, out destination);
            }
            if (FixedVector3.Dot(tangent, scratch.Up) <= FixedQ4816.Zero) { return false; }
            direction = (-Motion.HoldNormal).RejectFrom(scratch.Up).Normalize();
            if (direction == FixedVector3.Zero || TryFaceBehind(in HeldRow, PoseSection.Position + scratch.Up * (query.Height * scale), Motion.HoldNormal, HoldGravityUp, out _)) { return false; }
        }

        var minimum = query.Direction == BodyContactDirection.Command ? StepHeight : FixedQ4816.Zero;
        var highest = query.Height * scale;
        const int Samples = 4;
        for (var index = 1; index <= Samples && highest > minimum; index++) {
            var height = minimum + (highest - minimum) * FixedQ4816.FromInteger(index) / FixedQ4816.FromInteger(Samples);
            if (TrySupportedStep(in direction, height, depth, ref scratch, out var travel, out var normal) &&
                FixedVector3.Dot(travel, scratch.Up) > minimum) {
                var speed = ApplySpeedHeld(scratch.MoveSpeed, in scratch.Intent) * FixedQ4816.Min(commanded, FixedQ4816.One);
                destination = new(travel, scratch.Up * height, normal, default, direction * speed);
                return true;
            }
        }
        return false;
    }

    private bool TrySupportedStep(in FixedVector3 into, FixedQ4816 raise, FixedQ4816 depth, ref BodyMotionScratch scratch, out FixedVector3 travel, out FixedVector3 normal) {
        travel = FixedVector3.Zero;
        normal = default;

        if (
            !CanStartTimedMove ||
            (m_contactField is not { } field) ||
            (m_collider is null)
        ) {
            return false;
        }

        var start = PoseSection.Position;
        var still = FixedVector3.Zero;
        var step = ContactStep(field: field, scratch: ref scratch);

        if (!FixedStepUp.TryStep(
            blocked: in start,
            intended: (start + (into * depth)),
            result: out var landing,
            start: in start,
            step: ref step,
            stepHeight: raise,
            up: in scratch.Up,
            velocity: in still
        ) || !FixedStepUp.Stands(
            field: field,
            groundNormal: landing.Resolution.GroundNormal,
            orientation: scratch.Orientation,
            position: landing.Position,
            scratch: ContactScratch,
            up: scratch.Up,
            volumes: ScaledColliderVolumes()
        )) {
            return false;
        }

        travel = (landing.Position - start);
        normal = landing.Resolution.GroundNormal;

        return true;
    }
    // Cast back along the supplied surface tangent from the far side of an edge. Both legs to the
    // candidate must sweep successfully and the body's probe must still find the grip at arrival.
    private bool TrySampleGrip(in FixedBodyHold hold, in FixedVector3 gravityUp, in FixedVector3 traverse,
        FixedQ4816 reach, FixedQ4816 depth, IContactField field, ref BodyMotionScratch scratch, out ContactDestination destination) {
        destination = default;
        var standoff = HoldStandoff;
        var probe = HoldProbeOrigin;

        if (
            !TryTakeHoldAlong(
                candidate: out var past,
                direction: -traverse,
                hold: in hold,
                origin: ((probe + (traverse * (standoff + reach))) - (Motion.HoldNormal * (standoff + depth))),
                up: in gravityUp
            ) ||
            (FixedVector3.Dot(left: past.Normal, right: Motion.HoldNormal) >= hold.TrackAlignment)
        ) {
            return false;
        }

        var turned = FixedVector3.Dot(left: past.Normal, right: traverse);

        if (turned <= FixedQ4816.Zero || turned < hold.TrackAlignment) {
            return false;
        }

        // Where the body's middle arrives, and how far along the traverse it must go before the rest of the way runs
        // level with the new face.
        var offset = ((past.Point + (past.Normal * standoff)) - probe);
        var outDistance = (FixedVector3.Dot(left: offset, right: past.Normal) / turned);

        if (outDistance <= FixedQ4816.Zero) {
            return false;
        }

        var start = PoseSection.Position;
        var still = FixedVector3.Zero;
        var step = ContactStep(field: field, scratch: ref scratch);
        var corner = (start + (traverse * outDistance));
        var around = corner;
        var outward = step.Sweep(position: ref around, previousPosition: in start, velocity: ref still);

        if (
            (outward.Refusal != ContactRefusal.None) ||
            outward.Unproved
        ) {
            return false;
        }

        var landed = (around + ((start + offset) - corner));
        var inward = step.Sweep(position: ref landed, previousPosition: in around, velocity: ref still);

        if (
            (inward.Refusal != ContactRefusal.None) ||
            inward.Unproved ||
            (FixedVector3.Dot(left: (landed - start), right: traverse) <= FixedQ4816.Zero) ||
            !TryFaceBehind(
                candidate: out var arrived,
                hold: in hold,
                normal: past.Normal,
                origin: (landed + (PoseSection.Up * HoldProbeHeight)),
                up: in gravityUp
            )
        ) {
            return false;
        }

        destination = new(landed - start, around - start, arrived.Normal, arrived.Point, traverse * scratch.MoveSpeed);
        return true;
    }

    private readonly record struct ContactMove(WorldTimedBodyMove Move, FixedVector3 Normal, FixedVector3 Anchor, bool Bind);

    private bool TryPrepareContactMove(in CompiledBodyInstruction instruction, ref BodyMotionScratch scratch, out ContactMove result) {
        result = default;
        var query = instruction.Contact!;
        if (!TrySampleContact(query, ref scratch, out var target) ||
            !TryPrepareTimedMove(in instruction, scratch.Orientation, scratch.Up, scratch.AttitudeUp, out var move)) { return false; }

        var yaw = move.Motion.Yaw;
        if (query.Face) {
            var frame = TimedYawFrame(scratch.Up, scratch.AttitudeUp).Conjugate();
            var facing = frame.Rotate(-target.Normal).RejectFrom(FixedVector3.UnitY);
            if (facing != FixedVector3.Zero) {
                yaw += FixedQ4816.WrapAngle(facing.Yaw() - move.StartYaw);
            }
        }
        var motion = move.Motion with {
            Displacement = target.Travel + move.Motion.Displacement,
            Arc = move.Motion.Arc + (target.Clearance - target.Travel / FixedQ4816.FromInteger(2)) * query.Via,
            Yaw = yaw,
        };
        result = new(move with { Motion = motion, ExitVelocity = target.CommandVelocity * query.Carry },
            target.Normal, target.Anchor, query.Bind);
        return true;
    }

    private void BeginContactMove(in ContactMove target, ref BodyMotionScratch scratch) {
        MotionEdit.TimedMove = target.Move;
        if (HasTimedYaw) { MotionEdit.RotationAccumulator.Reset(); }
        if (target.Bind) {
            MotionEdit.HoldAnchor = target.Anchor;
            MotionEdit.HoldNormal = target.Normal;
        } else if (Motion.TimedMove.Motion.Exclusive) {
            MotionEdit.HoldIndex = -1;
            MotionEdit.HoldAnchor = default;
            MotionEdit.HoldNormal = default;
            MotionEdit.HoldSpendAccumulator.Reset();
            MotionEdit.HoldRestoreAccumulator.Reset();
            scratch.FaceInto = default;
        }
        if (Motion.TimedMove.Motion.Exclusive) {
            CancelImpulse();
            scratch.FaceGuard = FaceEdges.None;
        }
    }
}
