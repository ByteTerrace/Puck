using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Puck.Maths;

/// <summary>
/// An exact discrete generating function <c>sum_k c_k * x^k</c> with non-negative integer coefficients over
/// <see cref="NumberTheoreticTransform.Field"/>, built on <see cref="NumberTheoreticTransform"/> and
/// <see cref="NumberTheoreticTransformPlan"/>.
/// </summary>
/// <remarks>
/// <para>
/// A multiset or discrete outcome distribution is represented as a polynomial whose coefficient at exponent <c>k</c>
/// is the exact multiplicity or integer weight of outcome <c>k</c>: a fair six-sided die is
/// <c>x + x^2 + ... + x^6</c>, the sum of <c>n</c> independent rolls is its <c>n</c>-th power, a weighted table's
/// sum is a product, and drawing <c>k</c> elements without replacement from a bag is the <c>[y^k]</c> coefficient
/// extraction of <c>prod_i (1 + y * x^(v_i))</c>.
/// </para>
/// <para>
/// <b>Exactness invariant.</b> Every constructed instance holds non-negative coefficients whose sum
/// (<see cref="TotalWeight"/>) is strictly below <see cref="NumberTheoreticTransform.Modulus"/>
/// (<c>4,611,105,476,287,922,177</c>). Every product, power and bag-draw verifies this bound in
/// <see cref="UInt128"/> before computing, throwing <see cref="OverflowException"/> rather than silently wrapping
/// modulo the NTT prime. Probabilities and expectations are therefore exact <see cref="Rational"/> values derived
/// directly from integer counts, with no floating point anywhere in the simulation path.
/// </para>
/// <para>
/// <b>Storage and allocation.</b> Leading and trailing zero coefficients are trimmed; <see cref="Offset"/> records
/// the exponent of <c>Coefficients[0]</c>, so distributions over negative or shifted outcomes stay compact. NTT
/// scratch buffers up to 512 lanes are stack-allocated and larger buffers are rented from
/// <see cref="ArrayPool{T}.Shared"/>; plans up to length 4096 are cached lazily in a fixed bounded table unless the
/// caller supplies a <see cref="NumberTheoreticTransformPlan"/> directly.
/// </para>
/// </remarks>
public sealed class GeneratingFunction : IEquatable<GeneratingFunction> {
    private const int MaxCachedPlanLog2 = 12;
    private const int StackScratchCeiling = 512;
    private const int MaxBagKroneckerLength = (1 << 24);

    // Bounded lazy cache of plans for power-of-two lengths 1..4096 (13 slots total).
    private static readonly NumberTheoreticTransformPlan?[] CachedPlans = new NumberTheoreticTransformPlan?[(MaxCachedPlanLog2 + 1)];

    private readonly ulong[] m_coefficients;
    private readonly long m_offset;
    private readonly ulong m_totalWeight;
    private Moments? m_moments;

    /// <summary>The most coefficients one instance holds densely, from its least to its greatest exponent: 8 MiB of
    /// weights. Every construction that would hold more (a uniform range, a weighted table, a sum, product or power)
    /// refuses with <see cref="OverflowException"/> before it allocates, so a validator that builds an authored
    /// distribution refuses an oversized one instead of exhausting memory.</summary>
    public const int MaxDenseSpan = (1 << 20);

    private GeneratingFunction(ulong[] trimmed, long offset, ulong totalWeight) {
        m_coefficients = trimmed;
        m_offset = offset;
        m_totalWeight = totalWeight;
    }

    // The running weights (Prefix[i] is the weight of the first i coefficients, Prefix[^1] the total) and the first
    // moment (sum of exponent * weight), built on the first query that needs them and published whole, so every
    // cumulative count and expectation of one distribution reads them in O(1) however many readers share it.
    private sealed class Moments(ulong[] prefix, Int128 first) {
        public readonly ulong[] Prefix = prefix;
        public readonly Int128 First = first;
    }
    private Moments Measured() {
        if (Volatile.Read(location: ref m_moments) is { } measured) {
            return measured;
        }

        var prefix = new ulong[(m_coefficients.Length + 1)];
        var first = Int128.Zero;
        var running = 0UL;

        for (var i = 0; (i < m_coefficients.Length); ++i) {
            var weight = m_coefficients[i];

            running += weight;
            prefix[(i + 1)] = running;
            if (weight != 0UL) {
                first += (((Int128)(m_offset + i)) * weight);
            }
        }

        var built = new Moments(first: first, prefix: prefix);

        return (Interlocked.CompareExchange(comparand: null, location1: ref m_moments, value: built) ?? built);
    }

    /// <summary>Gets the zero generating function, holding no nonzero terms.</summary>
    public static GeneratingFunction Zero { get; } = new(
        offset: 0L,
        totalWeight: 0UL,
        trimmed: []
    );
    /// <summary>Gets the unit generating function <c>1 * x^0</c>, the multiplicative identity.</summary>
    public static GeneratingFunction One { get; } = new(
        offset: 0L,
        totalWeight: 1UL,
        trimmed: [1UL]
    );

    /// <summary>Gets the trimmed coefficients starting at <see cref="Offset"/>; empty for <see cref="Zero"/>.</summary>
    public ReadOnlySpan<ulong> Coefficients => m_coefficients;
    /// <summary>Gets whether this is the zero generating function.</summary>
    public bool IsZero => (m_coefficients.Length == 0);
    /// <summary>Gets the largest exponent with a nonzero coefficient, or <c>0</c> for <see cref="Zero"/>.</summary>
    public long MaxExponent => ((m_coefficients.Length == 0)
        ? 0L
        : (m_offset + (m_coefficients.Length - 1))
    );
    /// <summary>Gets the smallest exponent with a nonzero coefficient, or <c>0</c> for <see cref="Zero"/>.</summary>
    public long MinExponent => m_offset;
    /// <summary>Gets the exponent corresponding to <c>Coefficients[0]</c>, or <c>0</c> for <see cref="Zero"/>.</summary>
    public long Offset => m_offset;
    /// <summary>Gets the number of stored coefficients from <see cref="MinExponent"/> through <see cref="MaxExponent"/> inclusive.</summary>
    public int SpanLength => m_coefficients.Length;
    /// <summary>Gets the exact sum of all coefficients, strictly below <see cref="NumberTheoreticTransform.Modulus"/>.</summary>
    public ulong TotalWeight => m_totalWeight;

    /// <summary>Gets the exact coefficient of <c>x^exponent</c>, or <c>0</c> when the exponent lies outside the support.</summary>
    /// <param name="exponent">The outcome value (exponent).</param>
    /// <returns>The exact coefficient.</returns>
    public ulong this[long exponent] {
        get {
            if (
                (m_coefficients.Length == 0) ||
                (exponent < m_offset)
            ) {
                return 0UL;
            }

            var delta = ((ulong)(exponent - m_offset));

            return ((delta < ((ulong)m_coefficients.Length))
                ? m_coefficients[((int)delta)]
                : 0UL
            );
        }
    }

    internal static GeneratingFunction FromTrimmedSpan(ReadOnlySpan<ulong> values, long offset) {
        var start = 0;

        while (
            (start < values.Length) &&
            (values[start] == 0UL)
        ) {
            ++start;
        }

        if (start == values.Length) {
            return Zero;
        }

        var end = (values.Length - 1);

        while (
            (end > start) &&
            (values[end] == 0UL)
        ) {
            --end;
        }

        var slice = values[start..(end + 1)];
        var total = UInt128.Zero;

        for (var i = 0; (i < slice.Length); ++i) {
            total += slice[i];
            if (total >= NumberTheoreticTransform.Modulus) {
                throw new OverflowException(message: $"The generating function's total weight exceeds {NumberTheoreticTransform.Modulus - 1UL} (one below NumberTheoreticTransform.Modulus).");
            }
        }

        return new(
            offset: checked((offset + start)),
            totalWeight: ((ulong)total),
            trimmed: slice.ToArray()
        );
    }
    private static NumberTheoreticTransformPlan GetPlan(int length, NumberTheoreticTransformPlan? plan, string parameterName) {
        if (plan is not null) {
            if (plan.Length < length) {
                throw new ArgumentException(
                    message: $"plan length {plan.Length} is too small; this operation requires at least {length}.",
                    paramName: parameterName
                );
            }

            return plan;
        }

        var log2 = BitOperations.TrailingZeroCount(value: ((uint)length));

        if (log2 <= MaxCachedPlanLog2) {
            var cached = Volatile.Read(location: ref CachedPlans[log2]);

            if (cached is not null) {
                return cached;
            }

            var created = NumberTheoreticTransformPlan.Create(length: length);

            return (Interlocked.CompareExchange(
                comparand: null,
                location1: ref CachedPlans[log2],
                value: created
            ) ?? created);
        }

        return NumberTheoreticTransformPlan.Create(length: length);
    }
    // The one door every dense coefficient array passes: the span as an array length, or a refusal past MaxDenseSpan.
    private static int DenseLength(long span, string what) => ((span <= MaxDenseSpan)
        ? ((int)span)
        : throw new OverflowException(message: $"The {what} span ({span}) exceeds GeneratingFunction.MaxDenseSpan ({MaxDenseSpan})."));
    private static int RequiredNttLength(long outputSpan) {
        if ((outputSpan <= 0L) || (outputSpan > (1L << 30))) {
            throw new OverflowException(message: $"The required polynomial span ({outputSpan}) exceeds the representable NTT length.");
        }

        var next = ((uint)outputSpan).NextPowerOfTwo();

        if ((next == 0U) || (next > (1U << 30))) {
            throw new OverflowException(message: $"The required polynomial span ({outputSpan}) exceeds the representable NTT length.");
        }

        return ((int)next);
    }
    private static void ConvolveSpans(ReadOnlySpan<ulong> left, ReadOnlySpan<ulong> right, Span<ulong> destination, int nttLength, NumberTheoreticTransformPlan plan) {
        if (nttLength <= StackScratchCeiling) {
            Span<ulong> leftBuffer = stackalloc ulong[nttLength];
            Span<ulong> rightBuffer = stackalloc ulong[nttLength];
            Span<ulong> outputBuffer = stackalloc ulong[nttLength];

            left.CopyTo(destination: leftBuffer);
            leftBuffer[left.Length..].Clear();

            if (
                (left.Length == right.Length) &&
                left.SequenceEqual(other: right)
            ) {
                NumberTheoreticTransform.Convolve(
                    destination: outputBuffer,
                    left: leftBuffer,
                    plan: plan,
                    right: leftBuffer
                );
            } else {
                right.CopyTo(destination: rightBuffer);
                rightBuffer[right.Length..].Clear();
                NumberTheoreticTransform.Convolve(
                    destination: outputBuffer,
                    left: leftBuffer,
                    plan: plan,
                    right: rightBuffer
                );
            }

            outputBuffer[..destination.Length].CopyTo(destination: destination);

            return;
        }

        var rentedLeft = ArrayPool<ulong>.Shared.Rent(minimumLength: nttLength);
        var rentedOutput = ArrayPool<ulong>.Shared.Rent(minimumLength: nttLength);
        ulong[]? rentedRight = null;

        try {
            var leftSpan = rentedLeft.AsSpan(length: nttLength, start: 0);
            var outputSpan = rentedOutput.AsSpan(length: nttLength, start: 0);

            left.CopyTo(destination: leftSpan);
            leftSpan[left.Length..].Clear();

            if (
                (left.Length == right.Length) &&
                left.SequenceEqual(other: right)
            ) {
                NumberTheoreticTransform.Convolve(
                    destination: outputSpan,
                    left: leftSpan,
                    plan: plan,
                    right: leftSpan
                );
            } else {
                rentedRight = ArrayPool<ulong>.Shared.Rent(minimumLength: nttLength);
                var rightSpan = rentedRight.AsSpan(length: nttLength, start: 0);

                right.CopyTo(destination: rightSpan);
                rightSpan[right.Length..].Clear();
                NumberTheoreticTransform.Convolve(
                    destination: outputSpan,
                    left: leftSpan,
                    plan: plan,
                    right: rightSpan
                );
            }

            outputSpan[..destination.Length].CopyTo(destination: destination);
        } finally {
            ArrayPool<ulong>.Shared.Return(array: rentedLeft);
            ArrayPool<ulong>.Shared.Return(array: rentedOutput);
            if (rentedRight is not null) {
                ArrayPool<ulong>.Shared.Return(array: rentedRight);
            }
        }
    }
    private static ulong SumExact(ReadOnlySpan<ulong> values) {
        var total = UInt128.Zero;

        for (var i = 0; (i < values.Length); ++i) {
            total += values[i];
            if (total >= NumberTheoreticTransform.Modulus) {
                throw new OverflowException(message: $"The generating function's total weight exceeds {NumberTheoreticTransform.Modulus - 1UL}.");
            }
        }

        return ((ulong)total);
    }
    private static void RequireExactProduct(ulong leftTotal, ulong rightTotal) {
        if ((((UInt128)leftTotal) * rightTotal) >= NumberTheoreticTransform.Modulus) {
            throw new OverflowException(message: $"The product's total weight ({((UInt128)leftTotal) * rightTotal}) reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
        }
    }
    private static void RequireExactPower(ulong baseTotal, int exponent) {
        var result = UInt128.One;
        var power = ((UInt128)baseTotal);
        var remaining = exponent;

        while (remaining > 0) {
            if ((remaining & 1) != 0) {
                result *= power;
                if (result >= NumberTheoreticTransform.Modulus) {
                    throw new OverflowException(message: $"The power's total weight reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
                }
            }

            remaining >>= 1;
            if (remaining > 0) {
                if ((power >= NumberTheoreticTransform.Modulus) || ((power * power) >= NumberTheoreticTransform.Modulus)) {
                    throw new OverflowException(message: $"The power's total weight reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
                }

                power *= power;
            }
        }
    }
    private static GeneratingFunction MultiplyCore(GeneratingFunction left, GeneratingFunction right, long? maxExponent, NumberTheoreticTransformPlan? plan) {
        if (left.IsZero || right.IsZero) {
            return Zero;
        }

        var resultOffset = checked((left.m_offset + right.m_offset));

        if (maxExponent is { } cap && (resultOffset > cap)) {
            return Zero;
        }

        var fullLength = (((long)left.m_coefficients.Length) + right.m_coefficients.Length - 1L);
        var keepLength = ((maxExponent is { } limit)
            ? Math.Min(
                val1: fullLength,
                val2: checked(((limit - resultOffset) + 1L))
            )
            : fullLength
        );

        if (keepLength <= 0L) {
            return Zero;
        }
        var keep = DenseLength(span: keepLength, what: "product");
        var leftSlice = left.m_coefficients.AsSpan(
            length: Math.Min(val1: left.m_coefficients.Length, val2: keep),
            start: 0
        );
        var rightSlice = right.m_coefficients.AsSpan(
            length: Math.Min(val1: right.m_coefficients.Length, val2: keep),
            start: 0
        );
        var leftWeight = ((leftSlice.Length == left.m_coefficients.Length) ? left.m_totalWeight : SumExact(values: leftSlice));
        var rightWeight = ((rightSlice.Length == right.m_coefficients.Length) ? right.m_totalWeight : SumExact(values: rightSlice));

        RequireExactProduct(
            leftTotal: leftWeight,
            rightTotal: rightWeight
        );

        // Monomial short-circuit: scaling by a single term c * x^k needs no transform.
        if (leftSlice.Length == 1) {
            var factor = leftSlice[0];

            if (factor == 0UL) { return Zero; }

            var scaled = new ulong[rightSlice.Length];

            for (var i = 0; (i < rightSlice.Length); ++i) {
                scaled[i] = (factor * rightSlice[i]);
            }

            return FromTrimmedSpan(
                offset: resultOffset,
                values: scaled
            );
        }
        if (rightSlice.Length == 1) {
            var factor = rightSlice[0];

            if (factor == 0UL) { return Zero; }

            var scaled = new ulong[leftSlice.Length];

            for (var i = 0; (i < leftSlice.Length); ++i) {
                scaled[i] = (leftSlice[i] * factor);
            }

            return FromTrimmedSpan(
                offset: resultOffset,
                values: scaled
            );
        }

        var convLength = (((long)leftSlice.Length) + rightSlice.Length - 1L);
        var requiredLength = RequiredNttLength(outputSpan: convLength);
        var resolvedPlan = GetPlan(
            length: requiredLength,
            parameterName: nameof(plan),
            plan: plan
        );
        var product = new ulong[keep];

        ConvolveSpans(
            destination: product,
            left: leftSlice,
            nttLength: resolvedPlan.Length,
            plan: resolvedPlan,
            right: rightSlice
        );

        return FromTrimmedSpan(
            offset: resultOffset,
            values: product
        );
    }

    /// <summary>Creates a generating function from a span of coefficients starting at <paramref name="offset"/>.</summary>
    /// <param name="coefficients">The non-negative coefficients, lowest exponent first; leading and trailing zeros are trimmed.</param>
    /// <param name="offset">The exponent of <c>coefficients[0]</c>.</param>
    /// <returns>The generating function.</returns>
    /// <exception cref="OverflowException">The sum of <paramref name="coefficients"/> reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>.</exception>
    public static GeneratingFunction FromCoefficients(ReadOnlySpan<ulong> coefficients, long offset = 0L) =>
        FromTrimmedSpan(
            offset: offset,
            values: coefficients
        );
    /// <summary>Creates a single-term generating function <c>weight * x^exponent</c>.</summary>
    /// <param name="exponent">The outcome value.</param>
    /// <param name="weight">The non-negative weight.</param>
    /// <returns>The monomial, or <see cref="Zero"/> when <paramref name="weight"/> is zero.</returns>
    /// <exception cref="OverflowException"><paramref name="weight"/> reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>.</exception>
    public static GeneratingFunction Term(long exponent, ulong weight = 1UL) {
        if (weight == 0UL) {
            return Zero;
        }
        if (weight >= NumberTheoreticTransform.Modulus) {
            throw new OverflowException(message: $"The term weight ({weight}) reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
        }

        return new(
            offset: exponent,
            totalWeight: weight,
            trimmed: [weight]
        );
    }
    /// <summary>Creates the uniform discrete generating function <c>x^minimum + x^(minimum + 1) + ... + x^maximum</c>
    /// (for example, <c>Uniform(1, 6)</c> is one fair six-sided die).</summary>
    /// <param name="minimum">The inclusive lowest outcome.</param>
    /// <param name="maximum">The inclusive highest outcome; must be at least <paramref name="minimum"/>.</param>
    /// <returns>The uniform generating function.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximum"/> is below <paramref name="minimum"/>.</exception>
    /// <exception cref="OverflowException">The span exceeds <see cref="MaxDenseSpan"/>.</exception>
    public static GeneratingFunction Uniform(long minimum, long maximum) {
        if (maximum < minimum) {
            throw new ArgumentOutOfRangeException(
                message: "maximum must be at least minimum.",
                paramName: nameof(maximum)
            );
        }

        var length = DenseLength(span: checked(((maximum - minimum) + 1L)), what: "uniform");
        var coefficients = new ulong[length];

        Array.Fill(
            array: coefficients,
            value: 1UL
        );

        return new(
            offset: minimum,
            totalWeight: ((ulong)length),
            trimmed: coefficients
        );
    }
    /// <summary>Creates a generating function from weighted numeric outcomes, summing the weights of duplicate values.</summary>
    /// <param name="outcomes">The <c>(Value, Weight)</c> pairs.</param>
    /// <returns>The generating function.</returns>
    /// <exception cref="OverflowException">The value span exceeds <see cref="MaxDenseSpan"/> or the total weight reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>.</exception>
    public static GeneratingFunction FromWeighted(ReadOnlySpan<(long Value, ulong Weight)> outcomes) {
        var hasPositive = false;
        var minValue = long.MaxValue;
        var maxValue = long.MinValue;
        var total = UInt128.Zero;

        foreach (var (value, weight) in outcomes) {
            if (weight == 0UL) {
                continue;
            }

            hasPositive = true;
            if (value < minValue) { minValue = value; }
            if (value > maxValue) { maxValue = value; }

            total += weight;
            if (total >= NumberTheoreticTransform.Modulus) {
                throw new OverflowException(message: $"The weighted table's total weight reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
            }
        }

        if (!hasPositive) {
            return Zero;
        }

        var coefficients = new ulong[DenseLength(span: checked(((maxValue - minValue) + 1L)), what: "weighted outcome")];

        foreach (var (value, weight) in outcomes) {
            if (weight == 0UL) {
                continue;
            }

            coefficients[((int)(value - minValue))] += weight;
        }

        return new(
            offset: minValue,
            totalWeight: ((ulong)total),
            trimmed: coefficients
        );
    }
    /// <summary>Computes the exact sum distribution of drawing <paramref name="drawCount"/> elements without
    /// replacement from a bag of element values: the <c>[y^drawCount]</c> coefficient extraction of
    /// <c>prod_i (1 + y * x^(values[i]))</c>.</summary>
    /// <param name="values">The elements in the bag (duplicates represent repeated items).</param>
    /// <param name="drawCount">How many elements are drawn without replacement; must be non-negative.</param>
    /// <param name="plan">Optional prebuilt NTT plan; when supplied, its length must cover the root merge.</param>
    /// <returns>The exact generating function of the sum of the drawn elements, with total weight <c>C(values.Length, drawCount)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="drawCount"/> is negative.</exception>
    /// <param name="maxWork">The most bivariate table updates the construction may make (<see cref="BagDrawWork"/>);
    /// a bag that needs more is refused before any table is built.</param>
    /// <exception cref="OverflowException">The binomial total reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>, the bivariate Kronecker encoding exceeds its capacity, or the work exceeds <paramref name="maxWork"/>.</exception>
    public static GeneratingFunction FromBagDraw(ReadOnlySpan<long> values, int drawCount, NumberTheoreticTransformPlan? plan = null, long maxWork = long.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: drawCount);

        if (drawCount == 0) {
            return One;
        }
        if ((values.Length == 0) || (drawCount > values.Length)) {
            return Zero;
        }

        var sorted = values.ToArray();

        Array.Sort(array: sorted);

        var groups = new List<(long Value, int Multiplicity)>();
        var current = sorted[0];
        var count = 1;

        for (var i = 1; (i < sorted.Length); ++i) {
            if (sorted[i] == current) {
                ++count;
            } else {
                groups.Add(item: (current, count));
                current = sorted[i];
                count = 1;
            }
        }

        groups.Add(item: (current, count));

        return FromSortedBagGroups(
            drawCount: drawCount,
            groups: CollectionsMarshal.AsSpan(list: groups),
            maxWork: maxWork,
            plan: plan,
            totalItems: values.Length
        );
    }
    /// <summary>Computes the exact sum distribution of drawing <paramref name="drawCount"/> items without replacement
    /// from a bag described by <c>(Value, Multiplicity)</c> groups: the <c>[y^drawCount]</c> coefficient extraction of
    /// <c>prod_g (1 + y * x^(v_g))^(m_g)</c>.</summary>
    /// <param name="items">The value-and-multiplicity pairs; duplicate values are combined and zero multiplicities are ignored.</param>
    /// <param name="drawCount">How many items are drawn without replacement; must be non-negative.</param>
    /// <param name="plan">Optional prebuilt NTT plan; when supplied, its length must cover the root merge.</param>
    /// <returns>The exact generating function of the sum of the drawn items, with total weight <c>C(N, drawCount)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="drawCount"/> or any multiplicity is negative.</exception>
    /// <param name="maxWork">The most bivariate table updates the construction may make (<see cref="BagDrawWork"/>);
    /// a bag that needs more is refused before any table is built.</param>
    /// <exception cref="OverflowException">The total item count overflows, a binomial total reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>, the bivariate encoding exceeds capacity, or the work exceeds <paramref name="maxWork"/>.</exception>
    public static GeneratingFunction FromBagDraw(ReadOnlySpan<(long Value, int Multiplicity)> items, int drawCount, NumberTheoreticTransformPlan? plan = null, long maxWork = long.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: drawCount);

        var totalItems = 0;
        var filtered = new List<(long Value, int Multiplicity)>(capacity: items.Length);

        foreach (var (value, multiplicity) in items) {
            if (multiplicity < 0) {
                throw new ArgumentOutOfRangeException(
                    message: "A bag item's multiplicity must be non-negative.",
                    paramName: nameof(items)
                );
            }
            if (multiplicity == 0) {
                continue;
            }

            totalItems = checked((totalItems + multiplicity));
            filtered.Add(item: (value, multiplicity));
        }

        if (drawCount == 0) {
            return One;
        }
        if ((totalItems == 0) || (drawCount > totalItems)) {
            return Zero;
        }

        filtered.Sort(comparison: static (left, right) => left.Value.CompareTo(value: right.Value));

        var groups = new List<(long Value, int Multiplicity)>(capacity: filtered.Count);

        foreach (var (value, multiplicity) in filtered) {
            if ((groups.Count > 0) && (groups[^1].Value == value)) {
                groups[^1] = (value, checked((groups[^1].Multiplicity + multiplicity)));
            } else {
                groups.Add(item: (value, multiplicity));
            }
        }

        return FromSortedBagGroups(
            drawCount: drawCount,
            groups: CollectionsMarshal.AsSpan(list: groups),
            maxWork: maxWork,
            plan: plan,
            totalItems: totalItems
        );
    }
    /// <summary>Returns the most bivariate table updates a bag draw makes: one per group, drawn lane and Kronecker
    /// stride position, where the stride exceeds the largest sum of <paramref name="drawCount"/> values above the
    /// least by one. Both the direct and the transform construction stay within it, so it prices the construction
    /// truthfully.</summary>
    /// <param name="groupCount">The number of distinct values in the bag.</param>
    /// <param name="drawCount">How many items are drawn.</param>
    /// <param name="valueSpan">The greatest value less the least, or an upper bound on it.</param>
    /// <returns>The work bound, saturating at <see cref="long.MaxValue"/>.</returns>
    public static long BagDrawWork(long groupCount, int drawCount, long valueSpan) {
        var stride = (((Int128)drawCount) * valueSpan) + 1;
        var work = (((Int128)groupCount) * drawCount * stride);

        return ((work > long.MaxValue) ? long.MaxValue : (long)work);
    }
    // The checks and closed-form answers a bag draw makes before it builds a table, over the ascending distinct-value
    // groups of a bag of totalItems items with 0 < drawCount <= totalItems: refuses (OverflowException) every bag the
    // construction refuses, answers the two closed forms (every item drawn, one distinct value), and otherwise lays out
    // the Kronecker table the construction fills. FromSortedBagGroups and BagDrawAccumulator.Distribution both decide
    // through it, so an incremental distribution refuses exactly the bags a rebuild refuses.
    internal static GeneratingFunction? SettleBagDraw(ReadOnlySpan<(long Value, int Multiplicity)> groups, int totalItems, int drawCount, long maxWork,
        out long minValue, out int stride, out int truncatedLength) {
        minValue = 0L;
        stride = 0;
        truncatedLength = 0;
        // Every sub-product over a disjoint subset U of the bag has lane-j sum C(|U|, j) <= C(N, j). Proving
        // C(N, j) < Modulus for every j <= drawCount guarantees no intermediate or final coefficient ever wraps.
        for (var j = 0; (j <= drawCount); ++j) {
            var count = Combinatorics.Binomial(
                k: j,
                n: totalItems
            );

            if (count >= NumberTheoreticTransform.Modulus) {
                throw new OverflowException(message: $"C({totalItems}, {j}) = {count} reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
            }
        }

        if (drawCount == totalItems) {
            var sum = 0L;

            foreach (var (value, multiplicity) in groups) {
                sum = checked((sum + checked((value * multiplicity))));
            }

            return Term(
                exponent: sum,
                weight: 1UL
            );
        }

        if (groups.Length == 1) {
            return Term(
                exponent: checked((groups[0].Value * drawCount)),
                weight: Combinatorics.Binomial(
                    k: drawCount,
                    n: totalItems
                )
            );
        }

        // Shift all values by minValue so every shifted item is >= 0. In Kronecker encoding (y = z^stride, x = z),
        // any sum of <= drawCount distinct items from disjoint subsets lies in [0, maxSum] < stride, so no carry
        // ever crosses into lane j <= drawCount.
        minValue = groups[0].Value;
        var remaining = drawCount;
        var maxShiftedSum = 0L;

        for (var g = (groups.Length - 1); ((g >= 0) && (remaining > 0)); --g) {
            var take = Math.Min(
                val1: remaining,
                val2: groups[g].Multiplicity
            );

            maxShiftedSum = checked((maxShiftedSum + checked((take * checked((groups[g].Value - minValue))))));
            remaining -= take;
        }

        var strideLong = checked((maxShiftedSum + 1L));
        var truncatedLengthLong = checked((((long)(drawCount + 1)) * strideLong));

        // The result spans one lane (the dense door); the scratch table spans every lane up to the draw count.
        stride = DenseLength(span: strideLong, what: "bag-draw");

        if (truncatedLengthLong > MaxBagKroneckerLength) {
            throw new OverflowException(message: $"The bag-draw Kronecker table length ({truncatedLengthLong}) exceeds {MaxBagKroneckerLength}.");
        }

        truncatedLength = ((int)truncatedLengthLong);

        var sparseWork = (((long)groups.Length) * drawCount * stride);

        if (sparseWork > maxWork) {
            throw new OverflowException(message: $"The bag draw needs {sparseWork} table updates, more than the {maxWork} allowed.");
        }
        // The answer's least exponent, which the table's lane is offset by.
        _ = checked((drawCount * minValue));

        return null;
    }
    private static GeneratingFunction FromSortedBagGroups(ReadOnlySpan<(long Value, int Multiplicity)> groups, int totalItems, int drawCount, NumberTheoreticTransformPlan? plan, long maxWork) {
        if (SettleBagDraw(drawCount: drawCount, groups: groups, maxWork: maxWork, minValue: out var minValue, stride: out var stride, totalItems: totalItems,
            truncatedLength: out var truncatedLength) is { } closed) {
            return closed;
        }

        // When no explicit NTT plan is requested and the sparse bivariate factor update is below the NTT crossover,
        // multiply each sparse (1 + y * x^shifted)^multiplicity factor directly in-place using a single pooled or
        // stack-allocated table (zero intermediate allocations, exact in ulong since C(N, j) < Modulus < 2^62).
        var sparseWork = (((long)groups.Length) * drawCount * stride);

        if ((plan is null) && (sparseWork <= 131_072L)) {
            return FromSortedBagGroupsSparse(
                drawCount: drawCount,
                groups: groups,
                minValue: minValue,
                stride: stride,
                truncatedLength: truncatedLength
            );
        }

        // Build each group's leaf polynomial (1 + y * x^shifted)^multiplicity truncated to y^drawCount.
        var factors = new (ulong[] Coefficients, int YDegree)[groups.Length];

        for (var g = 0; (g < groups.Length); ++g) {
            var shifted = ((int)(groups[g].Value - minValue));
            var multiplicity = groups[g].Multiplicity;
            var yDeg = Math.Min(
                val1: multiplicity,
                val2: drawCount
            );
            var maxIndex = checked((yDeg * (stride + shifted)));
            var coefficients = new ulong[(maxIndex + 1)];

            for (var j = 0; (j <= yDeg); ++j) {
                coefficients[(j * (stride + shifted))] = Combinatorics.Binomial(
                    k: j,
                    n: multiplicity
                );
            }

            factors[g] = (coefficients, yDeg);
        }

        // Balanced binary product tree: multiply adjacent pairs via NTT and truncate y-degree past drawCount.
        var activeCount = factors.Length;

        while (activeCount > 1) {
            var nextCount = 0;

            for (var i = 0; (i < activeCount); i += 2) {
                if ((i + 1) == activeCount) {
                    factors[nextCount++] = factors[i];

                    continue;
                }

                var left = factors[i];
                var right = factors[(i + 1)];
                var combinedY = Math.Min(
                    val1: drawCount,
                    val2: (left.YDegree + right.YDegree)
                );
                var convLength = (((long)left.Coefficients.Length) + right.Coefficients.Length - 1L);
                var keepLength = ((int)Math.Min(
                    val1: convLength,
                    val2: (((long)(combinedY + 1)) * stride)
                ));
                var requiredNtt = RequiredNttLength(outputSpan: convLength);
                var useExplicitPlan = ((plan is not null) && ((activeCount == 2) || (plan.Length == requiredNtt)));
                var resolvedPlan = GetPlan(
                    length: requiredNtt,
                    parameterName: nameof(plan),
                    plan: (useExplicitPlan ? plan : null)
                );
                var merged = new ulong[keepLength];

                ConvolveSpans(
                    destination: merged,
                    left: left.Coefficients,
                    nttLength: resolvedPlan.Length,
                    plan: resolvedPlan,
                    right: right.Coefficients
                );

                // Trim trailing zeros so higher levels of the product tree stay as short as possible.
                var lastNonZero = (merged.Length - 1);

                while ((lastNonZero > 0) && (merged[lastNonZero] == 0UL)) {
                    --lastNonZero;
                }

                factors[nextCount++] = (((lastNonZero + 1) == merged.Length)
                    ? merged
                    : merged[..(lastNonZero + 1)], combinedY);
            }

            activeCount = nextCount;
        }

        var root = factors[0].Coefficients;
        var laneStart = (drawCount * stride);

        if (laneStart >= root.Length) {
            return Zero;
        }

        var laneLength = Math.Min(
            val1: stride,
            val2: (root.Length - laneStart)
        );

        return FromTrimmedSpan(
            offset: checked((drawCount * minValue)),
            values: root.AsSpan(
                length: laneLength,
                start: laneStart
            )
        );
    }
    private static GeneratingFunction FromSortedBagGroupsSparse(
        ReadOnlySpan<(long Value, int Multiplicity)> groups,
        long minValue,
        int drawCount,
        int stride,
        int truncatedLength
    ) {
        ulong[]? rented = null;
        var table = ((truncatedLength <= StackScratchCeiling)
            ? stackalloc ulong[truncatedLength]
            : (rented = ArrayPool<ulong>.Shared.Rent(minimumLength: truncatedLength)).AsSpan(start: 0, length: truncatedLength));

        try {
            table.Clear();
            table[0] = 1UL;

            var maxSumPerLane = ((drawCount < 64)
                ? stackalloc int[(drawCount + 1)]
                : new int[(drawCount + 1)]);

            maxSumPerLane.Fill(value: -1);
            maxSumPerLane[0] = 0;

            var currentMaxY = 0;
            var binomBuffer = ((drawCount < 64)
                ? stackalloc ulong[(drawCount + 1)]
                : new ulong[(drawCount + 1)]);

            for (var g = 0; (g < groups.Length); ++g) {
                var shifted = ((int)(groups[g].Value - minValue));
                var multiplicity = groups[g].Multiplicity;
                var yDeg = Math.Min(val1: multiplicity, val2: drawCount);

                for (var j = 1; (j <= yDeg); ++j) {
                    binomBuffer[j] = Combinatorics.Binomial(k: j, n: multiplicity);
                }

                var nextMaxY = Math.Min(val1: drawCount, val2: (currentMaxY + yDeg));

                for (var r = nextMaxY; (r >= 1); --r) {
                    var jMin = Math.Max(val1: 1, val2: (r - currentMaxY));
                    var jMax = Math.Min(val1: yDeg, val2: r);
                    var dstOffset = (r * stride);
                    var dstMax = maxSumPerLane[r];

                    for (var j = jMin; (j <= jMax); ++j) {
                        var srcLane = (r - j);
                        var srcMax = maxSumPerLane[srcLane];

                        if (srcMax < 0) { continue; }

                        var srcOffset = (srcLane * stride);
                        var shiftJ = (j * shifted);
                        var coeff = binomBuffer[j];

                        if (coeff == 1UL) {
                            for (var s = 0; (s <= srcMax); ++s) {
                                table[(dstOffset + s + shiftJ)] += table[(srcOffset + s)];
                            }
                        } else {
                            for (var s = 0; (s <= srcMax); ++s) {
                                var v = table[(srcOffset + s)];

                                if (v != 0UL) {
                                    table[(dstOffset + s + shiftJ)] += (v * coeff);
                                }
                            }
                        }

                        var candidateMax = (srcMax + shiftJ);

                        if (candidateMax > dstMax) { dstMax = candidateMax; }
                    }

                    maxSumPerLane[r] = dstMax;
                }

                currentMaxY = nextMaxY;
            }

            var laneStart = (drawCount * stride);
            var sliceLength = (maxSumPerLane[drawCount] + 1);

            if (sliceLength <= 0) {
                return Zero;
            }

            return FromTrimmedSpan(
                offset: checked((drawCount * minValue)),
                values: table.Slice(start: laneStart, length: sliceLength)
            );
        } finally {
            if (rented is not null) {
                ArrayPool<ulong>.Shared.Return(array: rented);
            }
        }
    }

    /// <summary>Adds two generating functions (unweighted mixture of two outcome distributions).</summary>
    /// <param name="left">The first generating function.</param>
    /// <param name="right">The second generating function.</param>
    /// <returns>The coefficientwise sum.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    /// <exception cref="OverflowException">The combined span exceeds <see cref="MaxDenseSpan"/> or the combined total weight reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>.</exception>
    public static GeneratingFunction Add(GeneratingFunction left, GeneratingFunction right) {
        ArgumentNullException.ThrowIfNull(argument: left);
        ArgumentNullException.ThrowIfNull(argument: right);

        if (left.IsZero) { return right; }
        if (right.IsZero) { return left; }

        if ((((UInt128)left.m_totalWeight) + right.m_totalWeight) >= NumberTheoreticTransform.Modulus) {
            throw new OverflowException(message: $"The sum's total weight reaches or exceeds NumberTheoreticTransform.Modulus ({NumberTheoreticTransform.Modulus}).");
        }

        var min = Math.Min(val1: left.MinExponent, val2: right.MinExponent);
        var max = Math.Max(val1: left.MaxExponent, val2: right.MaxExponent);
        var result = new ulong[DenseLength(span: checked(((max - min) + 1L)), what: "sum")];
        var leftShift = ((int)(left.m_offset - min));
        var rightShift = ((int)(right.m_offset - min));

        for (var i = 0; (i < left.m_coefficients.Length); ++i) {
            result[(leftShift + i)] = left.m_coefficients[i];
        }
        for (var i = 0; (i < right.m_coefficients.Length); ++i) {
            result[(rightShift + i)] += right.m_coefficients[i];
        }

        return FromTrimmedSpan(
            offset: min,
            values: result
        );
    }
    /// <summary>Multiplies two generating functions through <see cref="NumberTheoreticTransform.Convolve"/>: the exact
    /// distribution of the sum of two independent parts.</summary>
    /// <param name="left">The first generating function.</param>
    /// <param name="right">The second generating function.</param>
    /// <param name="plan">Optional prebuilt NTT plan whose length is at least the next power of two above
    /// <c>left.SpanLength + right.SpanLength - 1</c>.</param>
    /// <returns>The exact product.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="plan"/> is too short for the product.</exception>
    /// <exception cref="OverflowException">The product's total weight reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/> or its span exceeds <see cref="MaxDenseSpan"/>.</exception>
    public static GeneratingFunction Multiply(GeneratingFunction left, GeneratingFunction right, NumberTheoreticTransformPlan? plan = null) {
        ArgumentNullException.ThrowIfNull(argument: left);
        ArgumentNullException.ThrowIfNull(argument: right);

        return MultiplyCore(
            left: left,
            maxExponent: null,
            plan: plan,
            right: right
        );
    }
    /// <summary>Multiplies two generating functions, keeping only terms with exponent at most <paramref name="maxExponent"/>.</summary>
    /// <param name="left">The first generating function.</param>
    /// <param name="right">The second generating function.</param>
    /// <param name="maxExponent">The inclusive highest exponent retained.</param>
    /// <param name="plan">Optional prebuilt NTT plan.</param>
    /// <returns>The exact truncated product.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="left"/> or <paramref name="right"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="plan"/> is too short for the truncated product.</exception>
    /// <exception cref="OverflowException">The contributing weights' product reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/>.</exception>
    public static GeneratingFunction MultiplyTruncated(GeneratingFunction left, GeneratingFunction right, long maxExponent, NumberTheoreticTransformPlan? plan = null) {
        ArgumentNullException.ThrowIfNull(argument: left);
        ArgumentNullException.ThrowIfNull(argument: right);

        return MultiplyCore(
            left: left,
            maxExponent: maxExponent,
            plan: plan,
            right: right
        );
    }

    /// <summary>Returns the exact coefficient at <paramref name="exponent"/>.</summary>
    public ulong CountAt(long exponent) => this[exponent];
    /// <summary>Returns the exact sum of coefficients at or above <paramref name="minimum"/>.</summary>
    /// <param name="minimum">The inclusive lower bound on the outcome.</param>
    /// <returns>The exact tail weight.</returns>
    public ulong CountAtLeast(long minimum) {
        if (m_coefficients.Length == 0) {
            return 0UL;
        }
        if (minimum <= m_offset) {
            return m_totalWeight;
        }

        var delta = (minimum - m_offset);

        return ((delta >= m_coefficients.Length) ? 0UL : (m_totalWeight - Measured().Prefix[((int)delta)]));
    }
    /// <summary>Returns the exact sum of coefficients at or below <paramref name="maximum"/>.</summary>
    /// <param name="maximum">The inclusive upper bound on the outcome.</param>
    /// <returns>The exact cumulative weight.</returns>
    public ulong CountAtMost(long maximum) {
        if ((m_coefficients.Length == 0) || (maximum < m_offset)) {
            return 0UL;
        }

        var delta = (maximum - m_offset);

        return ((delta >= (m_coefficients.Length - 1)) ? m_totalWeight : Measured().Prefix[(((int)delta) + 1)]);
    }
    /// <summary>Returns the exact sum of coefficients in the inclusive range <c>[minimum, maximum]</c>.</summary>
    /// <param name="minimum">The inclusive lower bound.</param>
    /// <param name="maximum">The inclusive upper bound.</param>
    /// <returns>The exact weight in the range; zero when <paramref name="maximum"/> precedes <paramref name="minimum"/>.</returns>
    public ulong CountBetween(long minimum, long maximum) {
        if ((m_coefficients.Length == 0) || (maximum < minimum) || (maximum < m_offset)) {
            return 0UL;
        }

        var maxExp = MaxExponent;

        if (minimum > maxExp) {
            return 0UL;
        }

        var first = ((minimum <= m_offset) ? 0 : ((int)(minimum - m_offset)));
        var last = ((maximum >= maxExp) ? (m_coefficients.Length - 1) : ((int)(maximum - m_offset)));
        var prefix = Measured().Prefix;

        return (prefix[(last + 1)] - prefix[first]);
    }
    /// <summary>Returns the exact expected value <c>(sum_k k * c_k) / TotalWeight</c> as a reduced <see cref="Rational"/>.</summary>
    /// <returns>The exact rational expectation.</returns>
    /// <exception cref="InvalidOperationException">This is <see cref="Zero"/>, which has zero total weight.</exception>
    public Rational ExpectedValue() {
        if (m_totalWeight == 0UL) {
            throw new InvalidOperationException(message: "The zero generating function has no expected value.");
        }

        return new(
            Denominator: new BigInteger(value: m_totalWeight),
            Numerator: ((BigInteger)Measured().First)
        );
    }
    /// <summary>Raises this generating function to a non-negative integer power through NTT repeated squaring: one
    /// forward transform, pointwise binary exponentiation in Montgomery form (<see cref="ScaledResidueRing64.Power"/>),
    /// and one inverse transform.</summary>
    /// <param name="exponent">The non-negative power; zero returns <see cref="One"/>.</param>
    /// <param name="plan">Optional prebuilt NTT plan whose length is at least the next power of two above
    /// <c>(SpanLength - 1) * exponent + 1</c>.</param>
    /// <returns>The exact <paramref name="exponent"/>-th power.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="exponent"/> is negative.</exception>
    /// <exception cref="ArgumentException"><paramref name="plan"/> is too short for the power.</exception>
    /// <exception cref="OverflowException">The resulting total weight reaches or exceeds <see cref="NumberTheoreticTransform.Modulus"/> or the span exceeds <see cref="MaxDenseSpan"/>.</exception>
    public GeneratingFunction Pow(int exponent, NumberTheoreticTransformPlan? plan = null) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: exponent);

        if (exponent == 0) {
            return One;
        }
        if (IsZero) {
            return Zero;
        }
        if (exponent == 1) {
            return this;
        }

        RequireExactPower(
            baseTotal: m_totalWeight,
            exponent: exponent
        );

        var resultOffset = checked((m_offset * exponent));

        if (m_coefficients.Length == 1) {
            var ring = NumberTheoreticTransform.Ring;
            var powered = ring.Decode(value: ring.Power(
                exponent: ((ulong)exponent),
                value: ring.Encode(value: m_coefficients[0])
            ));

            return new(
                offset: resultOffset,
                totalWeight: powered,
                trimmed: [powered]
            );
        }

        var outputSpan = DenseLength(span: checked(((((long)(m_coefficients.Length - 1)) * exponent) + 1L)), what: "power");
        var requiredLength = RequiredNttLength(outputSpan: outputSpan);
        var resolvedPlan = GetPlan(
            length: requiredLength,
            parameterName: nameof(plan),
            plan: plan
        );
        var nttLength = resolvedPlan.Length;
        var result = new ulong[outputSpan];
        var montgomery = NumberTheoreticTransform.Ring;

        if (nttLength <= StackScratchCeiling) {
            Span<ulong> buffer = stackalloc ulong[nttLength];

            m_coefficients.CopyTo(destination: buffer);
            buffer[m_coefficients.Length..].Clear();
            NumberTheoreticTransform.Forward(
                plan: resolvedPlan,
                values: buffer
            );

            for (var i = 0; (i < nttLength); ++i) {
                buffer[i] = montgomery.Decode(value: montgomery.Power(
                    exponent: ((ulong)exponent),
                    value: montgomery.Encode(value: buffer[i])
                ));
            }

            NumberTheoreticTransform.Inverse(
                plan: resolvedPlan,
                values: buffer
            );
            buffer[..result.Length].CopyTo(destination: result);
        } else {
            var rented = ArrayPool<ulong>.Shared.Rent(minimumLength: nttLength);

            try {
                var buffer = rented.AsSpan(length: nttLength, start: 0);

                m_coefficients.CopyTo(destination: buffer);
                buffer[m_coefficients.Length..].Clear();
                NumberTheoreticTransform.Forward(
                    plan: resolvedPlan,
                    values: buffer
                );

                for (var i = 0; (i < nttLength); ++i) {
                    buffer[i] = montgomery.Decode(value: montgomery.Power(
                        exponent: ((ulong)exponent),
                        value: montgomery.Encode(value: buffer[i])
                    ));
                }

                NumberTheoreticTransform.Inverse(
                    plan: resolvedPlan,
                    values: buffer
                );
                buffer[..result.Length].CopyTo(destination: result);
            } finally {
                ArrayPool<ulong>.Shared.Return(array: rented);
            }
        }

        return FromTrimmedSpan(
            offset: resultOffset,
            values: result
        );
    }
    /// <summary>Raises this generating function to a non-negative integer power by repeated squaring in coefficient
    /// space, truncating every intermediate product past <paramref name="maxExponent"/>.</summary>
    /// <param name="exponent">The non-negative power; zero returns <see cref="One"/> (or <see cref="Zero"/> if <paramref name="maxExponent"/> is negative).</param>
    /// <param name="maxExponent">The inclusive highest exponent retained.</param>
    /// <param name="plan">Optional prebuilt NTT plan.</param>
    /// <returns>The exact power truncated to exponents at most <paramref name="maxExponent"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="exponent"/> is negative.</exception>
    public GeneratingFunction PowTruncated(int exponent, long maxExponent, NumberTheoreticTransformPlan? plan = null) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: exponent);

        if (exponent == 0) {
            return ((0L <= maxExponent)
                ? One
                : Zero
            );
        }
        if (IsZero) {
            return Zero;
        }
        if (exponent == 1) {
            return Truncate(maxExponent: maxExponent);
        }

        // For non-negative offsets, dropping terms past maxExponent before squaring preserves every term <= maxExponent;
        // for negative offsets a high term can combine with a negative term to land below maxExponent, so compute the
        // exact power and truncate once.
        if (m_offset < 0L) {
            return Pow(
                exponent: exponent,
                plan: plan
            ).Truncate(maxExponent: maxExponent);
        }

        var result = One;
        var power = Truncate(maxExponent: maxExponent);
        var remaining = exponent;

        while (remaining > 0) {
            if ((remaining & 1) != 0) {
                result = MultiplyTruncated(
                    left: result,
                    maxExponent: maxExponent,
                    plan: plan,
                    right: power
                );
                if (result.IsZero) {
                    return Zero;
                }
            }

            remaining >>= 1;
            if (remaining > 0) {
                power = MultiplyTruncated(
                    left: power,
                    maxExponent: maxExponent,
                    plan: plan,
                    right: power
                );
                if (power.IsZero) {
                    return Zero;
                }
            }
        }

        return result;
    }
    /// <summary>Returns the exact probability <c>CountAt(exponent) / TotalWeight</c> as a reduced <see cref="Rational"/>.</summary>
    /// <param name="exponent">The outcome value.</param>
    /// <returns>The exact probability, or <see cref="Rational.Zero"/> for <see cref="Zero"/>.</returns>
    public Rational Probability(long exponent) => ((m_totalWeight == 0UL)
        ? Rational.Zero
        : new(
            Denominator: new BigInteger(value: m_totalWeight),
            Numerator: new BigInteger(value: this[exponent])
        )
    );
    /// <summary>Returns the exact tail probability <c>P(X >= minimum)</c> as a reduced <see cref="Rational"/>.</summary>
    public Rational ProbabilityAtLeast(long minimum) => ((m_totalWeight == 0UL)
        ? Rational.Zero
        : new(
            Denominator: new BigInteger(value: m_totalWeight),
            Numerator: new BigInteger(value: CountAtLeast(minimum: minimum))
        )
    );
    /// <summary>Returns the exact cumulative probability <c>P(X &lt;= maximum)</c> as a reduced <see cref="Rational"/>.</summary>
    public Rational ProbabilityAtMost(long maximum) => ((m_totalWeight == 0UL)
        ? Rational.Zero
        : new(
            Denominator: new BigInteger(value: m_totalWeight),
            Numerator: new BigInteger(value: CountAtMost(maximum: maximum))
        )
    );
    /// <summary>Returns the exact interval probability <c>P(minimum &lt;= X &lt;= maximum)</c> as a reduced <see cref="Rational"/>.</summary>
    public Rational ProbabilityBetween(long minimum, long maximum) => ((m_totalWeight == 0UL)
        ? Rational.Zero
        : new(
            Denominator: new BigInteger(value: m_totalWeight),
            Numerator: new BigInteger(value: CountBetween(maximum: maximum, minimum: minimum))
        )
    );
    /// <summary>Returns the exact expected value rounded once to a fixed-point value with
    /// <paramref name="fractionBitCount"/> fraction bits, ties to even (<see cref="FixedPointRounding.RoundRational"/>).</summary>
    /// <param name="fractionBitCount">The fraction bits of the result: zero for the nearest integer, sixteen for a
    /// Q48.16 raw value.</param>
    /// <returns>The rounded expected value, or <c>0</c> for <see cref="Zero"/>.</returns>
    public long RoundedExpectedValue(int fractionBitCount = 0) => ((m_totalWeight == 0UL)
        ? 0L
        : ((long)FixedPointRounding.RoundRational(
            denominator: m_totalWeight,
            fractionBitCount: fractionBitCount,
            numerator: Measured().First
        )));
    /// <summary>Multiplies this generating function by <c>x^delta</c>, shifting every outcome by <paramref name="delta"/>
    /// without allocating.</summary>
    /// <param name="delta">The exponent shift.</param>
    /// <returns>The shifted generating function.</returns>
    public GeneratingFunction Shift(long delta) => ((IsZero || (delta == 0L))
        ? this
        : new(
            offset: checked((m_offset + delta)),
            totalWeight: m_totalWeight,
            trimmed: m_coefficients
        )
    );
    /// <summary>Drops all terms whose exponent exceeds <paramref name="maxExponent"/>.</summary>
    /// <param name="maxExponent">The inclusive highest exponent kept.</param>
    /// <returns>The truncated generating function.</returns>
    public GeneratingFunction Truncate(long maxExponent) {
        if ((m_coefficients.Length == 0) || (maxExponent < m_offset)) {
            return Zero;
        }
        if (maxExponent >= MaxExponent) {
            return this;
        }

        return FromTrimmedSpan(
            offset: m_offset,
            values: m_coefficients.AsSpan(
                length: ((int)((maxExponent - m_offset) + 1L)),
                start: 0
            )
        );
    }
    /// <summary>Keeps only terms whose exponent lies in the inclusive range <c>[minExponent, maxExponent]</c>.</summary>
    /// <param name="minExponent">The inclusive lowest exponent kept.</param>
    /// <param name="maxExponent">The inclusive highest exponent kept.</param>
    /// <returns>The truncated generating function.</returns>
    public GeneratingFunction Truncate(long minExponent, long maxExponent) {
        if ((m_coefficients.Length == 0) || (maxExponent < minExponent) || (maxExponent < m_offset) || (minExponent > MaxExponent)) {
            return Zero;
        }
        if ((minExponent <= m_offset) && (maxExponent >= MaxExponent)) {
            return this;
        }

        var start = ((minExponent <= m_offset) ? 0 : ((int)(minExponent - m_offset)));
        var end = ((maxExponent >= MaxExponent) ? (m_coefficients.Length - 1) : ((int)(maxExponent - m_offset)));

        return FromTrimmedSpan(
            offset: (m_offset + start),
            values: m_coefficients.AsSpan(
                length: ((end - start) + 1),
                start: start
            )
        );
    }

    /// <inheritdoc/>
    public bool Equals(GeneratingFunction? other) => (
        (other is not null) &&
        (m_offset == other.m_offset) &&
        (m_totalWeight == other.m_totalWeight) &&
        SequenceEqualityComparer<ulong>.Instance.Equals(
            x: m_coefficients,
            y: other.m_coefficients
        )
    );
    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(other: (obj as GeneratingFunction));
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(
        value1: m_offset,
        value2: SequenceHash.Of(elements: ((ReadOnlySpan<ulong>)m_coefficients))
    );
    /// <inheritdoc/>
    public override string ToString() {
        if (IsZero) {
            return "0";
        }

        var builder = new StringBuilder();

        for (var i = 0; (i < m_coefficients.Length); ++i) {
            var coefficient = m_coefficients[i];

            if (coefficient == 0UL) {
                continue;
            }
            if (builder.Length > 0) {
                _ = builder.Append(value: " + ");
            }

            var exponent = (m_offset + i);

            if (exponent == 0L) {
                _ = builder.Append(value: coefficient.ToString(provider: CultureInfo.InvariantCulture));
            } else {
                if (coefficient != 1UL) {
                    _ = builder.Append(value: coefficient.ToString(provider: CultureInfo.InvariantCulture)).Append(value: '*');
                }

                _ = builder.Append(value: 'x');
                if (exponent != 1L) {
                    _ = builder.Append(value: '^').Append(value: exponent.ToString(provider: CultureInfo.InvariantCulture));
                }
            }
        }

        return builder.ToString();
    }

    /// <summary>Tests two generating functions for exact equality.</summary>
    public static bool operator ==(GeneratingFunction? left, GeneratingFunction? right) => (left?.Equals(other: right) ?? (right is null));
    /// <summary>Tests two generating functions for inequality.</summary>
    public static bool operator !=(GeneratingFunction? left, GeneratingFunction? right) => !(left == right);
    /// <summary>Adds two generating functions.</summary>
    public static GeneratingFunction operator +(GeneratingFunction left, GeneratingFunction right) => Add(
        left: left,
        right: right
    );
    /// <summary>Multiplies two generating functions through <see cref="NumberTheoreticTransform"/>.</summary>
    public static GeneratingFunction operator *(GeneratingFunction left, GeneratingFunction right) => Multiply(
        left: left,
        right: right
    );
}
