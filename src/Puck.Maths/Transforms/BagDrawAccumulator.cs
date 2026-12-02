namespace Puck.Maths;

/// <summary>
/// The without-replacement bag-draw distribution of a bag that changes one item at a time, kept by exact polynomial
/// arithmetic instead of rebuilt: the bag's bivariate generating function <c>prod_i (1 + y * x^(v_i))</c>, truncated
/// past <c>y^drawCount</c>, is multiplied by <c>(1 + y * x^v)</c> when an item of value <c>v</c> joins and divided by
/// it when one leaves. Each change costs one pass over the table, <c>O(drawCount * drawCount * (Maximum - Minimum))</c>
/// word updates, however many items the bag holds, where <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/>
/// pays for every distinct value again.
/// </summary>
/// <remarks>
/// <para>
/// <b>Exactness.</b> The table is kept in the ring of 64-bit words, where multiplying by <c>(1 + y * x^v)</c> and
/// dividing by it are exact inverses (the factor's constant term is one, so the division is the lane-by-lane
/// recurrence <c>Q_r = P_r - x^v * Q_(r-1)</c>). Every coefficient a bag the construction admits holds is a count
/// below <see cref="NumberTheoreticTransform.Modulus"/>, so once the bag is one the construction admits the words are
/// the true counts again, whatever the bag passed through on the way.
/// </para>
/// <para>
/// <b>One answer.</b> <see cref="Distribution"/> decides refusals and closed forms through the same settlement the
/// construction uses, and reads the drawn lane off the table, so for every bag it answers exactly what
/// <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/> answers
/// for the same items, an <see cref="OverflowException"/> included.
/// </para>
/// <para>An instance is not safe for concurrent use.</para>
/// </remarks>
public sealed class BagDrawAccumulator {
    // Lanes 0 through DrawCount, each m_width words: lane r, column e counts the r-item sub-bags whose values less
    // r * Minimum sum to e.
    private readonly ulong[] m_table;
    // How many items of each value the bag holds, by value less Minimum.
    private readonly int[] m_counts;
    private readonly int m_range;
    private readonly int m_width;
    private (long Value, int Multiplicity)[] m_groups = [];
    private int m_distinct;

    /// <summary>Initializes a new instance of the <see cref="BagDrawAccumulator"/> class holding the empty bag, with
    /// room for items valued from <paramref name="minimum"/> through <paramref name="maximum"/>.</summary>
    /// <param name="drawCount">The number of items drawn without replacement; must be non-negative.</param>
    /// <param name="minimum">The least item value the bag can hold.</param>
    /// <param name="maximum">The greatest item value the bag can hold; at least <paramref name="minimum"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="drawCount"/> is negative, or
    /// <paramref name="maximum"/> is below <paramref name="minimum"/>.</exception>
    /// <exception cref="OverflowException">The table (<see cref="TableLength"/>) or the value range would exceed
    /// <see cref="Array.MaxLength"/>.</exception>
    public BagDrawAccumulator(int drawCount, long minimum, long maximum) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: drawCount);
        ArgumentOutOfRangeException.ThrowIfLessThan(other: minimum, paramName: nameof(maximum), value: maximum);
        var length = TableLength(drawCount: drawCount, maximum: maximum, minimum: minimum);

        if ((length > Array.MaxLength) || ((((Int128)maximum) - minimum) >= Array.MaxLength)) {
            throw new OverflowException(message: $"A bag-draw table for values {minimum} through {maximum} exceeds the largest array.");
        }
        DrawCount = drawCount;
        Minimum = minimum;
        Maximum = maximum;
        m_range = (int)(maximum - minimum);
        m_width = ((drawCount * m_range) + 1);
        m_table = new ulong[length];
        m_table[0] = 1UL;
        m_counts = new int[(m_range + 1)];
    }

    /// <summary>Gets the number of items drawn without replacement.</summary>
    public int DrawCount { get; }
    /// <summary>Gets the least item value the bag can hold.</summary>
    public long Minimum { get; }
    /// <summary>Gets the greatest item value the bag can hold.</summary>
    public long Maximum { get; }
    /// <summary>Gets the number of items the bag holds.</summary>
    public int Count { get; private set; }

    /// <summary>Returns the words an accumulator's table takes: one lane per drawn count from zero through
    /// <paramref name="drawCount"/>, each <c>drawCount * (maximum - minimum) + 1</c> wide.</summary>
    /// <param name="drawCount">The number of items drawn; must be non-negative.</param>
    /// <param name="minimum">The least item value.</param>
    /// <param name="maximum">The greatest item value; at least <paramref name="minimum"/>.</param>
    /// <returns>The word count, saturating at <see cref="long.MaxValue"/>.</returns>
    public static long TableLength(int drawCount, long minimum, long maximum) {
        var width = ((((Int128)drawCount) * (((Int128)maximum) - minimum)) + 1);
        var length = (width * (((Int128)drawCount) + 1));

        return ((length > long.MaxValue) ? long.MaxValue : (long)length);
    }
    /// <summary>Returns whether the bag has room for an item of a value.</summary>
    /// <param name="value">The item's value.</param>
    /// <returns><see langword="true"/> when <paramref name="value"/> lies from <see cref="Minimum"/> through
    /// <see cref="Maximum"/>.</returns>
    public bool Holds(long value) => ((value >= Minimum) && (value <= Maximum));
    /// <summary>Adds one item, multiplying the generating function by <c>(1 + y * x^value)</c>.</summary>
    /// <param name="value">The item's value.</param>
    /// <exception cref="ArgumentOutOfRangeException">The bag has no room for <paramref name="value"/> (<see cref="Holds"/>).</exception>
    /// <exception cref="OverflowException">The bag already holds <see cref="int.MaxValue"/> items.</exception>
    public void Add(long value) {
        var shift = Shift(value: value);
        var count = checked((Count + 1));
        var table = m_table.AsSpan();

        // Each lane takes the one below it before that lane changes, so the lanes are walked downward.
        for (var lane = Math.Min(val1: DrawCount, val2: count); (lane >= 1); --lane) {
            var source = table.Slice(start: ((lane - 1) * m_width), length: (((lane - 1) * m_range) + 1));
            var destination = table.Slice(start: ((lane * m_width) + shift), length: source.Length);

            for (var column = 0; (column < source.Length); ++column) {
                destination[column] = unchecked((destination[column] + source[column]));
            }
        }
        if (m_counts[shift]++ == 0) {
            ++m_distinct;
        }
        Count = count;
    }
    /// <summary>Adds several items of one value, multiplying the generating function by <c>(1 + y * x^value)^multiplicity</c>
    /// in one pass of <c>O(min(multiplicity, DrawCount))</c> lane products.</summary>
    /// <param name="value">The items' value.</param>
    /// <param name="multiplicity">The number of items; must be non-negative.</param>
    /// <exception cref="ArgumentOutOfRangeException">The bag has no room for <paramref name="value"/> (<see cref="Holds"/>),
    /// or <paramref name="multiplicity"/> is negative.</exception>
    /// <exception cref="OverflowException">The bag would hold more than <see cref="int.MaxValue"/> items.</exception>
    public void Add(long value, int multiplicity) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: multiplicity);
        var shift = Shift(value: value);
        var count = checked((Count + multiplicity));
        var terms = Math.Min(val1: multiplicity, val2: DrawCount);

        if (multiplicity <= 1) {
            if (multiplicity == 1) { Add(value: value); }
            return;
        }
        // C(multiplicity, j) for every j a lane takes; a coefficient past a word is a bag no draw admits, which single
        // multiplications carry exactly in the ring instead.
        var binomials = ((terms < 64) ? stackalloc ulong[(terms + 1)] : new ulong[(terms + 1)]);

        try {
            for (var j = 1; (j <= terms); ++j) { binomials[j] = Combinatorics.Binomial(k: j, n: multiplicity); }
        } catch (OverflowException) {
            for (var item = 0; (item < multiplicity); ++item) { Add(value: value); }
            return;
        }
        var table = m_table.AsSpan();

        for (var lane = Math.Min(val1: DrawCount, val2: count); (lane >= 1); --lane) {
            for (var j = 1; (j <= Math.Min(val1: terms, val2: lane)); ++j) {
                var source = table.Slice(start: ((lane - j) * m_width), length: (((lane - j) * m_range) + 1));
                var destination = table.Slice(start: ((lane * m_width) + (j * shift)), length: source.Length);
                var coefficient = binomials[j];

                for (var column = 0; (column < source.Length); ++column) {
                    destination[column] = unchecked((destination[column] + (coefficient * source[column])));
                }
            }
        }
        if (m_counts[shift] == 0) {
            ++m_distinct;
        }
        m_counts[shift] += multiplicity;
        Count = count;
    }
    /// <summary>Removes one item, dividing the generating function by <c>(1 + y * x^value)</c> exactly.</summary>
    /// <param name="value">The item's value, which the bag holds.</param>
    /// <exception cref="ArgumentOutOfRangeException">The bag has no room for <paramref name="value"/> (<see cref="Holds"/>).</exception>
    /// <exception cref="InvalidOperationException">The bag holds no item of <paramref name="value"/>.</exception>
    public void Remove(long value) {
        var shift = Shift(value: value);

        if (m_counts[shift] == 0) {
            throw new InvalidOperationException(message: $"The bag holds no item of value {value}.");
        }
        var table = m_table.AsSpan();

        // Each lane subtracts the quotient already settled in the lane below it, so the lanes are walked upward.
        for (var lane = 1; (lane <= Math.Min(val1: DrawCount, val2: Count)); ++lane) {
            var quotient = table.Slice(start: ((lane - 1) * m_width), length: (((lane - 1) * m_range) + 1));
            var destination = table.Slice(start: ((lane * m_width) + shift), length: quotient.Length);

            for (var column = 0; (column < quotient.Length); ++column) {
                destination[column] = unchecked((destination[column] - quotient[column]));
            }
        }
        if (--m_counts[shift] == 0) {
            --m_distinct;
        }
        --Count;
    }
    /// <summary>Empties the bag.</summary>
    public void Clear() {
        Array.Clear(array: m_table);
        Array.Clear(array: m_counts);
        m_table[0] = 1UL;
        m_distinct = 0;
        Count = 0;
    }
    /// <summary>Returns the exact sum distribution of drawing <see cref="DrawCount"/> items without replacement from
    /// the bag as it stands: the answer <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/>
    /// gives for the same items and <paramref name="maxWork"/>.</summary>
    /// <param name="maxWork">The most bivariate table updates a rebuild of the distribution may make
    /// (<see cref="GeneratingFunction.BagDrawWork"/>); a bag whose rebuild needs more is refused, as the construction
    /// refuses it.</param>
    /// <returns>The distribution.</returns>
    /// <exception cref="OverflowException">The construction refuses the bag: a binomial total reaches
    /// <see cref="NumberTheoreticTransform.Modulus"/>, its table exceeds the construction's capacity, or its rebuild
    /// exceeds <paramref name="maxWork"/>.</exception>
    public GeneratingFunction Distribution(long maxWork = long.MaxValue) {
        if (DrawCount == 0) {
            return GeneratingFunction.One;
        }
        if ((Count == 0) || (DrawCount > Count)) {
            return GeneratingFunction.Zero;
        }
        if (m_groups.Length < m_distinct) {
            m_groups = new (long, int)[m_distinct];
        }
        var filled = 0;

        for (var shift = 0; (filled < m_distinct); ++shift) {
            if (m_counts[shift] != 0) {
                m_groups[filled++] = ((Minimum + shift), m_counts[shift]);
            }
        }
        if (GeneratingFunction.SettleBagDraw(drawCount: DrawCount, groups: m_groups.AsSpan(start: 0, length: filled), maxWork: maxWork, minValue: out var least,
            stride: out _, totalItems: Count, truncatedLength: out _) is { } closed) {
            return closed;
        }
        // The drawn lane, read from the least sum the bag can make: no sum of DrawCount items lies below it.
        var skip = (int)(DrawCount * (least - Minimum));

        return GeneratingFunction.FromTrimmedSpan(
            offset: (DrawCount * least),
            values: m_table.AsSpan(start: ((DrawCount * m_width) + skip), length: (m_width - skip))
        );
    }

    private int Shift(long value) => (Holds(value: value)
        ? (int)(value - Minimum)
        : throw new ArgumentOutOfRangeException(paramName: nameof(value), message: $"The bag holds values from {Minimum} through {Maximum}; {value} is outside them."));
}
