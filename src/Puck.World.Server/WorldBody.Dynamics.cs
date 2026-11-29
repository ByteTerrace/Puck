using Puck.Maths;
using Puck.Physics.Motion;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    private SecondOrderDynamics m_followerSource;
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
        if (m_planarFollower.Position != m_planarVelocity) {
            m_planarFollower = m_planarFollower.WithPosition(position: m_planarVelocity);
        }

        // The FIRST step after a reset seeds m_planarPreviousTarget rather than differencing it against the zeroed
        // default — otherwise a teleport under a held stick manufactures a target-velocity impulse the reset never
        // intended (r ≠ 0 would react to it as if the target had actually swept from the origin in one tick).
        var targetVelocity = (m_planarFollowerSeeded
            ? ((target - m_planarPreviousTarget) * StepRateHz(step: in step))
            : FixedVector3.Zero
        );

        m_planarFollowerSeeded = true;
        m_planarFollower = step.Step(
            state: m_planarFollower,
            target: target,
            targetVelocity: targetVelocity
        );
        m_planarPreviousTarget = target;

        m_planarVelocity = m_planarFollower.Position.ClampLength(maximum: ceiling);

        return m_planarVelocity;
    }
    // The medium's vertical lane counterpart to StepPlanarFollower, under the SAME compiled propagator — clamped to
    // the medium's own terminal speeds rather than a target-magnitude ceiling (the vertical target is already signed
    // and asymmetric, unlike the planar target's isotropic disc).
    private FixedQ4816 StepVerticalFollower(in SecondOrderStep step, FixedQ4816 target, FixedQ4816 minimum, FixedQ4816 maximum) {
        if (m_verticalFollower.Position != m_verticalVelocity) {
            m_verticalFollower = m_verticalFollower.WithPosition(position: m_verticalVelocity);
        }

        var targetVelocity = (m_verticalFollowerSeeded
            ? ((target - m_verticalPreviousTarget) * StepRateHz(step: in step))
            : FixedQ4816.Zero
        );

        m_verticalFollowerSeeded = true;
        m_verticalFollower = step.Step(
            state: m_verticalFollower,
            target: target,
            targetVelocity: targetVelocity
        );
        m_verticalPreviousTarget = target;

        m_verticalVelocity = FixedQ4816.Clamp(
            value: m_verticalFollower.Position,
            minimum: minimum,
            maximum: maximum
        );

        return m_verticalVelocity;
    }
}
