using System.Numerics;

namespace Puck.Maths;

/// <summary>
/// A summary of a run of values that two summaries of adjacent runs combine into: the aggregate of a window, a stream or
/// any sequence a fold would reduce. <see cref="Combine"/> is associative and <see cref="Empty"/> is its identity on both
/// sides, so the summary of a run is the same however the run is split. It needs no inverse (a minimum cannot be undone)
/// and no commutativity: operands are always passed oldest first, so a summary that depends on order (a concatenation, a
/// composition of transforms) stays correct.
/// </summary>
/// <remarks>The implementer is a struct that is never constructed: a consumer takes it as a type parameter, so each call
/// binds to the monoid's static members at compile time, with no virtual or delegate call.
/// <see cref="SlidingAggregate{TMonoid, TValue, TAggregate}"/> keeps such a summary over a window of recent values.</remarks>
/// <typeparam name="TValue">One value of the run.</typeparam>
/// <typeparam name="TAggregate">The summary of a run.</typeparam>
public interface IAggregateMonoid<TValue, TAggregate> {
    /// <summary>Gets the summary of an empty run: the identity of <see cref="Combine"/>.</summary>
    static abstract TAggregate Empty { get; }

    /// <summary>Returns the summary of a run's operands taken together: <paramref name="left"/> is the earlier run and
    /// <paramref name="right"/> the later one.</summary>
    /// <param name="left">The summary of the earlier run.</param>
    /// <param name="right">The summary of the later run.</param>
    /// <returns>The summary of the earlier run followed by the later.</returns>
    static abstract TAggregate Combine(TAggregate left, TAggregate right);
    /// <summary>Returns the summary of a run of one value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The value's summary.</returns>
    static abstract TAggregate Unit(TValue value);
}

/// <summary>The least value of a run. <see cref="IAggregateMonoid{TValue, TAggregate}.Empty"/> is the type's greatest
/// value, so a run holding nothing reads as that and a value of exactly that greatest value is indistinguishable from an
/// empty run; the values must also be ordered (no floating-point NaN).</summary>
/// <typeparam name="T">The value type.</typeparam>
public readonly struct MinMonoid<T> : IAggregateMonoid<T, T>
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T> {
    /// <inheritdoc/>
    public static T Empty => T.MaxValue;

    /// <inheritdoc/>
    public static T Combine(T left, T right) => ((right < left) ? right : left);
    /// <inheritdoc/>
    public static T Unit(T value) => value;
}

/// <summary>The greatest value of a run. <see cref="IAggregateMonoid{TValue, TAggregate}.Empty"/> is the type's least
/// value, so a run holding nothing reads as that and a value of exactly that least value is indistinguishable from an
/// empty run; the values must also be ordered (no floating-point NaN).</summary>
/// <typeparam name="T">The value type.</typeparam>
public readonly struct MaxMonoid<T> : IAggregateMonoid<T, T>
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T> {
    /// <inheritdoc/>
    public static T Empty => T.MinValue;

    /// <inheritdoc/>
    public static T Combine(T left, T right) => ((right > left) ? right : left);
    /// <inheritdoc/>
    public static T Unit(T value) => value;
}

/// <summary>The least and greatest value of a run, read in one pass.</summary>
/// <typeparam name="T">The value type.</typeparam>
/// <param name="Minimum">The least value; the type's greatest value while the run is empty.</param>
/// <param name="Maximum">The greatest value; the type's least value while the run is empty.</param>
public readonly record struct MinMax<T>(T Minimum, T Maximum)
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T> {
    /// <summary>Gets the summary of an empty run: a minimum above every value and a maximum below every value.</summary>
    public static MinMax<T> Empty => new(Minimum: T.MaxValue, Maximum: T.MinValue);
}

/// <summary>The least and greatest value of a run together (the pair <see cref="MinMonoid{T}"/> and
/// <see cref="MaxMonoid{T}"/> make), under the same empty-run and ordering terms.</summary>
/// <typeparam name="T">The value type.</typeparam>
public readonly struct MinMaxMonoid<T> : IAggregateMonoid<T, MinMax<T>>
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T> {
    /// <inheritdoc/>
    public static MinMax<T> Empty => MinMax<T>.Empty;

    /// <inheritdoc/>
    public static MinMax<T> Combine(MinMax<T> left, MinMax<T> right) => new(
        Minimum: ((right.Minimum < left.Minimum) ? right.Minimum : left.Minimum),
        Maximum: ((right.Maximum > left.Maximum) ? right.Maximum : left.Maximum)
    );
    /// <inheritdoc/>
    public static MinMax<T> Unit(T value) => new(Minimum: value, Maximum: value);
}

/// <summary>The sum of a run. An integer sum wraps on overflow, as the type's own addition does; a floating-point sum
/// is the sum of exactly the values in the run, grouped as the run was split, so it carries no error from values that
/// left the run (a window never subtracts what it evicts).</summary>
/// <typeparam name="T">The value type.</typeparam>
public readonly struct SumMonoid<T> : IAggregateMonoid<T, T>
    where T : IAdditionOperators<T, T, T>, IAdditiveIdentity<T, T> {
    /// <inheritdoc/>
    public static T Empty => T.AdditiveIdentity;

    /// <inheritdoc/>
    public static T Combine(T left, T right) => (left + right);
    /// <inheritdoc/>
    public static T Unit(T value) => value;
}

/// <summary>How many values a run holds, their sum and their extremes: what a mean, a range or a worst case is read
/// from.</summary>
/// <param name="Count">The number of values.</param>
/// <param name="Sum">The sum of the values.</param>
/// <param name="Minimum">The least value; positive infinity while the run is empty.</param>
/// <param name="Maximum">The greatest value; negative infinity while the run is empty.</param>
public readonly record struct SampleSummary(long Count, double Sum, double Minimum, double Maximum) {
    /// <summary>Gets the mean of the values; zero for an empty run.</summary>
    public double Mean => ((Count == 0L) ? 0.0 : (Sum / Count));
}

/// <summary>The <see cref="SampleSummary"/> of a run of <see cref="double"/> values: count plus mean, and the extremes
/// beside them in the same pass. The values must be ordered (no NaN).</summary>
public readonly struct SampleSummaryMonoid : IAggregateMonoid<double, SampleSummary> {
    /// <inheritdoc/>
    public static SampleSummary Empty => new(Count: 0L, Sum: 0.0, Minimum: double.PositiveInfinity, Maximum: double.NegativeInfinity);

    /// <inheritdoc/>
    public static SampleSummary Combine(SampleSummary left, SampleSummary right) => new(
        Count: (left.Count + right.Count),
        Maximum: ((right.Maximum > left.Maximum) ? right.Maximum : left.Maximum),
        Minimum: ((right.Minimum < left.Minimum) ? right.Minimum : left.Minimum),
        Sum: (left.Sum + right.Sum)
    );
    /// <inheritdoc/>
    public static SampleSummary Unit(double value) => new(Count: 1L, Maximum: value, Minimum: value, Sum: value);
}

/// <summary>Deterministic count, sum and extremes of a run of values of type <typeparamref name="T"/>, suitable for
/// simulation state (<see cref="long"/>, <see cref="FixedQ4816"/>).</summary>
/// <typeparam name="T">The ordered additive value type.</typeparam>
/// <param name="Count">The number of values in the run.</param>
/// <param name="Sum">The sum of the values; <see cref="IAdditiveIdentity{TSelf, TResult}.AdditiveIdentity"/> while empty.</param>
/// <param name="Minimum">The least value; <see cref="IMinMaxValue{TSelf}.MaxValue"/> while empty.</param>
/// <param name="Maximum">The greatest value; <see cref="IMinMaxValue{TSelf}.MinValue"/> while empty.</param>
public readonly record struct SampleSummary<T>(long Count, T Sum, T Minimum, T Maximum)
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T>, IAdditionOperators<T, T, T>, IAdditiveIdentity<T, T> {
    /// <summary>Gets the summary of an empty run.</summary>
    public static SampleSummary<T> Empty => new(
        Count: 0L,
        Maximum: T.MinValue,
        Minimum: T.MaxValue,
        Sum: T.AdditiveIdentity
    );
}

/// <summary>The <see cref="SampleSummary{T}"/> of a run of values: count, sum and extremes in one associative pass.</summary>
/// <typeparam name="T">The ordered additive value type.</typeparam>
public readonly struct SampleSummaryMonoid<T> : IAggregateMonoid<T, SampleSummary<T>>
    where T : IComparisonOperators<T, T, bool>, IMinMaxValue<T>, IAdditionOperators<T, T, T>, IAdditiveIdentity<T, T> {
    /// <inheritdoc/>
    public static SampleSummary<T> Empty => SampleSummary<T>.Empty;

    /// <inheritdoc/>
    public static SampleSummary<T> Combine(SampleSummary<T> left, SampleSummary<T> right) => new(
        Count: (left.Count + right.Count),
        Maximum: ((right.Maximum > left.Maximum) ? right.Maximum : left.Maximum),
        Minimum: ((right.Minimum < left.Minimum) ? right.Minimum : left.Minimum),
        Sum: (left.Sum + right.Sum)
    );
    /// <inheritdoc/>
    public static SampleSummary<T> Unit(T value) => new(Count: 1L, Maximum: value, Minimum: value, Sum: value);
}

/// <summary>An aggregate value paired with the tick of the oldest entry it summarizes, so a two-stack window can expire
/// entries by age in constant amortised time.</summary>
/// <typeparam name="TAggregate">The underlying summary type.</typeparam>
/// <param name="OldestTick">The tick of the oldest entry in the summarized run (undefined when <paramref name="HasValue"/> is <see langword="false"/>).</param>
/// <param name="HasValue"><see langword="true"/> when at least one entry contributed to <paramref name="Value"/>.</param>
/// <param name="Value">The underlying aggregate.</param>
public readonly record struct TimestampedAggregate<TAggregate>(long OldestTick, bool HasValue, TAggregate Value);

/// <summary>Lifts any <see cref="IAggregateMonoid{TValue, TAggregate}"/> to carry the oldest entry's tick across
/// <see cref="Combine"/> (since <c>left</c> is always the earlier run).</summary>
/// <typeparam name="TMonoid">The inner monoid.</typeparam>
/// <typeparam name="TValue">The inner value type.</typeparam>
/// <typeparam name="TAggregate">The inner aggregate type.</typeparam>
public readonly struct TimestampedMonoid<TMonoid, TValue, TAggregate>
    : IAggregateMonoid<(long Tick, TValue Value), TimestampedAggregate<TAggregate>>
    where TMonoid : struct, IAggregateMonoid<TValue, TAggregate> {
    /// <inheritdoc/>
    public static TimestampedAggregate<TAggregate> Empty => new(OldestTick: 0L, HasValue: false, Value: TMonoid.Empty);

    /// <inheritdoc/>
    public static TimestampedAggregate<TAggregate> Combine(TimestampedAggregate<TAggregate> left, TimestampedAggregate<TAggregate> right) {
        if (!left.HasValue) {
            return right;
        }
        if (!right.HasValue) {
            return left;
        }

        return new(
            HasValue: true,
            OldestTick: left.OldestTick,
            Value: TMonoid.Combine(left: left.Value, right: right.Value)
        );
    }
    /// <inheritdoc/>
    public static TimestampedAggregate<TAggregate> Unit((long Tick, TValue Value) value) => new(
        HasValue: true,
        OldestTick: value.Tick,
        Value: TMonoid.Unit(value: value.Value)
    );
}
