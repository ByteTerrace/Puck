using Puck.Maths;

namespace Puck.World;

/// <summary>
/// Converts an authored duration in seconds to a whole count of SIMULATION ticks — the unit <c>WorldServer</c>'s own
/// tick counter (<c>NextInputTick</c>) advances in, one per <c>WorldServer.Step</c> call. Distinct from
/// <see cref="FixedTickConversion"/>'s engine tick (50400/s, fixed), which <c>Puck.World.Server.WorldBody</c>'s
/// per-body effect timers advance in.
/// <para>The simulation rate is an authored per-world field (<see cref="WorldSimulationDefaults"/>), so every method
/// here takes <c>ratePerSecond</c> as a parameter rather than caching one.</para>
/// <para>A world-rule countdown cell (a <c>setState</c>/<c>addState</c> effect's <c>valueSeconds</c>) compiles
/// through <see cref="FixedTickConversion.TryDurationEngineTicksExact"/> instead. This type serves
/// simulation-tick-scoped bookkeeping such as <c>population.reconnectGraceTicks</c> and the <c>$parked:</c> reserved
/// channel.</para>
/// </summary>
public static class WorldSimulationTickConversion {
    /// <summary>Converts an authored duration to a <see cref="CompiledTickDuration"/>, distinguishing an
    /// authored-disabled zero from the rate-0 case where no tick mapping exists at all
    /// (<see cref="DurationTicks(float, uint)"/> alone cannot signal that; it can only return a tick count, and 0
    /// is a legitimate count). At <paramref name="ratePerSecond"/> 0, a positive <paramref name="seconds"/> has no
    /// tick mapping (<see cref="CompiledTickDuration.Never"/>); a non-positive <paramref name="seconds"/> compiles
    /// to zero ticks at any rate, including 0. At a positive rate this defers entirely to
    /// <see cref="DurationTicks(float, uint)"/>.</summary>
    /// <param name="seconds">The authored duration.</param>
    /// <param name="ratePerSecond">The simulation rate (Hz) to convert against — a world's own
    /// <see cref="WorldDefinition.SimulationRateHz"/>.</param>
    public static CompiledTickDuration CompiledDuration(float seconds, uint ratePerSecond) {
        if (ratePerSecond == 0U) {
            return ((seconds > 0f)
                ? CompiledTickDuration.Never
                : CompiledTickDuration.FromTicks(ticks: 0)
            );
        }

        return CompiledTickDuration.FromTicks(ticks: checked((int)DurationTicks(
            ratePerSecond: ratePerSecond,
            seconds: seconds
        )));
    }
    /// <summary>Converts an authored duration to the smallest whole simulation-tick count no less than its decimal
    /// value — the engine's one round-up rule, <see cref="FixedTickConversion.DurationTicks(decimal, ulong)"/>, at the
    /// world's authored rate. The <c>float</c> field reaches the rule as a decimal of seven significant digits, which
    /// recovers every authored value of seven digits or fewer, never through its binary quantization, so <c>0.1</c> at
    /// 30 Hz is three ticks. Rounds up rather than refusing an inexact duration; a world-rule countdown authored via
    /// <c>valueSeconds</c> must use <see cref="FixedTickConversion.TryDurationEngineTicksExact"/> instead, which
    /// refuses.</summary>
    /// <param name="seconds">The authored duration, in seconds.</param>
    /// <param name="ratePerSecond">The simulation rate (Hz) to convert against — a world's own
    /// <see cref="WorldDefinition.SimulationRateHz"/>.</param>
    /// <returns><paramref name="seconds"/> in simulation ticks, rounded up; <c>0</c> when <paramref name="seconds"/>
    /// is zero or negative.</returns>
    /// <exception cref="OverflowException"><paramref name="seconds"/> is not finite or lies outside the decimal range,
    /// or the rounded tick count exceeds the 64-bit tick carrier.</exception>
    public static ulong DurationTicks(float seconds, uint ratePerSecond) => FixedTickConversion.DurationTicks(
        ratePerSecond: ratePerSecond,
        seconds: DecimalSpelling.Of(value: seconds)
    );
    /// <summary>The inverse of <see cref="DurationTicks(float, uint)"/> — the number of seconds a whole
    /// simulation-tick count spells, for round-tripping an authored value on save/read-back. Exact whenever
    /// <paramref name="ticks"/> is a multiple of <paramref name="ratePerSecond"/>; otherwise the nearest
    /// <c>float</c> to the true rational, which may reconvert through <see cref="DurationTicks(float, uint)"/> to a
    /// tick count one away from <paramref name="ticks"/>.
    /// <para>Refuses at rate 0 rather than dividing by zero — there is no tick-to-seconds mapping for a world whose
    /// simulation rate is 0, since every tick has already compiled through <see cref="CompiledTickDuration"/> by
    /// the time it reaches this codebase's request-time consumers.</para></summary>
    /// <param name="ticks">The tick count to convert.</param>
    /// <param name="ratePerSecond">The simulation rate (Hz) to convert against — a world's own
    /// <see cref="WorldDefinition.SimulationRateHz"/>.</param>
    /// <exception cref="InvalidOperationException"><paramref name="ratePerSecond"/> is 0.</exception>
    public static float SecondsFromTicks(int ticks, uint ratePerSecond) {
        if (ratePerSecond == 0U) {
            throw new InvalidOperationException(message: $"cannot convert {ticks} simulation ticks to seconds at simulation rate 0 — a resident, non-stepping world's durable stop has no tick-to-seconds mapping.");
        }

        return (ticks / ((float)ratePerSecond));
    }
}
