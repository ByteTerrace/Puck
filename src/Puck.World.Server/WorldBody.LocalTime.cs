using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldBody {

    internal FixedQ4816 LocalTimeRate => m_stateLane is { LocalTimeRateSlot: >= 0 } lane
        ? FixedQ4816.Max(FixedQ4816.Zero, StateCounter(lane.LocalTimeRateSlot))
        : FixedQ4816.One;

    // The engine-time span of the step the population admitted this body to (TryBeginOrdinaryAdvance): the world's
    // engine tick at its start and at its end. Deadlines the body keeps as engine ticks (the sleep floor's idle span)
    // are read against it. It is set before every admitted advance and read by that advance alone; a deferral or a
    // refused admission forgets it, so no checkpoint carries it and a restored body reads none until its next admission.
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_stepStartEngineTick;
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_stepEndEngineTick;
    [NotSection(NotSectionKind.Scratch)]
    private bool m_stepClockKnown;

    private void BeginStepClock(ulong startEngineTick, ulong engineTicks) {
        m_stepStartEngineTick = startEngineTick;
        m_stepEndEngineTick = (startEngineTick + engineTicks);
        m_stepClockKnown = (engineTicks != 0UL);
    }

    // Rigid bodies consume their time when admitted to the shared solver, including newly awakened bodies.
    internal ulong MotionStepTicks(ulong elapsed) {
        var local = LocalTicks(elapsed, consume: !IsRigid || Motion.CarriedBy >= 0);
        if ((local == 0) && (PoseSection.PreviousPosition != PoseSection.Position)) {
            PoseEdit.PreviousPosition = PoseSection.Position;
        }
        return local;
    }

    // A body's local ticks for an elapsed span of world engine ticks, carrying the fraction of a tick the span leaves.
    // The fraction is written only when it changes: at the normal rate (and at rest) it never does, so a body that runs
    // in world time writes no clock to convert its step.
    private ulong LocalTicks(ulong elapsed, bool consume = true) {
        var fraction = Clocks.LocalTimeFraction;
        var local = FixedTickConversion.LocalTicks(elapsed, LocalTimeRate, ref fraction);

        if (consume && (fraction != Clocks.LocalTimeFraction)) { ClocksEdit.LocalTimeFraction = fraction; }
        return local;
    }

    // The local ticks a span of world engine ticks holds at a rate, from a whole tick: what a deadline's span reads.
    private static ulong SpanLocalTicks(ulong elapsed, FixedQ4816 rate) {
        var fraction = (ushort)0;

        return FixedTickConversion.LocalTicks(elapsed, rate, ref fraction);
    }
}
