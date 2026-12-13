using Puck.Maths;
using Puck.Physics.Motion;
using Puck.Physics.Navigation;

namespace Puck.World.Server;

public sealed partial class WorldBody {
    // Tick-local binding, rebuilt before Advance; no domain object or diagnostic counter belongs in a checkpoint.
    [NotSection(NotSectionKind.Configuration)]
    private NavigationRuntime.Domain? m_flockMovementDomain;

    [NotSection(NotSectionKind.Scratch)]
    internal bool FlockMotionChecked { get; private set; }
    [NotSection(NotSectionKind.Scratch)]
    internal bool FlockMotionRefused { get; private set; }

    internal void SetFlockMovementDomain(NavigationRuntime.Domain? domain) {
        m_flockMovementDomain = domain;
        FlockMotionChecked = false;
        FlockMotionRefused = false;
    }

    private void ConstrainFlockLocomotion(ref BodyMotionScratch scratch) {
        if (
            (m_flockMovementDomain is not { } domain) ||
            (scratch.NextPosition == PoseSection.Position)
        ) { return; }
        FlockMotionChecked = true;
        if (domain.AdmitsLocomotion(
            from: PoseSection.Position,
            scratch: ContactScratch,
            to: scratch.NextPosition
        )) { return; }
        FlockMotionRefused = true;
        scratch.NextPosition = PoseSection.Position;
        MotionEdit.PositionAccumulator.Reset();
        ResetTranslationMomentum();
    }
    private void ProduceFlockIntent(ref BodyMotionScratch scratch) {
        var desired = scratch.ProducerSensors.FlockDesired;
        FixedVector3 facing;
        FixedVector3 right;
        FixedVector3 up;

        if (m_usesLocalTargetVelocity) {
            facing = (m_tuning.MoveFrame.SubmitsWorldAxes()
                ? -FixedVector3.UnitZ
                : PoseSection.Orientation.Rotate(vector: -FixedVector3.UnitZ)
            );
            right = (m_tuning.MoveFrame.SubmitsWorldAxes()
                ? FixedVector3.UnitX
                : PoseSection.Orientation.Rotate(vector: FixedVector3.UnitX)
            );
            up = (m_tuning.MoveFrame.SubmitsWorldAxes()
                ? FixedVector3.UnitY
                : PoseSection.Orientation.Rotate(vector: FixedVector3.UnitY)
            );
        } else {
            // The same transported translation basis ResolveYawAttitudeAndPlanarFrame consumes. A producer's
            // preference is in world axes; a World-frame kit on a wall still consumes its transported tangent axes.
            var basis = (m_tuning.MoveFrame.SubmitsWorldAxes()
                ? Clocks.Frame
                : PoseSection.Orientation
            );

            facing = basis.Rotate(vector: -FixedVector3.UnitZ);
            right = basis.Rotate(vector: FixedVector3.UnitX);
            up = PoseSection.Up;
        }
        scratch.Intent = m_roleOrdinals.Intent(
            moveAdvance: FixedVector3.Dot(
                left: desired,
                right: facing
            ),
            moveStrafe: FixedVector3.Dot(
                left: desired,
                right: right
            ),
            moveUp: FixedVector3.Dot(
                left: desired,
                right: up
            )
        );
    }
}
