using System.Numerics;

namespace Puck.Maths.Tests;

/// <summary>
/// Law claims for exact discrete generating functions (<see cref="GeneratingFunction"/>) and Schwartz–Zippel
/// multiset fingerprints (<see cref="MultisetFingerprint"/>).
/// </summary>
internal static class ChanceAlgebraClaims {
    /// <summary>
    /// Verifies <see cref="GeneratingFunction"/> uniform dice sums, powers, products, cumulative counts, exact
    /// <see cref="Rational"/> probabilities, and expected values against an independent brute-force enumeration oracle.
    /// </summary>
    public static string? GeneratingFunctionDicePowerVsBruteForce() {
        var specs = new (long Min, long Max, int Count)[] {
            (1L, 6L, 1),
            (1L, 6L, 2),
            (1L, 6L, 3),
            (1L, 6L, 4),
            (1L, 6L, 5),
            (1L, 8L, 2),
            (1L, 4L, 3),
            (-2L, 3L, 3),
            (0L, 1L, 6),
        };

        foreach (var (min, max, count) in specs) {
            var oracle = EnumerateDiceSumOracle(min: min, max: max, count: count);
            var die = GeneratingFunction.Uniform(minimum: min, maximum: max);
            var powered = die.Pow(exponent: count);

            // Compare Pow against repeated Multiply / operator *
            var repeated = GeneratingFunction.One;

            for (var i = 0; (i < count); ++i) {
                repeated = ((i % 2) == 0)
                    ? GeneratingFunction.Multiply(left: repeated, right: die)
                    : (repeated * die);
            }

            if (powered != repeated) {
                return $"Uniform({min},{max}).Pow({count}) differed from repeated Multiply";
            }

            // Explicit plan agreement
            var planLength = 1;
            var requiredLength = (powered.SpanLength + 1);

            while (planLength < requiredLength) { planLength <<= 1; }

            var explicitPlan = NumberTheoreticTransformPlan.Create(length: planLength);
            var poweredExplicit = die.Pow(exponent: count, plan: explicitPlan);

            if (poweredExplicit != powered) {
                return $"Uniform({min},{max}).Pow({count}) with explicit plan differed";
            }

            var mismatch = CompareAgainstOracle(
                actual: powered,
                oracle: oracle,
                label: $"Uniform({min},{max})^{count}"
            );

            if (mismatch is not null) { return mismatch; }

            // Check cumulative counts, probabilities, and expected value against BigInteger oracle
            BigInteger total = 0;
            BigInteger weightedSum = 0;

            foreach (var (k, w) in oracle) {
                total += w;
                weightedSum += (w * k);
            }

            if ((BigInteger)powered.TotalWeight != total) {
                return $"Uniform({min},{max})^{count} TotalWeight {powered.TotalWeight} != {total}";
            }

            var expectedRational = new Rational(
                Denominator: total,
                Numerator: weightedSum
            );

            if (powered.ExpectedValue() != expectedRational) {
                return $"Uniform({min},{max})^{count} ExpectedValue {powered.ExpectedValue()} != {expectedRational}";
            }

            var expectedRounded = (long)FixedPointRounding.RoundRational(
                denominator: ((UInt128)total),
                fractionBitCount: 0,
                numerator: ((Int128)weightedSum)
            );

            if (powered.RoundedExpectedValue() != expectedRounded) {
                return $"Uniform({min},{max})^{count} RoundedExpectedValue {powered.RoundedExpectedValue()} != {expectedRounded}";
            }

            for (var k = (powered.MinExponent - 1L); (k <= (powered.MaxExponent + 1L)); ++k) {
                var at = oracle.TryGetValue(key: k, value: out var v) ? v : BigInteger.Zero;
                var atLeast = BigInteger.Zero;
                var atMost = BigInteger.Zero;

                foreach (var (ok, ow) in oracle) {
                    if (ok >= k) { atLeast += ow; }
                    if (ok <= k) { atMost += ow; }
                }

                if ((BigInteger)powered.CountAt(exponent: k) != at) {
                    return $"CountAt({k}) mismatch on Uniform({min},{max})^{count}";
                }
                if ((BigInteger)powered.CountAtLeast(minimum: k) != atLeast) {
                    return $"CountAtLeast({k}) mismatch on Uniform({min},{max})^{count}";
                }
                if ((BigInteger)powered.CountAtMost(maximum: k) != atMost) {
                    return $"CountAtMost({k}) mismatch on Uniform({min},{max})^{count}";
                }
                if ((powered.CountAtLeast(minimum: k) + powered.CountAtMost(maximum: k) - powered.CountAt(exponent: k)) != powered.TotalWeight) {
                    return $"Inclusion-exclusion identity failed at k={k} on Uniform({min},{max})^{count}";
                }

                var probAt = new Rational(Denominator: total, Numerator: at);
                var probAtLeast = new Rational(Denominator: total, Numerator: atLeast);
                var probAtMost = new Rational(Denominator: total, Numerator: atMost);

                if (powered.Probability(exponent: k) != probAt) {
                    return $"Probability({k}) mismatch on Uniform({min},{max})^{count}";
                }
                if (powered.ProbabilityAtLeast(minimum: k) != probAtLeast) {
                    return $"ProbabilityAtLeast({k}) mismatch on Uniform({min},{max})^{count}";
                }
                if (powered.ProbabilityAtMost(maximum: k) != probAtMost) {
                    return $"ProbabilityAtMost({k}) mismatch on Uniform({min},{max})^{count}";
                }
            }

            var midLow = (powered.MinExponent + 1L);
            var midHigh = (powered.MaxExponent - 1L);

            if (midLow <= midHigh) {
                var between = BigInteger.Zero;

                foreach (var (ok, ow) in oracle) {
                    if ((ok >= midLow) && (ok <= midHigh)) { between += ow; }
                }

                if ((BigInteger)powered.CountBetween(minimum: midLow, maximum: midHigh) != between) {
                    return $"CountBetween({midLow},{midHigh}) mismatch on Uniform({min},{max})^{count}";
                }

                var probBetween = new Rational(Denominator: total, Numerator: between);

                if (powered.ProbabilityBetween(minimum: midLow, maximum: midHigh) != probBetween) {
                    return $"ProbabilityBetween({midLow},{midHigh}) mismatch on Uniform({min},{max})^{count}";
                }
            }
        }

        // Known classic 3d6 spot checks
        var threeD6 = GeneratingFunction.Uniform(minimum: 1L, maximum: 6L).Pow(exponent: 3);

        if ((threeD6.TotalWeight != 216UL)
            || (threeD6[10L] != 27UL)
            || (threeD6[11L] != 27UL)
            || (threeD6.CountAtLeast(minimum: 15L) != 20UL)
            || (threeD6.ExpectedValue() != new Rational(Denominator: 2, Numerator: 21))) {
            return "Classic 3d6 spot check failed";
        }

        return null;
    }
    /// <summary>
    /// Verifies weighted construction, addition, shift, truncation, truncated multiply/power, identities, and
    /// value equality against an independent sparse <see cref="BigInteger"/> polynomial oracle.
    /// </summary>
    public static string? GeneratingFunctionWeightedAndAlgebraVsOracle() {
        // Identities
        if (!GeneratingFunction.Zero.IsZero || (GeneratingFunction.Zero.TotalWeight != 0UL) || (GeneratingFunction.Zero.SpanLength != 0)) {
            return "Zero invariants broken";
        }
        if (GeneratingFunction.One.IsZero || (GeneratingFunction.One[0L] != 1UL) || (GeneratingFunction.One.TotalWeight != 1UL)) {
            return "One invariants broken";
        }

        var term = GeneratingFunction.Term(exponent: -3L, weight: 5UL);

        if ((term[-3L] != 5UL) || (term.Offset != -3L) || (term.TotalWeight != 5UL)) {
            return "Term(-3, 5) broken";
        }
        if ((GeneratingFunction.Zero + term) != term) {
            return "Zero + x != x";
        }
        if ((GeneratingFunction.One * term) != term) {
            return "One * x != x";
        }
        if ((GeneratingFunction.Zero * term) != GeneratingFunction.Zero) {
            return "Zero * x != Zero";
        }

        // Trimming and equality
        var padded = GeneratingFunction.FromCoefficients(
            coefficients: [0UL, 2UL, 0UL, 3UL, 0UL],
            offset: -2L
        );
        var trimmed = GeneratingFunction.FromCoefficients(
            coefficients: [2UL, 0UL, 3UL],
            offset: -1L
        );

        if ((padded != trimmed) || !padded.Equals(obj: (object)trimmed) || (padded.GetHashCode() != trimmed.GetHashCode())) {
            return "Trimmed FromCoefficients failed Equals/GetHashCode";
        }
        if (padded == GeneratingFunction.Zero) {
            return "Non-zero equalled Zero";
        }
        if (string.IsNullOrWhiteSpace(value: padded.ToString()) || string.IsNullOrWhiteSpace(value: GeneratingFunction.Zero.ToString())) {
            return "ToString returned empty";
        }

        // Weighted tables with duplicate keys, negative values, and zero weights
        var rng = Pcg32XshRr.Create(state: 0x0DD5_2026_0001UL, stream: 7UL);

        for (var trial = 0; (trial < 16); ++trial) {
            var leftPairs = new (long Value, ulong Weight)[8];
            var rightPairs = new (long Value, ulong Weight)[7];
            var leftOracle = new Dictionary<long, BigInteger>();
            var rightOracle = new Dictionary<long, BigInteger>();

            for (var i = 0; (i < leftPairs.Length); ++i) {
                var value = ((long)(rng.NextUInt32() % 13U) - 5L);
                var weight = (ulong)(rng.NextUInt32() % 17U);

                leftPairs[i] = (value, weight);
                AddOracle(target: leftOracle, exponent: value, weight: weight);
            }
            for (var i = 0; (i < rightPairs.Length); ++i) {
                var value = ((long)(rng.NextUInt32() % 11U) - 3L);
                var weight = (ulong)(rng.NextUInt32() % 13U);

                rightPairs[i] = (value, weight);
                AddOracle(target: rightOracle, exponent: value, weight: weight);
            }

            var left = GeneratingFunction.FromWeighted(outcomes: leftPairs);
            var right = GeneratingFunction.FromWeighted(outcomes: rightPairs);

            if (CompareAgainstOracle(actual: left, oracle: leftOracle, label: $"weighted-left-{trial}") is { } e1) { return e1; }
            if (CompareAgainstOracle(actual: right, oracle: rightOracle, label: $"weighted-right-{trial}") is { } e2) { return e2; }

            // Add
            var sumOracle = new Dictionary<long, BigInteger>(collection: leftOracle);

            foreach (var (k, w) in rightOracle) { AddOracle(target: sumOracle, exponent: k, weight: w); }

            if (CompareAgainstOracle(actual: (left + right), oracle: sumOracle, label: $"add-{trial}") is { } e3) { return e3; }
            if (GeneratingFunction.Add(left: left, right: right) != (left + right)) { return $"Add != operator + on trial {trial}"; }

            // Shift
            var delta = ((long)(rng.NextUInt32() % 9U) - 4L);
            var shiftedOracle = new Dictionary<long, BigInteger>();

            foreach (var (k, w) in leftOracle) { AddOracle(target: shiftedOracle, exponent: (k + delta), weight: w); }

            if (CompareAgainstOracle(actual: left.Shift(delta: delta), oracle: shiftedOracle, label: $"shift-{trial}") is { } e4) { return e4; }

            // Multiply & MultiplyTruncated
            var prodOracle = MultiplyOracle(left: leftOracle, right: rightOracle);
            var prod = (left * right);

            if (CompareAgainstOracle(actual: prod, oracle: prodOracle, label: $"mul-{trial}") is { } e5) { return e5; }

            var cutMax = 3L;
            var cutMin = -2L;
            var truncUpperOracle = TruncateOracle(source: prodOracle, minExponent: long.MinValue, maxExponent: cutMax);
            var truncRangeOracle = TruncateOracle(source: prodOracle, minExponent: cutMin, maxExponent: cutMax);

            if (CompareAgainstOracle(actual: prod.Truncate(maxExponent: cutMax), oracle: truncUpperOracle, label: $"truncMax-{trial}") is { } e6) { return e6; }
            if (CompareAgainstOracle(actual: prod.Truncate(minExponent: cutMin, maxExponent: cutMax), oracle: truncRangeOracle, label: $"truncRange-{trial}") is { } e7) { return e7; }
            if (CompareAgainstOracle(actual: GeneratingFunction.MultiplyTruncated(left: left, right: right, maxExponent: cutMax), oracle: truncUpperOracle, label: $"mulTrunc-{trial}") is { } e8) { return e8; }

            // PowTruncated on non-negative exponents (so truncation commutes with multiplication)
            var nonNegPairs = new (long Value, ulong Weight)[5];
            var nonNegOracle = new Dictionary<long, BigInteger>();

            for (var i = 0; (i < nonNegPairs.Length); ++i) {
                var value = (long)(rng.NextUInt32() % 6U);
                var weight = (ulong)((rng.NextUInt32() % 5U) + 1U);

                nonNegPairs[i] = (value, weight);
                AddOracle(target: nonNegOracle, exponent: value, weight: weight);
            }

            var nonNeg = GeneratingFunction.FromWeighted(outcomes: nonNegPairs);
            var powExp = 4;
            var powCap = 9L;
            var powOracle = new Dictionary<long, BigInteger> { [0L] = BigInteger.One };

            for (var step = 0; (step < powExp); ++step) {
                powOracle = TruncateOracle(
                    source: MultiplyOracle(left: powOracle, right: nonNegOracle),
                    minExponent: long.MinValue,
                    maxExponent: powCap
                );
            }

            var powTrunc = nonNeg.PowTruncated(exponent: powExp, maxExponent: powCap);

            if (CompareAgainstOracle(actual: powTrunc, oracle: powOracle, label: $"powTrunc-{trial}") is { } e9) { return e9; }
            if (nonNeg.PowTruncated(exponent: 0, maxExponent: 0L) != GeneratingFunction.One) { return "PowTruncated(0, 0) != One"; }
            if (nonNeg.PowTruncated(exponent: 0, maxExponent: -1L) != GeneratingFunction.Zero) { return "PowTruncated(0, -1) != Zero"; }
        }

        return null;
    }
    /// <summary>
    /// Verifies <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/>
    /// and its multiplicity overload against independent brute-force subset enumeration and exact 52-card combinatorics.
    /// </summary>
    public static string? GeneratingFunctionBagDrawVsBruteForce() {
        var flatCases = new (long[] Bag, int Draw)[] {
            ([1L, 2L, 3L, 4L, 5L], 0),
            ([1L, 2L, 3L, 4L, 5L], 1),
            ([1L, 2L, 3L, 4L, 5L], 2),
            ([1L, 2L, 3L, 4L, 5L], 3),
            ([1L, 2L, 3L, 4L, 5L], 5),
            ([1L, 1L, 2L, 2L, 5L, 10L, 10L], 3),
            ([-3L, -1L, 0L, 2L, 2L, 4L, 7L], 4),
            ([10L, 10L, 10L, 10L], 2),
            ([], 0),
        };

        foreach (var (bag, draw) in flatCases) {
            var oracle = EnumerateBagDrawOracle(bag: bag, drawCount: draw);
            var actual = GeneratingFunction.FromBagDraw(values: bag, drawCount: draw);

            if (CompareAgainstOracle(actual: actual, oracle: oracle, label: $"bag(n={bag.Length},k={draw})") is { } err) {
                return err;
            }

            var expectedBinomial = Combinatorics.Binomial(n: bag.Length, k: draw);

            if (actual.TotalWeight != expectedBinomial) {
                return $"FromBagDraw(n={bag.Length},k={draw}) TotalWeight {actual.TotalWeight} != C({bag.Length},{draw})={expectedBinomial}";
            }

            // Compress into (Value, Multiplicity) and verify overload equivalence
            var counts = new Dictionary<long, int>();

            foreach (var v in bag) {
                counts[v] = (counts.TryGetValue(key: v, value: out var c) ? (c + 1) : 1);
            }

            var items = counts.Select(selector: kv => (kv.Key, kv.Value)).ToArray();
            var actualMult = GeneratingFunction.FromBagDraw(items: items, drawCount: draw);

            if (actualMult != actual) {
                return $"FromBagDraw multiplicity overload disagreed on (n={bag.Length},k={draw})";
            }
        }

        // 52-card standard value deck: 4 each of 1..9, 16 of 10
        var deckItems = new (long Value, int Multiplicity)[10];

        for (var rank = 1; (rank <= 9); ++rank) { deckItems[rank - 1] = (rank, 4); }

        deckItems[9] = (10L, 16);

        var flatDeck = new List<long>(capacity: 52);

        foreach (var (value, mult) in deckItems) {
            for (var i = 0; (i < mult); ++i) { flatDeck.Add(item: value); }
        }

        var twoCard = GeneratingFunction.FromBagDraw(items: deckItems, drawCount: 2);
        var twoCardFlat = GeneratingFunction.FromBagDraw(values: flatDeck.ToArray(), drawCount: 2);

        if (twoCard != twoCardFlat) { return "52-card 2-draw flat vs multiplicity disagreed"; }
        if (twoCard.TotalWeight != 1326UL) { return $"52-card 2-draw TotalWeight {twoCard.TotalWeight} != 1326"; }

        // Exact 2-card sums:
        // sum == 20: C(16, 2) = 120
        // sum == 11: (1,10): 4*16=64, (2,9): 16, (3,8): 16, (4,7): 16, (5,6): 16 -> total 128
        // sum == 2:  C(4, 2) = 6
        if ((twoCard[20L] != 120UL) || (twoCard[11L] != 128UL) || (twoCard[2L] != 6UL)) {
            return $"52-card 2-draw exact counts wrong: [20]={twoCard[20L]}, [11]={twoCard[11L]}, [2]={twoCard[2L]}";
        }

        var threeCard = GeneratingFunction.FromBagDraw(items: deckItems, drawCount: 3);

        if (threeCard.TotalWeight != 22100UL) { return $"52-card 3-draw TotalWeight {threeCard.TotalWeight} != 22100"; }
        if (threeCard[30L] != Combinatorics.Binomial(n: 16, k: 3)) { return $"52-card 3-draw [30] {threeCard[30L]} != 560"; }

        // Explicit NTT plan reuse check on 52-card 3-draw (stride = 31, max degree = 3*31 + 30 = 123 -> plan 256)
        var deckPlan = NumberTheoreticTransformPlan.Create(length: 256);
        var threeCardExplicit = GeneratingFunction.FromBagDraw(items: deckItems, drawCount: 3, plan: deckPlan);

        if (threeCardExplicit != threeCard) { return "52-card 3-draw explicit plan disagreed"; }

        return null;
    }
    /// <summary>
    /// Verifies that <see cref="BagDrawAccumulator"/>, kept by one multiplication or exact division per item, answers
    /// after every step of seeded random add and remove sequences exactly what a from-scratch
    /// <see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/> of the
    /// same items answers, a refusal included.
    /// </summary>
    public static string? BagDrawAccumulatorVsRebuild() {
        // Each sequence adds with odds AddNinths / 9 in its first half and (9 - AddNinths) / 9 in its second, so a bag
        // that grows past what the construction admits (the 30-draw binomial, the work bound, a sum past long) is
        // walked back under it, through the wrapped words, to be checked exact again.
        var specs = new (int Draw, long Minimum, long Maximum, long MaxWork, int Steps, uint AddNinths)[] {
            (0, -2L, 5L, long.MaxValue, 40, 5U),
            (1, 0L, 9L, long.MaxValue, 160, 5U),
            (3, -4L, 6L, long.MaxValue, 400, 6U),
            (5, 0L, 12L, long.MaxValue, 400, 6U),
            (4, 1L, 30L, 600L, 300, 7U),
            (2, (long.MaxValue / 2L) - 8L, (long.MaxValue / 2L) + 8L, long.MaxValue, 120, 6U),
            (30, 0L, 1L, long.MaxValue, 600, 8U),
        };
        var rng = Pcg32XshRr.Create(state: 0xBA6D_0DD5_0001UL, stream: 11UL);

        foreach (var (draw, minimum, maximum, maxWork, steps, addNinths) in specs) {
            var accumulator = new BagDrawAccumulator(drawCount: draw, maximum: maximum, minimum: minimum);
            var bag = new List<long>();
            var span = (ulong)(maximum - minimum) + 1UL;

            for (var step = 0; (step < steps); ++step) {
                var odds = ((step < (steps / 2)) ? addNinths : (9U - addNinths));

                if ((bag.Count == 0) || ((rng.NextUInt32() % 9U) < odds)) {
                    var value = (minimum + (long)(rng.NextUInt32() % (uint)span));
                    // One add in four brings two to four items of one value in one multiplication.
                    var multiplicity = (((rng.NextUInt32() % 4U) == 0U) ? (2 + (int)(rng.NextUInt32() % 3U)) : 1);

                    if (multiplicity == 1) {
                        accumulator.Add(value: value);
                    } else {
                        accumulator.Add(multiplicity: multiplicity, value: value);
                    }
                    for (var item = 0; (item < multiplicity); ++item) { bag.Add(item: value); }
                } else {
                    var at = (int)(rng.NextUInt32() % (uint)bag.Count);

                    accumulator.Remove(value: bag[at]);
                    bag.RemoveAt(index: at);
                }
                if (accumulator.Count != bag.Count) { return $"accumulator(k={draw}) count {accumulator.Count} != bag {bag.Count} at step {step}"; }
                GeneratingFunction? incremental = null, rebuilt = null;

                try { incremental = accumulator.Distribution(maxWork: maxWork); } catch (OverflowException) { }
                try { rebuilt = GeneratingFunction.FromBagDraw(drawCount: draw, maxWork: maxWork, values: bag.ToArray()); } catch (OverflowException) { }
                if (incremental != rebuilt) {
                    return $"accumulator(k={draw}, [{minimum}, {maximum}], work {maxWork}) step {step} over {bag.Count} items: incremental {incremental?.ToString() ?? "refused"} != rebuilt {rebuilt?.ToString() ?? "refused"}";
                }
            }
        }

        // A group whose binomials pass a word (C(200, 40) > 2^64) is carried item by item, and the bag walked back
        // to ten items answers exactly.
        var wide = new BagDrawAccumulator(drawCount: 4, maximum: 2L, minimum: 0L);

        wide.Add(multiplicity: 200, value: 1L);
        wide.Add(multiplicity: 3, value: 2L);
        for (var item = 0; (item < 193); ++item) { wide.Remove(value: 1L); }
        if (wide.Distribution() != GeneratingFunction.FromBagDraw(drawCount: 4, items: [(1L, 7), (2L, 3)])) { return "a 200-item group walked back to seven disagreed"; }
        var deep = new BagDrawAccumulator(drawCount: 40, maximum: 1L, minimum: 0L);

        deep.Add(multiplicity: 200, value: 0L);
        deep.Add(multiplicity: 30, value: 1L);
        for (var item = 0; (item < 180); ++item) { deep.Remove(value: 0L); }
        if (deep.Distribution() != GeneratingFunction.FromBagDraw(drawCount: 40, items: [(0L, 20), (1L, 30)])) { return "a 40-draw bag past a word walked back to fifty items disagreed"; }

        var cleared = new BagDrawAccumulator(drawCount: 2, maximum: 3L, minimum: 0L);

        cleared.Add(value: 1L);
        cleared.Add(value: 3L);
        cleared.Add(value: 3L);
        cleared.Clear();
        cleared.Add(value: 2L);
        cleared.Add(value: 0L);
        if (cleared.Distribution() != GeneratingFunction.FromBagDraw(drawCount: 2, values: [2L, 0L])) { return "Clear left a residue"; }

        try {
            cleared.Remove(value: 1L);

            return "Remove of an absent value was admitted";
        } catch (InvalidOperationException) { }
        try {
            cleared.Add(value: 4L);

            return "Add outside the room was admitted";
        } catch (ArgumentOutOfRangeException) { }
        if (cleared.Holds(value: 4L) || !cleared.Holds(value: 3L) || !cleared.Holds(value: 0L) || cleared.Holds(value: -1L)) { return "Holds disagreed with the room [0, 3]"; }
        if ((cleared.DrawCount != 2) || (cleared.Minimum != 0L) || (cleared.Maximum != 3L)) { return "the room's shape did not read back"; }
        if (BagDrawAccumulator.TableLength(drawCount: 2, maximum: 3L, minimum: 0L) != 21L) { return "TableLength(2, [0, 3]) != 3 lanes of 7"; }
        if (BagDrawAccumulator.TableLength(drawCount: int.MaxValue, maximum: long.MaxValue, minimum: long.MinValue) != long.MaxValue) { return "TableLength did not saturate"; }

        return null;
    }
    /// <summary>
    /// Verifies exactness-overflow and argument refusal contracts on <see cref="GeneratingFunction"/>.
    /// </summary>
    public static string? GeneratingFunctionRefusalsAndOverflow() {
        var d6 = GeneratingFunction.Uniform(minimum: 1L, maximum: 6L);

        // 6^25 = 28,430,288,029,929,701,376 > Modulus (~4.61e18): must throw OverflowException, never wrap mod p.
        if (!Throws<OverflowException>(action: () => _ = d6.Pow(exponent: 25))) {
            return "d6.Pow(25) did not throw OverflowException";
        }

        // Exactness overflow on FromWeighted
        var nearMod = (NumberTheoreticTransform.Modulus - 5UL);

        if (!Throws<OverflowException>(action: () => _ = GeneratingFunction.FromWeighted(outcomes: [(0L, nearMod), (1L, 10UL)]))) {
            return "FromWeighted exceeding Modulus did not throw OverflowException";
        }

        // Exactness overflow on FromBagDraw: C(70, 35) >> Modulus
        if (!Throws<OverflowException>(action: () => _ = GeneratingFunction.FromBagDraw(items: [(1L, 70)], drawCount: 35))) {
            return "FromBagDraw with C(70,35) > Modulus did not throw OverflowException";
        }

        var high = (long.MaxValue / 2);
        var upperBag = new BagDrawAccumulator(drawCount: 2, minimum: high, maximum: (high + 2L));
        for (var value = high; value <= (high + 2L); value++) { upperBag.Add(value: value); }
        if (!Throws<OverflowException>(action: () => _ = upperBag.Distribution()) ||
            !Throws<OverflowException>(action: () => _ = GeneratingFunction.FromBagDraw(values: [high, high + 1L, high + 2L], drawCount: 2))) {
            return "A bag with sums above Int64.MaxValue was admitted.";
        }
        var low = (long.MinValue / 2);
        var lowerBag = new BagDrawAccumulator(drawCount: 2, minimum: (low - 1L), maximum: (low + 2L));
        lowerBag.Add(value: (low - 1L));
        lowerBag.Add(value: (low + 1L));
        lowerBag.Add(value: (low + 2L));
        var lower = lowerBag.Distribution();
        if ((lower != GeneratingFunction.FromBagDraw(values: [low - 1L, low + 1L, low + 2L], drawCount: 2)) ||
            (lower.CountAt(exponent: long.MinValue) != 1UL) || (lower.CountAt(exponent: long.MinValue + 1L) != 1UL) ||
            (lower.CountAt(exponent: long.MinValue + 3L) != 1UL) ||
            (lower.CountAtLeast(minimum: long.MaxValue) != 0UL) || (lower.CountAtMost(maximum: long.MaxValue) != 3UL)) {
            return "A bag anchored below Int64.MinValue lost representable sums or wrapped a cumulative query.";
        }
        if (GeneratingFunction.FromBagDraw(values: [long.MinValue, -1L, long.MaxValue], drawCount: 3).CountAt(exponent: -2L) != 1UL) {
            return "A whole-bag draw lost its representable sum after an intermediate crossed Int64.MinValue.";
        }

        // Invalid arguments
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = d6.Pow(exponent: -1))) {
            return "Pow(-1) did not throw ArgumentOutOfRangeException";
        }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = GeneratingFunction.Uniform(minimum: 5L, maximum: 2L))) {
            return "Uniform(5, 2) did not throw ArgumentOutOfRangeException";
        }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = GeneratingFunction.FromBagDraw(values: [1L, 2L], drawCount: -1))) {
            return "FromBagDraw negative drawCount did not throw ArgumentOutOfRangeException";
        }
        if (GeneratingFunction.FromBagDraw(values: [1L, 2L], drawCount: 3) != GeneratingFunction.Zero) {
            return "FromBagDraw drawCount > bagSize did not return Zero";
        }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = GeneratingFunction.FromBagDraw(items: [(1L, -1)], drawCount: 1))) {
            return "FromBagDraw negative multiplicity did not throw ArgumentOutOfRangeException";
        }
        if (!Throws<InvalidOperationException>(action: () => _ = GeneratingFunction.Zero.ExpectedValue())) {
            return "Zero.ExpectedValue() did not throw InvalidOperationException";
        }
        if (GeneratingFunction.Zero.RoundedExpectedValue() != 0L) {
            return "Zero.RoundedExpectedValue() did not return 0";
        }

        return null;
    }
    /// <summary>
    /// Verifies <see cref="MultisetFingerprint"/> exactness against a <see cref="BigInteger"/> oracle across
    /// permutations, incremental add/remove including zero factors, batch range ops, signed values, and unions.
    /// </summary>
    public static string? MultisetFingerprintVsOracle() {
        var fields = new[] {
            MultisetFingerprint.DefaultField,
            PrimeField64.Create(modulus: 65521UL),
            PrimeField64.Create(modulus: 101UL),
        };

        if (MultisetFingerprint.DefaultField != NumberTheoreticTransform.Field) {
            return "DefaultField != NumberTheoreticTransform.Field";
        }

        var rng = Pcg32XshRr.Create(state: 0xF1A9_5EED_0001UL, stream: 3UL);

        foreach (var field in fields) {
            var point = MultisetFingerprint.SamplePoint(field: field, seed: 0x123456789ABCDEF0UL, stream: 11UL);
            var empty = MultisetFingerprint.Empty(field: field, seed: 0x123456789ABCDEF0UL, stream: 11UL);

            if ((empty.Field != field) || (empty.Point != point) || (empty.Product != 1UL) || (empty.ZeroCount != 0) || (empty.Count != 0) || (empty.Value != 1UL)) {
                return $"Empty fingerprint invariants broken for p={field.Modulus}";
            }

            // Build a multiset containing regular elements, duplicates, AND two copies of the exact evaluation point r!
            var elements = new ulong[24];
            elements[0] = point;
            elements[1] = point;
            elements[2] = (point + field.Modulus); // also congruent to r mod p (when it fits)

            for (var i = 3; (i < elements.Length); ++i) {
                elements[i] = (((ulong)rng.NextUInt32() << 32) | rng.NextUInt32());
            }

            // Sequential Add
            var fpSeq = empty;

            foreach (var e in elements) { fpSeq = fpSeq.Add(element: e); }

            // Batch AddRange
            var fpBatch = empty.AddRange(elements: elements);

            if ((fpSeq != fpBatch) || (fpSeq.Count != elements.Length) || (fpSeq.ZeroCount != 3) || (fpSeq.Value != 0UL)) {
                return $"Zero-factor tracking or AddRange mismatch for p={field.Modulus}: seq={fpSeq}, batch={fpBatch}";
            }

            // Independent BigInteger oracle on the full multiset
            var oracleFull = MultisetFingerprintOracle(modulus: field.Modulus, point: point, elements: elements);

            if (fpSeq.Value != oracleFull) {
                return $"Full fingerprint {fpSeq.Value} != oracle {oracleFull} for p={field.Modulus}";
            }

            // Remove all three zero-factor copies one by one -> Value must stay 0 until the third is removed, then match oracle of remaining 21 elements!
            var afterRemove1 = fpSeq.Remove(element: elements[0]);
            var afterRemove2 = afterRemove1.Remove(element: elements[1]);
            var afterRemove3 = afterRemove2.Remove(element: elements[2]);
            var remaining = elements.AsSpan(start: 3);
            var oracleRemaining = MultisetFingerprintOracle(modulus: field.Modulus, point: point, elements: remaining);

            if ((afterRemove1.Value != 0UL) || (afterRemove1.ZeroCount != 2)
                || (afterRemove2.Value != 0UL) || (afterRemove2.ZeroCount != 1)
                || (afterRemove3.ZeroCount != 0) || (afterRemove3.Value != oracleRemaining)) {
                return $"Zero-factor removal recovery failed for p={field.Modulus}";
            }

            // Batch RemoveRange of the first 10 elements must equal sequential Remove and match oracle of last 14 elements
            var removedBatch = fpBatch.RemoveRange(elements: elements.AsSpan(start: 0, length: 10));
            var tail = elements.AsSpan(start: 10);
            var oracleTail = MultisetFingerprintOracle(modulus: field.Modulus, point: point, elements: tail);

            if ((removedBatch.Count != tail.Length) || (removedBatch.Value != oracleTail)) {
                return $"RemoveRange mismatch for p={field.Modulus}: got {removedBatch.Value}, expected {oracleTail}";
            }

            // Removing all elements in reverse order must return exactly to Empty
            var reversed = elements.ToArray();
            Array.Reverse(array: reversed);
            var roundTripped = fpSeq.RemoveRange(elements: reversed);

            if (roundTripped != empty) {
                return $"Full RemoveRange round-trip failed for p={field.Modulus}: got {roundTripped}";
            }

            // Permutation invariance + Union commutativity/associativity
            var leftHalf = empty.AddRange(elements: elements.AsSpan(start: 0, length: 11));
            var rightHalf = empty.AddRange(elements: elements.AsSpan(start: 11));
            var unionLR = leftHalf.Union(other: rightHalf);
            var unionRL = rightHalf.Union(other: leftHalf);

            if ((unionLR != fpSeq) || (unionRL != fpSeq)) {
                return $"Union mismatch for p={field.Modulus}";
            }

            // Signed long consistency (including negative numbers and long.MinValue)
            var signedValues = new[] { long.MinValue, -42L, -1L, 0L, 1L, 42L, long.MaxValue };
            var fpSignedSeq = empty;

            foreach (var s in signedValues) { fpSignedSeq = fpSignedSeq.Add(element: s); }

            var fpSignedBatch = empty.AddRange(elements: signedValues);

            if (fpSignedSeq != fpSignedBatch) {
                return $"Signed AddRange disagreed with signed Add for p={field.Modulus}";
            }

            var fpSignedBack = fpSignedSeq;

            for (var i = (signedValues.Length - 1); (i >= 0); --i) {
                fpSignedBack = fpSignedBack.Remove(element: signedValues[i]);
            }

            if (fpSignedBack != empty) {
                return $"Signed Add/Remove round-trip failed for p={field.Modulus}";
            }
        }

        // Default-field convenience overloads
        var defaultPt = MultisetFingerprint.SamplePoint(seed: 99UL, stream: 5UL);
        var defaultEmpty = MultisetFingerprint.Empty(seed: 99UL, stream: 5UL);
        var defaultAt = MultisetFingerprint.EmptyAt(point: defaultPt);

        if ((defaultEmpty != defaultAt) || (defaultPt >= MultisetFingerprint.DefaultField.Modulus)) {
            return "Default-field Empty / EmptyAt / SamplePoint disagreed";
        }

        return null;
    }
    /// <summary>
    /// Exhaustively verifies the Schwartz–Zippel collision bound (<c>collisions &lt;= n</c> across all <c>p</c> points of
    /// <c>F_p</c>) and checks refusal contracts on <see cref="MultisetFingerprint"/>.
    /// </summary>
    public static string? MultisetFingerprintSchwartzZippel() {
        var field = PrimeField64.Create(modulus: 101UL);
        var pairs = new (ulong[] Left, ulong[] Right)[] {
            ([7UL], [8UL]),
            ([1UL, 2UL], [1UL, 3UL]),
            ([1UL, 2UL, 3UL], [1UL, 2UL, 4UL]),
            ([10UL, 10UL, 20UL], [10UL, 20UL, 20UL]),
            ([1UL, 4UL, 9UL, 16UL, 25UL], [1UL, 4UL, 9UL, 17UL, 24UL]),
            ([2UL, 3UL, 5UL, 7UL, 11UL, 13UL, 17UL, 19UL], [2UL, 3UL, 5UL, 7UL, 11UL, 13UL, 17UL, 23UL]),
            ([5UL, 10UL, 15UL, 20UL, 25UL], [5UL, 10UL, 15UL, 20UL]),
        };

        foreach (var (left, right) in pairs) {
            var maxN = Math.Max(val1: left.Length, val2: right.Length);
            var collisions = 0;

            for (var r = 0UL; (r < field.Modulus); ++r) {
                var fpLeft = MultisetFingerprint.EmptyAt(field: field, point: r).AddRange(elements: left);
                var fpRight = MultisetFingerprint.EmptyAt(field: field, point: r).AddRange(elements: right);

                if (fpLeft.Value == fpRight.Value) { ++collisions; }
            }

            if (collisions > maxN) {
                return $"Schwartz–Zippel violated over F_101: {collisions} collisions > maxN={maxN}";
            }
        }

        // SamplePoint determinism & range
        var p1 = MultisetFingerprint.SamplePoint(field: field, seed: 777UL, stream: 2UL);
        var p2 = MultisetFingerprint.SamplePoint(field: field, seed: 777UL, stream: 2UL);

        if ((p1 != p2) || (p1 >= field.Modulus)) {
            return "SamplePoint non-deterministic or out of field range";
        }

        // Refusals
        var uninit = default(MultisetFingerprint);

        if (!Throws<InvalidOperationException>(action: () => _ = uninit.Value)) {
            return "default(MultisetFingerprint).Value did not throw";
        }
        if (!Throws<InvalidOperationException>(action: () => _ = uninit.Add(element: 1UL))) {
            return "default(MultisetFingerprint).Add did not throw";
        }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = MultisetFingerprint.EmptyAt(field: field, point: field.Modulus))) {
            return "EmptyAt(p) did not throw ArgumentOutOfRangeException";
        }

        var e1 = MultisetFingerprint.EmptyAt(field: field, point: 5UL);
        var e2 = MultisetFingerprint.EmptyAt(field: field, point: 6UL);
        var eOtherField = MultisetFingerprint.EmptyAt(field: PrimeField64.Create(modulus: 103UL), point: 5UL);

        if (!Throws<InvalidOperationException>(action: () => _ = e1.Remove(element: 1UL))) {
            return "Remove on empty fingerprint did not throw";
        }
        if (!Throws<InvalidOperationException>(action: () => _ = e1.Add(element: 1UL).Remove(element: 5UL))) {
            return "Remove of evaluation point when ZeroCount==0 did not throw";
        }
        if (!Throws<ArgumentException>(action: () => _ = e1.Union(other: e2))) {
            return "Union with mismatched points did not throw";
        }
        if (!Throws<ArgumentException>(action: () => _ = e1.Union(other: eOtherField))) {
            return "Union with mismatched fields did not throw";
        }

        return null;
    }

    private static Dictionary<long, BigInteger> EnumerateDiceSumOracle(long min, long max, int count) {
        var result = new Dictionary<long, BigInteger>();

        void Recurse(int remaining, long runningSum) {
            if (remaining == 0) {
                AddOracle(target: result, exponent: runningSum, weight: BigInteger.One);

                return;
            }

            for (var face = min; (face <= max); ++face) {
                Recurse(remaining: (remaining - 1), runningSum: (runningSum + face));
            }
        }

        Recurse(remaining: count, runningSum: 0L);

        return result;
    }
    private static Dictionary<long, BigInteger> EnumerateBagDrawOracle(long[] bag, int drawCount) {
        var result = new Dictionary<long, BigInteger>();

        void Recurse(int index, int remaining, long runningSum) {
            if (remaining == 0) {
                AddOracle(target: result, exponent: runningSum, weight: BigInteger.One);

                return;
            }
            if ((bag.Length - index) < remaining) { return; }

            Recurse(index: (index + 1), remaining: (remaining - 1), runningSum: (runningSum + bag[index]));
            Recurse(index: (index + 1), remaining: remaining, runningSum: runningSum);
        }

        Recurse(index: 0, remaining: drawCount, runningSum: 0L);

        return result;
    }
    private static Dictionary<long, BigInteger> MultiplyOracle(Dictionary<long, BigInteger> left, Dictionary<long, BigInteger> right) {
        var result = new Dictionary<long, BigInteger>();

        foreach (var (lk, lw) in left) {
            foreach (var (rk, rw) in right) {
                AddOracle(target: result, exponent: (lk + rk), weight: (lw * rw));
            }
        }

        return result;
    }
    private static Dictionary<long, BigInteger> TruncateOracle(Dictionary<long, BigInteger> source, long minExponent, long maxExponent) {
        var result = new Dictionary<long, BigInteger>();

        foreach (var (k, w) in source) {
            if ((k >= minExponent) && (k <= maxExponent) && !w.IsZero) { result[k] = w; }
        }

        return result;
    }
    private static void AddOracle(Dictionary<long, BigInteger> target, long exponent, BigInteger weight) {
        if (weight.IsZero) { return; }

        var next = (target.TryGetValue(key: exponent, value: out var current) ? (current + weight) : weight);

        if (next.IsZero) {
            target.Remove(key: exponent);
        } else {
            target[exponent] = next;
        }
    }
    private static string? CompareAgainstOracle(GeneratingFunction actual, Dictionary<long, BigInteger> oracle, string label) {
        if (oracle.Count == 0) {
            return (actual.IsZero ? null : $"{label}: expected Zero, got {actual}");
        }

        var minK = oracle.Keys.Min();
        var maxK = oracle.Keys.Max();

        if ((actual.MinExponent != minK) || (actual.MaxExponent != maxK)) {
            return $"{label}: exponent range [{actual.MinExponent}..{actual.MaxExponent}] != [{minK}..{maxK}]";
        }
        if (actual.Coefficients.Length != (int)((maxK - minK) + 1L)) {
            return $"{label}: Coefficients.Length {actual.Coefficients.Length} != {(maxK - minK) + 1L}";
        }

        for (var k = minK; (k <= maxK); ++k) {
            var expected = (oracle.TryGetValue(key: k, value: out var w) ? w : BigInteger.Zero);

            if ((BigInteger)actual[k] != expected) {
                return $"{label}: coeff[{k}] = {actual[k]} != oracle {expected}";
            }
        }

        return null;
    }
    private static ulong MultisetFingerprintOracle(ulong modulus, ulong point, ReadOnlySpan<ulong> elements) {
        var p = new BigInteger(value: modulus);
        var r = new BigInteger(value: point);
        var product = BigInteger.One;

        foreach (var element in elements) {
            var a = (new BigInteger(value: element) % p);
            var factor = ((r - a + p) % p);

            product = ((product * factor) % p);
        }

        return (ulong)product;
    }
    private static bool Throws<TException>(Action action)
        where TException : Exception {
        try {
            action();

            return false;
        } catch (TException) {
            return true;
        }
    }
}
