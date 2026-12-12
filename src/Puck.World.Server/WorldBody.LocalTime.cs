using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldBody {

    internal FixedQ4816 LocalTimeRate => m_stateLane is { LocalTimeRateSlot: >= 0 } lane
        ? FixedQ4816.Max(FixedQ4816.Zero, StateCounter(lane.LocalTimeRateSlot))
        : FixedQ4816.One;

    // Rigid bodies consume their time when admitted to the shared solver, including newly awakened bodies.
    internal ulong MotionStepTicks(ulong elapsed) {
        var local = LocalTicks(elapsed, consume: !IsRigid || Motion.CarriedBy >= 0);
        if (local == 0) {
            PoseEdit.PreviousPosition = PoseSection.Position;
        }
        return local;
    }

    private ulong LocalTicks(ulong elapsed, bool consume = true) {
        if (consume) { return FixedTickConversion.LocalTicks(elapsed, LocalTimeRate, ref ClocksEdit.LocalTimeFraction); }
        var fraction = Clocks.LocalTimeFraction;
        return FixedTickConversion.LocalTicks(elapsed, LocalTimeRate, ref fraction);
    }
}
