namespace Puck.Maths;

/// <summary>
/// The engine's deterministic time base and every conversion into and out of it: rate periods, authored and runtime
/// durations rounded up to whole ticks, and ticks back to seconds. Every project that counts time in engine ticks
/// reads it here, so the base has one definition.
/// </summary>
public static class FixedTickConversion {
    /// <summary>The number of engine ticks in one second (<c>50400 = 2⁵·3²·5²·7</c>). Its divisors include every
    /// common animation and display rate (24, 25, 30, 48, 50, 60, 72, 90, 120, 144, 240, 288 and 480 Hz, and animating
    /// on 2s, 3s and 4s), so a frame or update period at any of them is a whole number of ticks and never has to be
    /// mapped or repeated. Keeping the <c>5²</c> factor keeps the 25-based rates exact, which the larger highly
    /// composite counts that trade it for the unused prime 11 do not.</summary>
    public const ulong TicksPerSecond = 50400UL;

    /// <summary>Converts an elapsed world interval to whole local ticks at a fixed-point clock rate.</summary>
    /// <param name="elapsed">World ticks since the previous sample.</param>
    /// <param name="rate">Local ticks per world tick. A non-positive rate pauses the clock.</param>
    /// <param name="fraction">Unspent 1/65536 tick units, carried between samples.</param>
    /// <returns>The elapsed whole local ticks.</returns>
    public static ulong LocalTicks(ulong elapsed, FixedQ4816 rate, ref ushort fraction) {
        if (rate == FixedQ4816.One) { return elapsed; }
        if (rate <= FixedQ4816.Zero) { return 0; }

        var credit = (UInt128)elapsed * (ulong)rate.Value + fraction;
        fraction = unchecked((ushort)credit);
        return checked((ulong)(credit >> FixedQ4816.FractionBitCount));
    }

    /// <summary>Converts an authored duration to the smallest whole engine-tick count no less than its exact decimal
    /// value — <see cref="DurationTicks(decimal, ulong)"/> at <see cref="TicksPerSecond"/>.</summary>
    /// <param name="seconds">The authored duration, in seconds.</param>
    /// <returns><paramref name="seconds"/> in engine ticks, rounded up; <c>0</c> when <paramref name="seconds"/> is
    /// zero or negative.</returns>
    /// <exception cref="OverflowException">The rounded tick count exceeds <see cref="ulong.MaxValue"/>.</exception>
    public static ulong DurationEngineTicks(decimal seconds) => DurationTicks(
        ratePerSecond: TicksPerSecond,
        seconds: seconds
    );
    /// <summary>Converts a runtime fixed-point duration to the smallest whole engine-tick count no less than its exact
    /// value — <see cref="DurationTicks(FixedQ4816, ulong)"/> at <see cref="TicksPerSecond"/>.</summary>
    /// <param name="seconds">The duration to convert, a value that is already fixed-point simulation state.</param>
    /// <returns><paramref name="seconds"/> in engine ticks, rounded up; <c>0</c> when <paramref name="seconds"/> is
    /// zero or negative.</returns>
    public static ulong DurationEngineTicks(FixedQ4816 seconds) => DurationTicks(
        ratePerSecond: TicksPerSecond,
        seconds: seconds
    );
    /// <summary>Converts an authored duration to the smallest whole tick count no less than its exact decimal value at
    /// <paramref name="ratePerSecond"/> ticks per second: the rule every compile path that converts authored seconds
    /// shares, so a document's <c>0.1</c> at 30 Hz is three ticks on every clock and never the four its binary
    /// quantization would round up to.</summary>
    /// <param name="seconds">The authored duration, in seconds, exact as the decimal denotes it.</param>
    /// <param name="ratePerSecond">The ticks in one second; <c>0</c> converts every duration to zero ticks.</param>
    /// <returns><paramref name="seconds"/> in ticks, rounded up; <c>0</c> when <paramref name="seconds"/> is zero or
    /// negative.</returns>
    /// <exception cref="OverflowException">The rounded tick count exceeds <see cref="ulong.MaxValue"/>.</exception>
    public static ulong DurationTicks(decimal seconds, ulong ratePerSecond) {
        if (seconds <= 0m) {
            return 0UL;
        }

        var exact = Rational.FromDecimal(value: seconds);
        var ticks = (new Rational(
            Numerator: (exact.Numerator * ratePerSecond),
            Denominator: exact.Denominator
        )).Ceiling();

        if (ticks > ulong.MaxValue) {
            throw new OverflowException(message: "The rounded tick count exceeds the 64-bit tick carrier.");
        }

        return ((ulong)ticks);
    }
    /// <summary>Converts a runtime fixed-point duration to the smallest whole tick count no less than its exact value
    /// at <paramref name="ratePerSecond"/> ticks per second, so a positive duration always advances by at least one
    /// tick; a non-positive duration converts to zero. The same ceiling as <see cref="DurationTicks(decimal, ulong)"/>,
    /// applied to a value that is already fixed-point simulation state — an authored duration takes the decimal
    /// overload, so its ticks come from its exact decimal rather than from its binary quantization.
    /// <see cref="Int128"/> intermediate arithmetic keeps the product exact for every raw value and rate, so a
    /// duration that divides the rate evenly always round-trips to the same tick count.</summary>
    /// <param name="seconds">The duration to convert.</param>
    /// <param name="ratePerSecond">The ticks in one second; <c>0</c> converts every duration to zero ticks.</param>
    /// <returns><paramref name="seconds"/> in ticks, rounded up; <c>0</c> when <paramref name="seconds"/> is zero or
    /// negative.</returns>
    /// <exception cref="OverflowException">The rounded tick count exceeds <see cref="ulong.MaxValue"/>.</exception>
    public static ulong DurationTicks(FixedQ4816 seconds, ulong ratePerSecond) {
        if (seconds <= FixedQ4816.Zero) {
            return 0UL;
        }

        var scaled = (((Int128)seconds.Value) * ratePerSecond);

        return checked((ulong)scaled.CeilingDivide(divisor: ((Int128)(1L << FixedQ4816.FractionBitCount))));
    }
    /// <summary>Returns the whole number of engine ticks in one period of the given rate.</summary>
    /// <param name="ratePerSecond">A rate in hertz; it must divide <see cref="TicksPerSecond"/> exactly.</param>
    /// <returns>The exact period <c><see cref="TicksPerSecond"/> / <paramref name="ratePerSecond"/></c> in engine
    /// ticks.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ratePerSecond"/> is zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="ratePerSecond"/> does not divide <see cref="TicksPerSecond"/>
    /// exactly: a rate that did would be truncated to a slightly different period, forfeiting the strobe-free alignment
    /// the tick base exists for without any visible failure.</exception>
    public static ulong PerRate(uint ratePerSecond) {
        ArgumentOutOfRangeException.ThrowIfZero(value: ratePerSecond);

        if (!TryPerRate(period: out var period, ratePerSecond: ratePerSecond)) {
            throw new ArgumentException(
                message: $"The rate {ratePerSecond} Hz must divide {TicksPerSecond} engine ticks per second exactly; use a divisor of {TicksPerSecond}.",
                paramName: nameof(ratePerSecond)
            );
        }

        return period;
    }
    /// <summary>Returns the share of a remaining gap that an exponential approach with a half-life of
    /// <paramref name="halfLifeTicks"/> closes over one step <paramref name="stepTicks"/> wide,
    /// <c>1 − 2^(−stepTicks / halfLifeTicks)</c>, through <see cref="FixedQ4816.Exp2"/>. Closing this share of what
    /// remains each step halves the gap every half-life whatever the step width, so an approach authored in seconds
    /// reads the same at any simulation rate.</summary>
    /// <param name="stepTicks">The step width in engine ticks.</param>
    /// <param name="halfLifeTicks">The half-life in engine ticks; zero closes the whole gap.</param>
    /// <returns>The share in <c>[0, 1]</c>.</returns>
    public static FixedQ4816 HalfLifeShare(ulong stepTicks, ulong halfLifeTicks) => ((halfLifeTicks == 0UL)
        ? FixedQ4816.One
        : (FixedQ4816.One - FixedQ4816.Exp2(value: -(FixedQ4816.FromInteger(value: checked((long)stepTicks)) / FixedQ4816.FromInteger(value: checked((long)halfLifeTicks))))));
    /// <summary>Returns a per-second quantity's share of one step <paramref name="stepTicks"/> engine ticks wide,
    /// <c>perSecond · stepTicks / <see cref="TicksPerSecond"/></c>, rounded once to nearest with ties to even. The step
    /// may be any whole number of engine ticks, a divisor of a second or not. For a quantity integrated step after step,
    /// where the rounding would accumulate, integrate through a <see cref="FixedRateAccumulator"/> bound to
    /// <see cref="TicksPerSecond"/> instead: it carries what each step could not represent into the next.</summary>
    /// <param name="perSecond">The quantity per second.</param>
    /// <param name="stepTicks">The step width in engine ticks; zero answers zero.</param>
    /// <returns>The rounded share, wrapped to the carrier on overflow as its operators wrap.</returns>
    public static FixedQ4816 ShareOfStep(FixedQ4816 perSecond, ulong stepTicks) {
        var negative = (perSecond.Value < 0L);

        return FixedQ4816.FromRawBits(value: FusedArithmetic.DivideProductSum(
            denominator: (((UInt128)TicksPerSecond) << FixedQ4816.FractionBitCount),
            numerator: (negative, (((UInt128)FusedArithmetic.RawMagnitude(value: perSecond.Value)) * stepTicks))
        ));
    }
    /// <summary>Returns the number of whole steps of <paramref name="stepTicks"/> engine ticks that cover
    /// <paramref name="engineTicks"/>: the cross-rate bridge from an engine-tick span to a count of steps, rounded
    /// up.</summary>
    /// <param name="engineTicks">The span to cover, in engine ticks.</param>
    /// <param name="stepTicks">The step width in engine ticks; must be positive.</param>
    /// <returns><c>ceil(<paramref name="engineTicks"/> / <paramref name="stepTicks"/>)</c>; <c>0</c> for a zero
    /// span.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    /// <exception cref="OverflowException">The sum <c><paramref name="engineTicks"/> + <paramref name="stepTicks"/> - 1</c>
    /// overflows 128 bits.</exception>
    public static UInt128 StepsCovering(UInt128 engineTicks, ulong stepTicks) {
        ArgumentOutOfRangeException.ThrowIfZero(value: stepTicks);

        return (checked((engineTicks + stepTicks) - UInt128.One) / stepTicks);
    }
    /// <summary>Returns whether a rate in hertz divides <see cref="TicksPerSecond"/> exactly, so its period is a whole
    /// number of engine ticks.</summary>
    /// <param name="ratePerSecond">The rate in hertz.</param>
    /// <returns><see langword="true"/> when <paramref name="ratePerSecond"/> is positive and a divisor of
    /// <see cref="TicksPerSecond"/>.</returns>
    public static bool IsRate(ulong ratePerSecond) =>
        ((ratePerSecond != 0UL) && ((TicksPerSecond % ratePerSecond) == 0UL));
    /// <summary>Returns the whole number of engine ticks in one period of the given rate, without throwing.</summary>
    /// <param name="ratePerSecond">A rate in hertz.</param>
    /// <param name="period">The exact period <c><see cref="TicksPerSecond"/> / <paramref name="ratePerSecond"/></c>
    /// when this method returns <see langword="true"/>; <c>0</c> otherwise.</param>
    /// <returns><see langword="true"/> when <paramref name="ratePerSecond"/> divides <see cref="TicksPerSecond"/>
    /// exactly (see <see cref="IsRate(ulong)"/>); <see langword="false"/> for zero or a rate that does not.</returns>
    public static bool TryPerRate(uint ratePerSecond, out ulong period) {
        if (!IsRate(ratePerSecond: ratePerSecond)) {
            period = 0UL;

            return false;
        }

        period = (TicksPerSecond / ratePerSecond);

        return true;
    }
    /// <summary>Converts a whole tick count at <paramref name="ratePerSecond"/> ticks per second to fixed-point seconds,
    /// rounded once to nearest with ties to even.</summary>
    /// <param name="ticks">The tick count.</param>
    /// <param name="ratePerSecond">The ticks in one second; must be positive.</param>
    /// <returns><c>ticks / ratePerSecond</c> seconds, the nearest Q48.16 value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="ratePerSecond"/> is zero.</exception>
    /// <exception cref="OverflowException">The rounded seconds exceed <see cref="FixedQ4816.MaxValue"/>.</exception>
    public static FixedQ4816 SecondsOf(ulong ticks, ulong ratePerSecond) {
        ArgumentOutOfRangeException.ThrowIfZero(value: ratePerSecond);

        var numerator = (((UInt128)ticks) << FixedQ4816.FractionBitCount);
        var quotient = (numerator / ratePerSecond);
        var remainder = (numerator - (quotient * ratePerSecond));

        quotient = FixedPointRounding.RoundToNearestTiesToEven(
            distanceToNext: (ratePerSecond - remainder),
            distanceToTruncated: remainder,
            truncated: quotient
        );

        return FixedQ4816.FromRawBits(value: checked((long)quotient));
    }
    /// <summary>Converts a count of engine ticks to seconds, for presentation.</summary>
    /// <param name="ticks">The number of engine ticks to convert.</param>
    /// <returns>The duration of <paramref name="ticks"/> ticks in seconds, as a double; a presentation-out value that
    /// never re-enters simulation state.</returns>
    public static double ToSeconds(ulong ticks) =>
        (((double)ticks) / TicksPerSecond);
    /// <summary>Converts a duration to an EXACT whole engine-tick count — the non-rounding sibling of
    /// <see cref="DurationEngineTicks(FixedQ4816)"/>, for a caller that must REFUSE an inexact duration rather than
    /// silently round it. <paramref name="seconds"/> is <see cref="decimal"/> — base-10, exact for any terminating
    /// decimal literal — rather than a binary float: <see cref="FixedQ4816"/> and <see langword="float"/>/
    /// <see langword="double"/> all carry a binary (power-of-two) fraction, which cannot represent most terminating
    /// decimals exactly either (0.1 has no exact binary spelling any more than it has an exact <see cref="TicksPerSecond"/>-tick
    /// spelling), so routing this exactness check through either would reject values a decimal author reasonably
    /// expects to be exact, or accept values that are not. The arithmetic decomposes the decimal's 96-bit integer
    /// mantissa and base-10 scale into <see cref="UInt128"/> values, so neither decimal multiplication nor a
    /// binary-float intermediate can round or overflow.</summary>
    /// <param name="seconds">The duration, parsed directly from decimal text (a JSON number deserializes to
    /// <see cref="decimal"/> without a binary-float intermediate).</param>
    /// <param name="ticks">The exact whole engine-tick count, when this method returns <see langword="true"/>;
    /// <c>0</c> otherwise.</param>
    /// <returns><see langword="true"/> when <paramref name="seconds"/> is non-negative and a whole multiple of
    /// <c>1/<see cref="TicksPerSecond"/></c> second (equivalently, a multiple of 1/800 s — the largest
    /// terminating-decimal-compatible divisor of 50400, since only its factors of 2 and 5 can terminate in base 10);
    /// <see langword="false"/> for a negative duration, one that divides 50400 unevenly, or an exact duration whose
    /// tick count does not fit in <see cref="ulong"/>.</returns>
    public static bool TryDurationEngineTicksExact(decimal seconds, out ulong ticks) {
        if (seconds < 0m) {
            ticks = 0UL;

            return false;
        }

        Span<int> bits = stackalloc int[4];

        _ = decimal.GetBits(d: seconds, destination: bits);
        var scale = ((int)((((uint)bits[3]) >> 16) & 0xFFU));
        var unscaled = (((UInt128)((uint)bits[2])) << 64) | (((UInt128)((uint)bits[1])) << 32) | ((uint)bits[0]);
        var denominator = UInt128.One;

        for (var index = 0; (index < scale); index++) {
            denominator *= 10U;
        }

        // A decimal mantissa is 96 bits and TicksPerSecond is 16 bits, so this product always fits UInt128.
        var numerator = (unscaled * TicksPerSecond);
        var wholeTicks = (numerator / denominator);

        if (
            ((numerator % denominator) != UInt128.Zero) ||
            (wholeTicks > ulong.MaxValue)
        ) {
            ticks = 0UL;

            return false;
        }

        ticks = ((ulong)wholeTicks);

        return true;
    }
}
