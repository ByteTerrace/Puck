using Puck.Maths;
using Puck.Physics;

namespace Puck.World.Server;

public sealed partial class WorldBody {

    // The one live writer of either side of a carry on this body. Each side is a body fact (Carrying, Carried) the rule
    // host's fact scan reads, and that scan passes over a sleeping body whose facts are not marked changed, so a change
    // marks them. A section or transfer restore writes the fields raw: it restores the image whole, and the population
    // re-derives every body's facts after it.
    private void SetCarrying(int index) => SetCarryParty(index: index, side: ref MotionEdit.Carrying);
    private void SetCarriedBy(int index) => SetCarryParty(index: index, side: ref MotionEdit.CarriedBy);
    private void SetCarryParty(ref int side, int index) {
        if (side != index) {
            side = index;
            NotifyPopulationFactChanged();
        }
    }

    /// <summary>Gets the population index of the rigid body this body is currently carrying, or
    /// <see langword="null"/> when it is carrying nothing.</summary>
    public int? Carrying => ((Motion.Carrying >= 0)
        ? Motion.Carrying
        : null
    );

    /// <summary>Gets whether the currently compiled kit still owns the carry facet an active relationship needs.</summary>
    internal bool HasCarryFacet => (m_carry is not null);

    /// <summary>Gets the population index of the body currently carrying this one, or <see langword="null"/> when
    /// this body is not carried. A carried body's own <see cref="Advance"/> call is a no-op — its pose and rigid
    /// velocity are DERIVED from the carrier every tick by <see cref="FollowCarrier"/> instead, called from
    /// <see cref="WorldPopulation"/> after movement and correction passes complete.</summary>
    public int? CarriedBy => ((Motion.CarriedBy >= 0)
        ? Motion.CarriedBy
        : null
    );

    /// <summary>Attempts to begin carrying <paramref name="target"/> (<see cref="CanBeginCarry"/>), and on success
    /// zeroes <paramref name="target"/>'s rigid velocity (its own integration or step is suspended —
    /// <see cref="FollowCarrier"/> takes over every tick), ends any strike it held and wakes it from rest.</summary>
    /// <param name="target">The candidate body to pick up.</param>
    /// <param name="targetIndex">The candidate's population index.</param>
    /// <param name="selfIndex">This body's own population index — refuses carrying itself.</param>
    /// <param name="reason">The refusal, by name, on failure; empty on success.</param>
    internal bool TryBeginCarry(WorldBody target, int targetIndex, int selfIndex, out string reason) {
        if (!CanBeginCarry(reason: out reason, selfIndex: selfIndex, target: target, targetIndex: targetIndex)) { return false; }

        SetCarrying(index: targetIndex);
        // A sleeping target wakes, so the step its release hands it a velocity for is not slept through.
        target.WakeUp();
        target.SetCarriedBy(index: selfIndex);
        target.MotionEdit.RigidVelocity = FixedVector3.Zero;
        target.MotionEdit.RigidAngularVelocity = FixedVector3.Zero;
        target.MotionEdit.RigidResting = false;
        target.ClocksEdit.RigidRestingHoldTicks = 0UL;
        // A carried body takes no step, so a strike it held would hang in the air with its clock stopped: the carry ends it.
        target.MotionEdit.Strike = target.Motion.Strike.Ended();
        return true;
    }
    /// <summary>Gets what this body weighs held by a carrier, at its live <see cref="Scale"/>: a rigid body's
    /// <see cref="RigidMass"/>, and a locomotion body's kit's inertial mass (<see cref="FixedWorldKit.InertialMass"/>)
    /// scaled by <c>Scale³</c>, the law <see cref="ScaleRigid"/> derives a rigid mass under. Zero for a locomotion kit
    /// authoring none.</summary>
    public FixedQ4816 CarriedMass => (IsRigid
        ? RigidMass
        : SaturatingNonnegativeProduct(left: m_inertialMass, right: SaturatingNonnegativeProduct(left: SaturatingNonnegativeProduct(left: PoseSection.Scale, right: PoseSection.Scale), right: PoseSection.Scale)));
    /// <summary>Returns whether this body could begin carrying <paramref name="target"/>, changing nothing: this body's
    /// kit must author a carry facet, <paramref name="target"/> must have a collider, neither body may already be a party
    /// to another carry relationship, <paramref name="target"/> must sit within the carrier's own live-scaled reach, and
    /// <paramref name="target"/>'s <see cref="CarriedMass"/> must not exceed the carrier's own live-scaled carry ceiling
    /// (<see cref="FixedWorldCarry.MaxCarryMass"/> × this body's Scale³, the same mass law <see cref="ScaleRigid"/>
    /// derives against).</summary>
    /// <param name="target">The candidate body to pick up.</param>
    /// <param name="targetIndex">The candidate's population index.</param>
    /// <param name="selfIndex">This body's own population index — refuses carrying itself.</param>
    /// <param name="reason">The refusal, by name, on failure; empty on success.</param>
    /// <returns><see langword="true"/> when the carry may begin.</returns>
    internal bool CanBeginCarry(WorldBody target, int targetIndex, int selfIndex, out string reason) {
        if (m_carry is not { } carry) {
            reason = "its kit carries no carry facet";
            return false;
        }
        if (target.m_collider is null) {
            reason = $"body:{targetIndex} has no collider to carry";
            return false;
        }
        if (targetIndex == selfIndex) {
            reason = "cannot carry itself";
            return false;
        }
        if (Motion.Carrying >= 0) {
            reason = $"already carrying body:{Motion.Carrying}";
            return false;
        }
        if (Motion.CarriedBy >= 0) {
            reason = $"body:{selfIndex} is already carried by body:{Motion.CarriedBy}";
            return false;
        }
        if (target.Motion.CarriedBy >= 0) {
            reason = $"already carried by body:{target.Motion.CarriedBy}";
            return false;
        }
        if (target.Motion.Carrying >= 0) {
            reason = $"body:{targetIndex} is already carrying body:{target.Motion.Carrying}";
            return false;
        }

        var scaleSquared = SaturatingNonnegativeProduct(
            left: PoseSection.Scale,
            right: PoseSection.Scale
        );
        var scaleCubed = SaturatingNonnegativeProduct(
            left: scaleSquared,
            right: PoseSection.Scale
        );
        var reach = SaturatingNonnegativeProduct(
            left: carry.MaxReach,
            right: MotionFactor(m_tuning.Factors.Reach)
        );
        var distance = (target.PoseSection.Position - PoseSection.Position).Length;

        if (distance > reach) {
            reason = $"body:{targetIndex} is out of reach ({((double)distance):0.###} > {((double)reach):0.###})";
            return false;
        }

        var ceiling = SaturatingNonnegativeProduct(
            left: carry.MaxCarryMass,
            right: scaleCubed
        );
        var targetMass = target.CarriedMass;

        if (targetMass > ceiling) {
            reason = $"body:{targetIndex}'s mass {((double)targetMass):0.###} exceeds this body's carry ceiling {((double)ceiling):0.###}";
            return false;
        }

        reason = "";
        return true;
    }

    /// <summary>Gets whether this body's own collider, at its CURRENT pose, overlaps the static contact field — a
    /// zero-displacement probe sweep (previous position equal to current) that still reports a correction exactly
    /// when the pose is already embedded, or proves neither (an embedded pose the field measures no way out of). Used to
    /// refuse a carry release whose left-behind pose would penetrate a wall — see <c>WorldPopulation.TryEndCarry</c>. A
    /// rigid body at rest reads clear: its contacts settle in the rest band past the skin
    /// (<see cref="WorldPopulation.RigidRestBand"/>), where the probe pushes nothing.
    /// <see langword="false"/> for a body with no collider or contact field, since there is nothing there to embed
    /// in.</summary>
    public bool IsPenetratingStaticGeometry() {
        if (
            (m_contactField is not { } field) ||
            (m_collider is not { } collider)
        ) {
            return false;
        }

        var volumes = StaticContactVolumes();
        var probePosition = PoseSection.Position;
        var probeVelocity = FixedVector3.Zero;

        var resolution = field.ResolveSweep(
            orientation: in PoseSection.Orientation,
            position: ref probePosition,
            previousPosition: in PoseSection.Position,
            scratch: ContactScratch,
            up: FixedVector3.UnitY,
            velocity: ref probeVelocity,
            volumes: volumes
        );

        return ((probePosition != PoseSection.Position) || resolution.Unproved);
    }

    /// <summary>Ends this body's active carry, handing <paramref name="target"/> back to its own motion with this
    /// body's own current world velocity (<see cref="ApproximateWorldVelocity"/>) plus <paramref name="launch"/> turned
    /// by this body's facing (<see cref="LaunchVelocity"/>): a released body leaves with the carrier's motion rather
    /// than snapping to rest, and a thrown one with the throw. A rigid target takes the sum as its rigid velocity; a
    /// kinematic one takes it split along its up into its vertical and planar velocity, the launch's planar part riding
    /// as an overlay for <paramref name="launchTicks"/> when that is positive. A no-op (never a refusal) when this body
    /// carries nothing; there is nothing a retry could change about "already released".</summary>
    /// <param name="target">The carried body — the caller resolves it from <see cref="Carrying"/>.</param>
    /// <param name="launch">The launch velocity in this body's frame, in metres a second; zero for a plain release.</param>
    /// <param name="launchTicks">How long a kinematic target's planar launch rides, in engine ticks.</param>
    /// <param name="thrower">This body's identity, the thrower of a rigid target the release sends past its flight
    /// speed.</param>
    internal void EndCarry(WorldBody target, WorldStrikeOwner thrower, FixedVector3 launch = default, ulong launchTicks = 0UL) {
        if (Motion.Carrying < 0) {
            return;
        }

        var carried = ApproximateWorldVelocity();
        var thrown = PoseSection.Orientation.Rotate(vector: launch);

        target.SetCarriedBy(index: -1);
        target.MotionEdit.RigidAngularVelocity = FixedVector3.Zero;
        SetCarrying(index: -1);
        // The released body moves on its own from here, with the velocity below, so it runs this step whatever it was.
        target.WakeUp();
        if (target.IsRigid) {
            target.MotionEdit.RigidVelocity = (carried + thrown);
            target.LaunchFlight(thrower: thrower);
            return;
        }

        target.MotionEdit.RigidVelocity = FixedVector3.Zero;
        if (launchTicks == 0UL) {
            target.SplitVelocity(resetVerticalRemainder: true, velocity: (carried + thrown));
        } else {
            var up = target.PoseSection.Up;
            var rise = (up * FixedVector3.Dot(left: thrown, right: up));

            target.SplitVelocity(resetVerticalRemainder: true, velocity: (carried + rise));
            target.MotionEdit.OverlayVelocity = (thrown - rise);
            target.ClocksEdit.OverlayRemainingTicks = launchTicks;
            target.MotionEdit.OverlayAccumulator.Reset();
        }
        if (target.Motion.VerticalVelocity > FixedQ4816.Zero) { target.MotionEdit.Grounded = false; }
    }
    /// <summary>Returns the velocity a carried rigid target would leave with on a release launched by
    /// <paramref name="launch"/>, so a release is judged against the world's rigid speed ceiling before it lands.</summary>
    /// <param name="launch">The launch velocity in this body's frame, in metres a second.</param>
    /// <returns>This body's world velocity plus the launch turned by its facing.</returns>
    internal FixedVector3 LaunchVelocity(FixedVector3 launch) => (ApproximateWorldVelocity() + PoseSection.Orientation.Rotate(vector: launch));
    /// <summary>Clears this body's own <see cref="Carrying"/> without touching any other body — the carrier-side
    /// half of an orphaned relationship's cleanup (its target went inactive, lost its rigid facet, or the mirror
    /// otherwise broke), applied by <see cref="WorldPopulation"/>'s per-tick sweep rather than
    /// <see cref="EndCarry"/>, which additionally hands the target a release velocity that presumes it is still a
    /// live body to hand one to.</summary>
    internal void ForceDropCarrying() => SetCarrying(index: -1);
    /// <summary>Clears this body's own <see cref="CarriedBy"/> and re-arms it for the rigid solver — the
    /// target-side half of an orphaned relationship's cleanup (its carrier went inactive or lost its carry facet).
    /// Velocity is left at whatever <see cref="FollowCarrier"/> last wrote (typically the carrier's own, zero if it
    /// never ran this tick) rather than forced to zero, so a body orphaned mid-swing keeps falling from where it
    /// was instead of snapping to rest.</summary>
    internal void ForceRelease() => SetCarriedBy(index: -1);
    /// <summary>Derives this carried body's pose and rigid velocity from <paramref name="carrier"/>'s own frame for
    /// current tick — called before body contacts and again after the rigid solve, so the solve sees the held pose
    /// and the body then follows a rigid carrier's final pose. The body-local carry point scales with the
    /// carrier on the same geometric terms as its collider and reach. TANGIBLE: the carrier's frame names a desired
    /// pose, never an unconditional one — this body's own collider is swept from its previous position to that
    /// desired one against static geometry, so it is BLOCKED at a wall rather than passing through it as the carrier
    /// keeps walking; whatever correction the sweep applied is handed straight back to the carrier
    /// (<see cref="ApplyDynamicContact"/>), so the carrier is stopped too, not just the object it is holding. A
    /// no-op when <paramref name="carrier"/>'s kit carries no carry facet (its own <see cref="RecompileKit"/> retuned
    /// away from one while this body stayed attached — the caller is still responsible for tearing down the
    /// relationship in that case). Pushing and being blocked by another BODY (rather than static geometry) is the
    /// caller's own separate pass — see <c>WorldPopulation.ResolveCarriedBodyPush</c> — since only the population
    /// can see every other body.</summary>
    /// <param name="carrier">The body carrying this one.</param>
    /// <param name="scratch">The caller's step scratch, which a refused sweep restores this body from.</param>
    internal void FollowCarrier(WorldBody carrier, StepScratch scratch) {
        if (carrier.m_carry is not { } carry) {
            return;
        }

        var previousPosition = PoseSection.Position;
        var desiredPosition = (carrier.PoseSection.Position + carrier.PoseSection.Orientation.Rotate(vector: (carry.Offset * carrier.PoseSection.Scale)));
        // A refused sweep is a full block for this body alone (WorldBody.SweepRefusal.cs): it stays as it was, and the
        // carrier is handed no correction, so a refusal never reaches it.
        CaptureMotion(scratch: scratch);

        m_sweepRefusal = ContactRefusal.None;
        PoseEdit.Orientation = carrier.PoseSection.Orientation;

        if (
            (m_contactField is { } field) &&
            (m_collider is { } collider)
        ) {
            var volumes = StaticContactVolumes();
            var sweptPosition = desiredPosition;
            var sweptVelocity = (desiredPosition - previousPosition);

            var resolution = ((field is IEntityContactField entityField)
                ? entityField.ResolveCarriedSweep(body: this, carrier: carrier,
                    previousPosition: in previousPosition, position: ref sweptPosition, velocity: ref sweptVelocity,
                    orientation: in PoseSection.Orientation, volumes: volumes, up: FixedVector3.UnitY, scratch: ContactScratch)
                : SweepContact(
                field: field,
                orientation: in PoseSection.Orientation,
                position: ref sweptPosition,
                previousPosition: in previousPosition,
                up: FixedVector3.UnitY,
                velocity: ref sweptVelocity,
                volumes: volumes
            ));

            if (resolution.Refusal != ContactRefusal.None) {
                NoteSweepRefusal(refusal: resolution.Refusal);
                RestoreMotion(scratch: scratch);

                return;
            }

            var blockCorrection = (sweptPosition - desiredPosition);

            desiredPosition = sweptPosition;

            // A carrier is corrected only by a proven contact: a sweep that held the body for want of proof is no
            // physical block, and hands the carrier nothing, the same as a refusal.
            if (
                (blockCorrection != FixedVector3.Zero) &&
                (field is not IEntityContactField) &&
                !resolution.Unproved
            ) {
                // The carried body's OWN position already took the full sweep correction above — it is never left
                // penetrating. What reaches the CARRIER is bounded to this body's own bounding radius: a legitimate
                // touch-and-block push is well under an object's own size, while a correction larger than the
                // object itself (a carried body posed — or otherwise placed — already embedded in geometry, so the
                // very first sweep reports a one-shot depenetration spanning most of the gap) would otherwise hand
                // the carrier a shove sized by that embedding depth rather than by contact, launching it.
                carrier.ApplyCarryBlock(correction: blockCorrection, ceiling: RigidBoundingRadius);
            }
        }

        PoseEdit.Position = desiredPosition;
        MotionEdit.RigidVelocity = carrier.ApproximateWorldVelocity();
        MotionEdit.RigidAngularVelocity = FixedVector3.Zero;
    }

    internal int EntityIndex => ((m_population is null) ? m_entityIndex : m_populationIndex);

    // The two doors through which one body's sweep moves another, its carrier: a carried body's block and a
    // neighbour's admitted response. A kit partition steps only its own bodies, so both refuse there.
    internal void ApplyCarryBlock(FixedVector3 correction, FixedQ4816 ceiling) {
        m_population?.ThrowIfPartitioned();
        if (m_sweepRefusedThisTick) { return; }
        if (ceiling > FixedQ4816.Zero) { correction = correction.ClampLength(maximum: ceiling); }
        if (IsRigid) { ApplyAdmittedContactResponse(position: (PoseSection.Position + correction), velocity: ApproximateWorldVelocity()); } else { ApplyDynamicContact(correction: correction); }
    }
    internal void ApplyAdmittedContactResponse(FixedVector3 position, FixedVector3 velocity) {
        m_population?.ThrowIfPartitioned();
        if ((position == PoseSection.Position) && (velocity == ApproximateWorldVelocity())) { return; }
        WakeUp();
        PoseEdit.Position = position;
        if (IsRigid) {
            MotionEdit.RigidVelocity = velocity;
            InvalidateRigidRest();
        } else { SplitVelocity(resetVerticalRemainder: true, velocity: velocity); }
    }
}
