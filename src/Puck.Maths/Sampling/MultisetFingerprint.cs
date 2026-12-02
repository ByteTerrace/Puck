using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace Puck.Maths;

/// <summary>
/// An order-independent multiset fingerprint over <see cref="PrimeField64"/> with a proven Schwartz–Zippel collision
/// bound: for a multiset <c>{a_1, ..., a_n}</c>, evaluates the characteristic polynomial
/// <c>P(r) = prod_i (r - a_i) mod p</c> at a seeded random point <c>r</c> of the prime field <c>F_p</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Proven collision bound.</b> Distinct multisets <c>A</c> and <c>B</c> of reduced residues in <c>[0, p)</c> define
/// distinct monic polynomials <c>P_A(x) != P_B(x)</c> of degree at most <c>n = max(|A|, |B|)</c>. By the
/// Schwartz–Zippel lemma, over a uniformly sampled point <c>r</c> in <c>F_p</c>,
/// <c>Pr[P_A(r) == P_B(r)] &lt;= n / p</c> (and <c>(n - 1) / p</c> when <c>|A| == |B|</c>, since the leading
/// <c>x^n</c> terms cancel). Over <see cref="DefaultField"/> (<c>p = 4,611,105,476,287,922,177 &gt; 2^61.99</c>), a
/// 1000-element multiset collides with probability below <c>2.2 * 10^-16</c>. Unlike <see cref="MultisetDigest"/>,
/// whose bound is heuristic and which serves presentation change keys, this type is the sound choice for authority
/// hashes, key ledgers, board repetition checks and cross-machine verification.
/// </para>
/// <para>
/// <b>Zero-factor soundness.</b> An element whose residue equals <c>r</c> contributes a zero factor <c>(r - r) = 0</c>.
/// Multiplying directly by zero would collapse the running product and prevent later removal. The fingerprint instead
/// keeps the product of all nonzero factors (<see cref="Product"/>, always in <c>[1, p)</c>) alongside the count of
/// zero factors (<see cref="ZeroCount"/>) and the element count (<see cref="Count"/>). <see cref="Value"/> returns
/// <c>0</c> whenever <see cref="ZeroCount"/> is positive and <see cref="Product"/> otherwise, matching
/// <c>prod_i (r - a_i) mod p</c> identically while keeping <see cref="Add(ulong)"/>, <see cref="Remove(ulong)"/> and
/// <see cref="Union"/> exact inverses for every element in the field.
/// </para>
/// <para>
/// <b>Uninitialized default.</b> A default-initialized value carries <c>Field.Modulus == 0</c> and names no field;
/// every operation on it throws <see cref="InvalidOperationException"/>, following <see cref="PrimeField64"/>.
/// </para>
/// </remarks>
public readonly record struct MultisetFingerprint {
    private const int StackBatchCeiling = 256;

    /// <summary>Gets the default prime field (<see cref="NumberTheoreticTransform.Field"/>, modulus <c>262111 * 2^44 + 1</c>).</summary>
    public static PrimeField64 DefaultField => NumberTheoreticTransform.Field;

    private MultisetFingerprint(PrimeField64 field, ulong point, ulong product, int zeroCount, int count) {
        Field = field;
        Point = point;
        Product = product;
        ZeroCount = zeroCount;
        Count = count;
    }

    /// <summary>Gets the prime field the fingerprint is evaluated in.</summary>
    public PrimeField64 Field { get; }
    /// <summary>Gets the evaluation point <c>r</c> in <c>[0, Field.Modulus)</c>.</summary>
    public ulong Point { get; }
    /// <summary>Gets the product of all nonzero factors <c>(r - a_i) mod p</c>, in <c>[1, Field.Modulus)</c>.</summary>
    public ulong Product { get; }
    /// <summary>Gets how many elements currently in the multiset satisfy <c>a_i == r (mod p)</c>.</summary>
    public int ZeroCount { get; }
    /// <summary>Gets the total number of elements currently in the multiset.</summary>
    public int Count { get; }
    /// <summary>Gets the exact polynomial evaluation <c>prod_i (r - a_i) mod p</c>: zero when <see cref="ZeroCount"/> is
    /// positive, otherwise <see cref="Product"/>.</summary>
    /// <exception cref="InvalidOperationException">The fingerprint is default-initialized.</exception>
    public ulong Value {
        get {
            ThrowIfUninitialized();

            return ((ZeroCount == 0)
                ? Product
                : 0UL
            );
        }
    }

    private bool PrintMembers(StringBuilder builder) {
        builder.Append(value: "Modulus = ");
        builder.Append(value: Field.Modulus);
        builder.Append(value: ", Point = ");
        builder.Append(value: Point);
        builder.Append(value: ", Product = ");
        builder.Append(value: Product);
        builder.Append(value: ", ZeroCount = ");
        builder.Append(value: ZeroCount);
        builder.Append(value: ", Count = ");
        builder.Append(value: Count);

        return true;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfUninitialized() {
        if (Field.Modulus == 0UL) {
            ThrowUninitialized();
        }
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowUninitialized() =>
        throw new InvalidOperationException(message: "The multiset fingerprint is default-initialized; construct it with MultisetFingerprint.Empty or MultisetFingerprint.EmptyAt before using it.");

    /// <summary>Samples a uniformly random evaluation point <c>r</c> in <c>[0, DefaultField.Modulus)</c> from a seeded
    /// <see cref="Pcg32XshRr"/> stream through <see cref="BoundedRandomSampling.TrySampleWide{TSource}"/>.</summary>
    /// <param name="seed">The generator seed.</param>
    /// <param name="stream">The PCG stream id.</param>
    /// <returns>An unbiased point in <c>[0, DefaultField.Modulus)</c>.</returns>
    public static ulong SamplePoint(ulong seed, ulong stream = 0UL) => SamplePoint(
        field: DefaultField,
        seed: seed,
        stream: stream
    );
    /// <summary>Samples a uniformly random evaluation point <c>r</c> in <c>[0, field.Modulus)</c> from a seeded
    /// <see cref="Pcg32XshRr"/> stream through <see cref="BoundedRandomSampling.TrySampleWide{TSource}"/>.</summary>
    /// <param name="field">The prime field.</param>
    /// <param name="seed">The generator seed.</param>
    /// <param name="stream">The PCG stream id.</param>
    /// <returns>An unbiased point in <c>[0, field.Modulus)</c>.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="field"/> is default-initialized.</exception>
    public static ulong SamplePoint(PrimeField64 field, ulong seed, ulong stream = 0UL) {
        _ = field.One;

        var words = new DrawGeneratorWords<Pcg32XshRr>(generator: Pcg32XshRr.Create(
            state: seed,
            stream: stream
        ));
        var bound = ((UInt128)field.Modulus);

        while (true) {
            if (BoundedRandomSampling.TrySampleWide(
                exclusiveHigh: bound,
                maxAttempts: 64,
                reason: out _,
                source: ref words,
                value: out var candidate,
                words: out _
            )) {
                return ((ulong)candidate);
            }
        }
    }
    /// <summary>Creates the empty multiset fingerprint over <see cref="DefaultField"/> at the point derived from
    /// <paramref name="seed"/> and <paramref name="stream"/>.</summary>
    public static MultisetFingerprint Empty(ulong seed, ulong stream = 0UL) => EmptyAt(
        field: DefaultField,
        point: SamplePoint(
            field: DefaultField,
            seed: seed,
            stream: stream
        )
    );
    /// <summary>Creates the empty multiset fingerprint over <paramref name="field"/> at the point derived from
    /// <paramref name="seed"/> and <paramref name="stream"/>.</summary>
    public static MultisetFingerprint Empty(PrimeField64 field, ulong seed, ulong stream = 0UL) => EmptyAt(
        field: field,
        point: SamplePoint(
            field: field,
            seed: seed,
            stream: stream
        )
    );
    /// <summary>Creates the empty multiset fingerprint over <see cref="DefaultField"/> at an explicit evaluation point.</summary>
    /// <param name="point">The evaluation point in <c>[0, DefaultField.Modulus)</c>.</param>
    /// <returns>The empty fingerprint.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="point"/> is at or above <see cref="DefaultField"/>'s modulus.</exception>
    public static MultisetFingerprint EmptyAt(ulong point) => EmptyAt(
        field: DefaultField,
        point: point
    );
    /// <summary>Creates the empty multiset fingerprint over <paramref name="field"/> at an explicit evaluation point.</summary>
    /// <param name="field">The prime field.</param>
    /// <param name="point">The evaluation point in <c>[0, field.Modulus)</c>.</param>
    /// <returns>The empty fingerprint.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="field"/> is default-initialized.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="point"/> is at or above <paramref name="field"/>'s modulus.</exception>
    public static MultisetFingerprint EmptyAt(PrimeField64 field, ulong point) {
        _ = field.One;
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            other: field.Modulus,
            paramName: nameof(point),
            value: point
        );

        return new(
            count: 0,
            field: field,
            point: point,
            product: 1UL,
            zeroCount: 0
        );
    }

    /// <summary>Returns the fingerprint with one copy of <paramref name="element"/> added.</summary>
    /// <param name="element">The element word, reduced modulo <see cref="Field"/>.</param>
    /// <returns>The updated fingerprint.</returns>
    /// <exception cref="InvalidOperationException">The fingerprint is default-initialized.</exception>
    /// <exception cref="OverflowException">The element count overflows <see cref="int"/>.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public MultisetFingerprint Add(ulong element) {
        ThrowIfUninitialized();

        var reduced = Field.Reduce(value: element);
        var factor = Field.Subtract(
            left: Point,
            right: reduced
        );

        return ((factor == 0UL)
            ? new(
                count: checked((Count + 1)),
                field: Field,
                point: Point,
                product: Product,
                zeroCount: checked((ZeroCount + 1))
            )
            : new(
                count: checked((Count + 1)),
                field: Field,
                point: Point,
                product: Field.Multiply(
                    left: Product,
                    right: factor
                ),
                zeroCount: ZeroCount
            )
        );
    }
    /// <summary>Returns the fingerprint with one copy of signed <paramref name="element"/> added, folded into
    /// <c>[0, Field.Modulus)</c> via <see cref="PrimeField64.Reduce(long)"/>.</summary>
    public MultisetFingerprint Add(long element) {
        ThrowIfUninitialized();

        return Add(element: Field.Reduce(value: element));
    }
    /// <summary>Returns the fingerprint with every element of <paramref name="elements"/> added in a single
    /// Montgomery-form chain (<see cref="ScaledResidueRing64"/>), paying no hardware division in the product loop.</summary>
    /// <param name="elements">The elements to add.</param>
    /// <returns>The updated fingerprint.</returns>
    /// <exception cref="InvalidOperationException">The fingerprint is default-initialized.</exception>
    /// <exception cref="OverflowException">The element count overflows <see cref="int"/>.</exception>
    public MultisetFingerprint AddRange(ReadOnlySpan<ulong> elements) {
        ThrowIfUninitialized();

        if (elements.IsEmpty) {
            return this;
        }

        var nextCount = checked((Count + elements.Length));
        var ring = ((Field.Modulus == NumberTheoreticTransform.Modulus)
            ? NumberTheoreticTransform.Ring
            : new ScaledResidueRing64(modulus: Field.Modulus)
        );
        var modulus = ring.Modulus;
        var inverse = ring.ModulusInverse;
        var radixSquared = ring.RadixSquared;
        var pointEncoded = ring.Encode(value: Point);
        var product = ring.Encode(value: Product);
        var zeros = ZeroCount;

        for (var i = 0; (i < elements.Length); ++i) {
            var encodedElement = ScaledResidueRing64.Reduce(
                inverse: inverse,
                left: elements[i],
                modulus: modulus,
                right: radixSquared
            );
            var factorEncoded = ScaledResidueRing64.Subtract(
                left: pointEncoded,
                modulus: modulus,
                right: encodedElement
            );

            if (factorEncoded == 0UL) {
                zeros = checked((zeros + 1));
            } else {
                product = ScaledResidueRing64.Reduce(
                    inverse: inverse,
                    left: product,
                    modulus: modulus,
                    right: factorEncoded
                );
            }
        }

        return new(
            count: nextCount,
            field: Field,
            point: Point,
            product: ring.Decode(value: product),
            zeroCount: zeros
        );
    }
    /// <summary>Returns the fingerprint with one copy of <paramref name="element"/> removed, multiplying by the
    /// multiplicative inverse of <c>(r - element) mod p</c>.</summary>
    /// <param name="element">The element word, which the multiset holds.</param>
    /// <returns>The updated fingerprint.</returns>
    /// <exception cref="InvalidOperationException">The fingerprint is default-initialized, empty, or removing a zero-factor element when <see cref="ZeroCount"/> is zero.</exception>
    public MultisetFingerprint Remove(ulong element) {
        ThrowIfUninitialized();

        if (Count == 0) {
            throw new InvalidOperationException(message: "Cannot remove an element from an empty multiset fingerprint.");
        }

        var reduced = Field.Reduce(value: element);
        var factor = Field.Subtract(
            left: Point,
            right: reduced
        );

        if (factor == 0UL) {
            if (ZeroCount == 0) {
                throw new InvalidOperationException(message: "Cannot remove the evaluation-point element: its zero-factor count is already zero.");
            }

            return new(
                count: (Count - 1),
                field: Field,
                point: Point,
                product: Product,
                zeroCount: (ZeroCount - 1)
            );
        }

        return new(
            count: (Count - 1),
            field: Field,
            point: Point,
            product: Field.Multiply(
                left: Product,
                right: Field.Inverse(value: factor)
            ),
            zeroCount: ZeroCount
        );
    }
    /// <summary>Returns the fingerprint with one copy of signed <paramref name="element"/> removed.</summary>
    public MultisetFingerprint Remove(long element) {
        ThrowIfUninitialized();

        return Remove(element: Field.Reduce(value: element));
    }
    /// <summary>Returns the fingerprint with every element of <paramref name="elements"/> removed through a single
    /// field inversion over the product of all nonzero factors.</summary>
    /// <param name="elements">The elements to remove.</param>
    /// <returns>The updated fingerprint.</returns>
    /// <exception cref="InvalidOperationException">The fingerprint is default-initialized, holds fewer elements than <paramref name="elements"/>, or removes more zero-factor elements than <see cref="ZeroCount"/>.</exception>
    public MultisetFingerprint RemoveRange(ReadOnlySpan<ulong> elements) {
        ThrowIfUninitialized();

        if (elements.IsEmpty) {
            return this;
        }
        if (elements.Length > Count) {
            throw new InvalidOperationException(message: $"Cannot remove {elements.Length} element(s) from a multiset fingerprint holding {Count}.");
        }

        var ring = ((Field.Modulus == NumberTheoreticTransform.Modulus)
            ? NumberTheoreticTransform.Ring
            : new ScaledResidueRing64(modulus: Field.Modulus)
        );
        var modulus = ring.Modulus;
        var inverse = ring.ModulusInverse;
        var radixSquared = ring.RadixSquared;
        var pointEncoded = ring.Encode(value: Point);
        var removedProduct = ring.One;
        var removedZeros = 0;

        for (var i = 0; (i < elements.Length); ++i) {
            var encodedElement = ScaledResidueRing64.Reduce(
                inverse: inverse,
                left: elements[i],
                modulus: modulus,
                right: radixSquared
            );
            var factorEncoded = ScaledResidueRing64.Subtract(
                left: pointEncoded,
                modulus: modulus,
                right: encodedElement
            );

            if (factorEncoded == 0UL) {
                ++removedZeros;
            } else {
                removedProduct = ScaledResidueRing64.Reduce(
                    inverse: inverse,
                    left: removedProduct,
                    modulus: modulus,
                    right: factorEncoded
                );
            }
        }

        if (removedZeros > ZeroCount) {
            throw new InvalidOperationException(message: $"Cannot remove {removedZeros} evaluation-point element(s) when ZeroCount is {ZeroCount}.");
        }

        var decodedRemoved = ring.Decode(value: removedProduct);
        var nextProduct = ((decodedRemoved == 1UL)
            ? Product
            : Field.Multiply(
                left: Product,
                right: Field.Inverse(value: decodedRemoved)
            )
        );

        return new(
            count: (Count - elements.Length),
            field: Field,
            point: Point,
            product: nextProduct,
            zeroCount: (ZeroCount - removedZeros)
        );
    }
    /// <summary>Returns the fingerprint of the multiset union (summing multiplicities) of this fingerprint and
    /// <paramref name="other"/>.</summary>
    /// <param name="other">Another fingerprint evaluated in the same <see cref="Field"/> at the same <see cref="Point"/>.</param>
    /// <returns>The combined fingerprint.</returns>
    /// <exception cref="InvalidOperationException">Either fingerprint is default-initialized.</exception>
    /// <exception cref="ArgumentException"><paramref name="other"/> uses a different field or evaluation point.</exception>
    /// <exception cref="OverflowException">The combined count overflows <see cref="int"/>.</exception>
    public MultisetFingerprint Union(MultisetFingerprint other) {
        ThrowIfUninitialized();
        other.ThrowIfUninitialized();

        if ((Field != other.Field) || (Point != other.Point)) {
            throw new ArgumentException(
                message: "MultisetFingerprint.Union requires both fingerprints to share one field and evaluation point.",
                paramName: nameof(other)
            );
        }

        return new(
            count: checked((Count + other.Count)),
            field: Field,
            point: Point,
            product: Field.Multiply(
                left: Product,
                right: other.Product
            ),
            zeroCount: checked((ZeroCount + other.ZeroCount))
        );
    }
    /// <summary>Computes the fingerprint of a batch of signed values, allocating no heap memory up to 256 elements.</summary>
    /// <param name="elements">The signed elements to add.</param>
    /// <returns>The updated fingerprint.</returns>
    public MultisetFingerprint AddRange(ReadOnlySpan<long> elements) {
        ThrowIfUninitialized();

        if (elements.IsEmpty) {
            return this;
        }

        if (elements.Length <= StackBatchCeiling) {
            Span<ulong> reduced = stackalloc ulong[elements.Length];

            for (var i = 0; (i < elements.Length); ++i) {
                reduced[i] = Field.Reduce(value: elements[i]);
            }

            return AddRange(elements: ((ReadOnlySpan<ulong>)reduced));
        }

        var rented = ArrayPool<ulong>.Shared.Rent(minimumLength: elements.Length);

        try {
            var reduced = rented.AsSpan(length: elements.Length, start: 0);

            for (var i = 0; (i < elements.Length); ++i) {
                reduced[i] = Field.Reduce(value: elements[i]);
            }

            return AddRange(elements: ((ReadOnlySpan<ulong>)reduced));
        } finally {
            ArrayPool<ulong>.Shared.Return(array: rented);
        }
    }
}
