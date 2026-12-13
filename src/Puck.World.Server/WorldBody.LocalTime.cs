using Puck.Maths;

namespace Puck.World.Server;

public sealed partial class WorldBody {

    internal FixedQ4816 LocalTimeRate => m_stateLane is { LocalTimeRateSlot: >= 0 } lane
        ? FixedQ4816.Max(FixedQ4816.Zero, StateCounter(lane.LocalTimeRateSlot))
        : FixedQ4816.One;

    // The engine-time span of the step the population admitted this body to (TryBeginOrdinaryAdvance): the world's
    // engine tick at its start and at its end. Deadlines the body keeps as engine ticks (the sleep floor's idle span,
    // the action timers' span) are read against it. It is set before every admitted advance and read by that advance
    // alone, save that the action timers are read at its end once the step has settled, until the next admission; a
    // deferral or a refused admission forgets it, so no checkpoint carries it and a restored body reads none until its
    // next admission.
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_stepStartEngineTick;
    [NotSection(NotSectionKind.Scratch)]
    private ulong m_stepEndEngineTick;
    [NotSection(NotSectionKind.Scratch)]
    private bool m_stepClockKnown;
    // Whether the admitted step has settled (SettleStep): the action timers are read at the step clock's start until it
    // has, and at its end after.
    [NotSection(NotSectionKind.Scratch)]
    private bool m_stepSettled;

    private void BeginStepClock(ulong startEngineTick, ulong engineTicks) {
        m_stepStartEngineTick = startEngineTick;
        m_stepEndEngineTick = (startEngineTick + engineTicks);
        m_stepClockKnown = (engineTicks != 0UL);
        m_stepSettled = false;
    }
    /// <summary>Forgets the step clock, as a restore that writes this body's sections in place must: the clock read
    /// the body as it stood before, and a restored body reads none until its next admission
    /// (<see cref="TryBeginOrdinaryAdvance"/>).</summary>
    internal void ForgetStepClock() {
        m_stepClockKnown = false;
        m_stepSettled = false;
    }

    // Rigid bodies consume their time when admitted to the shared solver, including newly awakened bodies.
    internal ulong MotionStepTicks(ulong elapsed) {
        var local = LocalTicks(elapsed, consume: !IsRigid || Motion.CarriedBy >= 0);

        // A running timer span reads this step at the rate the step converts at.
        if (Action.TimerSincePlusOne != 0UL) { RerateTimers(rate: LocalTimeRate); }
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

    // THE ACTION TIMERS (BodyActionSection's remarks). A timed press is never counted down: its local ticks left are
    // its base less what the timer span has read since it began. The span begins at the end of the first accepted step
    // that counts a press, with the fraction of a tick that step's conversion left (LocalTicks), so from then on it
    // reads exactly the local ticks the body's own conversion yields, tick by tick; it takes each new local time rate
    // at the start of the step that converts at it (MotionStepTicks). The time a press holds counts only over the
    // body's accepted steps, as it did when it was counted down, so every step the body does not take stops the span
    // where that step began: a refused admission or sweep, a deferral, a step the body cannot take (asleep, carried,
    // rigid), and a fall asleep, at its step's end. A body whose presses stand writes nothing.

    // Whether a timed press is live on any channel.
    private bool HoldsTimedPress => (((ReadOnlySpan<ulong>)Action.TimerBaseTicks).IndexOfAnyExcept(value: 0UL) >= 0);
    // The local ticks the timer span has read by an engine tick: the body's local ticks over the engine ticks since the
    // span began, at its rate and from its fraction; zero while no span runs.
    private ulong TimerSpanTicks(ulong atEngineTick) {
        var sincePlusOne = Action.TimerSincePlusOne;

        if (sincePlusOne == 0UL) { return 0UL; }
        var fraction = Action.TimerFraction;

        return FixedTickConversion.LocalTicks(atEngineTick.SubtractSaturating(right: (sincePlusOne - 1UL)), Action.TimerRate, ref fraction);
    }
    // The local ticks the timer span has read where the timers are read now: the step clock's start while an admitted
    // step runs, its end once the step has settled. A body with no step clock (restored, and not admitted since) reads
    // its span as just begun.
    private ulong TimerSpanTicksNow() => (m_stepClockKnown
        ? TimerSpanTicks(atEngineTick: (m_stepSettled ? m_stepEndEngineTick : m_stepStartEngineTick))
        : 0UL);
    // The local ticks left on one channel's timed press, read now; zero for a channel no timed press holds.
    private ulong TimerTicksLeft(int ordinal) => Action.TimerBaseTicks[ordinal].SubtractSaturating(right: TimerSpanTicksNow());
    // Sets one channel's timed press to the local ticks left it holds from now: its base is those ticks plus what the
    // span has read, so the span reads them down from here. With no step clock a running span first stops where it
    // reads, so the press holds what it was set to.
    private void SetTimerTicksLeft(int ordinal, ulong ticks) {
        if (!m_stepClockKnown) { FreezeTimers(spent: 0UL); }
        var baseTicks = ((ticks == 0UL) ? 0UL : (ticks + TimerSpanTicksNow()));

        if (Action.TimerBaseTicks[ordinal] != baseTicks) { ActionEdit.TimerBaseTicks[ordinal] = baseTicks; }
    }
    // Takes spent local ticks off every live press; a press with none left ends.
    private void SpendTimers(ulong spent) {
        if (spent == 0UL) { return; }
        for (var lane = 0; (lane < ActionLaneCount); lane++) {
            var baseTicks = Action.TimerBaseTicks[lane];

            if (baseTicks != 0UL) { ActionEdit.TimerBaseTicks[lane] = baseTicks.SubtractSaturating(right: spent); }
        }
    }
    // Ends the timer span, written only when one is held.
    private void ForgetTimerSpan() {
        if ((Action.TimerSincePlusOne != 0UL) || (Action.TimerRate != FixedQ4816.Zero) || (Action.TimerFraction != 0)) {
            ActionEdit.TimerSincePlusOne = 0UL;
            ActionEdit.TimerRate = FixedQ4816.Zero;
            ActionEdit.TimerFraction = 0;
        }
    }
    // Stops a running timer span where it has read spent local ticks: each press keeps the ticks it has left there as
    // its base, and no time counts against it until an accepted step begins a span again.
    private void FreezeTimers(ulong spent) {
        if (Action.TimerSincePlusOne == 0UL) { return; }
        SpendTimers(spent: spent);
        ForgetTimerSpan();
    }
    // Stops a running timer span at the admitted step's start: the body takes no step that counts the presses (a
    // refusal, a deferral, a step it cannot take). With no step clock the span stops where it reads.
    private void FreezeTimersAtStepStart() {
        if (Action.TimerSincePlusOne == 0UL) { return; }
        FreezeTimers(spent: (m_stepClockKnown ? TimerSpanTicks(atEngineTick: m_stepStartEngineTick) : 0UL));
    }
    // Moves a running timer span to the rate the admitted step converts at: what the old rate read up to the step's
    // start is taken off the presses, and the span begins again there, from the fraction that reading leaves, which is
    // the fraction the body's own conversion carries into the step.
    private void RerateTimers(FixedQ4816 rate) {
        var sincePlusOne = Action.TimerSincePlusOne;

        if ((sincePlusOne == 0UL) || (Action.TimerRate == rate) || !m_stepClockKnown) { return; }
        var fraction = Action.TimerFraction;
        var spent = FixedTickConversion.LocalTicks(m_stepStartEngineTick.SubtractSaturating(right: (sincePlusOne - 1UL)), Action.TimerRate, ref fraction);

        SpendTimers(spent: spent);
        ActionEdit.TimerSincePlusOne = (m_stepStartEngineTick + 1UL);
        ActionEdit.TimerRate = rate;
        ActionEdit.TimerFraction = fraction;
    }
    // Settles the timed presses over an accepted step of stepTicks local ticks. Under a running span a press that ran
    // out by the step's end ends, and one still running writes nothing. With none running the presses count the step
    // down as it was converted, and a span begins at its end, at the rate the body runs at and from the fraction the
    // conversion left. With no step clock (a step the population did not admit through TryBeginOrdinaryAdvance) the
    // presses are counted down, as they were before they were deadlines, and a running span stops where it reads.
    private void SettleTimers(ulong stepTicks) {
        m_stepSettled = true;
        if (!HoldsTimedPress) {
            ForgetTimerSpan();
            return;
        }
        if (Action.TimerSincePlusOne != 0UL) {
            if (m_stepClockKnown) {
                var spent = TimerSpanTicks(atEngineTick: m_stepEndEngineTick);

                for (var lane = 0; (lane < ActionLaneCount); lane++) {
                    var baseTicks = Action.TimerBaseTicks[lane];

                    if ((baseTicks != 0UL) && (baseTicks <= spent)) { ActionEdit.TimerBaseTicks[lane] = 0UL; }
                }
                if (!HoldsTimedPress) { ForgetTimerSpan(); }
                return;
            }
            FreezeTimers(spent: 0UL);
        }

        var counting = false;

        for (var lane = 0; (lane < ActionLaneCount); lane++) {
            var baseTicks = Action.TimerBaseTicks[lane];
            var remaining = baseTicks.SubtractSaturating(right: stepTicks);

            if (baseTicks != remaining) { ActionEdit.TimerBaseTicks[lane] = remaining; }
            counting |= (remaining != 0UL);
        }
        if (counting && m_stepClockKnown) {
            ActionEdit.TimerSincePlusOne = (m_stepEndEngineTick + 1UL);
            ActionEdit.TimerRate = LocalTimeRate;
            ActionEdit.TimerFraction = Clocks.LocalTimeFraction;
        }
    }
    // Each channel's timed press's local ticks left, read now, in a fresh array: what a crossing carries, a duration
    // rather than the span's deadline, so the destination counts it on its own clock.
    private ulong[] AllTimerTicksLeft() {
        ReadOnlySpan<ulong> bases = Action.TimerBaseTicks;
        var left = Take<ulong>(length: bases.Length);
        var spent = TimerSpanTicksNow();

        for (var ordinal = 0; (ordinal < bases.Length); ordinal++) { left[ordinal] = bases[ordinal].SubtractSaturating(right: spent); }
        return left;
    }
}
