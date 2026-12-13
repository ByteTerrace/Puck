using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    [NotSection(NotSectionKind.Diagnostic)]
    private FixedVector3? m_diagnosticManifoldPoint;

    /// <summary>The actual last analytic support solve, absent when ungrounded or not evaluated by that provider.</summary>
    [NotSection(NotSectionKind.Diagnostic)]
    public ContactSupportWitness? DiagnosticSupport { get; private set; }
    /// <summary>The authored snap search reach, information only, never a diagnostic hover tolerance.</summary>
    public double DiagnosticSnapReach => ((double)GroundSnap);
    /// <summary>Whether the solved normal velocity is within one fixed-point unit of rest.</summary>
    public bool DiagnosticSettled => ((DiagnosticSupport is { } support) &&
        (FixedQ4816.Abs(value: FixedVector3.Dot(left: (IsRigid ? Motion.RigidVelocity : ComposedVelocity()),
            right: support.Push.Normal)) <= FixedQ4816.Epsilon));

    // Position/planar contact response applies to ANY collider-bearing body regardless of body motion program — a flying
    // body still shouldn't clip through a wall. The vertical WRITE-BACK (m_verticalVelocity, m_planarVelocity, the
    // grounded position-accumulator reset) is gated on CompiledBodyMotionProgram.OwnsVerticalContactState — see its
    // own remarks for which programs cede the channel and which keep it. m_grounded/m_lastContactCount stay
    // informational for every model (RunActionTriggers' ActionFact.Grounded/Airborne reads them under any program),
    // since they never feed back into an integration.
    private void ResolveProgramContacts(ref BodyMotionScratch scratch) {
        DiagnosticSupport = null;
        if (
            (m_contactField is { } field) &&
            (m_collider is { } collider)
        ) {
            var resolvedVelocity = scratch.Velocity;
            var intended = scratch.NextPosition;
            var step = ContactStep(field: field, scratch: ref scratch);
            var contactResolution = step.Sweep(
                position: ref scratch.NextPosition,
                previousPosition: PoseSection.Position,
                velocity: ref resolvedVelocity
            );

            // A refused step writes nothing from its resolution; everything the step wrote is restored once it ends.
            if (contactResolution.Refusal != ContactRefusal.None) {
                NoteSweepRefusal(refusal: contactResolution.Refusal);

                return;
            }

            // What the step's own sweep left unproved, which no later move of the step may widen.
            var stepUncertainty = contactResolution.Uncertainty;
            var ownsGround = (m_bodyMotionProgram.OwnsVerticalContactState && !HoldOwnsVerticalChannel);
            var wasGrounded = Motion.Grounded;
            // The nosing the body stands level on and the riser under its axis, from whichever support it ends the
            // phase on (FixedStepUpResult.Foothold): what the ground line descends from.
            FixedVector3? foothold = null;
            var drop = FixedQ4816.Zero;

            // FLAT FOOT. A walking body whose collider rests on a step's edge stands level on the step's top, and one whose
            // axis has passed a ledge leaves it (FixedStepUp.TryFoot); the snap below does the same for support it lowers
            // onto.
            if (Motion.Grounded && ownsGround && contactResolution.Grounded && (contactResolution.Support is { Push.IsEdge: true })) {
                var footed = new FixedStepUpResult(Position: scratch.NextPosition, Velocity: resolvedVelocity, Resolution: contactResolution);

                if (FixedStepUp.TryFoot(landed: ref footed, reach: FootReach, step: ref step, up: in scratch.Up)) {
                    scratch.NextPosition = footed.Position;
                    resolvedVelocity = footed.Velocity;
                    contactResolution = footed.Resolution;
                    foothold = footed.Foothold;
                    drop = footed.Drop;
                } else {
                    contactResolution = (contactResolution with { Grounded = false, GroundNormal = FixedVector3.Zero });
                }
            }

            // STEP-UP. A grounded body (m_grounded is still last tick's verdict here) whose step met a non-walkable
            // face retries it over the face, through the same sweep; FixedStepUp keeps the retry only when it lands
            // walkable within the kit's step height.
            var attemptedStep = (
                Motion.Grounded &&
                (contactResolution.ObstructionNormal != FixedVector3.Zero) &&
                (m_tuning.StepHeight > FixedQ4816.Zero) &&
                m_bodyMotionProgram.OwnsVerticalContactState &&
                !HoldOwnsVerticalChannel
            );
            var stepOutcome = FixedStepUpOutcome.NotAttempted;
            var stepRise = FixedQ4816.Zero;
            var blockedResolution = contactResolution;

            if (attemptedStep) {
                stepOutcome = FixedStepUp.Attempt(
                    requiredStepHeight: contactResolution.RequiredStepHeight,
                    blocked: in scratch.NextPosition,
                    intended: in intended,
                    result: out var stepped,
                    start: PoseSection.Position,
                    step: ref step,
                    stepHeight: StepHeight,
                    up: in scratch.Up,
                    velocity: in scratch.Velocity
                );
                if (stepOutcome == FixedStepUpOutcome.Taken) {
                    stepRise = FixedVector3.Dot(left: (stepped.Position - PoseSection.Position), right: scratch.Up);
                    scratch.NextPosition = stepped.Position;
                    resolvedVelocity = stepped.Velocity;
                    contactResolution = stepped.Resolution;
                    foothold = stepped.Foothold;
                    drop = stepped.Drop;
                }
            }

            // Keep walking contact across crests and descending slopes. A jump or deliberate launch clears
            // m_grounded before integration; direct upward input also owns its departure. An unproved step is snapped
            // too, onto support the snap proves: a step that leaves its ground by less than a field's box bounds can
            // prove clear is unproved by construction, which is the pose a snap exists to settle, and its landing may
            // leave uncertain only the pairs the step already did.
            // A snap counts only where it lowered the body: one that holds a body level on an edge it stands on
            // (FixedStepUp.TryFoot) lands where it started. Down a flight the snap reaches as far again as the flight
            // falls at its pitch over the step (PitchFall), as the walk down a ramp follows its slope.
            var snappedDown = false;

            if (Motion.Grounded && ownsGround && !HoldIsMedium &&
                (scratch.DirectVerticalVelocity <= FixedQ4816.Zero) && !contactResolution.Grounded &&
                FixedStepUp.TrySnap(step: ref step, start: in scratch.NextPosition, velocity: in resolvedVelocity,
                    up: in scratch.Up, distance: (GroundSnap + PitchFall(next: in scratch.NextPosition, up: in scratch.Up)), result: out var snapped,
                    uncertain: contactResolution.Uncertainty,
                    footReach: FootReach)) {
                snappedDown = (FixedVector3.Dot(left: (scratch.NextPosition - snapped.Position), right: scratch.Up) > FixedContactPushMath.RestingBand);
                scratch.NextPosition = snapped.Position;
                resolvedVelocity = snapped.Velocity;
                contactResolution = snapped.Resolution with { ObstructionNormal = contactResolution.ObstructionNormal };
                foothold = snapped.Foothold;
                drop = snapped.Drop;
            }

            // A falling body lands on an edge only where ground lies under its axis (FixedStepUp.Stands), and a rising one
            // on none: one whose axis has passed the edge, or whose launch still carries it up (a jump up a stair meeting
            // the next nosing), is held off it as a wall holds a body, across up, so it keeps its flight and slides past.
            if (!Motion.Grounded && ownsGround && contactResolution.Grounded && (contactResolution.Support is { Push.IsEdge: true } edge) &&
                ((FixedVector3.Dot(left: scratch.Velocity, right: scratch.Up) > FixedQ4816.Zero) ||
                    !FixedStepUp.Stands(field: field, groundNormal: contactResolution.GroundNormal, orientation: scratch.Orientation,
                        position: scratch.NextPosition, scratch: ContactScratch, up: scratch.Up, volumes: ScaledColliderVolumes()))) {
                var lift = FixedQ4816.Max(x: FixedQ4816.Zero, y: FixedVector3.Dot(left: (scratch.NextPosition - intended), right: scratch.Up));
                var falling = (resolvedVelocity.RejectFrom(unitAxis: scratch.Up) + (scratch.Up * FixedVector3.Dot(left: scratch.Velocity, right: scratch.Up)));
                var held = FixedContactPushMath.ComputeOrdinary(blockClimb: true, groundedThreshold: edge.WalkableThreshold, normal: edge.Push.Normal,
                    penetration: (lift * FixedVector3.Dot(left: edge.Push.Normal, right: scratch.Up)), up: scratch.Up, velocity: in falling);

                scratch.NextPosition = ((scratch.NextPosition - (scratch.Up * lift)) + held.PositionDelta);
                resolvedVelocity = (falling + held.VelocityDelta);
                contactResolution = (contactResolution with { Grounded = false, GroundNormal = FixedVector3.Zero });
            }

            // The contact measured walkability against the body's own up; ground is also what the field presses the
            // body onto. A floor the field has turned away from is slid along, not stood on.
            MotionEdit.Grounded = (
                contactResolution.Grounded &&
                ((contactResolution.GroundNormal == FixedVector3.Zero) || FieldHoldsOn(normal: contactResolution.GroundNormal))
            );
            // The line runs through every edge the body stands on, level on its top or over it. A walk from one ground
            // onto another, a stair's line among them, keeps each ground's own pace; where that moves the body, the line
            // is followed again from where the step began.
            var lineBefore = Motion.GroundLine;

            FollowGroundLine(field: field, drop: drop, nosing: StoodNosing(foothold: foothold, resolution: in contactResolution), scratch: in scratch,
                startNormal: in Motion.GroundNormal, wasGrounded: (wasGrounded && ownsGround));
            if (wasGrounded && Motion.Grounded && ownsGround &&
                WalkPastFold(drop: ref drop, foothold: ref foothold, intended: in intended, lineBefore: in lineBefore, resolution: ref contactResolution,
                    scratch: ref scratch, step: ref step, uncertain: in stepUncertainty)) {
                MotionEdit.GroundLine = lineBefore;
                FollowGroundLine(field: field, drop: drop, nosing: StoodNosing(foothold: foothold, resolution: in contactResolution), scratch: in scratch,
                    startNormal: in Motion.GroundNormal, wasGrounded: true);
            }
            // An edge only a flat foot stands on is support only where the body stands on it.
            DiagnosticSupport =((Motion.Grounded || (contactResolution.Support is { Walkable: true })) ? contactResolution.Support : null);
            MotionEdit.GroundNormal = (Motion.Grounded ? contactResolution.GroundNormal : FixedVector3.Zero);
            // Ground holds a standing body along its up, as the contact's own push does, so the planar motion it drives
            // stays as it drives it, down a slope as up one; only its rise or fall follows the ground.
            if (Motion.Grounded && m_bodyMotionProgram.OwnsVerticalContactState && !HoldOwnsVerticalChannel) {
                resolvedVelocity = resolvedVelocity.ProjectOntoPlaneAlong(unitAxis: scratch.Up, unitNormal: contactResolution.GroundNormal);
            }

            // Under SurfaceFollowing, a standing body's up is the SURFACE it stands on, not the direction its field
            // pulls. The two differ wherever a floor is not perpendicular to the field — a flat floor under a field
            // tilted by distant attractors is the ordinary case — and walking the field's tangent instead of the
            // floor's carries the body off the floor a little further every tick.
            //
            // The velocity is carried into the new frame by the SAME rotation. Decomposing motion that was tangent to
            // the old surface against a rotated up reads part of it as climbing, and the write-back below stores that
            // as ballistic velocity: on a sphere that is a launch, and the faster the body runs the harder it is
            // thrown off.
            // Only under SurfaceFollowing: a measured normal is a fact about the surface, and only a body policy that
            // admits surface-following may let it move the axis — a rounded lip or a blended corner tilts the normal,
            // and adopting that tilt under Ambient pitches the body over and lets the face beside it read as
            // ground. And only where this body participates in an authored solved field:
            // outside every area in an area-only world the up axis has a single source already (the field provider's
            // own per-sample gradient), and adopting a measured contact normal on top would make it wobble, which a
            // marginal handoff — an adjacency seam strip — cannot absorb.
            if (
                StandsBySurface() &&
                (contactResolution.GroundNormal != FixedVector3.Zero)
            ) {
                // BOUNDED, for the same reason the field's axis is: a measured normal is continuous only where the
                // surface is. The analytic collider approximates a creation as a UNION of its primitives and carries
                // none of the authored blend, so wherever two blend in the render — a planetoid's outcrops into its
                // core — the walked surface has a crease the seen surface does not, and the normal jumps across it.
                // Adopting that jump whole rotates the velocity with it, so a body running over a crease is kicked
                // sideways by tens of degrees in a single tick.
                //
                // The ceiling is far above any real curvature (a body at full sprint on the tightest planetoid turns
                // its normal an order of magnitude slower), so ordinary running still tracks the surface exactly and
                // only a discontinuity is spread — over a few ticks, which reads as instant.
                FixedQuaternion transport;

                if (Clocks.UpNeedsReseat) {
                    ClocksEdit.UpNeedsReseat = false;
                    transport = FixedQuaternion.FromTo(
                        from: PoseSection.Up,
                        to: contactResolution.GroundNormal
                    );
                    SetUp(next: contactResolution.GroundNormal);
                } else {
                    transport = SteerUpToward(
                        contact: true,
                        halfRate: ContactUpTurnHalfRate,
                        stepTicks: scratch.StepTicks,
                        target: contactResolution.GroundNormal
                    );
                }

                resolvedVelocity = transport.Rotate(vector: resolvedVelocity);
                scratch.Up = PoseSection.Up;
            }
            m_lastContactCount = (Motion.Grounded
                ? 1
                : 0
            );
            // scratch.Intent's raw MoveAdvance/MoveStrafe roles are the idle signal — resolved once by NextIntent
            // before ANY op runs, so it is available and current at this exact point regardless of the compiled
            // program's op order (unlike scratch.TargetVelocity/scratch.Velocity, which a Compute*TargetVelocity op
            // may not have written yet this tick depending on where contact resolution sits in that order, and which
            // — once written — is the RESPONSE-RAMPED result the wall itself just clipped: using either would risk
            // a feedback loop, a wall stopping the body read back as "input released").
            UpdateObstructionWitness(
                rawObstruction: contactResolution.ObstructionNormal,
                intent: in scratch.Intent,
                position: scratch.NextPosition,
                stepTicks: scratch.StepTicks
            );
            WitnessKinematics(attemptedStep: attemptedStep, blocked: in blockedResolution, resolution: in contactResolution, scratch: in scratch, snapped: snappedDown,
                stepOutcome: stepOutcome, stepRise: stepRise);

            if (
                !m_bodyMotionProgram.OwnsVerticalContactState ||
                HoldOwnsVerticalChannel
            ) {
                // A grip owns the whole tangent-plane velocity, vertical component included — splitting it against
                // the body's up axis and storing the remainder as ballistic velocity would leave the climb's own
                // rise to be re-added by gravity the tick the hold ends.
                return;
            }

            var resolvedNormal = FixedVector3.Dot(
                left: resolvedVelocity,
                right: scratch.Up
            );

            // The ballistic tangent keeps what the contact left of it, and the planar channel the rest of the
            // resolved velocity across the up. Ground ends it: its motion along the surface becomes the drive's.
            if (Motion.Grounded) {
                ClearBallisticTangent();
            } else if (Motion.BallisticTangent != FixedVector3.Zero) {
                MotionEdit.BallisticTangent = Motion.BallisticTangent
                    .LimitAlong(maximum: FixedQ4816.Zero, unitAxis: -contactResolution.ObstructionNormal)
                    .LimitAlong(maximum: FixedQ4816.Zero, unitAxis: -contactResolution.GroundNormal)
                    .RejectFrom(unitAxis: scratch.Up);
            }

            MotionEdit.PlanarVelocity = ((resolvedVelocity - (scratch.Up * resolvedNormal)) - Motion.BallisticTangent);

            // A walk the ground slowed or sped (WorldBody.AlongGround) stores its drive's planar velocity, not the share
            // it moved at: every contact response is linear in the velocity, so dividing the share back out leaves what
            // the contact did to the drive itself.
            if (scratch.GroundShare > FixedQ4816.Zero) {
                MotionEdit.PlanarVelocity /= scratch.GroundShare;
            }

            // The direct term is one tick of authored input, not persistent motion state. Never fold contact's
            // clipped drive into the ballistic channel: holding down against a floor would otherwise store an equal
            // upward launch for the frame the trigger was released.
            if (scratch.DirectVerticalVelocity != FixedQ4816.Zero) {
                MotionEdit.VerticalVelocity = FixedQ4816.Zero;
                MotionEdit.VerticalVelocityAccumulator.Reset();
                if (Motion.Grounded) {
                    MotionEdit.PositionAccumulator.ResetY();
                }
                return;
            }

            var settled = resolvedNormal;

            if (settled != Motion.VerticalVelocity) {
                MotionEdit.VerticalVelocity = settled;
                MotionEdit.VerticalVelocityAccumulator.Reset();
            }

            if (Motion.Grounded) {
                MotionEdit.PositionAccumulator.ResetY();
            }
        } else {
            MotionEdit.Grounded = false;
            MotionEdit.GroundNormal = FixedVector3.Zero;
            MotionEdit.GroundLine = default;
            m_lastContactCount = 0;
            m_obstructionWitness = FixedVector3.Zero;
            m_obstructionWitnessGraceTicks = 0;
        }
    }

    // How many even steps the embedding escape divides its authored reach into: a search budget, so the cost of an
    // escape is bounded whatever the reach.
    private const int EmbeddingEscapeSteps = 64;

    // Moves a body whose kit just handed it a different collider out of any static geometry that collider finds it
    // embedded in, as far as the kit's authored reach (WorldMotion.EmbedEscape): a body leaving a volumeless kit inside
    // a wall, or one whose new volume is taller than the room it stands in. The ordinary solve pushes each volume out
    // along its shallowest axis, which from deep inside a box can be down through the floor beneath it, so this searches
    // the nearest free pose up the body's axis and along world X and Z, never down, and takes the first at the least
    // distance (up wins a tie). A kit authoring no reach, and a body nowhere free within it, keeps its pose and the
    // ordinary solve resolves it.
    private void EscapeEmbedding() {
        var reach = m_tuning.EmbedEscape;

        if (
            (reach <= FixedQ4816.Zero) ||
            (m_contactField is not { } field) ||
            (m_collider is null) ||
            IsRigid ||
            !IsEmbeddedAt(field: field, position: PoseSection.Position)
        ) {
            return;
        }

        ReadOnlySpan<FixedVector3> directions = [PoseSection.Up, FixedVector3.UnitX, -FixedVector3.UnitX, FixedVector3.UnitZ, -FixedVector3.UnitZ];
        var stride = (reach / FixedQ4816.FromInteger(value: EmbeddingEscapeSteps));

        for (var step = 1; (step <= EmbeddingEscapeSteps); step++) {
            var distance = (stride * FixedQ4816.FromInteger(value: step));

            foreach (var direction in directions) {
                var candidate = (PoseSection.Position + (direction * distance));

                if (!IsEmbeddedAt(field: field, position: candidate)) {
                    WakeUp();
                    PoseEdit.Position = candidate;

                    return;
                }
            }
        }
    }
    private static bool SameVolumes(FixedWorldCollider? left, FixedWorldCollider? right) =>
        (((left is { } leftCollider) && (right is { } rightCollider))
            ? leftCollider.Volumes.SequenceEqual(other: rightCollider.Volumes)
            : (left.HasValue == right.HasValue));
    // How far a resting contact may still push a body at a free pose: the world's contact skin and the band every solve
    // asks beyond it (FixedContactPushMath.RestingBand). The embedding escape and the growth clearance both measure
    // against it, so neither holds its own world-unit tolerance apart from the authored skin.
    private FixedQ4816 RestingPush => (Configuration.ContactSkin + FixedContactPushMath.RestingBand);

    // Whether the static solve pushes this body's volumes further than a resting contact would at a pose.
    private bool IsEmbeddedAt(IContactField field, FixedVector3 position) {
        var resolved = position;
        var velocity = FixedVector3.Zero;

        _ = field.Resolve(
            orientation: in PoseSection.Orientation,
            position: ref resolved,
            scratch: ContactScratch,
            up: in PoseSection.Up,
            velocity: ref velocity,
            volumes: ScaledColliderVolumes()
        );

        var tolerance = RestingPush;

        return ((resolved - position).LengthSquared > (tolerance * tolerance));
    }

    /// <summary>Applies one deterministic body-contact depenetration without turning it into a teleport. A body whose
    /// sweep was refused this tick (<see cref="SweepRefusedThisTick"/>) is immovable until the tick ends, so the
    /// correction is not applied.</summary>
    internal void ApplyDynamicContact(FixedVector3 correction) {
        if (
            (correction == FixedVector3.Zero) ||
            m_sweepRefusedThisTick
        ) {
            return;
        }

        // A peer pushed this body: its program must run again to carry the push.
        WakeUp();

        PoseEdit.Position += correction;
        var velocity = ComposedVelocity();
        var separating = velocity.LimitAlong(maximum: FixedQ4816.Zero, unitAxis: -correction.Normalize());

        if (separating != velocity) {
            SplitVelocity(
                resetVerticalRemainder: true,
                velocity: separating
            );
        }
    }
    // Carries a body that stood on an attached solid last tick along with it: the field reports how far the platform's
    // carrier moved between its last two refreshes, and the body moves by the same before its own step, so a rising
    // platform lifts it without a push and a falling one keeps it standing rather than dropping it a tick at a time. A
    // grounded rider's heading turns by the carrier's turn about world up, so a body on a turntable turns with it.
    // Only a grounded locomotion body rides, or one a pull holds on a net's face, which rides the net's movement under
    // its hold's anchor (WorldColliderSet.TryHeldDisplacement) and carries the anchor with it; a rigid or carried body has
    // its own contact path.
    internal void RideAttachedSupport(WorldColliderSet field, ulong stepTicks) {
        if ((m_collider is null) || IsRigid || (Motion.CarriedBy >= 0) || m_sweepRefusedThisTick) { return; }

        FixedVector3 displacement;
        int supportRow;
        var held = false;
        var turn = FixedQuaternion.Identity;

        if (Motion.Grounded) {
            if (!field.TryRideDisplacement(displacement: out displacement, orientation: in PoseSection.Orientation, position: PoseSection.Position,
                scratch: ContactScratch, stepTicks: stepTicks, supportRow: out supportRow, turn: out turn, up: in PoseSection.Up, volumes: ScaledColliderVolumes())) {
                return;
            }
        } else if (Holding && (HeldRow.Kind == Puck.Physics.Motion.BodyHoldKind.Pull) && (Motion.HoldNormal != FixedVector3.Zero) &&
            field.TryHeldDisplacement(anchor: in Motion.HoldAnchor, displacement: out displacement, stepTicks: stepTicks, supportRow: out supportRow)) {
            held = true;
        } else {
            return;
        }

        var next = (PoseSection.Position + displacement);
        var velocity = ComposedVelocity();
        ContactResolution resolution;

        using (field.ExcludeRideSupport(row: supportRow)) {
            resolution = SweepContact((m_contactField ?? field), PoseSection.Position, ref next, ref velocity,
                PoseSection.Orientation, ScaledColliderVolumes(), PoseSection.Up);
        }
        if (resolution.Refusal != ContactRefusal.None) { NoteSweepRefusal(refusal: resolution.Refusal); return; }
        WakeUp();
        if (held) { MotionEdit.HoldAnchor += (next - PoseSection.Position); }
        var yawDelta = ((turn != FixedQuaternion.Identity) ? turn.Yaw() : FixedQ4816.Zero);

        // The ride is a rigid motion of everything standing with the body, so presentation carries what it latched in
        // world space (planted feet, followers) by it rather than seeing the body move away from them.
        m_continuity = m_continuity.Then(later: EntityContinuity.Carry(carried: WorldPoseCarry.AboutUp(
            after: next.ToVector3(),
            before: PoseSection.Position.ToVector3(),
            yawRadians: ((float)yawDelta)
        )));
        PoseEdit.Position = next;
        TurnHeading(yawDelta: yawDelta);
    }
    // Turns a grounded body's heading about world up by a carrier's turn: its yaw, the attitude that mirrors it, its
    // planar velocity and a timed yaw's start, so the turn reads as the carrier's and never as the body's own steering.
    private void TurnHeading(FixedQ4816 yawDelta) {
        if (yawDelta == FixedQ4816.Zero) { return; }
        var rotation = FixedQuaternion.FromAxisAngle(angle: yawDelta, axis: FixedVector3.UnitY);

        PoseEdit.Yaw = FixedQ4816.WrapAngle(radians: (PoseSection.Yaw + yawDelta));
        PoseEdit.Orientation = (rotation * PoseSection.Orientation).Normalize();
        MotionEdit.PlanarVelocity = rotation.Rotate(vector: Motion.PlanarVelocity);
        if (HasTimedYaw) {
            MotionEdit.TimedMove = Motion.TimedMove with { StartYaw = FixedQ4816.WrapAngle(radians: (Motion.TimedMove.StartYaw + yawDelta)) };
        }
    }

    // The body's support-distance answer, kept from step to step while everything the query reads stands, so a body at
    // rest on a field that has not changed asks it once, and a step's two ground snaps (the support search before
    // integration, when the body does not rest where it stands, and the crest snap after the move) ask once where the
    // body has not moved between them. It is keyed by the query itself (the start, the orientation, the up axis, the
    // reach and the volumes' derivation: BroadphaseRadiusComputations moves on every write of the scale or the collider,
    // RescaleColliderVolumes, and never goes back), by the field, and by what the field answers from: its support stamp
    // (IContactField.TrySupportStamp) and the population's contact-field version the step began under (BeginStep). An
    // answer is a function of those, so a kept one is given only for the exact query: a body that moved asks again. A
    // field that cannot stamp its answers keeps them only for the step in progress, as every answer was kept before.
    // BodyContactStep reaches the field's support query only through Query, the one place the sharing is decided. The
    // memo never changes an answer, so it is no simulation state: checkpoints and replays ignore it, and a restore
    // empties it.
    [NotSection(NotSectionKind.Scratch)]
    private BodySupportMemo m_supportMemo;

    private struct BodySupportMemo {
        private IContactField? m_field;
        private long m_volumes;
        private FixedVector3 m_position;
        private FixedQuaternion m_orientation;
        private FixedVector3 m_up;
        private FixedQ4816 m_reach;
        private ContactStamp m_stamp;
        private ulong m_fieldVersion;
        private bool m_held;
        private bool m_stamped;
        private bool m_met;
        private FixedQ4816 m_descent;
        // The contact-field version of the step in progress.
        private ulong m_stepVersion;

        // Opens a step under the population's contact-field version: an answer kept from an earlier step stands only
        // where its field stamped it and the version has not moved since.
        public void BeginStep(ulong contactFieldVersion) {
            if (!m_stamped || (m_fieldVersion != contactFieldVersion)) {
                m_held = false;
            }
            m_stepVersion = contactFieldVersion;
        }
        public void Clear() => this = default;

        public bool Query(IContactField field, long volumesRevision, in FixedVector3 position, in FixedQuaternion orientation,
            ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up, FixedQ4816 reach, ScratchContext scratch, out FixedQ4816 descent) {
            var stamped = field.TrySupportStamp(stamp: out var stamp);

            if (!(m_held && ReferenceEquals(objA: m_field, objB: field) && (m_stamped == stamped) &&
                (!stamped || ((m_stamp == stamp) && (m_fieldVersion == m_stepVersion))) &&
                (m_volumes == volumesRevision) && (m_position == position) && (m_orientation == orientation) && (m_up == up) && (m_reach == reach))) {
                m_met = field.TrySupportDistance(descent: out m_descent, orientation: in orientation, position: in position,
                    reach: reach, scratch: scratch, up: in up, volumes: volumes);
                (m_field, m_volumes, m_position, m_orientation, m_up, m_reach) = (field, volumesRevision, position, orientation, up, reach);
                (m_stamp, m_stamped, m_fieldVersion, m_held) = (stamp, stamped, m_stepVersion, true);
            }
            descent = m_descent;
            return m_met;
        }
    }
    // The body's contact step at the pose the step is integrating: the one binding the ordinary step, the support search
    // and contact-target queries sweep through, so each proof resolves against what the next step will.
    private BodyContactStep ContactStep(IContactField field, ref BodyMotionScratch scratch) => new(
        body: this,
        field: field,
        memo: ref m_supportMemo,
        orientation: scratch.Orientation,
        up: scratch.Up,
        volumes: ScaledColliderVolumes(),
        volumesRevision: BroadphaseRadiusComputations
    );
    // One body's swept contact solve, bound to its pose and volumes: the ordinary step and every step-up move run
    // through it, so an entity-aware field resolves each of them against the other bodies too. Its support distance is
    // asked through the step's memo.
    private readonly ref struct BodyContactStep : IFixedContactStep {
        private readonly IContactField m_field;
        private readonly WorldBody m_body;
        private readonly FixedQuaternion m_orientation;
        private readonly FixedVector3 m_axis;
        private readonly ReadOnlySpan<FixedBodyColliderVolume> m_volumes;
        private readonly long m_volumesRevision;
        private readonly ref BodySupportMemo m_memo;

        public BodyContactStep(IContactField field, WorldBody body, FixedQuaternion orientation, FixedVector3 up,
            ReadOnlySpan<FixedBodyColliderVolume> volumes, long volumesRevision, ref BodySupportMemo memo) {
            m_field = field;
            m_body = body;
            m_orientation = orientation;
            m_axis = up;
            m_volumes = volumes;
            m_volumesRevision = volumesRevision;
            m_memo = ref memo;
        }

        public bool TrySupportDistance(in FixedVector3 start, FixedQ4816 reach, out FixedQ4816 descent) =>
            m_memo.Query(descent: out descent, field: m_field, orientation: in m_orientation, position: in start, reach: reach,
                scratch: m_body.ContactScratch, up: in m_axis, volumes: m_volumes, volumesRevision: m_volumesRevision);
        public bool TryAxisGround(in FixedVector3 start, FixedQ4816 reach, out FixedAxisGround ground) =>
            FixedStepUp.TryAxisGround(field: m_field, ground: out ground, reach: reach, scratch: m_body.ContactScratch, start: in start, up: in m_axis);
        public ContactResolution Sweep(in FixedVector3 previousPosition, ref FixedVector3 position, ref FixedVector3 velocity) =>
            m_body.SweepContact(field: m_field, orientation: in m_orientation, position: ref position,
                previousPosition: in previousPosition, up: in m_axis, velocity: ref velocity, volumes: m_volumes);
        public ContactResolution SweepSupport(in FixedVector3 previousPosition, in FixedVector3 responseOrigin, ref FixedVector3 position, ref FixedVector3 velocity) =>
            ((m_field is IEntityContactField entityField)
                ? entityField.ResolveEntitySupportSweep(body: m_body, orientation: in m_orientation,
                    position: ref position, previousPosition: in previousPosition, responseOrigin: in responseOrigin, scratch: m_body.ContactScratch,
                    up: in m_axis, velocity: ref velocity, volumes: m_volumes)
                : Sweep(position: ref position, previousPosition: in previousPosition, velocity: ref velocity));
    }

    // The one dispatch every sweep that moves this body goes through: the body hands itself to an entity-aware field,
    // so what a neighbour answers is admitted against this body's own budget and no caller names a body by index
    // (WorldPopulation.AdmitAdjacencyResponse). A probe that moves no body calls the field directly and names none.
    // It is also the one place a kit's motion plane (WorldMotionPlane) holds: the move is set into the plane before it
    // meets the field and what the field leaves is set into it again, so every mover is held alike.
    private ContactResolution SweepContact(IContactField field, in FixedVector3 previousPosition, ref FixedVector3 position,
        ref FixedVector3 velocity, in FixedQuaternion orientation, ReadOnlySpan<FixedBodyColliderVolume> volumes, in FixedVector3 up) {
        var plane = m_tuning.Plane;

        plane?.Hold(position: ref position, velocity: ref velocity);

        var scratch = ContactScratch;
        var resolution = ((field is IEntityContactField entityField)
            ? entityField.ResolveEntitySweep(body: this, orientation: in orientation, position: ref position,
                previousPosition: in previousPosition, scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes)
            : field.ResolveSweep(orientation: in orientation, position: ref position, previousPosition: in previousPosition,
                scratch: scratch, up: in up, velocity: ref velocity, volumes: volumes));

        plane?.Hold(position: ref position, velocity: ref velocity);

        return resolution;
    }

    // A walking body's velocity in world space: its planar velocity, tangent to the body's own up, plus its vertical
    // velocity along that up and its ballistic tangent, the frame it integrates in (IntegratePlanarAndVerticalVelocity).
    // Every write that moves the velocity in world space composes it here and splits it back with SplitVelocity, so
    // none splits it against world Y, which differs from the body's up wherever the field or the surface tilts it.
    private FixedVector3 ComposedVelocity() => ((Motion.PlanarVelocity + (PoseSection.Up * Motion.VerticalVelocity)) + Motion.BallisticTangent);
    // Splits a world-space velocity into the planar and vertical channels against the body's own up, handing the
    // ballistic tangent to the planar channel. A vertical velocity that changes starts its rate remainder afresh only
    // when the caller says so; the paths that never reset it keep their remainder as before.
    private void SplitVelocity(FixedVector3 velocity, bool resetVerticalRemainder) {
        var vertical = FixedVector3.Dot(
            left: velocity,
            right: PoseSection.Up
        );

        MotionEdit.PlanarVelocity = velocity.RejectFrom(unitAxis: PoseSection.Up);
        ClearBallisticTangent();

        if (Motion.VerticalVelocity != vertical) {
            MotionEdit.VerticalVelocity = vertical;

            if (resetVerticalRemainder) {
                MotionEdit.VerticalVelocityAccumulator.Reset();
            }
        }
    }
}
