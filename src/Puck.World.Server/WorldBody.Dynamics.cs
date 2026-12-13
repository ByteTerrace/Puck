using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    [NotSection(NotSectionKind.Configuration)]
    private SecondOrderDynamics m_followerSource;
    [NotSection(NotSectionKind.Derived)]
    private SecondOrderStep m_localFollower;

    private SecondOrderStep FollowerStep(in FixedMotionDynamics dynamics, ulong ticks) {
        if (ticks == dynamics.Planar.StepTicks) { return dynamics.Planar; }
        if (ticks != m_localFollower.StepTicks || dynamics.Source != m_followerSource) {
            m_followerSource = dynamics.Source;
            m_localFollower = dynamics.Source.Compile(ticks, dynamics.Planar.TicksPerSecond);
        }
        return m_localFollower;
    }

    private static FixedQ4816 StepRateHz(in SecondOrderStep step) =>
        new((long)(((UInt128)step.TicksPerSecond << FixedQ4816.FractionBitCount) / step.StepTicks));
    // Advances the planar dynamics follower by one step and writes m_planarVelocity from it, magnitude-clamped to
    // the resolved planar move speed (sprint included, never the CURRENT target's own magnitude — a released stick's
    // target is zero, and clamping to that would snap the coast-down to zero instead of letting it decay through the
    // follower's own release rate). A live overshoot (r > 0, ζ < 1) never exceeds what the kit's speed envelope
    // admits. The follower's own Position lane is left at its unclamped step result; the NEXT step's re-seed (above)
    // is what pulls it back to the clamped value, so the clamp never discards the follower's own physics, only what
    // reaches the body.
    private FixedVector3 StepPlanarFollower(in SecondOrderStep step, FixedVector3 target, FixedQ4816 ceiling) {
        if (Motion.PlanarFollower.Position != Motion.PlanarVelocity) {
            MotionEdit.PlanarFollower = Motion.PlanarFollower.WithPosition(position: Motion.PlanarVelocity);
        }

        // The FIRST step after a reset seeds m_planarPreviousTarget rather than differencing it against the zeroed
        // default — otherwise a teleport under a held stick manufactures a target-velocity impulse the reset never
        // intended (r ≠ 0 would react to it as if the target had actually swept from the origin in one tick).
        var targetVelocity = (Motion.PlanarFollowerSeeded
            ? ((target - Motion.PlanarFollowerPreviousTarget) * StepRateHz(step: in step))
            : FixedVector3.Zero
        );

        MotionEdit.PlanarFollowerSeeded = true;
        MotionEdit.PlanarFollower = step.Step(
            state: Motion.PlanarFollower,
            target: target,
            targetVelocity: targetVelocity
        );
        MotionEdit.PlanarFollowerPreviousTarget = target;

        MotionEdit.PlanarVelocity = Motion.PlanarFollower.Position.ClampLength(maximum: ceiling);

        return Motion.PlanarVelocity;
    }
    // The medium's vertical lane counterpart to StepPlanarFollower, under the SAME compiled propagator — clamped to
    // the medium's own terminal speeds rather than a target-magnitude ceiling (the vertical target is already signed
    // and asymmetric, unlike the planar target's isotropic disc).
    private FixedQ4816 StepVerticalFollower(in SecondOrderStep step, FixedQ4816 target, FixedQ4816 minimum, FixedQ4816 maximum) {
        if (Motion.VerticalFollower.Position != Motion.VerticalVelocity) {
            MotionEdit.VerticalFollower = Motion.VerticalFollower.WithPosition(position: Motion.VerticalVelocity);
        }

        var targetVelocity = (Motion.VerticalFollowerSeeded
            ? ((target - Motion.VerticalFollowerPreviousTarget) * StepRateHz(step: in step))
            : FixedQ4816.Zero
        );

        MotionEdit.VerticalFollowerSeeded = true;
        MotionEdit.VerticalFollower = step.Step(
            state: Motion.VerticalFollower,
            target: target,
            targetVelocity: targetVelocity
        );
        MotionEdit.VerticalFollowerPreviousTarget = target;

        MotionEdit.VerticalVelocity = FixedQ4816.Clamp(
            value: Motion.VerticalFollower.Position,
            minimum: minimum,
            maximum: maximum
        );

        return Motion.VerticalVelocity;
    }
}
