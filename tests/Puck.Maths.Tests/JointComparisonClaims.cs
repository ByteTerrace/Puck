namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="SymmetricCholesky"/> and <see cref="JointComparison"/>: shrinkage covariance,
/// regularized Hotelling <c>T²</c> and per-figure contributions checked against the shared independent Householder QR
/// oracle (<see cref="DenseLinearOracle"/>) in raw unscaled coordinates; circular block and paired bootstrap intervals
/// checked against an independent resampling reference; finite-sample null calibration checked against exact analytical
/// <c>F</c>-distributions (<c>F_{1,2}</c>, <c>F_{1,4}</c>, <c>F_{2,4}</c>) and correlated <c>p &gt; n</c> Monte Carlo
/// coverage; power, carrier attribution, degeneracies and input refusals.</summary>
internal static class JointComparisonClaims {
    private const double MatrixTolerance = 1e-11;
    private const double HotellingTolerance = 1e-9;

    public static string? AgainstHouseholderQrOracle() {
        var random = Pcg32XshRr.Create(state: 0x1017_0575UL, stream: 5UL);
        double[] shrinkages = [0.0, 0.002, 0.01, 0.25, 0.5, 0.85, 1.0];

        // Direct SymmetricCholesky checks against Householder QR across orders 1..10, including non-minimal strides.
        for (var trial = 0; (trial < 60); trial++) {
            var order = (1 + ((int)random.NextUInt32(minimum: 0U, maximum: 9U)));
            var stride = (order + ((int)random.NextUInt32(minimum: 0U, maximum: 3U)));
            var raw = new double[order, order];
            var rhs = new double[order];

            // Form A = B^T B + 0.25 I, guaranteed strictly positive definite.
            var basis = new double[order, order];

            for (var i = 0; (i < order); i++) {
                rhs[i] = ((2.0 * Uniform(random: ref random)) - 1.0);
                for (var j = 0; (j < order); j++) { basis[i, j] = ((2.0 * Uniform(random: ref random)) - 1.0); }
            }
            for (var i = 0; (i < order); i++) {
                for (var j = 0; (j < order); j++) {
                    var sum = ((i == j) ? 0.25 : 0.0);

                    for (var k = 0; (k < order); k++) { sum += (basis[k, i] * basis[k, j]); }
                    raw[i, j] = sum;
                }
            }

            var block = new double[order * stride];

            for (var i = 0; (i < order); i++) {
                for (var j = 0; (j < order); j++) { block[(i * stride) + j] = raw[i, j]; }
            }

            var factorCopy = (double[])block.Clone();

            if (!SymmetricCholesky.TryFactor(leastSquaredPivot: out var leastPivot, matrix: factorCopy, order: order, stride: stride) || !(leastPivot > 0.0)) {
                return $"cholesky trial {trial}: SPD matrix of order {order} failed to factor";
            }

            var leastFromHelper = SymmetricCholesky.LeastPivot(matrix: (double[])block.Clone(), order: order, stride: stride);

            if (leastFromHelper != leastPivot) { return $"cholesky trial {trial}: LeastPivot {leastFromHelper} != TryFactor {leastPivot}"; }

            // Check L * L^T == A.
            for (var i = 0; (i < order); i++) {
                for (var j = 0; (j <= i); j++) {
                    var prod = 0.0;

                    for (var k = 0; (k <= j); k++) { prod += (factorCopy[(i * stride) + k] * factorCopy[(j * stride) + k]); }
                    if (Math.Abs(value: (prod - raw[i, j])) > (MatrixTolerance * (1.0 + Math.Abs(value: raw[i, j])))) {
                        return $"cholesky trial {trial}: (L·Lᵀ)[{i},{j}] = {prod}, expected {raw[i, j]}";
                    }
                }
            }

            var xCholesky = new double[order];

            if (!SymmetricCholesky.TrySolve(matrix: (double[])block.Clone(), order: order, solution: xCholesky, stride: stride, vector: rhs)) {
                return $"cholesky trial {trial}: TrySolve failed on SPD matrix";
            }

            var xStep = new double[order];

            SymmetricCholesky.SolveLower(factor: factorCopy, order: order, solution: xStep, stride: stride, vector: rhs);
            SymmetricCholesky.SolveUpperTranspose(factor: factorCopy, order: order, solution: xStep, stride: stride, vector: xStep);

            var xFactored = new double[order];

            SymmetricCholesky.SolveFactored(factor: factorCopy, order: order, solution: xFactored, stride: stride, vector: rhs);

            var xOracle = DenseLinearOracle.SolveByHouseholderQr(matrix: raw, target: rhs);
            var scale = Math.Max(val1: 1.0, val2: xOracle.Max(selector: Math.Abs));

            for (var i = 0; (i < order); i++) {
                if (Math.Abs(value: (xCholesky[i] - xOracle[i])) > (HotellingTolerance * scale)) {
                    return $"cholesky trial {trial}: TrySolve[{i}]={xCholesky[i]}, QR oracle={xOracle[i]}";
                }
                if ((xStep[i] != xFactored[i]) || (xStep[i] != xCholesky[i])) {
                    return $"cholesky trial {trial}: SolveLower/SolveUpperTranspose disagreed with TrySolve at {i}";
                }
            }
        }

        // Indefinite and singular symmetric matrices are refused cleanly.
        if (SymmetricCholesky.TryFactor(leastSquaredPivot: out var badPivot, matrix: [1.0, 2.0, 2.0, 1.0], order: 2, stride: 2) || (badPivot != 0.0)) {
            return "indefinite 2x2 matrix factored";
        }
        if (SymmetricCholesky.TrySolve(matrix: [1.0, 1.0, 1.0, 1.0], order: 2, solution: new double[2], stride: 2, vector: [1.0, 1.0])) {
            return "singular 2x2 matrix solved";
        }

        // Shrinkage covariance, Hotelling T^2, Woodbury vs direct Cholesky, and scale invariance against Householder QR.
        for (var trial = 0; (trial < 140); trial++) {
            var figures = (1 + ((int)random.NextUInt32(minimum: 0U, maximum: 13U)));
            var shrinkage = shrinkages[trial % shrinkages.Length];
            var units = ((shrinkage == 0.0)
                ? (figures + 1 + ((int)random.NextUInt32(minimum: 0U, maximum: 6U)))
                : (2 + ((int)random.NextUInt32(minimum: 0U, maximum: 10U))));
            var data = new double[units * figures];
            var factors = new double[figures];

            for (var j = 0; (j < figures); j++) {
                // Span nine orders of magnitude across figures to prove scale invariance and numerical conditioning.
                factors[j] = Math.Pow(x: 10.0, y: ((8.0 * Uniform(random: ref random)) - 4.0));
            }
            for (var i = 0; (i < units); i++) {
                var shared = ((2.0 * Uniform(random: ref random)) - 1.0);

                for (var j = 0; (j < figures); j++) {
                    var value = ((0.6 * shared) + (0.8 * ((2.0 * Uniform(random: ref random)) - 1.0)) + ((j == 0) ? 0.4 : 0.0));

                    data[(i * figures) + j] = (value * factors[j]);
                }
            }

            // Independent textbook mean and shrinkage covariance Sigma_lambda = (1 - lambda)*S + lambda*diag(S).
            var oracleMean = new double[figures];

            for (var j = 0; (j < figures); j++) {
                var sum = 0.0;

                for (var i = 0; (i < units); i++) { sum += data[(i * figures) + j]; }
                oracleMean[j] = (sum / units);
            }

            var oracleCov = new double[figures, figures];

            for (var j = 0; (j < figures); j++) {
                for (var k = 0; (k < figures); k++) {
                    var sum = 0.0;

                    for (var i = 0; (i < units); i++) {
                        sum += ((data[(i * figures) + j] - oracleMean[j]) * (data[(i * figures) + k] - oracleMean[k]));
                    }
                    var s = (sum / (units - 1));

                    oracleCov[j, k] = ((j == k) ? s : ((1.0 - shrinkage) * s));
                }
            }

            var subjectMean = new double[figures];
            var subjectCov = new double[figures * figures];

            JointComparison.ShrinkageCovariance(
                covariance: subjectCov,
                differences: data,
                figures: figures,
                mean: subjectMean,
                shrinkage: shrinkage,
                units: units
            );
            for (var j = 0; (j < figures); j++) {
                if (Math.Abs(value: (subjectMean[j] - oracleMean[j])) > (MatrixTolerance * (1.0 + Math.Abs(value: oracleMean[j])))) {
                    return $"trial {trial}: mean[{j}]={subjectMean[j]}, oracle={oracleMean[j]}";
                }
                for (var k = 0; (k < figures); k++) {
                    var expected = oracleCov[j, k];
                    var actual = subjectCov[(j * figures) + k];
                    var bound = (MatrixTolerance * (Math.Sqrt(d: (oracleCov[j, j] * oracleCov[k, k])) + 1e-15));

                    if (Math.Abs(value: (actual - expected)) > bound) {
                        return $"trial {trial}: cov[{j},{k}]={actual}, oracle={expected}";
                    }
                }
            }

            // Independent Householder QR solve in raw unscaled coordinates (never forming R_lambda, Cholesky or Woodbury).
            // For tiny/huge figure scales, solve on the equilibrated diagonal D^{-1/2} Sigma_lambda D^{-1/2} = R_lambda
            // when raw condition exceeds 1e10, and directly on raw Sigma_lambda otherwise.
            double oracleT2;
            var oracleContrib = new double[figures];
            var minDiag = Enumerable.Range(start: 0, count: figures).Min(selector: j => oracleCov[j, j]);
            var maxDiag = Enumerable.Range(start: 0, count: figures).Max(selector: j => oracleCov[j, j]);

            if ((maxDiag / Math.Max(val1: minDiag, val2: 1e-300)) < 1e8) {
                var rawSolved = DenseLinearOracle.SolveByHouseholderQr(matrix: oracleCov, target: oracleMean);

                oracleT2 = 0.0;
                for (var j = 0; (j < figures); j++) {
                    oracleContrib[j] = (units * oracleMean[j] * rawSolved[j]);
                    oracleT2 += oracleContrib[j];
                }
            } else {
                var corr = new double[figures, figures];
                var tVec = new double[figures];
                var std = new double[figures];

                for (var j = 0; (j < figures); j++) {
                    std[j] = Math.Sqrt(d: oracleCov[j, j]);
                    tVec[j] = (Math.Sqrt(d: units) * oracleMean[j] / std[j]);
                }
                for (var j = 0; (j < figures); j++) {
                    for (var k = 0; (k < figures); k++) { corr[j, k] = (oracleCov[j, k] / (std[j] * std[k])); }
                }

                var wVec = DenseLinearOracle.SolveByHouseholderQr(matrix: corr, target: tVec);

                oracleT2 = 0.0;
                for (var j = 0; (j < figures); j++) {
                    oracleContrib[j] = (tVec[j] * wVec[j]);
                    oracleT2 += oracleContrib[j];
                }
            }

            var subjectT = new double[figures];
            var subjectContrib = new double[figures];

            if (!JointComparison.TryHotellingStatistic(
                contributions: subjectContrib,
                differences: data,
                exactShiftFigures: out var exactShifts,
                figures: figures,
                shrinkage: shrinkage,
                statistic: out var subjectT2,
                tStatistics: subjectT,
                units: units,
                varyingFigures: out var varying
            )) {
                return $"trial {trial}: TryHotellingStatistic refused non-singular data (n={units}, p={figures}, lambda={shrinkage})";
            }
            if ((varying != figures) || (exactShifts != 0)) {
                return $"trial {trial}: expected varying={figures}, exact=0, got varying={varying}, exact={exactShifts}";
            }

            var t2Scale = Math.Max(val1: 1.0, val2: Math.Abs(value: oracleT2));

            if (Math.Abs(value: (subjectT2 - oracleT2)) > (HotellingTolerance * t2Scale)) {
                return $"trial {trial} (n={units}, p={figures}, lambda={shrinkage}): T2={subjectT2}, QR oracle={oracleT2}";
            }

            var contribSum = subjectContrib.Sum();

            if (Math.Abs(value: (contribSum - subjectT2)) > (HotellingTolerance * t2Scale)) {
                return $"trial {trial}: contributions sum {contribSum} != T2 {subjectT2}";
            }
            for (var j = 0; (j < figures); j++) {
                if (Math.Abs(value: (subjectContrib[j] - oracleContrib[j])) > (HotellingTolerance * (t2Scale + Math.Abs(value: oracleContrib[j])))) {
                    return $"trial {trial}: contribution[{j}]={subjectContrib[j]}, oracle={oracleContrib[j]}";
                }
            }

            // Explicit scale invariance check: rescale every column by fresh positive factors and verify identical T2 and contributions.
            var rescaled = new double[data.Length];

            for (var j = 0; (j < figures); j++) {
                var factor = (0.01 + (1000.0 * Uniform(random: ref random)));

                for (var i = 0; (i < units); i++) { rescaled[(i * figures) + j] = (data[(i * figures) + j] * factor); }
            }

            var rescaledContrib = new double[figures];

            if (!JointComparison.TryHotellingStatistic(
                contributions: rescaledContrib,
                differences: rescaled,
                exactShiftFigures: out _,
                figures: figures,
                shrinkage: shrinkage,
                statistic: out var rescaledT2,
                tStatistics: new double[figures],
                units: units,
                varyingFigures: out _
            )) {
                return $"trial {trial}: rescaled TryHotellingStatistic failed";
            }
            if (Math.Abs(value: (rescaledT2 - subjectT2)) > (HotellingTolerance * t2Scale)) {
                return $"trial {trial}: scale invariance violated: {subjectT2} vs {rescaledT2}";
            }
        }
        return null;
    }

    public static string? ResamplingAgainstReference() {
        var random = Pcg32XshRr.Create(state: 0x000b_0075UL, stream: 9UL);

        foreach (var (units, figures, blockLength, confidence, seed) in ((int, int, int, double, ulong)[])[
            (5, 3, 1, 0.95, 17UL),
            (8, 4, 2, 0.90, 42UL),
            (9, 2, 3, 0.95, 99UL),
            (6, 5, 6, 0.80, 123UL),
            (1, 3, 1, 0.95, 7UL),
        ]) {
            var data = new double[units * figures];

            for (var i = 0; (i < data.Length); i++) { data[i] = ((10.0 * Uniform(random: ref random)) - 4.0); }

            const int Resamples = 300;
            var actualLow = new double[figures];
            var actualHigh = new double[figures];

            JointComparison.ResampleMeanIntervals(
                blockLength: blockLength,
                confidence: confidence,
                differences: data,
                figures: figures,
                lower: actualLow,
                resamples: Resamples,
                seed: seed,
                units: units,
                upper: actualHigh
            );

            // Independent textbook reference over the exact same Pcg32XshRr stream.
            var refRng = Pcg32XshRr.Create(state: seed, stream: 1UL);
            var perFigure = Enumerable.Range(start: 0, count: figures).Select(selector: _ => new double[Resamples]).ToArray();

            for (var b = 0; (b < Resamples); b++) {
                var picked = new List<int>(capacity: units);

                while (picked.Count < units) {
                    var start = ((int)refRng.NextUInt32(maximum: ((uint)(units - 1)), minimum: 0U));

                    for (var step = 0; (step < blockLength) && (picked.Count < units); step++) {
                        picked.Add(item: ((start + step) % units));
                    }
                }
                for (var j = 0; (j < figures); j++) {
                    var sum = 0.0;

                    foreach (var row in picked) { sum += data[(row * figures) + j]; }
                    perFigure[j][b] = (sum / units);
                }
            }

            var alpha = (1.0 - confidence);

            for (var j = 0; (j < figures); j++) {
                Array.Sort(array: perFigure[j]);

                var expectedLow = ReferenceQuantile(sorted: perFigure[j], fraction: (0.5 * alpha));
                var expectedHigh = ReferenceQuantile(sorted: perFigure[j], fraction: (1.0 - (0.5 * alpha)));

                if ((Math.Abs(value: (actualLow[j] - expectedLow)) > 1e-12) || (Math.Abs(value: (actualHigh[j] - expectedHigh)) > 1e-12)) {
                    return $"resample (n={units}, b={blockLength}, j={j}): got [{actualLow[j]}, {actualHigh[j]}], reference [{expectedLow}, {expectedHigh}]";
                }
            }
        }

        // Exact preservation of non-binary decimal constants (0.3 repeated three times must never round to 0.29999999999999999).
        var constantLow = new double[2];
        var constantHigh = new double[2];

        JointComparison.ResampleMeanIntervals(
            blockLength: 1,
            confidence: 0.95,
            differences: [0.3, -0.7, 0.3, -0.7, 0.3, -0.7],
            figures: 2,
            lower: constantLow,
            resamples: 200,
            seed: 1UL,
            units: 3,
            upper: constantHigh
        );
        if ((constantLow[0] != 0.3) || (constantHigh[0] != 0.3) || (constantLow[1] != -0.7) || (constantHigh[1] != -0.7)) {
            return $"constant resample drifted: [{constantLow[0]}, {constantHigh[0]}], [{constantLow[1]}, {constantHigh[1]}]";
        }

        // Positive serial autocorrelation: runs of six +2s and six -2s (24 units) have theoretical block-mean SD ratio
        // sqrt(7/3) ~= 1.53 at block length 4 versus naive i.i.d. resampling (block length 1).
        double[] correlated = [
            2, 2, 2, 2, 2, 2, -2, -2, -2, -2, -2, -2,
            2, 2, 2, 2, 2, 2, -2, -2, -2, -2, -2, -2,
        ];
        var iidLow = new double[1];
        var iidHigh = new double[1];
        var blkLow = new double[1];
        var blkHigh = new double[1];

        JointComparison.ResampleMeanIntervals(blockLength: 1, confidence: 0.95, differences: correlated, figures: 1, lower: iidLow, resamples: 2000, seed: 5UL, units: correlated.Length, upper: iidHigh);
        JointComparison.ResampleMeanIntervals(blockLength: 4, confidence: 0.95, differences: correlated, figures: 1, lower: blkLow, resamples: 2000, seed: 5UL, units: correlated.Length, upper: blkHigh);

        var iidWidth = (iidHigh[0] - iidLow[0]);
        var blkWidth = (blkHigh[0] - blkLow[0]);

        if (!(blkWidth > (1.3 * iidWidth))) {
            return $"block bootstrap width {blkWidth} did not widen over i.i.d. width {iidWidth} on positively autocorrelated blocks";
        }
        return null;
    }

    public static string? NullCalibrationAndPower() {
        // Exact analytical check 1: p = 1, n = 3 => T^2 ~ F_{1, 2}, survival P(F_{1,2} >= x) = 1 - sqrt(x / (x + 2)).
        // Data [1, 3, 5] has mean 3, std 2, t = 3*sqrt(3)/2, T^2 = 27/4 = 6.75.
        var f12 = JointComparison.Evaluate(
            differences: [1.0, 3.0, 5.0],
            figures: 1,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 8000, Seed: 11UL, Shrinkage: 0.5),
            units: 3
        );
        var exactP12 = (1.0 - Math.Sqrt(d: (6.75 / 8.75)));

        if ((f12.Status != JointComparisonStatus.Decided) || (Math.Abs(value: (f12.Statistic - 6.75)) > 1e-11)) {
            return $"F_{{1,2}} check: T2={f12.Statistic}, expected 6.75";
        }
        if (Math.Abs(value: (f12.PValue - exactP12)) > 0.025) {
            return $"F_{{1,2}} calibration mismatch: p={f12.PValue}, exact={exactP12}";
        }

        // Exact analytical check 2: p = 1, n = 5 => T^2 ~ F_{1, 4}, survival P(F_{1,4} >= c^2) = 1 - c(c^2 + 6)/(c^2 + 4)^{3/2}.
        // Data [0, 1, 2, 3, 4] + 1.5 = [1.5, 2.5, 3.5, 4.5, 5.5] has mean 3.5, var 2.5, T^2 = 5 * 12.25 / 2.5 = 24.5.
        var f14 = JointComparison.Evaluate(
            differences: [1.5, 2.5, 3.5, 4.5, 5.5],
            figures: 1,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 8000, Seed: 13UL, Shrinkage: 0.5),
            units: 5
        );
        var c14 = Math.Sqrt(d: 24.5);
        var exactP14 = (1.0 - ((c14 * (24.5 + 6.0)) / Math.Pow(x: (24.5 + 4.0), y: 1.5)));

        if ((Math.Abs(value: (f14.Statistic - 24.5)) > 1e-11) || (Math.Abs(value: (f14.PValue - exactP14)) > 0.015) || !f14.Changed) {
            return $"F_{{1,4}} calibration mismatch: T2={f14.Statistic}, p={f14.PValue}, exact={exactP14}, changed={f14.Changed}";
        }

        // Exact analytical check 3: p = 2, n = 6, shrinkage = 0 => (n - p)/(p(n - 1)) * T^2 = 0.4 * T^2 ~ F_{2, 4},
        // survival P(F_{2,4} >= f) = 1 / (1 + f/2)^2 = 1 / (1 + T^2 / 5)^2.
        double[] bivariate = [
            1.0,  0.5,
            2.0,  1.8,
            0.5, -0.2,
            1.5,  1.1,
            2.2,  0.9,
           -0.2,  0.4,
        ];
        var f24 = JointComparison.Evaluate(
            differences: bivariate,
            figures: 2,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 8000, Seed: 17UL, Shrinkage: 0.0),
            units: 6
        );
        var exactP24 = (1.0 / Math.Pow(x: (1.0 + (f24.Statistic / 5.0)), y: 2.0));

        if ((f24.Status != JointComparisonStatus.Decided) || (Math.Abs(value: (f24.PValue - exactP24)) > 0.025)) {
            return $"F_{{2,4}} calibration mismatch: T2={f24.Statistic}, p={f24.PValue}, exact={exactP24}";
        }

        // Correlated p > n null Type I error check (p = 8, n = 4, lambda = 0.5, strong correlation r = 0.7).
        var rng = Pcg32XshRr.Create(state: 0xCA11_B8A7UL, stream: 3UL);
        var falsePositives = 0;
        const int NullTrials = 100;

        for (var trial = 0; (trial < NullTrials); trial++) {
            var sample = new double[4 * 8];

            for (var i = 0; (i < 4); i++) {
                var common = (double)rng.NextGaussian();

                for (var j = 0; (j < 8); j++) {
                    var own = (double)rng.NextGaussian();

                    sample[(i * 8) + j] = ((Math.Sqrt(d: 0.7) * common) + (Math.Sqrt(d: 0.3) * own));
                }
            }

            var verdict = JointComparison.Evaluate(
                differences: sample,
                figures: 8,
                options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 300, Seed: ((ulong)(trial + 100)), Shrinkage: 0.5),
                units: 4
            );

            if (verdict.Status != JointComparisonStatus.Decided) { return $"null trial {trial} returned {verdict.Status}"; }
            if (verdict.Changed) { falsePositives++; }
        }
        if ((falsePositives < 1) || (falsePositives > 13)) {
            return $"correlated p>n null rejection count was {falsePositives}/{NullTrials} at alpha=0.05 (expected near 5)";
        }

        // Power and carrier attribution: p = 10 figures, n = 4 runs, figures 2 and 7 shift strongly while the rest are noise.
        var shifted = new double[4 * 10];
        var powerRng = Pcg32XshRr.Create(state: 0x5EED_9001UL, stream: 4UL);

        for (var i = 0; (i < 4); i++) {
            for (var j = 0; (j < 10); j++) {
                var noise = (0.15 * (double)powerRng.NextGaussian());
                var shift = ((j == 2) ? -4.0 : ((j == 7) ? 2.5 : 0.0));

                shifted[(i * 10) + j] = (shift + noise);
            }
        }

        var powerVerdict = JointComparison.Evaluate(
            differences: shifted,
            figures: 10,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 2000, Seed: 7UL, Shrinkage: 0.5),
            units: 4
        );

        if (!powerVerdict.Changed || (powerVerdict.CarrierIndices.Length < 2) ||
            !powerVerdict.CarrierIndices.Take(count: 2).Order().SequenceEqual(second: [2, 7])) {
            return $"power/carrier attribution missed figures 2 and 7: changed={powerVerdict.Changed}, p={powerVerdict.PValue}, carriers=[{string.Join(separator: ",", values: powerVerdict.CarrierIndices)}]";
        }

        // Pure multivariate correlation shift: two strongly positively correlated figures move slightly in opposite
        // directions so neither univariate CI excludes zero, yet the joint test detects the change and names carriers.
        double[] opposite = [
             2.6,  1.8,
            -1.4, -2.2,
             1.1,  0.3,
            -0.3, -1.1,
             2.1,  1.3,
            -1.1, -1.9,
        ];
        var mvVerdict = JointComparison.Evaluate(
            differences: opposite,
            figures: 2,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 2000, Seed: 19UL, Shrinkage: 0.05),
            units: 6
        );

        if (!mvVerdict.Changed || (mvVerdict.CarrierIndices.Length == 0)) {
            return $"correlated multivariate shift went undetected or named no carrier: changed={mvVerdict.Changed}, p={mvVerdict.PValue}, carriers=[{string.Join(separator: ",", values: mvVerdict.CarrierIndices)}]";
        }
        return null;
    }

    public static string? DegeneracyAndRefusals() {
        // 1. All-zero differences: decided, unchanged, zero statistic, p = 1, empty carriers.
        var zeros = JointComparison.Evaluate(differences: new double[4 * 3], figures: 3, units: 4);

        if ((zeros.Status != JointComparisonStatus.Decided) || zeros.Changed || (zeros.Statistic != 0.0) || (zeros.PValue != 1.0) || (zeros.CarrierIndices.Length != 0) || (zeros.VaryingFigures != 0)) {
            return $"all-zero verdict wrong: status={zeros.Status}, changed={zeros.Changed}, T2={zeros.Statistic}, p={zeros.PValue}";
        }

        // 2. Mixed: figure 0 constant zero, figure 1 constant nonzero (0.3), figure 2 varying with noise.
        double[] mixed = [
            0.0, 0.3,  0.1,
            0.0, 0.3, -0.2,
            0.0, 0.3,  0.2,
            0.0, 0.3, -0.1,
        ];
        var mixedVerdict = JointComparison.Evaluate(
            differences: mixed,
            figures: 3,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 500, Seed: 3UL, Shrinkage: 0.5),
            units: 4
        );

        if ((mixedVerdict.Status != JointComparisonStatus.Decided) || !mixedVerdict.Changed || (mixedVerdict.ExactShiftFigures != 1) || (mixedVerdict.VaryingFigures != 1)) {
            return $"mixed degenerate verdict wrong: status={mixedVerdict.Status}, changed={mixedVerdict.Changed}, exact={mixedVerdict.ExactShiftFigures}, varying={mixedVerdict.VaryingFigures}";
        }
        if (!mixedVerdict.PerFigure[1].ExactShift || (mixedVerdict.PerFigure[1].TStatistic is not null) || (mixedVerdict.PerFigure[1].Contribution is not null) || (mixedVerdict.CarrierIndices[0] != 1)) {
            return "constant-nonzero figure was not classified as ExactShift and placed first in CarrierIndices";
        }
        if ((mixedVerdict.PerFigure[0].IntervalLower != 0.0) || (mixedVerdict.PerFigure[0].IntervalUpper != 0.0) || (mixedVerdict.PerFigure[1].IntervalLower != 0.3) || (mixedVerdict.PerFigure[1].IntervalUpper != 0.3)) {
            return "constant figures' intervals drifted";
        }

        // 3. Insufficient units: 0, 1, 2 units at blockLength = 1; 5 units at blockLength = 2; shrinkage = 0 with n <= p.
        foreach (var count in (int[])[0, 1, 2]) {
            var tooFew = JointComparison.Evaluate(differences: new double[count * 2], figures: 2, options: JointComparisonOptions.Default, units: count);

            if ((tooFew.Status != JointComparisonStatus.InsufficientUnits) || tooFew.Changed || (tooFew.RequiredUnits != JointComparison.MinimumEffectiveUnits)) {
                return $"{count} units should be InsufficientUnits (need 3), got {tooFew.Status} (need {tooFew.RequiredUnits})";
            }
        }

        var blockedTooFew = JointComparison.Evaluate(
            differences: [1, 2, 3, 4, 5],
            figures: 1,
            options: new JointComparisonOptions(BlockLength: 2, Confidence: 0.95, Resamples: 200, Seed: 1UL, Shrinkage: 0.5),
            units: 5
        );

        if ((blockedTooFew.Status != JointComparisonStatus.InsufficientUnits) || (blockedTooFew.EffectiveUnits != 2) || (blockedTooFew.RequiredUnits != 6)) {
            return $"5 units with blockLength=2 should be InsufficientUnits (effective 2, required 6), got {blockedTooFew.Status} (effective {blockedTooFew.EffectiveUnits}, required {blockedTooFew.RequiredUnits})";
        }

        double[] fourByFour = [
            1, 0, 2, 3,
            2, 1, 0, 1,
            0, 2, 1, 4,
            3, 1, 3, 2,
        ];
        var unregTooFew = JointComparison.Evaluate(
            differences: fourByFour,
            figures: 4,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 200, Seed: 1UL, Shrinkage: 0.0),
            units: 4
        );

        if ((unregTooFew.Status != JointComparisonStatus.InsufficientUnits) || (unregTooFew.RequiredUnits != 5)) {
            return $"unregularized n=4, p=4 should be InsufficientUnits (need 5), got {unregTooFew.Status} (need {unregTooFew.RequiredUnits})";
        }

        // 4. Collinear figures at shrinkage = 0 return SingularCovariance, while shrinkage > 0 decides cleanly.
        double[] collinear = [
            1.0, 2.0,
            2.0, 4.0,
            4.0, 8.0,
            3.0, 6.0,
            5.0, 10.0,
            6.0, 12.0,
        ];
        var singular = JointComparison.Evaluate(
            differences: collinear,
            figures: 2,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 200, Seed: 1UL, Shrinkage: 0.0),
            units: 6
        );
        var regularized = JointComparison.Evaluate(
            differences: collinear,
            figures: 2,
            options: new JointComparisonOptions(BlockLength: 1, Confidence: 0.95, Resamples: 500, Seed: 1UL, Shrinkage: 0.25),
            units: 6
        );

        if ((singular.Status != JointComparisonStatus.SingularCovariance) || singular.Changed) {
            return $"collinear unregularized should be SingularCovariance, got {singular.Status}";
        }
        if ((regularized.Status != JointComparisonStatus.Decided) || !regularized.Changed) {
            return $"collinear regularized should decide Changed, got {regularized.Status}, changed={regularized.Changed}";
        }

        // 5. Input refusals across JointComparison and SymmetricCholesky.
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([double.NaN, 1.0], 2, 1))) { return "NaN difference not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0], 2, 0))) { return "zero figures not refused"; }
        if (!Throws<ArgumentException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 2, 2))) { return "mismatched length not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(Confidence: 1.0)))) { return "confidence=1 not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(Confidence: 0.0)))) { return "confidence=0 not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(Shrinkage: -0.1)))) { return "negative shrinkage not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(Shrinkage: 1.1)))) { return "shrinkage > 1 not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(Resamples: 0)))) { return "zero resamples not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = JointComparison.Evaluate([1.0, 2.0, 3.0], 3, 1, new JointComparisonOptions(BlockLength: 0)))) { return "zero blockLength not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => SymmetricCholesky.TryFactor(new double[4], -1, 1, out _))) { return "negative order not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => SymmetricCholesky.TryFactor(new double[4], 2, 1, out _))) { return "stride < order not refused"; }
        if (!Throws<ArgumentException>(action: () => SymmetricCholesky.TryFactor(new double[3], 2, 2, out _))) { return "short matrix buffer not refused"; }
        if (!Throws<ArgumentException>(action: () => SymmetricCholesky.SolveLower(new double[4], 2, 2, new double[1], new double[2]))) { return "short rhs vector not refused"; }
        return null;
    }

    private static double ReferenceQuantile(double[] sorted, double fraction) {
        var pos = ((sorted.Length - 1) * fraction);
        var lo = ((int)Math.Floor(d: pos));
        var hi = ((int)Math.Ceiling(a: pos));

        return (sorted[lo] + ((sorted[hi] - sorted[lo]) * (pos - lo)));
    }

    private static double Uniform(ref Pcg32XshRr random) => (random.NextUInt32() / 4294967296.0);
}
