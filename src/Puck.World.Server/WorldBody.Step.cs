using Puck.Maths;
using Puck.World.Protocol;
using Puck.Physics.Motion;
using Puck.Physics;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    internal bool ApplyTargetedEffect(int sourceIndex, CompiledBodyInstruction instruction, bool validatedFiring = false) {
        var slot = ((instruction.StateName is null)
            ? -1
            : FindActionState(name: instruction.StateName)
        );
        // A deferred delivery is checked against the state preceding that delivery as well as the firing's
        // earlier proposal. Another body's intervening firing may have changed the allowed tuple.
        var local = instruction with { Target = ActionTarget.Self, StateSlot = slot };

        if (!validatedFiring && (m_stateLane?.Input is { } input) && !input.TryValidateEffects(m_stateOrdinal,
            new ReadOnlySpan<CompiledBodyInstruction>(reference: in local), default, out _)) { return false; }
        var applied = true;

        switch (instruction.Operation) {
            case BodyMotionOp.SetVerticalVelocity:
            case BodyMotionOp.ScaleVerticalVelocity:
            case BodyMotionOp.PlanarImpulse:
            case BodyMotionOp.TimedMove:
                applied = TryApplyKinematicEffect(in instruction, in InputReadbacks.ReadComposed, PoseSection.Orientation, PoseSection.Up, Motion.AttitudeUp);
                break;
            case BodyMotionOp.SetState when ((slot >= 0) && (m_actionStateDefinitions[slot].Kind == ActionStateKind.Counter)):
                ApplyRawState(
                    slot: slot,
                    requested: instruction.Value.Value,
                    writer: "foreign-effect",
                    reason: "setState"
                );
                MarkDurableDirty(slot: slot);
                break;
            case BodyMotionOp.AddState when ((slot >= 0) && (m_actionStateDefinitions[slot].Kind == ActionStateKind.Counter)):
                var beforeAdd = StateCounter(slot: slot);
                ApplyRawState(
                    slot: slot,
                    requested: (beforeAdd + instruction.Value).Value,
                    writer: "foreign-effect",
                    reason: "addState"
                );
                MarkDurableDirty(
                    slot: slot,
                    kind: WorldDocumentWriteKind.Add,
                    operand: (StateCounter(slot: slot) - beforeAdd)
                );
                break;
            case BodyMotionOp.StartTimer when ((slot >= 0) && (m_actionStateDefinitions[slot].Kind == ActionStateKind.Timer)):
                ApplyRawState(
                    reason: "startTimer",
                    requested: checked((long)instruction.DurationTicks),
                    slot: slot,
                    writer: "foreign-effect"
                );
                MarkDurableDirty(slot: slot);
                break;
            default:
                applied = false;
                break;
        }
        if (applied) {
            WakeUp();
            MotionEdit.AffectingSubject = sourceIndex;
            if (!validatedFiring && (instruction.Operation is BodyMotionOp.SetState or BodyMotionOp.AddState or BodyMotionOp.StartTimer)) {
                m_stateLane?.Input?.CommitKitEffects(m_stateOrdinal);
            }
        }
        return applied;
    }
    [System.Runtime.CompilerServices.SkipLocalsInit]
    internal void ExecuteProducer(CompiledBodyProducer producer, ref BodyProducerState state, in BodyProducerSensors sensors, ulong stepTicks) {
        System.Runtime.CompilerServices.Unsafe.SkipInit(value: out BodyMotionScratch scratch);
        scratch.Intent = default;
        scratch.Producer = producer;
        scratch.ProducerState = state;
        scratch.ProducerSensors = sensors;
        scratch.SensorTarget = BodySensorTarget.None;
        scratch.TurnSpeed = ResolveTurnRate();
        scratch.StepTicks = stepTicks;
        scratch.ShownOffsetBefore = Motion.GroundLine.Offset;
        scratch.GoverningShapingRow = -1;

        // A producer's operations write only the scratch, so a run that throws leaves the body and its producer state
        // exactly as they were: the run is refused, the body holds still for it, and the fault is the body's own.
        try {
            for (var phase = 0; (phase < producer.Program.Phases.Length); phase++) {
                foreach (var op in producer.Program.Phases[phase]) {
                    ExecutePhaseOperation(
                        op: op,
                        scratch: ref scratch
                    );
                }
            }
        } catch (Exception error) when (IsProducerFault(error: error)) {
            NoteProducerFault(error: error);
            StageProducerIntent(intent: default);

            return;
        }

        m_producerFault = null;
        state = scratch.ProducerState;
        StageProducerIntent(intent: in scratch.Intent);
    }

    private bool ApplyEffects(CompiledBodyInstruction[] effects, ref BodyMotionScratch scratch, int logicalChannel = -1) {
        if ((m_stateLane?.Input is { } input) && !input.TryValidateEffects(body: scratch.EntityIndex, effects: effects, reason: out _, targets: scratch.EffectTargets)) {
            return false;
        }
        if (ImpulseStopsAtFaceEdge(effects, ref scratch)) { return false; }

        // A firing samples every destination against its entry pose before spending anything. Most have
        // no sample, and a single sample stays on the stack.
        ContactMove first = default;
        ContactMove[]? others = null;
        var sampled = 0;
        for (var index = 0; index < effects.Length; index++) {
            if (effects[index].Contact is null) { continue; }
            if (!TryPrepareContactMove(in effects[index], ref scratch, out var target)) { return false; }
            if (sampled++ == 0) { first = target; }
            else { (others ??= new ContactMove[effects.Length])[index] = target; }
        }
        var epoch = InputEpoch;
        var writesState = false;

        sampled = 0;
        for (var index = 0; index < effects.Length; index++) {
            ref readonly var effect = ref effects[index];
            if (effect.Contact is not null) {
                BeginContactMove(sampled++ == 0 ? first : others![index], ref scratch);
                continue;
            }
            if (effect.Target == ActionTarget.Self) {
                writesState |= (effect.Operation is BodyMotionOp.SetState or BodyMotionOp.AddState or BodyMotionOp.StartTimer);
                ExecuteOperation(
                    instruction: in effect,
                    scratch: ref scratch
                );
                continue;
            }

            var target = scratch.EffectTargets.Resolve(target: effect.Target);

            if ((target >= 0) && (m_stateLane?.Input is { } runtime) &&
                (effect.Operation is BodyMotionOp.SetState or BodyMotionOp.AddState or BodyMotionOp.StartTimer)) {
                runtime.ApplyKitForeignState(instruction: effect, sourceIndex: scratch.EntityIndex, targetIndex: target);
                writesState = true;
                continue;
            }

            if (
                (target >= 0) &&
                (scratch.EffectOutputs is not null)
            ) {
                scratch.EffectOutputs.Add(item: new BodyEffectOutput(
                    Instruction: effect,
                    SourceIndex: scratch.EntityIndex,
                    TargetIndex: target
                ));
            }
        }
        if (writesState) { m_stateLane?.Input?.CommitKitEffects(body: scratch.EntityIndex, logicalChannel: logicalChannel); }
        if (InputEpoch != epoch) { scratch.Intent = InputReadbacks.EngagedIntent; }
        return true;
    }
    // The shared hard-teleport commit: clear the affected integration carries. Face only resets rotation; Warp resets
    // position and vertical state but preserves rotation; full Pose/Reconcile operations reset every carry. SetBodyMotionProgram
    // resets the pose carries and only resets vertical state when switching to grounded.
    private void CommitTeleport(bool resetPosition = true, bool resetVertical = true, bool resetRotation = true) {
        // Every hard-teleport caller (Pose/Warp/Face/Reconcile, a motion-program switch) is a pose the caller
        // directed at this body — see WorldBody.Sleep.cs's own remarks. It is a discontinuity: the door wakes what rests
        // on or holds the body and forgets its contacts; it reads the contacts and the island root, never the pose the
        // caller just wrote.
        Disturb();
        WakeUp();

        if (resetPosition) {
            MotionEdit.PositionAccumulator.Reset();
            // A hard reposition cancels any in-flight impulse overlay (a warp never carries a dash across).
            CancelImpulse();
            // Same discontinuity reason as the velocity resets below: without this, a warped body's swept
            // portal-crossing segment would ghost from the pre-warp position through every frame in between. The
            // caller has already written the new m_position by the time CommitTeleport runs, so this collapses the
            // segment to a point exactly at the landing spot — the degenerate case the swept test reduces to.
            PoseEdit.PreviousPosition = PoseSection.Position;
            // Nothing the body stood on or walked over comes with it.
            MotionEdit.GroundNormal = FixedVector3.Zero;
            MotionEdit.GroundLine = default;
        }

        if (resetRotation) {
            MotionEdit.RotationAccumulator.Reset();
        }
        if (resetPosition || resetRotation) {
            MotionEdit.TimedMove = default;
        }

        if (resetVertical) {
            ResetVertical();
        }
    }
    // Ends the impulse overlay a planarImpulse effect started, where something else takes the body's translation.
    private void CancelImpulse() {
        MotionEdit.OverlayVelocity = default;
        ClocksEdit.OverlayRemainingTicks = 0;
        MotionEdit.OverlayAccumulator.Reset();
    }
    // An angle in radians normalized into [0, 360) degrees, so an echo is a stable compass reading (a -10° pitch reads
    // as 350°, level as 0°).
    private static float CompassDegrees(float radians) =>
        float.RadiansToDegrees(radians: VectorFunctions.WrapTurn(radians: radians));
    private void ComputeLocalTargetVelocity(ref BodyMotionScratch scratch) {
        // The free program shares the kit's declared movement frame. Under World, the client has ALREADY rotated
        // the planar pair through camera yaw, so rotating it through body attitude again is a second composition
        // (the source of direction-dependent flight and apparent vertical loss after a handoff). World also makes
        // MoveUp literal world Y, keeping an upright hover body's ascent independent of its rendered facing. Heading
        // retains true 6DOF body-local flight.
        var facing = (m_tuning.MoveFrame.SubmitsWorldAxes()
            ? -FixedVector3.UnitZ
            : scratch.Orientation.Rotate(vector: -FixedVector3.UnitZ)
        );
        var right = (m_tuning.MoveFrame.SubmitsWorldAxes()
            ? FixedVector3.UnitX
            : scratch.Orientation.Rotate(vector: FixedVector3.UnitX)
        );
        var up = (m_tuning.MoveFrame.SubmitsWorldAxes()
            ? FixedVector3.UnitY
            : scratch.Orientation.Rotate(vector: FixedVector3.UnitY)
        );

        var (forward, strafe) = PlanarIntent(intent: in scratch.Intent);

        scratch.Velocity = ((((facing * forward) + (right * strafe)) + (up * Role(
            intent: in scratch.Intent,
            role: ChannelRole.MoveUp
        ))) * scratch.MoveSpeed);
        scratch.TargetVelocity = scratch.Velocity;
    }
    // Resolve the accepted tick's movement resultant through the same surface projection as locomotion.
    // Normalization gives a fixed overlay speed even at partial stick deflection.
    private FixedVector3 ImpulseDirection(in CompiledBodyInstruction instruction, in PlayerIntent intent, FixedQuaternion orientation) {
        // A world-frame push (a rule's push turned by another body) rides as the rule turned it.
        if (instruction.WorldFrame) { return instruction.Direction; }
        if (TryImpulseOnFace(direction: out var onFace, instruction: in instruction, intent: in intent, orientation: orientation)) {
            return onFace;
        }
        if (instruction.UseMoveDirection) {
            var scratch = default(BodyMotionScratch);
            FixedVector3 direction;

            scratch.Intent = intent;
            scratch.Orientation = orientation;
            scratch.Up = PoseSection.Up;

            if (!TryCommandedMoveDirection(direction: out direction, scratch: ref scratch)) {
                var (forward, strafe) = PlanarIntent(intent: in intent);

                direction = PlanarCommand(forward: forward, orientation: in orientation, strafe: strafe).RejectFrom(unitAxis: PoseSection.Up);
            }
            if (direction != FixedVector3.Zero) { return direction.WithLength(length: FixedQ4816.One); }
        }
        return orientation.Rotate(vector: instruction.Direction);
    }
    private bool TryApplyKinematicEffect(in CompiledBodyInstruction instruction, in PlayerIntent intent,
        FixedQuaternion orientation, FixedVector3 up, FixedVector3 attitudeUp) {
        switch (instruction.Operation) {
            case BodyMotionOp.SetVerticalVelocity:
            case BodyMotionOp.ScaleVerticalVelocity:
                MotionEdit.VerticalVelocity = ((instruction.Operation == BodyMotionOp.SetVerticalVelocity)
                    ? (instruction.Value * MotionFactor(m_tuning.Factors.Launch))
                    : (Motion.VerticalVelocity * instruction.Value));
                if (Motion.VerticalVelocity > FixedQ4816.Zero) { MotionEdit.Grounded = false; }
                MotionEdit.VerticalVelocityAccumulator.Reset();
                return true;
            case BodyMotionOp.PlanarImpulse:
                MotionEdit.OverlayVelocity = (ImpulseDirection(in instruction, in intent, orientation) * (instruction.Value * MotionFactor(m_tuning.Factors.Launch)));
                ClocksEdit.OverlayRemainingTicks = instruction.DurationTicks;
                MotionEdit.OverlayAccumulator.Reset();
                return true;
            case BodyMotionOp.TimedMove:
                if (!TryPrepareTimedMove(in instruction, orientation, up, attitudeUp, out var move)) { return false; }
                MotionEdit.TimedMove = move;
                if (HasTimedYaw) { MotionEdit.RotationAccumulator.Reset(); }
                return true;
            default:
                throw new ArgumentOutOfRangeException(nameof(instruction));
        }
    }
    private void ComputePlanarTargetVelocity(ref BodyMotionScratch scratch) {
        var effectiveMoveSpeed = ApplySpeedHeld(
            baseSpeed: scratch.MoveSpeed,
            intent: in scratch.Intent
        );

        if (TryCommandedMoveDirection(
            direction: out var direction,
            scratch: ref scratch
        )) {
            scratch.TargetVelocity = (direction * effectiveMoveSpeed);
        } else {
            var (forward, strafe) = PlanarIntent(intent: in scratch.Intent);

            (forward, strafe) = GuardFace(
                command: CommandOnFace(
                    forward: forward,
                    into: in scratch.FaceInto,
                    right: in scratch.Right,
                    strafe: strafe
                ),
                guard: scratch.FaceGuard
            );

            scratch.TargetVelocity = (((scratch.Facing * forward) + (scratch.Right * strafe)) * effectiveMoveSpeed);
        }

        if (m_bodyMotionProgram.PlanarTarget is { } planarTarget) {
            scratch.TargetVelocity = ScaleAgainstHeading(
                orientation: in scratch.Orientation,
                parameters: in planarTarget,
                target: scratch.TargetVelocity
            );
        }

        // A turn-around's skid aims the body at a standstill, so its shaping brakes it before the pivot.
        StartTurnAround(scratch: ref scratch);

        if (Motion.Grounded && (m_tuning.Facing is { } facing) && (TurnAroundPhaseOf(facing: in facing) == TurnAroundPhase.Skid)) {
            scratch.TargetVelocity = FixedVector3.Zero;
        }
    }
    // The program's planarTarget parameters: the target decomposes against the heading the frame operation resolved
    // (scratch.Orientation, which under a World move frame is the heading attitude while Facing/Right are world
    // axes), its lateral part scaled by Strafe and a part opposing the heading by Backward. The remainder (whatever
    // lies along the heading's up) passes through untouched.
    private static FixedVector3 ScaleAgainstHeading(in FixedQuaternion orientation, in FixedPlanarTarget parameters, FixedVector3 target) {
        var facing = orientation.Rotate(vector: -FixedVector3.UnitZ);
        var right = orientation.Rotate(vector: FixedVector3.UnitX);
        var along = FixedVector3.Dot(
            left: target,
            right: facing
        );
        var across = FixedVector3.Dot(
            left: target,
            right: right
        );
        var rest = ((target - (facing * along)) - (right * across));

        if (along < FixedQ4816.Zero) {
            along *= parameters.Backward;
        }

        return (((facing * along) + (right * (across * parameters.Strafe))) + rest);
    }
    // The commanded WORLD movement direction laid onto the surface the body stands on, or false when the world does
    // not declare the triple or nothing is commanded.
    //
    // The seat resolves the stick against the camera and the body's own up and sends the result whole
    // (WorldClient.ComposeMoveFrame), so the sim never reconstructs a basis for it — which is the point. A basis
    // reconstructed here can only be wrong on a curved surface: a frame CARRIED with the body comes back rotated
    // after a loop, so "forward" would depend on the route taken rather than the place reached, and a basis
    // PROJECTED from a fixed world axis has a ring where that axis lines up with the surface normal and the body
    // cannot leave it. Projecting the commanded RESULTANT has neither failure: it is a function of position and
    // command alone, and only the single command pointing straight into the surface resolves to nothing — every
    // other direction still moves, so there is nothing to be trapped by.
    //
    // The magnitude is restored after the projection so a command that grazes the surface keeps its authored speed
    // and only its DIRECTION is bent, rather than the body slowing down wherever the ground tilts.
    private bool TryCommandedMoveDirection(ref BodyMotionScratch scratch, out FixedVector3 direction) {
        direction = FixedVector3.Zero;

        if (!m_roleOrdinals.HasMoveDirection) {
            return false;
        }

        var commanded = new FixedVector3(
            X: Role(
                intent: in scratch.Intent,
                role: ChannelRole.MoveX
            ),
            Y: Role(
                intent: in scratch.Intent,
                role: ChannelRole.MoveY
            ),
            Z: Role(
                intent: in scratch.Intent,
                role: ChannelRole.MoveZ
            )
        );
        var speed = commanded.Length;

        if (speed <= FixedQ4816.Zero) {
            return false;
        }

        if (speed > FixedQ4816.One) {
            // The disc rule the planar pair obeys, in three dimensions: a saturated command is one direction at full
            // speed, never longer.
            commanded = (commanded / speed);
            speed = FixedQ4816.One;
        }

        var tangent = commanded.RejectFrom(unitAxis: scratch.Up);

        if (tangent == FixedVector3.Zero) {
            // Straight into (or out of) the surface: nothing to walk along. The body holds still rather than being
            // handed an arbitrary direction.
            return true;
        }

        direction = tangent.WithLength(length: speed);

        return true;
    }
    // The (forward, strafe) intent pair clamped to the unit disc: two digital keys (or a square-clamped stick) at
    // full deflection are one direction at full speed, never √2 of it. Inside the disc the pair passes through
    // untouched, so a stick's magnitude still meters speed.
    private (FixedQ4816 Forward, FixedQ4816 Strafe) PlanarIntent(in PlayerIntent intent) {
        var forward = Role(
            intent: in intent,
            role: ChannelRole.MoveAdvance
        );
        var strafe = Role(
            intent: in intent,
            role: ChannelRole.MoveStrafe
        );
        var lengthSquared = ((forward * forward) + (strafe * strafe));

        if (lengthSquared <= FixedQ4816.One) {
            return (forward, strafe);
        }

        var length = FixedQ4816.Sqrt(value: lengthSquared);

        return ((forward / length), (strafe / length));
    }
    // The presentation-side Tait-Bryan readback of the orientation FromYawPitchRoll built: the float echo of
    // body.where, never a value that re-enters state.
    private (float Yaw, float Pitch, float Roll) EulerRadians() =>
        VectorFunctions.EulerOf(attitude: PoseSection.Orientation.ToQuaternion());
    private void ExecutePhaseOperation(BodyMotionOp op, ref BodyMotionScratch scratch) {
        switch (op) {
            case BodyMotionOp.SenseNearestInCone:
                SenseTarget(candidate: scratch.ProducerSensors.Candidate, scratch: ref scratch);
                break;
            case BodyMotionOp.ProduceSteeringIntent:
                ProduceSteeringIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.ProduceFlockIntent:
                ProduceFlockIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.FaceSensorTarget:
                FaceSensorTarget(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveYawAttitudeAndPlanarFrame:
                ResolveYawAttitudeAndPlanarFrame(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegrateLocalAttitude:
                IntegrateLocalAttitude(scratch: ref scratch);
                break;
            case BodyMotionOp.ComputePlanarTargetVelocity:
                ComputePlanarTargetVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.ComputeLocalTargetVelocity:
                ComputeLocalTargetVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.ShapeVelocity:
                ShapeVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.SnapYawToPlanarIntent:
                SnapYawToPlanarIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveDriveFrame:
                ResolveDriveFrame(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveHold:
                ResolveHold(scratch: ref scratch);
                break;
            case BodyMotionOp.RunActionTriggers:
                ProcessLaneActions(scratch: ref scratch);
                break;
            case BodyMotionOp.ApplyHold:
                ApplyHold(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegratePlanarAndVerticalVelocity:
                IntegratePlanarAndVerticalVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegrateScratchVelocity:
                IntegrateScratchVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.CommitPose:
                CommitPose(scratch: ref scratch);
                break;
            default: {
                var instruction = new CompiledBodyInstruction(
                    Operation: op,
                    Value: default,
                    Direction: default,
                    DurationTicks: 0UL,
                    StateSlot: -1
                );

                ExecuteOperation(instruction: in instruction, scratch: ref scratch);
                break;
            }
        }
    }

    private void ExecuteOperation(in CompiledBodyInstruction instruction, ref BodyMotionScratch scratch) {
        switch (instruction.Operation) {
            case BodyMotionOp.SenseNearestInCone:
                SenseTarget(
                    candidate: scratch.ProducerSensors.Candidate,
                    scratch: ref scratch
                );
                break;
            case BodyMotionOp.ProduceSteeringIntent:
                ProduceSteeringIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.ProduceFlockIntent:
                ProduceFlockIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.FaceSensorTarget:
                FaceSensorTarget(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveYawAttitudeAndPlanarFrame:
                ResolveYawAttitudeAndPlanarFrame(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegrateLocalAttitude:
                IntegrateLocalAttitude(scratch: ref scratch);
                break;
            case BodyMotionOp.ComputePlanarTargetVelocity:
                ComputePlanarTargetVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.ComputeLocalTargetVelocity:
                ComputeLocalTargetVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.ShapeVelocity:
                ShapeVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.SnapYawToPlanarIntent:
                SnapYawToPlanarIntent(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveDriveFrame:
                ResolveDriveFrame(scratch: ref scratch);
                break;
            case BodyMotionOp.ResolveHold:
                ResolveHold(scratch: ref scratch);
                break;
            case BodyMotionOp.RunActionTriggers:
                ProcessLaneActions(scratch: ref scratch);
                break;
            case BodyMotionOp.ApplyHold:
                ApplyHold(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegratePlanarAndVerticalVelocity:
                IntegratePlanarAndVerticalVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.IntegrateScratchVelocity:
                IntegrateScratchVelocity(scratch: ref scratch);
                break;
            case BodyMotionOp.CommitPose:
                CommitPose(scratch: ref scratch);
                break;
            case BodyMotionOp.SetVerticalVelocity:
            case BodyMotionOp.ScaleVerticalVelocity:
            case BodyMotionOp.PlanarImpulse:
            case BodyMotionOp.TimedMove:
                if (!TryApplyKinematicEffect(in instruction, in scratch.Intent, scratch.Orientation, scratch.Up, scratch.AttitudeUp)) {
                    NoteSweepRefusal(refusal: ContactRefusal.UnrepresentableSweep);
                }
                break;
            case BodyMotionOp.SetState:
                ApplyRawState(
                    slot: instruction.StateSlot,
                    requested: instruction.Value.Value,
                    writer: "world-effect",
                    reason: "setState"
                );
                MarkDurableDirty(slot: instruction.StateSlot);
                break;
            case BodyMotionOp.AddState:
                var beforeAdd = StateCounter(slot: instruction.StateSlot);
                ApplyRawState(
                    slot: instruction.StateSlot,
                    requested: (beforeAdd + instruction.Value).Value,
                    writer: "world-effect",
                    reason: "addState"
                );
                MarkDurableDirty(
                    slot: instruction.StateSlot,
                    kind: WorldDocumentWriteKind.Add,
                    operand: (StateCounter(slot: instruction.StateSlot) - beforeAdd)
                );
                break;
            case BodyMotionOp.StartTimer:
                ApplyRawState(
                    slot: instruction.StateSlot,
                    requested: checked((long)instruction.DurationTicks),
                    writer: "world-effect",
                    reason: "startTimer"
                );
                MarkDurableDirty(slot: instruction.StateSlot);
                break;
            case BodyMotionOp.Strike:
                StartStrike(lead: scratch.FiringLead, stepTicks: scratch.StepTicks, strike: scratch.Strikes![instruction.Strike]);
                break;
            case BodyMotionOp.Designate:
                var subject = scratch.EffectTargets.Resolve(target: instruction.Target);
                if (
                    (subject >= 0) &&
                    (instruction.StateName is { } register) &&
                    (scratch.DesignationOutputs is not null)
                ) {
                    scratch.DesignationOutputs.Add(item: new WorldDesignation(
                        EntityIndex: scratch.EntityIndex,
                        Register: register,
                        Subject: GrantSubject.Body(index: subject)
                    ));
                }
                break;
            case BodyMotionOp.Generate:
                // STAGED, never applied here: the destination is a document row, so the firing joins the ordinary
                // mutation pipeline after the whole population advance (see WorldGeneratorInvocation).
                if (
                    (instruction.StateName is { } siteRow) &&
                    (scratch.GeneratorInvocations is not null)
                ) {
                    scratch.GeneratorInvocations.Add(item: new WorldGeneratorInvocation(Row: siteRow));
                }
                break;
            default:
                throw new InvalidOperationException(message: $"Body program reached uncompiled opcode value {((int)instruction.Operation)}.");
        }
    }
    private void ExecuteProgram(in PlayerIntent intent, FixedQ4816 moveSpeed, FixedQ4816 turnSpeed, ulong stepTicks, int entityIndex, BodyEffectTargets effectTargets, List<BodyEffectOutput>? effectOutputs, List<WorldDesignation>? designationOutputs, List<WorldGeneratorInvocation>? generatorInvocations) {
        m_entityIndex = entityIndex;
        // Written field by field into the zeroed local: an object initializer builds a temporary and copies the whole
        // scratch, references included, into the local through the runtime's bulk write barrier on every step.
        var scratch = default(BodyMotionScratch);

        scratch.AttitudeUp = PoseSection.Up;
        scratch.DesignationOutputs = designationOutputs;
        scratch.EffectOutputs = effectOutputs;
        scratch.EffectTargets = effectTargets;
        scratch.EntityIndex = entityIndex;
        scratch.GeneratorInvocations = generatorInvocations;
        scratch.GoverningShapingRow = -1;
        scratch.Intent = intent;
        scratch.MoveSpeed = moveSpeed;
        scratch.NextPosition = PoseSection.Position;
        scratch.Orientation = PoseSection.Orientation;
        scratch.PlanarSpeedBefore = Motion.PlanarVelocity.Length;
        scratch.ShownOffsetBefore = Motion.GroundLine.Offset;
        scratch.StepTicks = stepTicks;
        scratch.TurnSpeed = turnSpeed;
        scratch.Up = PoseSection.Up;

        // Refresh the shared shaping-table recency clocks (a Recently window refills while its fact holds, decays
        // otherwise) once, before phase 0, so every phase's gate read — a frame op's turnScale, ShapeVelocity's own
        // row, ApplyMedium's vertical lane — agrees on the same tick's answer.
        for (var slot = 0; (slot < m_motionRecency.Count); slot++) {
            var clock = m_motionRecency.Read[slot];
            var next = (FactHolds(fact: m_tuning.ShapingRecencyFacts[slot])
                ? m_tuning.ShapingRecencyWindows[slot]
                : clock.SubtractSaturating(right: stepTicks)
            );

            if (next != clock) { m_motionRecency.Write[slot] = next; }
        }

        // Gate evaluation is a once-per-body, once-per-tick decision. Besides avoiding up to three repeated
        // predicate walks, this snapshots facts before any operation can mutate them (an action may set vertical
        // velocity later in the program), so turn, planar shaping, and a medium's vertical lane cannot disagree on
        // which row governed the same tick.
        scratch.GoverningShapingRow = ResolveGoverningShapingRow(intent: in intent);
        AdvanceStrike(stepTicks: stepTicks);

        for (var phase = 0; (phase < m_bodyMotionProgram.Phases.Length); phase++) {
            foreach (var op in m_bodyMotionProgram.Phases[phase]) {
                ExecutePhaseOperation(
                    op: op,
                    scratch: ref scratch
                );
                if (m_sweepRefusal != ContactRefusal.None) { return; }
            }

            if (phase == 5) {
                if (!ProposeTimedMove(scratch: ref scratch)) { return; }
                var proposed = scratch.NextPosition;
                ResolveProgramContacts(scratch: ref scratch);
                if (m_sweepRefusal != ContactRefusal.None) { return; }
                SettleTimedMove(proposed: in proposed, resolved: in scratch.NextPosition);
            }
        }

        // What the hold spends is settled by where the step left the body, before the seat below corrects it along the
        // face normal.
        SpendHold(
            intent: in scratch.Intent,
            stepTicks: stepTicks
        );

        // The grip's inward standoff lands after the pose is committed, for the same reason the contact resolve
        // lands after integration: it is a correction to where the body ended up, not a term in how it got there.
        SeatToHold(stepTicks: stepTicks);
    }
    private void FaceSensorTarget(ref BodyMotionScratch scratch) {
        if (
            !scratch.SensorTarget.Exists ||
            (m_roleOrdinals.Turn < 0)
        ) {
            return;
        }

        var targetYaw = PlanarOffset(
            from: PoseSection.Position,
            to: scratch.SensorTarget.Position
        ).Yaw();
        var yawRate = (scratch.Producer!.Scalar(parameter: BodyProducerParameter.InwardGain) * FixedQ4816.WrapAngle(radians: (targetYaw - FixedYaw)));
        var turn = FixedQ4816.Clamp(
            value: (yawRate / scratch.Producer.Scalar(parameter: BodyProducerParameter.TurnScale)),
            minimum: NegativeOne,
            maximum: FixedQ4816.One
        );

        scratch.Intent = scratch.Intent.WithChannel(
            ordinal: m_roleOrdinals.Turn,
            value: turn
        );
    }
    // The free integration — full 6DOF in the body frame. Compose the yaw/pitch/roll rates (each × turnSpeed) into a
    // body-frame delta and post-multiply it into the attitude (q ← normalize(q · Δq), so the rates rotate about the
    // body's own axes), then fly along the fresh body axes: velocity = (forward·MoveAdvance + right·MoveStrafe +
    // up·MoveUp) · moveSpeed, with no ground pin and no gravity. The bound actions run after the attitude update, so a
    // fired vertical impulse (the surge) rides this tick; the written channel bleeds to zero at the tuning's rise
    // gravity (no fall phase).
    private void IntegrateLocalAttitude(ref BodyMotionScratch scratch) {
        var authority = ResolveTurnAuthority(
            governingRow: scratch.GoverningShapingRow,
            moveSpeed: scratch.MoveSpeed
        );
        var angularStep = MotionEdit.RotationAccumulator.Integrate(
            ratePerSecond: new FixedVector3(
                X: ((Role(
                    intent: in scratch.Intent,
                    role: ChannelRole.Turn
                ) * scratch.TurnSpeed) * authority),
                Y: ((Role(
                    intent: in scratch.Intent,
                    role: ChannelRole.Pitch
                ) * scratch.TurnSpeed) * authority),
                Z: ((Role(
                    intent: in scratch.Intent,
                    role: ChannelRole.Roll
                ) * scratch.TurnSpeed) * authority)
            ),
            elapsedTicks: scratch.StepTicks
        );
        var delta = FixedQuaternion.FromYawPitchRoll(
            pitch: angularStep.Y,
            roll: angularStep.Z,
            yaw: angularStep.X
        );

        scratch.Orientation = (PoseSection.Orientation * delta).Normalize();
    }
    private void IntegratePlanarAndVerticalVelocity(ref BodyMotionScratch scratch) {
        scratch.Velocity = ((Motion.PlanarVelocity + (scratch.Up * (Motion.VerticalVelocity + scratch.DirectVerticalVelocity))) + Motion.BallisticTangent);
        if (Motion.DirectVerticalVelocity != scratch.DirectVerticalVelocity) { MotionEdit.DirectVerticalVelocity = scratch.DirectVerticalVelocity; }
        // The support search only re-aims the planar velocity along what lies below: from a body at rest it lands a
        // zero velocity, and finding nothing keeps the zero it already holds, so a resting body skips its sweeps.
        var resting = ((Motion.PlanarVelocity == FixedVector3.Zero) && (scratch.Velocity == FixedVector3.Zero));

        if (!resting && Motion.Grounded && !HoldOwnsVerticalChannel && !HoldIsMedium && (scratch.DirectVerticalVelocity <= FixedQ4816.Zero) &&
            (m_contactField is { } field) && (m_collider is not null)) {
            var contactStep = ContactStep(field: field, scratch: ref scratch);

            if (FixedStepUp.TryFollowSupport(step: ref contactStep, start: in PoseSection.Position, velocity: in Motion.PlanarVelocity,
                up: in scratch.Up, distance: GroundSnap, result: out var support, standing: Motion.GroundNormal)) {
                scratch.Velocity = AlongGround(along: support.Velocity, scratch: ref scratch);
            }
        }
        var step = MotionEdit.PositionAccumulator.Integrate(
            elapsedTicks: scratch.StepTicks,
            ratePerSecond: scratch.Velocity
        );

        scratch.NextPosition = (PoseSection.Position + step);
        IntegrateOverlay(scratch: ref scratch);
    }
    // The walk along the ground the support search aimed the planar velocity onto: at the speed the drive asks (the
    // planar velocity's own), not the longer path that aim lifts it onto, times the kit's slope share at the travel's
    // grade (WorldSlope). Over a run of steps the level treads are walked as the ramp of the run's line
    // (WorldBody.TryLineGrade), so a stair reads its pitch as a ramp does. The share is kept on the scratch, so the
    // contact write-back divides it back out of what it stores: the planar velocity stays the drive's, and the share
    // never compounds through it.
    private FixedVector3 AlongGround(FixedVector3 along, ref BodyMotionScratch scratch) {
        var length = along.Length;

        if (length <= FixedQ4816.Zero) { return along; }

        var grade = (FixedVector3.Dot(left: along, right: scratch.Up) / length);
        var path = length;

        if (grade == FixedQ4816.Zero) {
            _ = TryLineGrade(grade: out grade, level: length, path: out path);
        }

        var share = ((Motion.PlanarVelocity.Length / path) * GroundPace(grade: grade));

        if ((share <= FixedQ4816.Zero) || (share == FixedQ4816.One)) { return along; }

        scratch.GroundShare = share;
        return (along * share);
    }
    // The share of the walk's speed the kit's slope shares keep along ground of a grade (the sine of its slope along the
    // travel, rising positive): one on the level and wherever the kit authors no shares.
    private FixedQ4816 GroundPace(FixedQ4816 grade) => ((m_tuning.Slope is { } slope)
        ? ((grade >= FixedQ4816.Zero)
            ? (FixedQ4816.One + ((slope.Climb - FixedQ4816.One) * grade))
            : (FixedQ4816.One - ((slope.Descend - FixedQ4816.One) * grade)))
        : FixedQ4816.One);
    private void IntegrateScratchVelocity(ref BodyMotionScratch scratch) {
        scratch.NextPosition = (PoseSection.Position + MotionEdit.PositionAccumulator.Integrate(
            elapsedTicks: scratch.StepTicks,
            ratePerSecond: scratch.Velocity
        ));
        IntegrateOverlay(scratch: ref scratch);
    }
    // Keep the timed displacement inside the program's ordinary swept contact boundary. The overlay
    // retains its own integration residue and never becomes persistent locomotion velocity.
    private void IntegrateOverlay(ref BodyMotionScratch scratch) {
        if (Clocks.OverlayRemainingTicks == 0) { return; }
        var ticks = Math.Min(val1: scratch.StepTicks, val2: Clocks.OverlayRemainingTicks);

        scratch.NextPosition += MotionEdit.OverlayAccumulator.Integrate(elapsedTicks: ticks, ratePerSecond: Motion.OverlayVelocity);
        ClocksEdit.OverlayRemainingTicks -= ticks;
        if (Clocks.OverlayRemainingTicks == 0) { MotionEdit.OverlayVelocity = default; MotionEdit.OverlayAccumulator.Reset(); }
    }
    // A step outside the kit transaction (StepIsLocal) has no tape, timed press, script controller or owner's press, so it
    // reads no admitted script (scripts: false) and reaches no input runtime. Scripted input was admitted by the tick's
    // input pass (AdmitBodyScripts, WorldInputRuntime.AdmitScripts); this step reads only what was admitted.
    private PlayerIntent NextIntent(ulong stepTicks, int body, bool scripts) {
        var movement = default(PlayerIntent);
        var resolved = false;

        while (
            !resolved &&
            (TapeCount > 0)
        ) {
            if (!(Tape.Remaining(index: 0) > 0)) {
                DropFrontSegment();

                continue;
            }

            var segment = Tape.Segments[0];

            // Charge this whole tick against the front segment; durations were quantized upward to whole host ticks at
            // enqueue, so no fractional tail or floating accumulator exists here.
            // The tape's image reaches the body only as the input pass admitted it for its actor.
            movement = (scripts ? AcceptedTape(segment: in segment) : segment.Intent);
            TapeEdit.FrontSpentTicks += stepTicks;

            // A relative channel's motion is the front segment's once: its first tick consumes it.
            var stripped = WithoutRelative(intent: segment.Intent);

            if (stripped != segment.Intent) { TapeEdit.Segments = Tape.Segments.SetItem(index: 0, item: (segment with { Intent = stripped })); }
            resolved = true;

            if (!(Tape.Remaining(index: 0) > 0)) {
                DropFrontSegment();
            }
        }

        // The press instants ride the submission they arrived with: a step the submission moves takes them.
        m_stepPresses = default;
        if (!resolved) {
            var submitted = (!InputImages.Source.IsIdle && InputImages.HasSubmitted);

            movement = (submitted
                ? InputImages.Submitted
                : ((SourceNamesProducer(source: InputImages.Source) && InputImages.HasProducer)
                    ? InputImages.Producer
                    : default
            ));
            if (submitted) { m_stepPresses = WorldPressImage.From(offsets: in InputImages.PressOffsets, ticks: in InputImages.PressTicks); }
        }

        // Both one-tick images are a one-step publish, even when a tape or the source masked them this time. Their
        // producers must republish on the next authoritative step, matching the snapshot discipline of every other
        // input source.
        ClearPresses();
        ConsumeOneTickImages(held: false);

        // Overlay the action track, per ordinal: a timed press the body holds for another actor (body.press) overlays
        // UNCONDITIONALLY — the poke stays a poke regardless of intent source — replacing whatever the movement tier
        // resolved for that ordinal with the value its admission accepted (AdmitBodyScripts), never the timer's own;
        // otherwise a non-role ordinal additionally takes the live-held device image, admitted under Live only (role
        // ordinals never carry a held-device overlay — a seat submits them directly inside `movement`), and every ordinal
        // takes the level the owners routing the body hold through their own presses, as a second key would. Two
        // simultaneous composition contributors join via WorldChannelTable.ComposeHeld's shape-aware rule: unipolar/binary
        // reproduce the old ActionLanes OR (maximum magnitude, both operands in [0, One]); bipolar sums the two instead,
        // so a resting (zero) side can never overwrite a genuinely negative one the way a numeric max used to.
        var channels = movement.Channels;
        var heldOverlay = default(ChannelValues);
        var liveHeld = (InputImages.HasTransferHeld
            ? InputImages.TransferHeld
            : InputImages.Held
        );
        var owned = (((scripts && (m_stateLane?.Input is { } input)) ? input.OwnScriptImage(body: body, target: m_channels) : default));

        for (var ordinal = 0; (ordinal < ActionLaneCount); ordinal++) {
            if (m_channelShapes[ordinal] == ChannelShape.Relative) { continue; }
            if (Action.TimerBaseTicks[ordinal] != 0UL) {
                channels[ordinal] = m_scriptAccepted[ordinal];
                continue;
            }
            if (
                InputImages.Source.IsLive &&
                !m_roleChannels[ordinal]
            ) {
                heldOverlay[ordinal] = liveHeld[ordinal];
                channels[ordinal] = FixedQ4816.FromRawBits(value: WorldChannelTable.ComposeHeld(
                    a: channels[ordinal].Value,
                    b: liveHeld[ordinal].Value,
                    shape: m_channelShapes[ordinal]
                ));
            }
            if (owned[ordinal] != FixedQ4816.Zero) {
                channels[ordinal] = FixedQ4816.FromRawBits(value: WorldChannelTable.ComposeHeld(a: channels[ordinal].Value, b: owned[ordinal].Value, shape: m_channelShapes[ordinal]));
            }
        }

        var readHeld = new PlayerIntent(Channels: heldOverlay);
        var composed = (movement with { Channels = channels });

        if (InputReadbacks.ReadHeld != readHeld) { InputReadbacksEdit.ReadHeld = readHeld; }
        if (InputReadbacks.ReadComposed != composed) { InputReadbacksEdit.ReadComposed = composed; }
        var scalar = ProjectRelative(intent: composed);

        if (InputReadbacks.ReadScalar != scalar) { InputReadbacksEdit.ReadScalar = scalar; }
        return scalar;
    }
    // The planar (XZ) offset from one point to another, whose Yaw is the bearing from the first to the second.
    private static FixedVector3 PlanarOffset(in FixedVector3 from, in FixedVector3 to) =>
        new(
            X: (to.X - from.X),
            Y: FixedQ4816.Zero,
            Z: (to.Z - from.Z)
        );
    // The body's own resolved up may differ from world Y (a tilted planetoid surface, a wall run) — a producer's
    // "preferred altitude" is a distance from the world origin along that axis, not a literal world-Y coordinate.
    // Under the ordinary UnitY up this is exactly the .Y component every world read before the term generalized.
    private FixedQ4816 AlongUp(in FixedVector3 point) => FixedVector3.Dot(
        left: point,
        right: PoseSection.Up
    );
    // One steering intent, dispatched per tick on whether this tick's SenseNearestInCone found a target. The roam
    // shape runs first, and only when the producer's own compiled RoamActive says the kit authored it — its
    // oscillator (state.Phase/ActivityPhase) then advances every tick regardless of which shape ends up steering, so
    // losing a sensed target resumes roam from the phase it would already be at rather than one frozen at the moment
    // sensing began; the approach shape, when a target exists, then overwrites its computed intent outright. A
    // program authoring both shapes (a stalking predator) takes both across its lifetime; a producer authoring no
    // roam scalars at all (an approach-only follower) leaves this tick's Intent exactly as handed in — a hold — on any
    // tick sensing finds nothing, rather than resuming a roam it never wanted.
    private void ProduceSteeringIntent(ref BodyMotionScratch scratch) {
        if (scratch.Producer!.RoamActive) {
            ProduceRoamIntent(scratch: ref scratch);
        }

        if (scratch.SensorTarget.Exists) {
            ProduceApproachIntent(scratch: ref scratch);
        }
    }
    private void ProduceApproachIntent(ref BodyMotionScratch scratch) {
        var producer = scratch.Producer!;
        var standoff = producer.Scalar(parameter: BodyProducerParameter.StandoffRadius);
        var forward = ((scratch.SensorTarget.DistanceSquared > (standoff * standoff))
            ? producer.Scalar(parameter: BodyProducerParameter.Approach)
            : FixedQ4816.Zero
        );
        var strafe = producer.Scalar(parameter: BodyProducerParameter.Orbit);
        var followsVolume = (producer.Target is { Source: BodyTargetSource.Navigated, NavigationKind: not WorldNavigationKind.Surface });
        var preferredAltitude = (followsVolume
            ? AlongUp(point: scratch.SensorTarget.Position)
            : scratch.ProducerState.PreferredAltitude
        );
        // Its own gain, distinct from the roam shape's AltitudeGain (ProduceRoamIntent) — the two shapes are
        // independently authorable, so zeroing one's altitude term never zeroes the other's.
        var up = ((followsVolume || m_usesLocalAttitude)
            ? FixedQ4816.Clamp(
                value: ((preferredAltitude - AlongUp(point: PoseSection.Position)) * producer.Scalar(parameter: BodyProducerParameter.ApproachAltitudeGain)),
                minimum: NegativeOne,
                maximum: FixedQ4816.One
            )
            : FixedQ4816.Zero
        );

        if (m_tuning.MoveFrame.SubmitsWorldAxes()) {
            // Under World, MoveAdvance/MoveStrafe are raw world axes (a seat rotates its stick through camera yaw
            // before submission); a producer must rotate its own body-relative approach/orbit pair the same way,
            // using the bearing TO the sensed target — the same atan2 convention FaceSensorTarget's Turn write
            // steers the drawn attitude toward, since that Turn value never reaches the World-frame translation
            // basis (ResolveYawAttitudeAndPlanarFrame). This is what steers movement.
            var targetYaw = PlanarOffset(
                from: PoseSection.Position,
                to: scratch.SensorTarget.Position
            ).Yaw();

            var (sinYaw, cosYaw) = FixedQ4816.SinCos(angle: targetYaw);

            scratch.Intent = m_roleOrdinals.Intent(
                moveAdvance: ((forward * cosYaw) + (strafe * sinYaw)),
                moveStrafe: ((-forward * sinYaw) + (strafe * cosYaw)),
                moveUp: up
            );
        } else {
            scratch.Intent = m_roleOrdinals.Intent(
                moveAdvance: forward,
                moveStrafe: strafe,
                moveUp: up
            );
        }
    }
    private static FixedQ4816 AdvancePhase(FixedQ4816 rate, ref long remainder, ulong stepTicks) {
        var accumulator = FixedRateAccumulator.FromRemainder(
            remainder: remainder,
            ticksPerSecond: EngineTicksPerSecond
        );
        var advance = accumulator.Integrate(
            elapsedTicks: stepTicks,
            ratePerSecond: rate
        );

        remainder = accumulator.Remainder;

        return advance;
    }
    private void ProduceRoamIntent(ref BodyMotionScratch scratch) {
        var producer = scratch.Producer!;
        var state = scratch.ProducerState;

        // A refresh covers whatever whole number of engine ticks its autonomy cadence batched; the carried remainders
        // keep a second of refreshes a second of phase at any cadence.
        state.Phase += AdvancePhase(
            rate: state.WeaveFrequency,
            remainder: ref state.PhaseRemainder,
            stepTicks: scratch.StepTicks
        );
        state.ActivityPhase += AdvancePhase(
            rate: state.ActivityRate,
            remainder: ref state.ActivityPhaseRemainder,
            stepTicks: scratch.StepTicks
        );

        // Measured from the body's own HOME, never the world origin: a population spread over several placements
        // steers back to the ground it was activated on, instead of every roaming body converging on (0, 0).
        // A body with no home (the zero default) reads exactly as it did when the origin was the only anchor.
        var planarX = (PoseSection.Position.X - Motion.Home.X);
        var planarZ = (PoseSection.Position.Z - Motion.Home.Z);
        var yawRate = (producer.Scalar(parameter: BodyProducerParameter.WeaveAmplitude) * FixedQ4816.Sin(angle: state.Phase));
        var radius = FixedQ4816.Sqrt(value: ((planarX * planarX) + (planarZ * planarZ)));

        if (radius > producer.Scalar(parameter: BodyProducerParameter.SoftRadius)) {
            // The bearing from the body back to its home.
            var inwardYaw = PlanarOffset(
                from: PoseSection.Position,
                to: Motion.Home
            ).Yaw();

            yawRate += (producer.Scalar(parameter: BodyProducerParameter.InwardGain) * FixedQ4816.WrapAngle(radians: (inwardYaw - FixedYaw)));
        }

        var turn = FixedQ4816.Clamp(
            value: (yawRate / producer.Scalar(parameter: BodyProducerParameter.TurnScale)),
            minimum: NegativeOne,
            maximum: FixedQ4816.One
        );
        var wave = FixedQ4816.Sin(angle: state.ActivityPhase);
        var altitudeCorrection = FixedQ4816.Clamp(
            value: ((state.PreferredAltitude - AlongUp(point: PoseSection.Position)) * producer.Scalar(parameter: BodyProducerParameter.AltitudeGain)),
            minimum: NegativeOne,
            maximum: FixedQ4816.One
        );

        if (m_usesLocalAttitude) {
            scratch.Intent = m_roleOrdinals.Intent(
                moveAdvance: producer.Scalar(parameter: BodyProducerParameter.Forward),
                moveStrafe: (wave * producer.Scalar(parameter: BodyProducerParameter.StrafeWave)),
                turn: turn,
                moveUp: (altitudeCorrection + (wave * producer.Scalar(parameter: BodyProducerParameter.UpWave))),
                pitch: (wave * producer.Scalar(parameter: BodyProducerParameter.PitchWave)),
                roll: (-turn * producer.Scalar(parameter: BodyProducerParameter.RollTurn))
            );
        } else {
            var angularIntent = FixedQ4816.Clamp(
                value: (turn + (wave * producer.Scalar(parameter: BodyProducerParameter.TurnWave))),
                minimum: NegativeOne,
                maximum: FixedQ4816.One
            );
            var forward = producer.Scalar(parameter: BodyProducerParameter.Forward);
            var strafe = (wave * producer.Scalar(parameter: BodyProducerParameter.StrafeWave));

            if (m_tuning.MoveFrame.SubmitsWorldAxes()) {
                // A producer owns a body-relative steering decision even when a seat-facing kit consumes world-frame
                // axes. Resolve that decision through the same yaw convention SnapYawToPlanarIntent reads; otherwise
                // the Turn channel is deliberately inert under World and every roamer can only march toward -Z.
                var targetYaw = (FixedYaw + FixedTickConversion.ShareOfStep(
                    perSecond: (angularIntent * scratch.TurnSpeed),
                    stepTicks: scratch.StepTicks
                ));

                var (sinYaw, cosYaw) = FixedQ4816.SinCos(angle: targetYaw);
                // The Turn role carries the same angular intent, so the heading integrates toward targetYaw (the
                // facing snap turns the ATTITUDE only; without this the roamer's heading would never advance).
                scratch.Intent = m_roleOrdinals.Intent(
                    moveAdvance: ((forward * cosYaw) + (strafe * sinYaw)),
                    moveStrafe: ((-forward * sinYaw) + (strafe * cosYaw)),
                    turn: angularIntent
                );
            } else {
                scratch.Intent = m_roleOrdinals.Intent(
                    moveAdvance: forward,
                    moveStrafe: strafe,
                    turn: angularIntent
                );
            }

            var press = producer.Channel(parameter: BodyProducerParameter.Press);
            var threshold = producer.Scalar(parameter: BodyProducerParameter.PressThreshold);

            if (
                (press >= 0) &&
                (threshold > FixedQ4816.Zero) &&
                (wave > threshold)
            ) {
                scratch.Intent = scratch.Intent.WithChannel(
                    ordinal: press,
                    value: FixedQ4816.One
                );
            }
        }

        scratch.ProducerState = state;
    }
    // Reset the grounded vertical state to a clean rest on the plane — called by every hard teleport, so a jump never
    // survives an authoritative reposition. The action track (held/timed lanes) is left alone: a teleport moves the
    // body, not the player's buttons.
    private void ResetVertical() {
        MotionEdit.PositionAccumulator.ResetY();
        MotionEdit.Grounded = CanBeGrounded;
        ResetTranslationMomentum();

        // A hard teleport also clears observations about the prior support/medium.
        if (m_motionRecency.Read.ContainsAnyExcept(value: 0UL)) { m_motionRecency.Write.Clear(); }
        MotionEdit.InMedium = false;
        MotionEdit.AtMediumBand = false;
    }
    // Stops integrated locomotion without claiming a teleport, changing support facts, or cancelling timed actions.
    private void ResetTranslationMomentum() {
        MotionEdit.VerticalVelocity = FixedQ4816.Zero;
        MotionEdit.DirectVerticalVelocity = FixedQ4816.Zero;
        MotionEdit.VerticalVelocityAccumulator.Reset();
        ClearBallisticTangent();

        // A teleport must not carry momentum: drop the ramped planar velocity, its accumulator carries (the
        // isotropic ramp and an anisotropic row's decomposed channels alike), the shaping table's recency clocks, and the
        // dynamics followers' own state and previous-target carries.
        MotionEdit.PlanarVelocity = default;
        MotionEdit.PlanarRampAccumulator.Reset();
        MotionEdit.DriveLongAccumulator.Reset();
        MotionEdit.DriveLatAccumulator.Reset();
        MotionEdit.DriveResidualAccumulator.Reset();
        MotionEdit.PlanarFollower = default;
        MotionEdit.PlanarFollowerPreviousTarget = default;
        MotionEdit.PlanarFollowerSeeded = false;
        MotionEdit.VerticalFollower = default;
        MotionEdit.VerticalFollowerPreviousTarget = default;
        MotionEdit.VerticalFollowerSeeded = false;

        MotionEdit.MediumThrustRampAccumulator.Reset();
    }
    // The one seat-time resolve. Shared by Advance (which feeds this into the program) and EffectiveMoveSpeed
    // (which only reads it back) so the two can never compute two different answers to "what speed is this body
    // actually moving at". One law for every kit: the seated profile's claimed rate, else the kit's own, clamped by
    // the kit's envelope. A kart pins its speed with min == max rather than opting out of the profile read; a held
    // speed multiplier (a drive's boost) multiplies AFTER this clamp, never inside it (see ApplySpeedHeld).
    private FixedQ4816 ResolveMoveSpeed() {
        var resolved = (Profile?.FixedMoveSpeed ?? m_tuning.Speed.Value);
        var clamped = (m_tuning.Speed.Envelope?.Clamp(value: resolved) ?? resolved);

        return ((clamped * MotionFactor(m_tuning.Factors.Speed)) * m_travelMultiplier);
    }
    // A body's own authored-field answer this tick, or false when the world authors no field or this body matched no
    // local area in an area-only field. True does NOT imply a nonzero vector: Replace can author a zero-G pocket,
    // Combine can cancel exactly, and a radial contribution is zero at its own centre.
    private bool TrySolvedGravity(out FixedVector3 acceleration) {
        acceleration = FixedVector3.Zero;

        return (
            (m_gravityField is { } field) &&
            field.TryAcceleration(
            acceleration: out acceleration,
            entityIndex: m_population is null ? m_entityIndex : m_populationIndex
        )
        );
    }
    // Moving the up axis rotates the frame the planar velocity lives in, so the velocity has to be carried with it.
    // Re-reading a stored tangent vector in a rotated frame is not the same motion: on a curved surface the component
    // that was tangent a tick ago points off the surface now, and re-applying it launches the body — the faster it
    // runs, the harder it is thrown. Rotating by the shortest arc between the two axes preserves both speed and
    // heading along the surface, which is what running around a sphere is.
    //
    // The ballistic velocity of an airborne body is not carried: it is what the field gave the body in world space,
    // and turning the body does not move it. The vertical channel and the ballistic tangent are re-expressed against
    // the new up with their world sum unchanged, so a body whose field turns over beneath it keeps falling the way it
    // was falling while it turns. Carrying it instead would swing a rising body's velocity round with its up and set it
    // back down where it started. On the ground the vertical channel is the surface's normal speed and turns with the
    // surface.
    private void SetUp(FixedVector3 next) {
        if (
            (next == FixedVector3.Zero) ||
            (next == PoseSection.Up)
        ) {
            return;
        }

        var transport = FixedQuaternion.FromTo(
            from: PoseSection.Up,
            to: next
        );

        if (!Motion.Grounded) {
            var ballistic = ((PoseSection.Up * Motion.VerticalVelocity) + Motion.BallisticTangent);

            MotionEdit.VerticalVelocity = FixedVector3.Dot(
                left: ballistic,
                right: next
            );
            MotionEdit.BallisticTangent = ballistic.RejectFrom(unitAxis: next);
        }

        MotionEdit.PlanarVelocity = transport.Rotate(vector: Motion.PlanarVelocity);

        // The follower's own velocity lane is an acceleration direction, not a re-derivable fact — carrying it
        // through the same transport keeps a live overshoot/anticipation curving with the surface instead of
        // snapping to whatever the next re-seed (StepPlanarFollower's position sync) happens to leave it pointing.
        // The position lane is left untouched here: it already tracks m_planarVelocity (rotated above) through that
        // same re-seed, next step.
        if (m_tuning.HasDynamics) {
            var rotatedVelocity = transport.Rotate(vector: Motion.PlanarFollower.Velocity);

            MotionEdit.PlanarFollower = new SecondOrderState3(
                X: Motion.PlanarFollower.X.WithVelocity(velocity: rotatedVelocity.X),
                Y: Motion.PlanarFollower.Y.WithVelocity(velocity: rotatedVelocity.Y),
                Z: Motion.PlanarFollower.Z.WithVelocity(velocity: rotatedVelocity.Z)
            );
            MotionEdit.PlanarFollowerPreviousTarget = transport.Rotate(vector: Motion.PlanarFollowerPreviousTarget);
        }

        ClocksEdit.Frame = (transport * Clocks.Frame).Normalize();
        PoseEdit.Up = next;
    }
    // Turns the held up axis TOWARD a field-derived target, by at most one step's share of FieldUpTurnRate.
    //
    // A field's direction is only as trustworthy as its magnitude, and the two fail together. Wherever an attractor's
    // pull cancels the world's — every attractor carries such a surface, a shell where the two balance — the
    // magnitude passes through zero while the direction reverses across it. A body reading that direction raw adopts
    // a full half turn between one tick and the next: FromTo answers the antipodal pair with a deterministic but
    // arbitrary axis, and both the planar velocity and the carried frame are yanked 180 degrees through it. Held
    // against such a shell the body simply buzzes, flipping end over end at tick rate and never crossing.
    //
    // Bounding the turn makes the crossing what it physically is — one continuous half turn taking about a second —
    // and costs nothing anywhere else: an ordinary field turns far slower than the budget, so the target is reached
    // in the same tick and the axis is exactly what it was before. The antipodal case is passed THROUGH rather than
    // jumped across, so no step ever asks FromTo for an undefined axis.
    //
    // Only the FIELD-derived axis is steered. A contact normal is a measurement of the surface underfoot, not a
    // reading of a field that can vanish, so a grounded body still adopts it exactly.
    private void SteerUp(FixedVector3 target, ulong stepTicks) => _ = SteerUpToward(
        contact: false,
        halfRate: FieldUpTurnHalfRate,
        stepTicks: stepTicks,
        target: target
    );
    // Turns the held up axis toward a target by at most one step's share of halfRate, and answers the rotation it
    // actually applied so a caller can carry anything else living in that frame by the SAME arc. The turn's budget
    // integrates through the field's or the contact's up-turn accumulator (contact) only while there is a turn to
    // make: an up already at its target turns nothing and writes nothing.
    private FixedQuaternion SteerUpToward(FixedVector3 target, ulong stepTicks, FixedQ4816 halfRate, bool contact) {
        if (PoseSection.Up == target) {
            return FixedQuaternion.Identity;
        }
        // The budget is accumulated as the HALF angle the rotor is built from, so the turn it authorizes is twice
        // halfRate and no runtime halving is needed.
        if (halfRate == FixedQ4816.Zero) {
            var full = FixedQuaternion.FromTo(from: PoseSection.Up, to: target);
            SetUp(next: target);
            return full;
        }
        var budget = (contact
            ? ClocksEdit.ContactUpTurnAccumulator.Integrate(elapsedTicks: stepTicks, ratePerSecond: halfRate)
            : ClocksEdit.UpTurnAccumulator.Integrate(elapsedTicks: stepTicks, ratePerSecond: halfRate)
        );

        if (budget <= FixedQ4816.Zero) {
            return FixedQuaternion.Identity;
        }

        var rotation = FixedQuaternion.FromTo(
            from: PoseSection.Up,
            to: target
        );
        // FromTo's W is cos(half the turn) and never negative, so a LARGER W is a SMALLER turn: the target is within
        // budget exactly when its W is at or above the budget's own.
        var (halfSin, halfCos) = FixedQ4816.SinCos(angle: budget);

        if (rotation.W >= halfCos) {
            SetUp(next: target);

            return rotation;
        }

        var axis = new FixedVector3(
            X: rotation.X,
            Y: rotation.Y,
            Z: rotation.Z
        ).Normalize();

        if (axis == FixedVector3.Zero) {
            SetUp(next: target);

            return rotation;
        }

        var step = new FixedQuaternion(
            W: halfCos,
            X: (axis.X * halfSin),
            Y: (axis.Y * halfSin),
            Z: (axis.Z * halfSin)
        );

        SetUp(next: step.Rotate(vector: PoseSection.Up).Normalize());

        return step;
    }
    // The ONE body-frame authority. Every policy follows solved gravity (or the contact field's ambient fallback),
    // preserving gravity's existing directional contract. SurfaceFollowing alone may keep a measured support normal
    // while grounded. A degenerate ambient query leaves the held value untouched rather than snapping to an arbitrary
    // direction. Centralizing every policy arm here makes a live policy rebuild authoritative on the very next step
    // instead of retaining whichever surface the previous policy last adopted.
    // Whether this body's up is the surface it stands on: a SurfaceFollowing body, grounded, in a solved field that
    // still presses it onto that surface. The one predicate the frame authority (ResolveUp) and the contact phase's
    // adoption of the measured normal both ask, so the two never disagree about whose axis it is. A field that no
    // longer presses the body onto a walkable surface (a gravity area turned over or across under its feet) gives the
    // axis back to the field, which steers it round while ApplyHoldGravity carries the body away along the field.
    private bool StandsBySurface() => (
        (Configuration.UpPolicy == WorldBodyUpPolicy.SurfaceFollowing) &&
        Motion.Grounded &&
        TrySolvedGravity(acceleration: out var acceleration) &&
        FieldHoldsOn(acceleration: acceleration, normal: PoseSection.Up)
    );
    // Whether a surface of this unit normal is ground under the body's solved field: the field presses the body onto it
    // within the world's walkable slope, measured from the field's own up, the axis a hold's cone is measured from. A
    // floor the field has turned over or across is a ceiling or a wall, whatever the body's own up still says. A field
    // too faint to orient the body carries no direction, so it takes no ground away, nor does a body with no solved
    // field.
    private bool FieldHoldsOn(FixedVector3 normal) => (
        !TrySolvedGravity(acceleration: out var acceleration) ||
        FieldHoldsOn(acceleration: acceleration, normal: normal)
    );
    private bool FieldHoldsOn(FixedVector3 acceleration, FixedVector3 normal) {
        var magnitude = acceleration.Length;

        return (
            !FieldOrients(magnitude: magnitude) ||
            (-FixedVector3.Dot(left: acceleration, right: normal) >= (Configuration.WalkableThreshold * magnitude))
        );
    }
    private FixedVector3 ResolveUp(ulong stepTicks) {
        // A SurfaceFollowing STANDING body's up is the surface it stands on, and it keeps it. The two candidates
        // disagree wherever a surface is not perpendicular to the field — every point of a planetoid under any second
        // attractor — and recomputing from the field each tick would flip the axis back and forth between them,
        // rotating the planar velocity one way and then the other until the body simply stops making progress.
        if (StandsBySurface() && (PoseSection.Up != FixedVector3.Zero)) {
            return PoseSection.Up;
        }

        // Airborne, the field decides: it is what the body is falling toward, and it is what the walkable test the
        // next landing runs measures against. It decides by STEERING the held axis, never by replacing it — see
        // SteerUp for why reading the raw direction each tick does not survive a null surface.
        if (TrySolvedGravity(acceleration: out var acceleration)) {
            // Below the kit's floor the field carries no direction for this body, so the held axis stands.
            if (FieldOrients(magnitude: acceleration.Length)) {
                var down = acceleration.Normalize();

                if (down != FixedVector3.Zero) {
                    if (Clocks.UpNeedsReseat) {
                        ClocksEdit.UpNeedsReseat = false;

                        SetUp(next: -down);
                    } else {
                        SteerUp(
                            stepTicks: stepTicks,
                            target: -down
                        );
                    }
                }
            }

            return PoseSection.Up;
        }

        if (
            (m_contactField is { } field) &&
            (m_collider is not null) &&
            field.TryUp(
            position: in PoseSection.Position,
            up: out var up
        )
        ) {
            if (Clocks.UpNeedsReseat) {
                ClocksEdit.UpNeedsReseat = false;
            }

            SetUp(next: up);
        }

        return PoseSection.Up;
    }
    // --- The anisotropic shaping row (ResolveDriveFrame plus ShapeVelocity's across-decomposition branch). ---

    // The turn tuning's speed-scaled authority curve, shared by every yaw-writing frame op: rises linearly from zero
    // at standstill to full at turn.referenceSpeed, falls linearly to turn.falloff× at the RESOLVED
    // (envelope-clamped) move speed — moveSpeed, so a clamped kit's falloff anchor moves with its clamp instead of an
    // unreachable authored rate — and reverses sign with reversing travel (a car backing up, not a turret). A kit
    // authoring no reference speed reads full authority at every speed (the compiled sentinel: ReferenceSpeed <= 0).
    // The governing shaping row's own turnScale multiplies the result — the tightened drift arc's spelling, and 1
    // for every ordinary row.
    private FixedQ4816 ResolveTurnAuthority(int governingRow, FixedQ4816 moveSpeed) {
        var turn = m_tuning.Turn;
        var turnScale = ((governingRow >= 0)
            ? m_tuning.Shaping[governingRow].TurnScale
            : FixedQ4816.One
        );

        if (turn.ReferenceSpeed <= FixedQ4816.Zero) {
            return turnScale;
        }

        // Shaping runs after every frame op, so the one-tick-old velocity/attitude is the deterministic witness
        // available here.
        var previousFacing = PoseSection.Orientation.Rotate(vector: -FixedVector3.UnitZ);
        var longitudinal = FixedVector3.Dot(
            left: Motion.PlanarVelocity,
            right: previousFacing
        );
        var speed = FixedQ4816.Abs(value: longitudinal);
        var authority = ((speed >= turn.ReferenceSpeed)
            ? FixedQ4816.One
            : (speed / turn.ReferenceSpeed)
        );

        if (
            (speed > turn.ReferenceSpeed) &&
            (moveSpeed > turn.ReferenceSpeed)
        ) {
            var over = FixedQ4816.Clamp(
                value: ((speed - turn.ReferenceSpeed) / (moveSpeed - turn.ReferenceSpeed)),
                minimum: FixedQ4816.Zero,
                maximum: FixedQ4816.One
            );

            authority = (FixedQ4816.One + (over * (turn.Falloff - FixedQ4816.One)));
        }

        if (longitudinal < FixedQ4816.Zero) {
            authority = -authority;
        }

        return (authority * turnScale);
    }
    // The drive frame (phase 0): resolve up, integrate speed-scaled steering into the heading, and (under a
    // positive pitchRate) integrate the Pitch channel into the clamped pitch scalar; facing/right derive from the
    // fresh yaw(+pitch) attitude. The rate at full authority is the kit's own turn.rate (scratch.TurnSpeed), the
    // same one every other frame operation turns at.
    private void ResolveDriveFrame(ref BodyMotionScratch scratch) {
        scratch.Up = ResolveUp(stepTicks: scratch.StepTicks);
        scratch.AttitudeUp = scratch.Up;

        var authority = ResolveTurnAuthority(
            governingRow: scratch.GoverningShapingRow,
            moveSpeed: scratch.MoveSpeed
        );
        var yawRate = ((Role(
            intent: in scratch.Intent,
            role: ChannelRole.Turn
        ) * scratch.TurnSpeed) * authority);
        var pitchRate = ((m_tuning.Turn.PitchRate > FixedQ4816.Zero)
            ? (Role(
                intent: in scratch.Intent,
                role: ChannelRole.Pitch
            ) * m_tuning.Turn.PitchRate)
            : FixedQ4816.Zero
        );
        var angleStep = MotionEdit.RotationAccumulator.Integrate(
            ratePerSecond: new FixedVector3(
                X: yawRate,
                Y: pitchRate,
                Z: FixedQ4816.Zero
            ),
            elapsedTicks: scratch.StepTicks
        );

        PoseEdit.Yaw += angleStep.X;
        MotionEdit.DrivePitch = FixedQ4816.Clamp(
            value: (Motion.DrivePitch + angleStep.Y),
            minimum: -MaxDrivePitch,
            maximum: MaxDrivePitch
        );

        var attitude = ((Motion.DrivePitch == FixedQ4816.Zero)
            ? FixedQuaternion.FromAxisAngle(
                angle: PoseSection.Yaw,
                axis: FixedVector3.UnitY
            )
            : FixedQuaternion.FromYawPitchRoll(
                pitch: Motion.DrivePitch,
                roll: FixedQ4816.Zero,
                yaw: PoseSection.Yaw
            )
        );

        scratch.Orientation = ((scratch.Up == FixedVector3.UnitY)
            ? attitude
            : (Clocks.Frame * attitude)
        );
        scratch.Facing = scratch.Orientation.Rotate(vector: -FixedVector3.UnitZ);
        scratch.Right = scratch.Orientation.Rotate(vector: FixedVector3.UnitX);
    }
    // The grounded integration — planar math for the horizontal axes plus the bound vertical action on the other.
    // Horizontal: under MotionMoveFrame.Heading (the default, tank controls) turn the heading, step along the fresh
    // facing/right (instant velocity — no ground/air acceleration yet). A pure-yaw facing/right carry no Y, so the
    // horizontal step never disturbs the vertical axis the action owns. Under MotionMoveFrame.World the two channels
    // are ALREADY world-frame (the seat composed its camera yaw client-side before submission — determinism: no
    // camera state ever enters the sim), so the heading integrator is bypassed entirely and facing only ever moves
    // via FacingSnap, below. Trigger instructions may write vertical velocity before gravity and integration. The
    // MoveUp/Pitch/Roll channels stay inert; contact geometry owns the resting altitude.
    private void ResolveYawAttitudeAndPlanarFrame(ref BodyMotionScratch scratch) {
        scratch.Up = ResolveUp(stepTicks: scratch.StepTicks);
        scratch.AttitudeUp = scratch.Up;

        var authority = ResolveTurnAuthority(
            governingRow: scratch.GoverningShapingRow,
            moveSpeed: scratch.MoveSpeed
        );

        if (m_tuning.MoveFrame.SubmitsWorldAxes()) {
            // World-frame movement means the TRANSLATION axes are already resolved by the seat; it does not make
            // the authored Turn role inert. Integrate facing independently so an author can choose camera-facing
            // strafe (no facing, right-stick.x -> Turn) or movement-facing locomotion (the kit's facing, which the
            // later SnapYawToPlanarIntent applies while movement is nonzero).
            IntegrateYawInput(scratch: in scratch, authority: authority);

            // World-frame movement resolves the TRANSLATION axes from the seat rather than the body's facing; it does
            // not mean the body ignores which way is up. The yaw attitude composes under the same up tilt the local
            // frame uses, and the axes come off that orientation, so a world-framed walker on a curved surface travels
            // its tangent instead of a fixed world direction. Identical to a hardcoded -Z/+X while up is world +Y, so
            // a flat world integrates exactly as before.
            var worldAttitude = FixedQuaternion.FromAxisAngle(
                angle: PoseSection.Yaw,
                axis: FixedVector3.UnitY
            );

            scratch.Orientation = ((scratch.Up == FixedVector3.UnitY)
                ? worldAttitude
                : (Clocks.Frame * worldAttitude)
            );
            // The TRANSLATION basis is the world's own axes carried into the body's up frame, NEVER the heading
            // attitude just built. Under MotionMoveFrame.World the seat has ALREADY rotated the stick into world
            // axes before submitting it (WorldClient.ComposeMoveFrame), so resolving it against the heading rotates
            // it a second time: the body travels at exactly m_yaw to where it faces, and because the heading keeps
            // integrating the Turn role — and re-adopts the snapped attitude whenever movement stops — that angle
            // grows with every turn instead of staying put.
            //
            // The attitude and the basis are answering different questions here, which is why they must not share a
            // rotation: the attitude is which way the body is DRAWN (the facing snap has the final word on it, from
            // the same world-frame stick vector), and the basis is what "forward" and "strafe" MEAN. Composing the
            // basis from the up frame alone keeps a planetoid walker travelling its own tangent while leaving a flat
            // world's axes exactly the hardcoded -Z/+X they were.
            scratch.Facing = ((scratch.Up == FixedVector3.UnitY)
                ? -FixedVector3.UnitZ
                : Clocks.Frame.Rotate(vector: -FixedVector3.UnitZ)
            );
            scratch.Right = ((scratch.Up == FixedVector3.UnitY)
                ? FixedVector3.UnitX
                : Clocks.Frame.Rotate(vector: FixedVector3.UnitX)
            );

            return;
        }

        IntegrateYawInput(scratch: in scratch, authority: authority);
        var yawRotation = FixedQuaternion.FromAxisAngle(
            angle: PoseSection.Yaw,
            axis: FixedVector3.UnitY
        );

        scratch.Orientation = ((scratch.Up == FixedVector3.UnitY)
            ? yawRotation
            : (Clocks.Frame * yawRotation)
        );
        scratch.Facing = scratch.Orientation.Rotate(vector: -FixedVector3.UnitZ);
        scratch.Right = scratch.Orientation.Rotate(vector: FixedVector3.UnitX);
    }

    private void IntegrateYawInput(in BodyMotionScratch scratch, FixedQ4816 authority) {
        if (HasTimedYaw) { return; }

        var angleStep = MotionEdit.RotationAccumulator.Integrate(
            ratePerSecond: new FixedVector3(
                X: ((Role(
                    intent: in scratch.Intent,
                    role: ChannelRole.Turn
                ) * scratch.TurnSpeed) * authority),
                Y: FixedQ4816.Zero,
                Z: FixedQ4816.Zero
            ),
            elapsedTicks: scratch.StepTicks
        );

        PoseEdit.Yaw += angleStep.X;
    }
    private void SenseTarget(BodySensorTarget candidate, ref BodyMotionScratch scratch) {
        var producer = scratch.Producer!;
        var current = scratch.ProducerSensors.CurrentTarget;

        // Release-radius hysteresis exists to damp flicker among a COMPETITIVELY sensed population (Sensed alone);
        // a Designated register and a Curve follow-point are each a single deterministic candidate every tick with
        // nothing to flicker against, so both take the fresh candidate outright. Flocks retain observations on
        // their own bounded perception cadence and do not consume the approach shape's release-radius scalar.
        if (
            (producer.Flock is not null) ||
            (producer.Target?.Source is not BodyTargetSource.Sensed)
        ) {
            scratch.SensorTarget = candidate;
        } else {
            var release = producer.Scalar(parameter: BodyProducerParameter.ReleaseRadius);

            if (
                current.Exists &&
                (current.DistanceSquared <= (release * release))
            ) {
                scratch.SensorTarget = current;
            } else {
                scratch.SensorTarget = candidate;
            }
        }

        scratch.ProducerState.AcquiredTarget = scratch.SensorTarget.Index;
    }
    // --- The shaping table (the Shape stage). ---
    // Converges velocity on the commanded intent through the kit's shaping table: the first row whose gate opens
    // governs. No row matching (an empty/absent table, or every gated row closed) snaps instantly — the built-in
    // fallback every ApplyMedium vertical lane shares, and the only path a kit declaring no table at all takes.
    private void ShapeVelocity(ref BodyMotionScratch scratch) {
        var governingRow = scratch.GoverningShapingRow;

        if (governingRow < 0) {
            MotionEdit.PlanarVelocity = scratch.TargetVelocity;
            scratch.Velocity = Motion.PlanarVelocity;

            return;
        }

        var row = m_tuning.Shaping[governingRow];

        if (row.Dynamics is { } dynamics) {
            var planar = FollowerStep(in dynamics, scratch.StepTicks);
            var ceiling = ApplySpeedHeld(
                baseSpeed: ResolveMoveSpeed(),
                intent: in scratch.Intent
            );

            scratch.Velocity = StepPlanarFollower(
                ceiling: ceiling,
                step: in planar,
                target: scratch.TargetVelocity
            );

            return;
        }

        if (row.Across is { } across) {
            ShapeAnisotropicVelocityRow(
                across: in across,
                along: row.Along!.Value,
                scratch: ref scratch
            );

            return;
        }

        ShapeWholeVelocityRow(
            along: row.Along!.Value,
            scratch: ref scratch
        );
    }
    // The whole-vector response law: converge the ramped planar velocity on the commanded target at the row's own
    // engage rate while the stick is deflected, its release rate while centered (the has-input axis is a property
    // of the command, not a body fact).
    private void ShapeWholeVelocityRow(in FixedShapingAlong along, ref BodyMotionScratch scratch) {
        var hasInput = ((Role(
            intent: in scratch.Intent,
            role: ChannelRole.MoveAdvance
        ) != FixedQ4816.Zero) || (Role(
            intent: in scratch.Intent,
            role: ChannelRole.MoveStrafe
        ) != FixedQ4816.Zero));
        var instant = (hasInput
            ? ShapingInstant.Engage
            : ShapingInstant.Release
        );

        if ((along.Instant & instant) != 0) {
            MotionEdit.PlanarRampAccumulator.Reset();
            MotionEdit.PlanarVelocity = scratch.TargetVelocity;
        } else {
            var rate = (hasInput
                ? along.Engage
                : along.Release
            );
            var maxDelta = MotionEdit.PlanarRampAccumulator.Integrate(
                elapsedTicks: scratch.StepTicks,
                ratePerSecond: rate
            );

            MotionEdit.PlanarVelocity = FixedVector3.MoveToward(
                current: Motion.PlanarVelocity,
                maxDelta: maxDelta,
                target: scratch.TargetVelocity
            );
        }
        scratch.Velocity = Motion.PlanarVelocity;
    }
    // The drive decomposition: split the carried velocity into heading-frame longitudinal/lateral/residual
    // components, converge each at its own authored rate, and recompose — the anisotropy a wheeled body's feel needs
    // and the isotropic MoveToward cannot express. The heading is the attitude the frame operation resolved, never
    // the translation basis: under a World move frame those are the world's axes, and a wheeled body grips across the
    // way it faces, not across world X.
    //
    // Longitudinal converges on the commanded target's advance along the heading — the velocity
    // ComputePlanarTargetVelocity resolved, so a seat's throttle, a World-framed stick and a producer's steering all
    // drive it alike, with the envelope-clamped move speed and any held multiplier already applied. Commanded
    // backward while moving forward reverses sign at the reversal rate, and from rest travels backward at the
    // commanded fraction of the move speed times the unenveloped backward speed; the over-speed excess bleeds at
    // release, which is also the coast with nothing commanded. Lateral and residual slip converge to zero at the
    // row's own lateral rate, whatever the target asks across the heading — a held-gated drift row authored ahead of
    // the ordinary anisotropic row is how a kart's lateral grip swaps while held. A contact-pinned variant
    // (turn.pitchRate zero) has no drive or lateral authority while airborne: a launched kart holds its velocity and
    // gravity owns the arc.
    private void ShapeAnisotropicVelocityRow(in FixedShapingAlong along, in FixedShapingAcross across, ref BodyMotionScratch scratch) {
        var facing = scratch.Orientation.Rotate(vector: -FixedVector3.UnitZ);
        var right = scratch.Orientation.Rotate(vector: FixedVector3.UnitX);
        var advance = FixedVector3.Dot(
            left: scratch.TargetVelocity,
            right: facing
        );
        var hasAuthority = ((m_tuning.Turn.PitchRate > FixedQ4816.Zero) || Motion.Grounded);
        var velocity = Motion.PlanarVelocity;
        var longitudinal = FixedVector3.Dot(
            left: velocity,
            right: facing
        );
        var lateral = FixedVector3.Dot(
            left: velocity,
            right: right
        );
        var residual = ((velocity - (facing * longitudinal)) - (right * lateral));

        if (hasAuthority) {
            FixedQ4816 target, rate;
            ShapingInstant instant;

            if (advance > FixedQ4816.Zero) {
                target = advance;
                rate = ((longitudinal <= target)
                    ? along.Engage
                    : along.Release
                );
                instant = ((longitudinal <= target)
                    ? ShapingInstant.Engage
                    : ShapingInstant.Release
                );
            } else if (advance < FixedQ4816.Zero) {
                if (longitudinal > FixedQ4816.Zero) {
                    target = FixedQ4816.Zero;
                    rate = along.ReversalRate;
                    instant = ShapingInstant.Reversal;
                } else {
                    var ceiling = ApplySpeedHeld(
                        baseSpeed: scratch.MoveSpeed,
                        intent: in scratch.Intent
                    );

                    target = ((ceiling > FixedQ4816.Zero)
                        ? (FixedQ4816.Clamp(value: (advance / ceiling), minimum: NegativeOne, maximum: FixedQ4816.Zero) * along.BackwardSpeed)
                        : FixedQ4816.Zero
                    );
                    rate = along.Engage;
                    instant = ShapingInstant.Engage;
                }
            } else {
                target = FixedQ4816.Zero;
                rate = along.Release;
                instant = ShapingInstant.Release;
            }

            if ((along.Instant & instant) != 0) {
                MotionEdit.DriveLongAccumulator.Reset();
                longitudinal = target;
            } else {
                longitudinal = FixedQ4816.MoveToward(
                    current: longitudinal,
                    target: target,
                    maxDelta: MotionEdit.DriveLongAccumulator.Integrate(
                        elapsedTicks: scratch.StepTicks,
                        ratePerSecond: rate
                    )
                );
            }

            if (across.Instant) {
                MotionEdit.DriveLatAccumulator.Reset();
                MotionEdit.DriveResidualAccumulator.Reset();
                lateral = FixedQ4816.Zero;
                residual = default;
            } else {
                lateral = FixedQ4816.MoveToward(
                    current: lateral,
                    target: FixedQ4816.Zero,
                    maxDelta: MotionEdit.DriveLatAccumulator.Integrate(
                        elapsedTicks: scratch.StepTicks,
                        ratePerSecond: across.Lateral
                    )
                );
                residual = FixedVector3.MoveToward(
                    current: residual,
                    target: default,
                    maxDelta: MotionEdit.DriveResidualAccumulator.Integrate(
                        elapsedTicks: scratch.StepTicks,
                        ratePerSecond: across.Lateral
                    )
                );
            }
        }

        MotionEdit.PlanarVelocity = (((facing * longitudinal) + (right * lateral)) + residual);
        scratch.Velocity = Motion.PlanarVelocity;
        scratch.TargetVelocity = Motion.PlanarVelocity;
    }
    // What faces the body, first that applies: a faced point (the program's face counters), then a commanded facing
    // (FaceX/FaceY/FaceZ, a world-frame direction, the seat's aim or steer) whenever its planar part is nonzero — the
    // body turns to either at once, heading and attitude both — then, under a world-axes frame and the kit's facing,
    // its commanded travel, which the heading turns toward at the kit's rate, or holds through a turn-around's skid and
    // swings to at its pivot's rate. All share one convention: yaw = atan2 of
    // a world planar direction, facing (-sin yaw, -cos yaw). FaceY is elevation — no yaw to take from it.
    private void SnapYawToPlanarIntent(ref BodyMotionScratch scratch) {
        if (HasTimedYaw || HoldOwnsHeading) { return; }
        if (TryFacedPoint(direction: out var faced)) {
            if (m_continuity.Kind != EntityContinuityKind.Teleport) {
                SnapYaw(
                    scratch: ref scratch,
                    yaw: faced.Yaw()
                );
            }

            return;
        }

        var faceX = Role(
            intent: in scratch.Intent,
            role: ChannelRole.FaceX
        );
        var faceZ = Role(
            intent: in scratch.Intent,
            role: ChannelRole.FaceZ
        );

        if (
            (faceX != FixedQ4816.Zero) ||
            (faceZ != FixedQ4816.Zero)
        ) {
            // A hard teleport earlier in this tick commands the heading. This tick's intent was composed before it,
            // against the pose the body left, so its facing does not undo the teleport; the next tick's intent is
            // composed against the posed body.
            if (m_continuity.Kind == EntityContinuityKind.Teleport) {
                return;
            }

            SnapYaw(
                scratch: ref scratch,
                yaw: (new FixedVector3(
                    X: faceX,
                    Y: FixedQ4816.Zero,
                    Z: faceZ
                )).Yaw()
            );

            return;
        }

        StartTurnAround(scratch: ref scratch);

        if (!TryTravelFacing(
            facing: out var facing,
            scratch: in scratch,
            travelYaw: out var travelYaw
        )) {
            return;
        }

        var phase = TurnAroundPhaseOf(facing: in facing);

        // Mid-skid the heading holds while the shaping brakes the body; mid-pivot it swings an even share of what
        // remains each step the timer has left, so it faces the push as the move ends; otherwise it closes the kit's
        // half-life share of the angle, no faster than its rate, and at once below its at-once speed.
        if (phase == TurnAroundPhase.Skid) {
            return;
        }

        var turn = FixedQ4816.WrapAngle(radians: (travelYaw - PoseSection.Yaw));

        if (phase == TurnAroundPhase.Pivot) {
            var stepsLeft = (((StateTimer(slot: facing.TurnAround!.Value.TimerSlot) + scratch.StepTicks) - 1UL) / scratch.StepTicks);

            turn = (turn / FixedQ4816.FromInteger(value: checked((long)stepsLeft)));
        } else if (scratch.PlanarSpeedBefore >= (facing.AtOnceBelow * MotionFactor(m_tuning.Factors.Speed))) {
            turn *= FixedTickConversion.HalfLifeShare(
                halfLifeTicks: facing.HalfLifeTicks,
                stepTicks: scratch.StepTicks
            );

            if (facing.Rate > FixedQ4816.Zero) {
                var step = FixedTickConversion.ShareOfStep(
                    perSecond: facing.Rate,
                    stepTicks: scratch.StepTicks
                );

                turn = FixedQ4816.Clamp(
                    value: turn,
                    minimum: -step,
                    maximum: step
                );
            }
        }

        SnapYaw(
            scratch: ref scratch,
            yaw: FixedQ4816.WrapAngle(radians: (PoseSection.Yaw + turn))
        );
    }
    // The kit's travel facing and the commanded world-frame direction's yaw (advance along −Z, strafe along +X), when
    // the kit faces its travel, the frame submits world axes, no teleport cut this step and the body is pushed. What
    // outranks travel facing (a timed yaw, a held surface, a faced point, a Face role) is the caller's to rule out.
    private bool TryTravelFacing(in BodyMotionScratch scratch, out FixedFacing facing, out FixedQ4816 travelYaw) {
        travelYaw = FixedQ4816.Zero;
        facing = default;

        var strafe = Role(
            intent: in scratch.Intent,
            role: ChannelRole.MoveStrafe
        );
        var advance = Role(
            intent: in scratch.Intent,
            role: ChannelRole.MoveAdvance
        );

        if (
            !m_tuning.MoveFrame.SubmitsWorldAxes() ||
            (m_tuning.Facing is not { } kitFacing) ||
            (m_continuity.Kind == EntityContinuityKind.Teleport) ||
            ((advance == FixedQ4816.Zero) && (strafe == FixedQ4816.Zero))
        ) {
            return false;
        }

        facing = kitFacing;
        travelYaw = (new FixedVector3(
            X: strafe,
            Y: FixedQ4816.Zero,
            Z: -advance
        )).Yaw();

        return true;
    }
    private enum TurnAroundPhase : byte { None, Skid, Pivot }
    // Where the kit's turn-around stands, read from its timer: the skid while more than the pivot's span remains, then
    // the pivot.
    private TurnAroundPhase TurnAroundPhaseOf(in FixedFacing facing) {
        if (facing.TurnAround is not { } around) {
            return TurnAroundPhase.None;
        }

        var remaining = StateTimer(slot: around.TimerSlot);

        return ((remaining == 0UL)
            ? TurnAroundPhase.None
            : ((remaining > around.PivotTicks) ? TurnAroundPhase.Skid : TurnAroundPhase.Pivot)
        );
    }
    // Starts the kit's turn-around when this step's push asks for one: none is running, the body stands on the ground at
    // its turn-around speed or faster, nothing outranks its travel facing, and the push lies further than the
    // turn-around's angle from the heading. Both the planar target (which brakes for the skid) and the facing call it,
    // whichever the program runs first; the running timer keeps the second from starting it again.
    private void StartTurnAround(ref BodyMotionScratch scratch) {
        if (
            (m_tuning.Facing?.TurnAround is not { } around) ||
            !Motion.Grounded ||
            (StateTimer(slot: around.TimerSlot) != 0UL) ||
            (scratch.PlanarSpeedBefore < (around.Above * MotionFactor(m_tuning.Factors.Speed))) ||
            HasTimedYaw ||
            HoldOwnsHeading ||
            TryFacedPoint(direction: out _) ||
            (Role(intent: in scratch.Intent, role: ChannelRole.FaceX) != FixedQ4816.Zero) ||
            (Role(intent: in scratch.Intent, role: ChannelRole.FaceZ) != FixedQ4816.Zero) ||
            !TryTravelFacing(facing: out _, scratch: in scratch, travelYaw: out var travelYaw) ||
            (FixedQ4816.Abs(value: FixedQ4816.WrapAngle(radians: (travelYaw - PoseSection.Yaw))) <= around.Beyond)
        ) {
            return;
        }

        ApplyRawState(
            reason: "turnAround",
            requested: checked((long)(around.SkidTicks + around.PivotTicks)),
            slot: around.TimerSlot,
            writer: "facing"
        );
        MarkDurableDirty(slot: around.TimerSlot);
    }
    // The planar direction from the body to the point its program's face counters name, while their active counter reads
    // nonzero and the point is not straight above or below the body (BodyFaceSlots).
    private bool TryFacedPoint(out FixedVector3 direction) {
        direction = FixedVector3.Zero;

        if (m_bodyMotionProgram.Face is null) {
            return false;
        }

        var slots = FaceSlots();

        if ((slots.Active < 0) || (StateCounter(slot: slots.Active) == FixedQ4816.Zero)) {
            return false;
        }

        direction = new FixedVector3(
            X: (StateCounter(slot: slots.X) - PoseSection.Position.X),
            Y: FixedQ4816.Zero,
            Z: (StateCounter(slot: slots.Z) - PoseSection.Position.Z)
        );

        return ((direction.X != FixedQ4816.Zero) || (direction.Z != FixedQ4816.Zero));
    }
    // The face counters' slots, derived from the program and the slot definitions, both replaced whole and never written
    // in place, so the pair of references it was resolved against is its version (the rule HoldSlots keeps).
    private (int Active, int X, int Z) FaceSlots() {
        if (!ReferenceEquals(objA: m_faceSlotsFor, objB: m_bodyMotionProgram) || !ReferenceEquals(objA: m_faceSlotsAgainst, objB: m_actionStateDefinitions)) {
            var face = m_bodyMotionProgram.Face;
            var active = StateSlotNamed(name: face?.Active);
            var x = StateSlotNamed(name: face?.X);
            var z = StateSlotNamed(name: face?.Z);

            m_faceSlots = (((active < 0) || (x < 0) || (z < 0)) ? (-1, -1, -1) : (active, x, z));
            m_faceSlotsFor = m_bodyMotionProgram;
            m_faceSlotsAgainst = m_actionStateDefinitions;
        }
        return m_faceSlots;
    }

    [NotSection(NotSectionKind.Derived)]
    private (int Active, int X, int Z) m_faceSlots = (-1, -1, -1);
    [NotSection(NotSectionKind.Derived)]
    private CompiledBodyMotionProgram? m_faceSlotsFor;
    [NotSection(NotSectionKind.Derived)]
    private CompiledActionStateSlot[]? m_faceSlotsAgainst;

    private void SnapYaw(ref BodyMotionScratch scratch, FixedQ4816 yaw) {
        PoseEdit.Yaw = yaw;
        SnapFacing(
            scratch: ref scratch,
            yaw: yaw
        );
    }
    // The attitude alone — the heading (m_yaw) is untouched.
    private static void SnapFacing(ref BodyMotionScratch scratch, FixedQ4816 yaw) {
        var attitude = FixedQuaternion.FromAxisAngle(
            angle: yaw,
            axis: FixedVector3.UnitY
        );

        // The snapped heading is a yaw about the axis the body's ATTITUDE stands against, so it composes under the
        // same tilt the frame resolve applies; assigning the bare yaw would drop a planetoid walker back to a
        // world-upright attitude mid-stride. That axis is ordinarily the contact axis and differs from it only where
        // a hold's lean has put the drawn body on a face the solver still measures against gravity — composing about
        // the contact axis there would flatten the lean out again on the very next phase.
        scratch.Orientation = ((scratch.AttitudeUp == FixedVector3.UnitY)
            ? attitude
            : (FixedQuaternion.FromTo(
                from: FixedVector3.UnitY,
                to: scratch.AttitudeUp
            ) * attitude)
        );
    }
    // Resolve this sub-step's full intent by the IntentSource merge rule: a live tape segment takes precedence for the
    // movement channels (consumed whole-frame, dropped when its time runs out; expired/empty front segments are
    // skipped first, so a drained tape falls through the same frame it empties); with the tape dry, the tick's
    // submitted intent (admitted unless Idle), else the producer image (iff the source names it), else zero. The
    // action-track lanes are then overlaid, so a wire body.press jumps a tape-driven runner.
    // Whether an intent source names a server-side producer whose staged image fills gaps.
    private static bool SourceNamesProducer(IntentSource source) => source.IsProducer;
    /// <summary>Updates the latched <c>world.contacts</c> obstruction witness from this tick's raw solver result. A
    /// fresh non-walkable push always (re)latches immediately and refills the grace window. Absent one, the
    /// existing latch clears immediately the instant either releasing condition holds — the raw planar move intent
    /// (<paramref name="intent"/>'s MoveAdvance/MoveStrafe roles, resolved once by <c>NextIntent</c> before any op
    /// runs — never a program-computed velocity, which may not be written yet at this exact point depending on op
    /// order, and which — once written — is the response-ramped result the wall itself just clipped, risking a
    /// feedback loop where a wall stopping the body reads back as "input released") has gone idle, or the body has
    /// meaningfully moved since the latch was captured — so the witness can never claim an obstruction the body has
    /// actually left or stopped pressing against. Short of either, the latch survives a solver pass reporting no
    /// push at all by spending down a brief grace window before giving up — ordinary query noise near a surface
    /// (the field provider's SDF gradient can land exactly on a quantization boundary, or a body settled into a
    /// blended wall/ground corner can drift in and out of the walkable classification for many consecutive ticks
    /// while genuinely never clearing) must not flicker the witness while the body is provably still pinned and
    /// still pressing.</summary>
    private void UpdateObstructionWitness(FixedVector3 rawObstruction, in PlayerIntent intent, FixedVector3 position, ulong stepTicks) {
        if (rawObstruction != FixedVector3.Zero) {
            m_obstructionWitness = rawObstruction;
            m_obstructionWitnessPosition = position;
            m_obstructionWitnessGraceTicks = ObstructionLatchGraceTicks;

            return;
        }

        if (m_obstructionWitness == FixedVector3.Zero) {
            return;
        }

        var idle = !DrivenBy(intent: in intent);
        var displaced = ((position - m_obstructionWitnessPosition).LengthSquared > ObstructionLatchDisplacementSquared);

        if (
            idle ||
            displaced
        ) {
            m_obstructionWitness = FixedVector3.Zero;
            m_obstructionWitnessGraceTicks = 0;

            return;
        }

        m_obstructionWitnessGraceTicks = m_obstructionWitnessGraceTicks.SubtractSaturating(right: stepTicks);

        if (m_obstructionWitnessGraceTicks == 0) {
            m_obstructionWitness = FixedVector3.Zero;
        }
    }

    private struct BodyMotionScratch {
        public PlayerIntent Intent;
        public CompiledBodyProducer? Producer;
        public BodyProducerState ProducerState;
        public BodyProducerSensors ProducerSensors;
        public BodySensorTarget SensorTarget;
        public FixedQ4816 MoveSpeed;
        public FixedQ4816 TurnSpeed;
        public ulong StepTicks;
        public FixedVector3 Up;
        // The axis the body's drawn attitude stands against — Up unless a hold's lean has moved it (see
        // WorldBody.Hold.cs's SetHoldFrame). Every attitude writer composes about this; every solver read uses Up.
        public FixedVector3 AttitudeUp;
        public FixedVector3 Facing;
        public FixedVector3 Right;
        // The level direction into the face a pull holds, set only for a world-framed kit: the command is then laid
        // onto the face (WorldBody.Hold.cs's CommandOnFace) with Facing up the face and Right along it. Zero otherwise.
        public FixedVector3 FaceInto;
        // The directions along the held face its edge guard refuses this step (WorldBody.Hold.cs's FaceEdges).
        public FaceEdges FaceGuard;
        public FixedVector3 TargetVelocity;
        // The body's planar speed as the step began, before the shaping stage moved it toward the target: how fast it
        // was going when this tick's push arrived (SnapYawToPlanarIntent's at-once turn reads it).
        public FixedQ4816 PlanarSpeedBefore;
        // The ground line's offset as the step began, against which the witness reads how far the drawn body rose
        // (WorldBody.CommitPose).
        public FixedQ4816 ShownOffsetBefore;
        // The share of its planar velocity a grounded walk moves at this step (WorldBody.AlongGround), which the contact
        // write-back divides back out; zero when the step scaled none.
        public FixedQ4816 GroundShare;
        public FixedQ4816 DirectVerticalVelocity;
        public FixedVector3 Velocity;
        public FixedVector3 NextPosition;
        public FixedQuaternion Orientation;
        public int EntityIndex;
        public BodyEffectTargets EffectTargets;
        public List<BodyEffectOutput>? EffectOutputs;
        public List<WorldDesignation>? DesignationOutputs;
        public List<WorldGeneratorInvocation>? GeneratorInvocations;
        public int GoverningShapingRow;
        public BodySupportMemo SupportMemo;
        // The strike table of the action whose effects are applying (CompiledActionSpec.Strikes), which a Strike
        // instruction indexes, and how far into the body's step the firing's instant stands, in its engine ticks (its
        // press's judged time; negative for a press judged in an earlier tick), which a strike it starts counts from;
        // null and zero outside a firing.
        public FixedStrike[]? Strikes;
        public long FiringLead;
    }
}
