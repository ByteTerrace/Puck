using System.Numerics;

namespace Puck.Maths;

/// <summary>One estimable main effect or interaction contrast of a <see cref="FractionalFactorialDesign"/>.</summary>
/// <param name="Mask">The bitmask of the primary effect over all factors (bit <c>j</c> marks factor <c>j</c>).</param>
/// <param name="BaseMask">The equivalent bitmask over the design's base factors, identifying its orthogonal column in
/// the <c>2^q</c> design matrix.</param>
/// <param name="Order">The interaction order (1 for a main effect, 2 for a two-factor interaction).</param>
/// <param name="Aliases">Bitmasks of all other order-1 and order-2 effects confounded with <paramref name="Mask"/> by
/// the design's defining subgroup; empty when the effect is clear of all main effects and two-factor interactions.</param>
public sealed record FractionalFactorialEffect(uint Mask, uint BaseMask, int Order, uint[] Aliases) {
    /// <summary>Gets whether this effect is clear of every other main effect and two-factor interaction.</summary>
    public bool Clear => (Aliases.Length == 0);
}

/// <summary>A two-level factorial or fractional-factorial (<c>2^(k-p)</c>) experimental design over <c>k</c> factors
/// with <c>q = k - p</c> base factors and <c>2^q</c> orthogonal treatment runs per replicate block.</summary>
public sealed class FractionalFactorialDesign {
    /// <summary>The largest number of base factors a design builds (<c>2^8 = 256</c> runs per replicate).</summary>
    public const int MaxBaseFactors = 8;
    /// <summary>The largest total factor count supported (15 factors fit in a 15-bit mask).</summary>
    public const int MaxFactors = 15;

    private readonly uint[] m_generators;
    private readonly uint[] m_definingSubgroup;

    internal FractionalFactorialDesign(int factors, uint[] generators, uint[] definingSubgroup, int? resolution) {
        Factors = factors;
        m_generators = generators;
        m_definingSubgroup = definingSubgroup;
        Resolution = resolution;
    }

    /// <summary>Gets the total number of two-level factors <c>k</c>.</summary>
    public int Factors { get; }
    /// <summary>Gets the fraction exponent <c>p</c> (zero for a full factorial).</summary>
    public int Fraction => m_generators.Length;
    /// <summary>Gets the number of base factors <c>q = k - p</c>.</summary>
    public int BaseFactors => (Factors - Fraction);
    /// <summary>Gets the number of treatment runs per replicate block, <c>2^q</c>.</summary>
    public int RunCount => (1 << BaseFactors);
    /// <summary>Gets the design resolution (the shortest nonzero defining word length), or <see langword="null"/> for
    /// a full factorial (<see cref="Fraction"/> is zero).</summary>
    public int? Resolution { get; }
    /// <summary>Gets the base-factor generator bitmask for each generated factor <c>q + r</c>.</summary>
    public ReadOnlySpan<uint> Generators => m_generators;
    /// <summary>Gets every word of the defining subgroup in <c>GF(2)^k</c>, starting with the identity word 0.</summary>
    public ReadOnlySpan<uint> DefiningSubgroup => m_definingSubgroup;

    /// <summary>Returns the signed level (<c>-1</c> for low, <c>+1</c> for high) of <paramref name="factor"/> in
    /// canonical treatment run <paramref name="run"/>.</summary>
    /// <param name="run">The zero-based canonical run index, in <c>[0, <see cref="RunCount"/>)</c>.</param>
    /// <param name="factor">The zero-based factor index, in <c>[0, <see cref="Factors"/>)</c>.</param>
    /// <returns><c>-1</c> or <c>+1</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="run"/> or <paramref name="factor"/> is out of range.</exception>
    public int Level(int run, int factor) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: run);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: run, other: RunCount);
        ArgumentOutOfRangeException.ThrowIfNegative(value: factor);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: factor, other: Factors);

        var mask = ((factor < BaseFactors) ? (1U << factor) : m_generators[factor - BaseFactors]);

        return ContrastSign(run: run, baseMask: mask);
    }

    /// <summary>Returns the signed level (<c>-1</c> or <c>+1</c>) of every factor in canonical treatment run
    /// <paramref name="run"/>.</summary>
    /// <param name="run">The zero-based canonical run index, in <c>[0, <see cref="RunCount"/>)</c>.</param>
    /// <param name="destination">Receives <see cref="Factors"/> signed levels (<c>-1</c> or <c>+1</c>).</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="run"/> is out of range.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> has fewer than <see cref="Factors"/> elements.</exception>
    public void Levels(int run, Span<int> destination) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: run);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: run, other: RunCount);
        if (destination.Length < Factors) { throw new ArgumentException(message: $"Destination needs at least {Factors} elements.", paramName: nameof(destination)); }
        for (var factor = 0; (factor < Factors); factor++) { destination[factor] = Level(run: run, factor: factor); }
    }

    /// <summary>Reduces an effect bitmask over all <see cref="Factors"/> to its equivalent orthogonal column bitmask
    /// over the <see cref="BaseFactors"/> base factors.</summary>
    /// <param name="effectMask">A factor bitmask in <c>[0, 2^k)</c>.</param>
    /// <returns>The base-factor column mask in <c>[0, 2^q)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="effectMask"/> sets a bit past <see cref="Factors"/>.</exception>
    public uint BaseMaskOf(uint effectMask) {
        if ((effectMask >> Factors) != 0U) {
            throw new ArgumentOutOfRangeException(actualValue: effectMask, message: $"Effect mask exceeds {Factors} factors.", paramName: nameof(effectMask));
        }

        var baseBits = (effectMask & ((1U << BaseFactors) - 1U));

        for (var r = 0; (r < Fraction); r++) {
            if ((effectMask & (1U << (BaseFactors + r))) != 0U) { baseBits ^= m_generators[r]; }
        }
        return baseBits;
    }

    /// <summary>Lists every estimable effect alias class up to interaction order <paramref name="maxOrder"/> (1 for
    /// main effects only, 2 for main effects and two-factor interactions), with its primary term and all confounded
    /// order-1/order-2 aliases.</summary>
    /// <param name="maxOrder">The largest interaction order to include, at least one and at most <see cref="Factors"/>.</param>
    /// <returns>The orthogonal estimable effects in ascending order and factor-index order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxOrder"/> is outside <c>1..Factors</c>.</exception>
    public FractionalFactorialEffect[] Effects(int maxOrder = 2) {
        var capped = Math.Min(val1: maxOrder, val2: Factors);

        ArgumentOutOfRangeException.ThrowIfLessThan(value: maxOrder, other: 1);

        var effects = new List<FractionalFactorialEffect>();
        var seenBase = new HashSet<uint>();

        // Enumerate order 1, then order 2, ... so lower-order effects always claim the primary slot of their alias class.
        for (var order = 1; (order <= capped); order++) {
            foreach (var mask in MasksOfOrder(factors: Factors, order: order)) {
                var baseMask = BaseMaskOf(effectMask: mask);

                if ((baseMask == 0U) || !seenBase.Add(item: baseMask)) { continue; }

                var aliases = new List<uint>();

                for (var w = 1; (w < m_definingSubgroup.Length); w++) {
                    var aliased = (mask ^ m_definingSubgroup[w]);
                    var aliasOrder = BitOperations.PopCount(value: aliased);

                    if ((aliasOrder >= 1) && (aliasOrder <= 2) && (aliased != mask)) { aliases.Add(item: aliased); }
                }
                aliases.Sort(comparison: static (a, b) => {
                    var orderCompare = BitOperations.PopCount(value: a).CompareTo(value: BitOperations.PopCount(value: b));

                    return ((orderCompare != 0) ? orderCompare : a.CompareTo(value: b));
                });
                effects.Add(item: new FractionalFactorialEffect(Aliases: [.. aliases], BaseMask: baseMask, Mask: mask, Order: order));
            }
        }
        return [.. effects];
    }

    /// <summary>Returns a deterministic Fisher-Yates randomized treatment run order for one replicate block, using
    /// <see cref="Pcg32XshRr.Shuffle{TElement}"/> on stream <c>replicate + 1</c>.</summary>
    /// <param name="replicate">The zero-based replicate block index.</param>
    /// <param name="seed">The 64-bit randomization seed.</param>
    /// <returns>A permutation of <c>0..RunCount-1</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="replicate"/> is negative.</exception>
    public int[] RandomizedRunOrder(int replicate, ulong seed) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: replicate);

        var order = new int[RunCount];

        for (var i = 0; (i < order.Length); i++) { order[i] = i; }

        var random = Pcg32XshRr.Create(state: seed, stream: ((ulong)(replicate + 1)));

        random.Shuffle(values: order);
        return order;
    }

    /// <summary>Returns the contrast sign (<c>-1</c> or <c>+1</c>) of orthogonal column <paramref name="baseMask"/> in
    /// canonical treatment run <paramref name="run"/>.</summary>
    /// <param name="run">The zero-based canonical run index.</param>
    /// <param name="baseMask">The base-factor column bitmask.</param>
    /// <returns><c>-1</c> or <c>+1</c>.</returns>
    public static int ContrastSign(int run, uint baseMask) =>
        (((BitOperations.PopCount(value: ((~((uint)run)) & baseMask)) & 1) == 0) ? 1 : -1);

    private static IEnumerable<uint> MasksOfOrder(int factors, int order) {
        if (order == 1) {
            for (var a = 0; (a < factors); a++) { yield return (1U << a); }
            yield break;
        }
        if (order == 2) {
            for (var a = 0; (a < factors); a++) {
                for (var b = (a + 1); (b < factors); b++) { yield return ((1U << a) | (1U << b)); }
            }
            yield break;
        }

        // General Gosper's hack for higher interaction orders when requested.
        var mask = ((1U << order) - 1U);
        var limit = (1U << factors);

        while (mask < limit) {
            yield return mask;

            var c = (mask & (0U - mask));
            var r = (mask + c);

            mask = ((((r ^ mask) >> 2) / c) | r);
        }
    }
}

/// <summary>One estimated factorial effect paired with its multivariate <see cref="JointComparisonResult"/> over the
/// replicate-block high-minus-low contrast vectors.</summary>
/// <param name="Effect">The effect identity, interaction order and alias chain.</param>
/// <param name="Verdict">The joint multivariate verdict and per-figure resampled intervals across replicate blocks
/// (<see cref="JointFigureSummary.MeanDifference"/> is the exact OLS high-minus-low factorial effect).</param>
public sealed record FractionalFactorialEffectResult(
    FractionalFactorialEffect Effect,
    JointComparisonResult Verdict
);

/// <summary>The full multivariate analysis of a replicated <c>2^(k-p)</c> factorial experiment.</summary>
/// <param name="Design">The experimental design.</param>
/// <param name="Replicates">The number of complete replicate blocks analyzed.</param>
/// <param name="Figures">The number of figures per run.</param>
/// <param name="GrandMean">The grand mean of every figure across all <c>Replicates * Design.RunCount</c> runs.</param>
/// <param name="Effects">Every estimable effect up to the requested interaction order with its alias chain and joint
/// verdict.</param>
public sealed record FractionalFactorialResult(
    FractionalFactorialDesign Design,
    int Replicates,
    int Figures,
    double[] GrandMean,
    FractionalFactorialEffectResult[] Effects
);

/// <summary>
/// Two-level full and fractional-factorial (<c>2^(k-p)</c>) experimental designs and multivariate contrast analysis
/// over vectors of measurement figures. Floating-point arithmetic for designed experiments; outside the determinism
/// contract.
/// <para><b>Orthogonal contrasts.</b> In every replicate block <c>r</c> of a balanced <c>2^q</c> design, each
/// estimable main effect or interaction <c>c</c> forms a per-block contrast vector <c>d_r^(c)</c> equal to the mean
/// of the <c>2^(q-1)</c> high-<c>c</c> runs minus the mean of the <c>2^(q-1)</c> low-<c>c</c> runs. Across <c>R</c>
/// replicate blocks, the sample mean of <c>d_r^(c)</c> equals the exact ordinary least-squares factorial effect
/// (<c>2·beta_c</c>), and feeding <c>d_0^(c), …, d_(R-1)^(c)</c> into
/// <see cref="JointComparison.Evaluate(ReadOnlySpan{double}, int, int, JointComparisonOptions)"/> yields
/// one regularized Hotelling verdict and per-figure bootstrap intervals per effect using the same solver and refusal
/// contract as paired A/B comparisons.</para>
/// </summary>
public static class FractionalFactorial {
    /// <summary>Creates a standard maximum-resolution, minimum-aberration <c>2^(k-p)</c> design for
    /// <paramref name="factors"/> two-level factors and fraction exponent <paramref name="fraction"/> (zero for a full
    /// factorial).</summary>
    /// <param name="factors">The number of two-level factors <c>k</c>, from one to eight for standard catalog designs
    /// (up to <see cref="FractionalFactorialDesign.MaxBaseFactors"/> when <paramref name="fraction"/> is zero).</param>
    /// <param name="fraction">The fraction exponent <c>p</c>, at least zero and leaving at least two base factors when
    /// fractional.</param>
    /// <returns>The design, carrying its exact defining subgroup and resolution.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="factors"/> or <paramref name="fraction"/> is out
    /// of range or has no standard resolution-III-or-higher catalog design.</exception>
    public static FractionalFactorialDesign Standard(int factors, int fraction = 0) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: factors, other: 1);
        ArgumentOutOfRangeException.ThrowIfNegative(value: fraction);
        if (fraction == 0) {
            if (factors > FractionalFactorialDesign.MaxBaseFactors) {
                throw new ArgumentOutOfRangeException(actualValue: factors, message: $"A full factorial supports at most {FractionalFactorialDesign.MaxBaseFactors} factors (256 runs).", paramName: nameof(factors));
            }
            return Create(factors: factors, generators: []);
        }

        // Standard minimum-aberration Box-Hunter-Hunter / Montgomery generators over base factors A=1, B=2, C=4, ...
        uint[]? generators = (factors, fraction) switch {
            (3, 1) => [0b011U],                                         // 2^(3-1)_III: C=AB
            (4, 1) => [0b0111U],                                        // 2^(4-1)_IV:  D=ABC
            (5, 1) => [0b01111U],                                       // 2^(5-1)_V:   E=ABCD
            (5, 2) => [0b011U, 0b101U],                                 // 2^(5-2)_III: D=AB, E=AC
            (6, 1) => [0b011111U],                                      // 2^(6-1)_VI:  F=ABCDE
            (6, 2) => [0b0111U, 0b1110U],                               // 2^(6-2)_IV:  E=ABC, F=BCD
            (6, 3) => [0b011U, 0b101U, 0b110U],                         // 2^(6-3)_III: D=AB, E=AC, F=BC
            (7, 1) => [0b0111111U],                                     // 2^(7-1)_VII: G=ABCDEF
            (7, 2) => [0b01111U, 0b11011U],                             // 2^(7-2)_IV:  F=ABCD, G=ABDE
            (7, 3) => [0b0111U, 0b1110U, 0b1101U],                      // 2^(7-3)_IV:  E=ABC, F=BCD, G=ACD
            (7, 4) => [0b011U, 0b101U, 0b110U, 0b111U],                 // 2^(7-4)_III: D=AB, E=AC, F=BC, G=ABC
            (8, 1) => [0b01111111U],                                    // 2^(8-1)_VIII: H=ABCDEFG
            (8, 2) => [0b001111U, 0b110011U],                           // 2^(8-2)_V:   G=ABCD, H=ABEF
            (8, 3) => [0b00111U, 0b01011U, 0b11110U],                   // 2^(8-3)_IV:  F=ABC, G=ABD, H=BCDE
            (8, 4) => [0b1110U, 0b1101U, 0b0111U, 0b1011U],             // 2^(8-4)_IV:  E=BCD, F=ACD, G=ABC, H=ABD
            _ => null,
        };

        if (generators is null) {
            throw new ArgumentOutOfRangeException(actualValue: fraction, message: $"No standard fractional-factorial catalog design for 2^({factors}-{fraction}); supply explicit generators via Create.", paramName: nameof(fraction));
        }
        return Create(factors: factors, generators: generators);
    }

    /// <summary>Creates a <c>2^(k-p)</c> design from <paramref name="factors"/> total factors and explicit base-factor
    /// <paramref name="generators"/> (one per generated factor <c>q..k-1</c>), refusing any design whose resolution
    /// falls below III.</summary>
    /// <param name="factors">The total number of factors <c>k</c>, from one to
    /// <see cref="FractionalFactorialDesign.MaxFactors"/>.</param>
    /// <param name="generators">Base-factor bitmasks defining generated factors <c>q..k-1</c>; each must use only bits
    /// below <c>q = factors - generators.Length</c> and combine at least two base factors.</param>
    /// <returns>The validated design.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Factor or base-factor counts exceed supported bounds.</exception>
    /// <exception cref="ArgumentException">A generator references bits outside <c>0..q-1</c>, combines fewer than two
    /// base factors, or induces a defining word of length below 3 (resolution below III).</exception>
    public static FractionalFactorialDesign Create(int factors, ReadOnlySpan<uint> generators) {
        if ((factors < 1) || (factors > FractionalFactorialDesign.MaxFactors)) {
            throw new ArgumentOutOfRangeException(actualValue: factors, message: $"Factors must lie in 1..{FractionalFactorialDesign.MaxFactors}.", paramName: nameof(factors));
        }

        var fraction = generators.Length;
        var baseFactors = (factors - fraction);

        if ((baseFactors < 1) || (baseFactors > FractionalFactorialDesign.MaxBaseFactors)) {
            throw new ArgumentOutOfRangeException(actualValue: baseFactors, message: $"Base factors (factors - generators) must lie in 1..{FractionalFactorialDesign.MaxBaseFactors}.", paramName: nameof(generators));
        }

        var baseLimit = (1U << baseFactors);
        var copy = generators.ToArray();
        var words = new uint[fraction];

        for (var r = 0; (r < fraction); r++) {
            var gen = copy[r];

            if ((gen == 0U) || (gen >= baseLimit) || (BitOperations.PopCount(value: gen) < 2)) {
                throw new ArgumentException(message: $"Generator {r} (0x{gen:X}) must combine at least two base factors in 0..{baseFactors - 1}.", paramName: nameof(generators));
            }
            words[r] = (gen | (1U << (baseFactors + r)));
        }

        var subgroupSize = (1 << fraction);
        var subgroup = new uint[subgroupSize];
        var minWeight = int.MaxValue;

        for (var subset = 1; (subset < subgroupSize); subset++) {
            var lsb = BitOperations.TrailingZeroCount(value: ((uint)subset));
            var word = (subgroup[subset ^ (1 << lsb)] ^ words[lsb]);

            subgroup[subset] = word;
            minWeight = Math.Min(val1: minWeight, val2: BitOperations.PopCount(value: word));
        }
        if ((fraction > 0) && (minWeight < 3)) {
            throw new ArgumentException(message: $"The generators induce resolution {minWeight}; fractional factorial designs require resolution at least III so main effects are not confounded with the grand mean or one another.", paramName: nameof(generators));
        }
        return new FractionalFactorialDesign(
            definingSubgroup: subgroup,
            factors: factors,
            generators: copy,
            resolution: ((fraction == 0) ? null : minWeight)
        );
    }

    /// <summary>Computes the per-replicate-block high-minus-low contrast vectors for one orthogonal column
    /// <paramref name="baseMask"/> over a response tensor shaped <c>[replicates, design.RunCount, figures]</c>.</summary>
    /// <param name="design">The design.</param>
    /// <param name="responses">Row-major responses in canonical treatment order per replicate block, length
    /// <c>replicates * design.RunCount * figures</c>, every entry finite.</param>
    /// <param name="replicates">The number of replicate blocks, at least one.</param>
    /// <param name="figures">The number of figures per run, at least one.</param>
    /// <param name="baseMask">A nonzero base-factor column bitmask in <c>[1, design.RunCount)</c>.</param>
    /// <param name="contrasts">Receives the row-major <c>[replicates, figures]</c> contrast matrix.</param>
    /// <exception cref="ArgumentNullException"><paramref name="design"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Counts, <paramref name="baseMask"/> or a response entry is out of range.</exception>
    /// <exception cref="ArgumentException">Buffer lengths do not match the tensor shape.</exception>
    public static void BlockContrasts(
        FractionalFactorialDesign design,
        ReadOnlySpan<double> responses,
        int replicates,
        int figures,
        uint baseMask,
        Span<double> contrasts
    ) {
        ArgumentNullException.ThrowIfNull(argument: design);
        ValidateResponses(design: design, figures: figures, replicates: replicates, responses: responses);
        if ((baseMask == 0U) || (baseMask >= ((uint)design.RunCount))) {
            throw new ArgumentOutOfRangeException(actualValue: baseMask, message: $"Base contrast mask must lie in 1..{design.RunCount - 1}.", paramName: nameof(baseMask));
        }
        if (contrasts.Length < (replicates * figures)) {
            throw new ArgumentException(message: $"Contrasts buffer needs at least {replicates * figures} elements.", paramName: nameof(contrasts));
        }

        var runCount = design.RunCount;
        var halfRuns = (runCount / 2);
        var invHalf = (1.0 / halfRuns);
        var blockStride = (runCount * figures);

        for (var r = 0; (r < replicates); r++) {
            var blockOffset = (r * blockStride);

            for (var j = 0; (j < figures); j++) {
                var posOrigin = 0.0;
                var negOrigin = 0.0;
                var hasPos = false;
                var hasNeg = false;
                var posSum = 0.0;
                var negSum = 0.0;

                for (var u = 0; (u < runCount); u++) {
                    var value = responses[blockOffset + (u * figures) + j];

                    if (FractionalFactorialDesign.ContrastSign(run: u, baseMask: baseMask) > 0) {
                        if (!hasPos) { posOrigin = value; hasPos = true; }
                        posSum += (value - posOrigin);
                    } else {
                        if (!hasNeg) { negOrigin = value; hasNeg = true; }
                        negSum += (value - negOrigin);
                    }
                }
                contrasts[(r * figures) + j] = ((posOrigin + (posSum * invHalf)) - (negOrigin + (negSum * invHalf)));
            }
        }
    }

    /// <summary>Analyzes a replicated <c>2^(k-p)</c> experiment over a vector of figures using
    /// <see cref="JointComparisonOptions.Default"/>.</summary>
    /// <param name="design">The experimental design.</param>
    /// <param name="responses">Row-major responses shaped <c>[replicates, design.RunCount, figures]</c>.</param>
    /// <param name="replicates">The number of complete replicate blocks, at least one.</param>
    /// <param name="figures">The number of figures per run, at least one.</param>
    /// <param name="maxOrder">The largest interaction order to estimate (default 2).</param>
    /// <returns>Grand means and one joint verdict per estimable effect.</returns>
    public static FractionalFactorialResult Analyze(
        FractionalFactorialDesign design,
        ReadOnlySpan<double> responses,
        int replicates,
        int figures,
        int maxOrder = 2
    ) => Analyze(design: design, figures: figures, maxOrder: maxOrder, options: JointComparisonOptions.Default, replicates: replicates, responses: responses);

    /// <summary>Analyzes a replicated <c>2^(k-p)</c> experiment over a vector of figures, producing grand means and
    /// one multivariate <see cref="JointComparisonResult"/> per estimable main effect and interaction.</summary>
    /// <param name="design">The experimental design.</param>
    /// <param name="responses">Row-major responses shaped <c>[replicates, design.RunCount, figures]</c>.</param>
    /// <param name="replicates">The number of complete replicate blocks, at least one.</param>
    /// <param name="figures">The number of figures per run, at least one.</param>
    /// <param name="options">Confidence level, shrinkage, resamples, block length and seed forwarded to
    /// <see cref="JointComparison.Evaluate(ReadOnlySpan{double}, int, int, JointComparisonOptions)"/>.</param>
    /// <param name="maxOrder">The largest interaction order to estimate (default 2).</param>
    /// <returns>Grand means and one joint verdict per estimable effect.</returns>
    public static FractionalFactorialResult Analyze(
        FractionalFactorialDesign design,
        ReadOnlySpan<double> responses,
        int replicates,
        int figures,
        JointComparisonOptions options,
        int maxOrder = 2
    ) {
        ArgumentNullException.ThrowIfNull(argument: design);
        ValidateResponses(design: design, figures: figures, replicates: replicates, responses: responses);

        var totalRuns = (replicates * design.RunCount);
        var grandMean = new double[figures];
        var invTotal = (1.0 / totalRuns);

        for (var j = 0; (j < figures); j++) {
            var origin = responses[j];
            var sum = 0.0;

            for (var row = 0; (row < totalRuns); row++) { sum += (responses[(row * figures) + j] - origin); }
            grandMean[j] = (origin + (sum * invTotal));
        }

        var effects = design.Effects(maxOrder: maxOrder);
        var results = new FractionalFactorialEffectResult[effects.Length];
        var contrasts = new double[replicates * figures];

        for (var index = 0; (index < effects.Length); index++) {
            var effect = effects[index];

            BlockContrasts(
                baseMask: effect.BaseMask,
                contrasts: contrasts,
                design: design,
                figures: figures,
                replicates: replicates,
                responses: responses
            );

            // Give each effect its own deterministic seed offset so sibling effects never reuse identical draws.
            var effectOptions = options with { Seed = unchecked((options.Seed + ((ulong)index * 0x9E37_79B9_7F4A_7C15UL))) };
            var verdict = JointComparison.Evaluate(differences: contrasts, figures: figures, options: effectOptions, units: replicates);

            results[index] = new FractionalFactorialEffectResult(Effect: effect, Verdict: verdict);
        }
        return new FractionalFactorialResult(
            Design: design,
            Effects: results,
            Figures: figures,
            GrandMean: grandMean,
            Replicates: replicates
        );
    }

    private static void ValidateResponses(FractionalFactorialDesign design, ReadOnlySpan<double> responses, int replicates, int figures) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: replicates, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: figures, other: 1);

        var expected = (replicates * design.RunCount * figures);

        if (responses.Length != expected) {
            throw new ArgumentException(message: $"Expected {expected} response values for {replicates} replicates x {design.RunCount} runs x {figures} figures, got {responses.Length}.", paramName: nameof(responses));
        }
        foreach (var value in responses) {
            if (!double.IsFinite(d: value)) {
                throw new ArgumentOutOfRangeException(actualValue: value, message: "Every response value must be finite.", paramName: nameof(responses));
            }
        }
    }
}
