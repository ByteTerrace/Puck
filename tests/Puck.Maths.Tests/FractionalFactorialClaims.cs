namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="FractionalFactorial"/> and <see cref="FractionalFactorialDesign"/>: orthogonality,
/// exact balance, resolution and alias chains checked by brute-force <c>GF(2)^k</c> enumeration across the full catalog
/// of <c>2^(k-p)</c> designs; effect estimates and per-block contrasts checked against the shared independent
/// Householder QR oracle (<see cref="DenseLinearOracle.SolveByHouseholderQr"/>) over the full model matrix; multivariate
/// joint screening recovery of main effects and two-factor interactions; randomization and refusals.</summary>
internal static class FractionalFactorialClaims {
    private const double Tolerance = 1e-10;

    public static string? DesignStructureAndAliases() {
        (int Factors, int Fraction, int? ExpectedResolution)[] catalog = [
            (1, 0, null), (2, 0, null), (3, 0, null), (4, 0, null),
            (3, 1, 3), (4, 1, 4), (5, 1, 5), (5, 2, 3),
            (6, 1, 6), (6, 2, 4), (6, 3, 3),
            (7, 1, 7), (7, 2, 4), (7, 3, 4), (7, 4, 3),
            (8, 1, 8), (8, 2, 5), (8, 3, 4), (8, 4, 4),
        ];

        foreach (var (factors, fraction, expectedResolution) in catalog) {
            var design = FractionalFactorial.Standard(factors: factors, fraction: fraction);
            var runs = design.RunCount;

            if (design.Resolution != expectedResolution) {
                return $"2^({factors}-{fraction}): resolution {design.Resolution}, expected {expectedResolution}";
            }
            if (runs != (1 << (factors - fraction))) {
                return $"2^({factors}-{fraction}): run count {runs}, expected {1 << (factors - fraction)}";
            }

            // Build the full run-by-factor sign matrix independently and check balance and pairwise orthogonality.
            var matrix = new int[runs, factors];
            var rowLevels = new int[factors];

            for (var u = 0; (u < runs); u++) {
                design.Levels(run: u, destination: rowLevels);
                for (var j = 0; (j < factors); j++) {
                    if ((rowLevels[j] != -1) && (rowLevels[j] != 1)) { return $"2^({factors}-{fraction}): invalid level {rowLevels[j]}"; }
                    if (rowLevels[j] != design.Level(run: u, factor: j)) { return $"2^({factors}-{fraction}): Levels disagreed with Level"; }
                    matrix[u, j] = rowLevels[j];
                }
            }
            for (var j = 0; (j < factors); j++) {
                var sum = 0;

                for (var u = 0; (u < runs); u++) { sum += matrix[u, j]; }
                if (sum != 0) { return $"2^({factors}-{fraction}): factor {j} is unbalanced (sum {sum})"; }
                for (var k = (j + 1); (k < factors); k++) {
                    var dot = 0;

                    for (var u = 0; (u < runs); u++) { dot += (matrix[u, j] * matrix[u, k]); }
                    if (dot != 0) { return $"2^({factors}-{fraction}): factors {j} and {k} are not orthogonal (dot {dot})"; }
                }
            }

            // Independently verify every effect column against product of factor levels and every alias claim by
            // direct column equality across all runs.
            var effects = design.Effects(maxOrder: 2);

            if (effects.Select(selector: static e => e.BaseMask).Distinct().Count() != effects.Length) {
                return $"2^({factors}-{fraction}): duplicate orthogonal columns in Effects()";
            }

            var allLowOrder = new List<uint>();

            for (var a = 0; (a < factors); a++) { allLowOrder.Add(item: (1U << a)); }
            for (var a = 0; (a < factors); a++) {
                for (var b = (a + 1); (b < factors); b++) { allLowOrder.Add(item: ((1U << a) | (1U << b))); }
            }

            int[] ColumnOf(uint mask) {
                var col = new int[runs];

                for (var u = 0; (u < runs); u++) {
                    var prod = 1;

                    for (var j = 0; (j < factors); j++) {
                        if ((mask & (1U << j)) != 0U) { prod *= matrix[u, j]; }
                    }
                    col[u] = prod;
                }
                return col;
            }

            foreach (var effect in effects) {
                var primaryCol = ColumnOf(mask: effect.Mask);
                var expectedAliases = allLowOrder.Where(predicate: m => (m != effect.Mask) && ColumnOf(mask: m).SequenceEqual(second: primaryCol)).Order().ToArray();
                var actualAliases = effect.Aliases.Order().ToArray();

                if (!actualAliases.SequenceEqual(second: expectedAliases)) {
                    return $"2^({factors}-{fraction}) mask 0x{effect.Mask:X}: aliases [{string.Join(separator: ",", values: actualAliases)}] != direct column aliases [{string.Join(separator: ",", values: expectedAliases)}]";
                }
                // Resolution IV+ must leave every main effect clear of all 2-factor interactions.
                if ((effect.Order == 1) && ((expectedResolution is null) || (expectedResolution >= 4)) && !effect.Clear) {
                    return $"2^({factors}-{fraction}) resolution {expectedResolution}: main effect 0x{effect.Mask:X} is not clear";
                }
                // Resolution V+ must leave every 2-factor interaction clear too.
                if ((effect.Order == 2) && ((expectedResolution is null) || (expectedResolution >= 5)) && !effect.Clear) {
                    return $"2^({factors}-{fraction}) resolution {expectedResolution}: 2FI 0x{effect.Mask:X} is not clear";
                }
            }
        }
        return null;
    }

    public static string? EffectsAgainstHouseholderQrOracle() {
        var rng = Pcg32XshRr.Create(state: 0xFACE_0F00UL, stream: 3UL);
        (int Factors, int Fraction, int Replicates, int Figures)[] cases = [
            (3, 0, 4, 3),
            (4, 1, 5, 4),
            (5, 1, 3, 6),
            (6, 2, 4, 5),
            (7, 3, 3, 4),
        ];

        foreach (var (factors, fraction, replicates, figures) in cases) {
            var design = FractionalFactorial.Standard(factors: factors, fraction: fraction);
            var runs = design.RunCount;
            var effects = design.Effects(maxOrder: 2);
            var responses = new double[replicates * runs * figures];

            for (var i = 0; (i < responses.Length); i++) { responses[i] = ((20.0 * Uniform(random: ref rng)) - 5.0); }

            var analysis = FractionalFactorial.Analyze(
                design: design,
                figures: figures,
                maxOrder: 2,
                options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 300, Seed: 7UL, Shrinkage: 0.5),
                replicates: replicates,
                responses: responses
            );

            // Build the full (replicates * runs) x (1 + effects.Length) OLS design matrix independently and solve each
            // figure column via the shared Householder QR oracle (DenseLinearOracle).
            var totalRows = (replicates * runs);
            var modelCols = (1 + effects.Length);
            var xFull = new double[totalRows, modelCols];
            var xBlock = new double[runs, modelCols];

            for (var u = 0; (u < runs); u++) {
                xBlock[u, 0] = 1.0;
                for (var e = 0; (e < effects.Length); e++) {
                    var prod = 1;

                    for (var f = 0; (f < factors); f++) {
                        if ((effects[e].Mask & (1U << f)) != 0U) { prod *= design.Level(run: u, factor: f); }
                    }
                    xBlock[u, 1 + e] = prod;
                }
            }
            for (var r = 0; (r < replicates); r++) {
                for (var u = 0; (u < runs); u++) {
                    for (var c = 0; (c < modelCols); c++) { xFull[(r * runs) + u, c] = xBlock[u, c]; }
                }
            }

            for (var j = 0; (j < figures); j++) {
                var yFull = new double[totalRows];

                for (var row = 0; (row < totalRows); row++) { yFull[row] = responses[(row * figures) + j]; }

                var betaFull = DenseLinearOracle.SolveByHouseholderQr(matrix: xFull, target: yFull);

                if (Math.Abs(value: (analysis.GrandMean[j] - betaFull[0])) > Tolerance) {
                    return $"2^({factors}-{fraction}) fig {j}: grand mean {analysis.GrandMean[j]} != QR intercept {betaFull[0]}";
                }
                for (var e = 0; (e < effects.Length); e++) {
                    var expectedEffect = (2.0 * betaFull[1 + e]);
                    var actualEffect = analysis.Effects[e].Verdict.PerFigure[j].MeanDifference;

                    if (Math.Abs(value: (actualEffect - expectedEffect)) > Tolerance) {
                        return $"2^({factors}-{fraction}) effect {e} fig {j}: mean effect {actualEffect} != 2*QR beta {expectedEffect}";
                    }
                }

                // Also check per-block contrasts against per-block QR solves.
                for (var e = 0; (e < effects.Length); e++) {
                    var blockContrasts = new double[replicates * figures];

                    FractionalFactorial.BlockContrasts(baseMask: effects[e].BaseMask, contrasts: blockContrasts, design: design, figures: figures, replicates: replicates, responses: responses);
                    for (var r = 0; (r < replicates); r++) {
                        var yBlock = new double[runs];

                        for (var u = 0; (u < runs); u++) { yBlock[u] = responses[((r * runs) + u) * figures + j]; }

                        var betaBlock = DenseLinearOracle.SolveByHouseholderQr(matrix: xBlock, target: yBlock);

                        if (Math.Abs(value: (blockContrasts[(r * figures) + j] - (2.0 * betaBlock[1 + e]))) > Tolerance) {
                            return $"2^({factors}-{fraction}) block {r} effect {e} fig {j}: block contrast {blockContrasts[(r * figures) + j]} != 2*QR {2.0 * betaBlock[1 + e]}";
                        }
                    }
                }
            }
        }
        return null;
    }

    public static string? MultivariateRecoveryAndRefusals() {
        // 2^(5-1)_V (16 runs, 5 factors, resolution V): 4 replicate blocks, 6 figures.
        // True effects: factor A lowers figure 0 by -3.0 ms and raises figure 1 by +0.8 ms;
        // factor C lowers figure 3 by -2.5 ms; interaction A:C raises figure 0 by +1.6 ms;
        // all other factors (B, D, E) and other interactions are pure noise.
        var design = FractionalFactorial.Standard(factors: 5, fraction: 1);
        const int Replicates = 4;
        const int Figures = 6;
        var responses = new double[Replicates * design.RunCount * Figures];
        var rng = Pcg32XshRr.Create(state: 0xD0E5_5C00UL, stream: 7UL);

        for (var r = 0; (r < Replicates); r++) {
            for (var u = 0; (u < design.RunCount); u++) {
                var a = design.Level(run: u, factor: 0);
                var c = design.Level(run: u, factor: 2);
                var offset = (((r * design.RunCount) + u) * Figures);

                for (var j = 0; (j < Figures); j++) {
                    var baseline = (5.0 + j + (0.2 * r)); // slow drift across replicate blocks cancels out inside each block!
                    var noise = (0.12 * (double)rng.NextGaussian());
                    var signal = j switch {
                        0 => ((-1.5 * a) + (0.8 * a * c)), // full effect A = -3.0, A:C = +1.6
                        1 => (0.4 * a),                    // full effect A = +0.8
                        3 => (-1.25 * c),                  // full effect C = -2.5
                        _ => 0.0,
                    };

                    responses[offset + j] = (baseline + signal + noise);
                }
            }
        }

        var result = FractionalFactorial.Analyze(
            design: design,
            figures: Figures,
            maxOrder: 2,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 1000, Seed: 11UL, Shrinkage: 0.5),
            replicates: Replicates,
            responses: responses
        );

        FractionalFactorialEffectResult ByMask(uint mask) => result.Effects.Single(predicate: e => (e.Effect.Mask == mask));

        var effA = ByMask(mask: 0b00001U);
        var effB = ByMask(mask: 0b00010U);
        var effC = ByMask(mask: 0b00100U);
        var effAC = ByMask(mask: 0b00101U);

        if (!effA.Verdict.Changed || !effA.Verdict.CarrierIndices.Contains(value: 0) || !effA.Verdict.CarrierIndices.Contains(value: 1)) {
            return $"factor A missed or wrong carriers: changed={effA.Verdict.Changed}, p={effA.Verdict.PValue}";
        }
        if (!effC.Verdict.Changed || !effC.Verdict.CarrierIndices.Contains(value: 3)) {
            return $"factor C missed or wrong carriers: changed={effC.Verdict.Changed}, p={effC.Verdict.PValue}";
        }
        if (!effAC.Verdict.Changed || !effAC.Verdict.CarrierIndices.Contains(value: 0)) {
            return $"interaction A:C missed or wrong carriers: changed={effAC.Verdict.Changed}, p={effAC.Verdict.PValue}";
        }
        if (effB.Verdict.Changed) {
            return $"inert factor B triggered false change (p={effB.Verdict.PValue})";
        }
        if ((Math.Abs(value: (effA.Verdict.PerFigure[0].MeanDifference - (-3.0))) > 0.25) ||
            (Math.Abs(value: (effAC.Verdict.PerFigure[0].MeanDifference - 1.6)) > 0.25)) {
            return $"effect magnitudes drifted: A[0]={effA.Verdict.PerFigure[0].MeanDifference}, AC[0]={effAC.Verdict.PerFigure[0].MeanDifference}";
        }

        // Randomized run order is a valid permutation and reproduces bit-for-bit from seed.
        var orderA = design.RandomizedRunOrder(replicate: 0, seed: 42UL);
        var orderB = design.RandomizedRunOrder(replicate: 0, seed: 42UL);
        var orderNext = design.RandomizedRunOrder(replicate: 1, seed: 42UL);

        if (!orderA.SequenceEqual(second: orderB) || !orderA.Order().SequenceEqual(second: Enumerable.Range(start: 0, count: design.RunCount))) {
            return "RandomizedRunOrder is not a deterministic permutation of 0..RunCount-1";
        }
        if (orderA.SequenceEqual(second: orderNext)) {
            return "consecutive replicates produced identical run order";
        }

        // Fewer than 3 replicates produce InsufficientUnits rather than guessing.
        var twoReps = FractionalFactorial.Analyze(design: FractionalFactorial.Standard(factors: 3, fraction: 1), figures: 2, replicates: 2, responses: new double[2 * 4 * 2]);

        if (twoReps.Effects.Any(predicate: static e => ((e.Verdict.Status != JointComparisonStatus.InsufficientUnits) || e.Verdict.Changed))) {
            return "2 replicates did not report InsufficientUnits";
        }

        // Refusals: resolution < III, out-of-range factors/generators, mismatched response length, NaN.
        if (!Throws<ArgumentException>(action: () => _ = FractionalFactorial.Create(factors: 4, generators: [0b011U, 0b011U]))) { return "resolution-II duplicate generator was not refused"; }
        if (!Throws<ArgumentException>(action: () => _ = FractionalFactorial.Create(factors: 3, generators: [0b01U]))) { return "single-factor generator was not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = FractionalFactorial.Standard(factors: 0))) { return "zero factors not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = FractionalFactorial.Standard(factors: 2, fraction: 1))) { return "unsupported 2^(2-1) catalog design not refused"; }
        if (!Throws<ArgumentException>(action: () => _ = FractionalFactorial.Analyze(design: design, figures: 1, replicates: 1, responses: [1.0]))) { return "short response buffer not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = FractionalFactorial.Analyze(design: FractionalFactorial.Standard(factors: 1), figures: 1, replicates: 1, responses: [double.NaN, 1.0]))) { return "NaN response not refused"; }
        return null;
    }

    private static double Uniform(ref Pcg32XshRr random) => (random.NextUInt32() / 4294967296.0);
}
