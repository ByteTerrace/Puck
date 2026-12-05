namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="RobustDecayedRegression"/>. The fit is checked against an independent dense solver:
/// from the fit's own samples and coefficients the oracle recomputes each sample's decay and Huber weight, builds the
/// whole weighted design matrix with the prior's ridge rows, solves it over the features the fit kept free by Householder
/// QR (never the normal equations the fit solves), and checks the Karush-Kuhn-Tucker conditions of the nonnegative
/// problem on the features it held at zero. Beside that: recovery through gross outliers where plain least squares
/// fails, the fall back to the prior along a collinear direction, decay across a change of regime, the persisted form,
/// and the refusals.</summary>
internal static class RobustDecayedRegressionClaims {
    // How far the fit's coefficients may stand from the oracle's, relative to the largest: the reweighting settles each
    // Huber weight to a billionth, and the two solvers round apart by far less than a millionth on these samples.
    private const double FixedPointTolerance = 1e-6;

    public static string? AgainstDenseSolver() {
        var random = Pcg32XshRr.Create(state: 0x5eed_c057UL, stream: 7UL);

        for (var trial = 0; (trial < 200); trial++) {
            var features = (1 + ((int)random.NextUInt32(minimum: 0U, maximum: 3U)));
            var prior = new double[features];
            var truth = new double[features];

            for (var feature = 0; (feature < features); feature++) {
                prior[feature] = Uniform(random: ref random);
                // Some true coefficients are zero or would fit negative, so the nonnegative search is exercised.
                truth[feature] = ((Uniform(random: ref random) < 0.25) ? 0.0 : ((4.0 * Uniform(random: ref random)) - 0.5));
            }

            var keep = (0.5 + (0.5 * Uniform(random: ref random)));
            var capacity = (8 + ((int)random.NextUInt32(minimum: 0U, maximum: 56U)));
            var fit = new RobustDecayedRegression(capacity: capacity, keep: keep, prior: prior);
            var samples = (4 + ((int)random.NextUInt32(minimum: 0U, maximum: 80U)));
            var row = new double[features];

            for (var sample = 0; (sample < samples); sample++) {
                var y = 0.0;

                for (var feature = 0; (feature < features); feature++) {
                    row[feature] = ((feature == 0) ? 1.0 : (100.0 * Uniform(random: ref random)));
                    y += (truth[feature] * row[feature]);
                }
                // Noise on every sample, and a gross error on about one in ten.
                y += ((Uniform(random: ref random) - 0.5) * 2.0);
                if (Uniform(random: ref random) < 0.1) { y += (500.0 * Uniform(random: ref random)); }
                fit.Add(features: row, weight: (0.5 + Uniform(random: ref random)), y: y);
            }
            if (Check(fit: fit) is { } failure) { return $"trial {trial}: {failure}"; }
        }
        return null;
    }

    public static string? Recovery() {
        var fit = new RobustDecayedRegression(capacity: 64, keep: 1.0, prior: [0.0, 0.0, 0.0]);
        var random = Pcg32XshRr.Create(state: 11UL, stream: 3UL);
        Span<double> truth = [2.0, 3.0, 0.5];

        for (var sample = 0; (sample < 60); sample++) {
            double[] row = [1.0, (10.0 * Uniform(random: ref random)), (40.0 * Uniform(random: ref random))];
            var y = ((truth[0] * row[0]) + (truth[1] * row[1]) + (truth[2] * row[2]));

            // Every tenth sample is a reading a thousand times its truth.
            fit.Add(features: row, y: (((sample % 10) == 3) ? (1000.0 * y) : y));
        }

        var coefficients = fit.Coefficients;

        for (var feature = 0; (feature < truth.Length); feature++) {
            if (Math.Abs(value: (coefficients[feature] - truth[feature])) > (1e-3 * truth[feature])) {
                return $"six gross outliers among sixty exact samples moved coefficient {feature} to {coefficients[feature]}, not {truth[feature]}";
            }
        }
        if (!fit.Trusted) { return $"sixty spread samples of three features are not trusted (pivot ratio {fit.PivotRatio})"; }

        // The same samples with every Huber weight held at one, solved by the oracle: plain least squares, which the
        // outliers carry far off.
        var plain = DenseSolve(fit: fit, huber: Ones(count: fit.Count), free: 0b111, scale: out _);

        if (Math.Abs(value: (plain[1] - truth[1])) < 0.1) { return $"plain least squares through the outliers fits {plain[1]}, so the claim shows no resistance"; }
        return Check(fit: fit);
    }

    public static string? CollinearFallsBackToPrior() {
        // The third feature is always twice the second: the samples fix c1 + 2 c2 and say nothing of the split.
        var fit = new RobustDecayedRegression(capacity: 32, keep: 0.875, prior: [0.0, 1.0, 1.0]);

        for (var sample = 1; (sample <= 20); sample++) { fit.Add(features: [1.0, sample, (2.0 * sample)], y: (5.0 + (9.0 * sample))); }
        if (fit.Trusted || !(fit.PivotRatio < RobustDecayedRegression.LeastPivot)) { return $"collinear samples are trusted (pivot ratio {fit.PivotRatio})"; }

        var coefficients = fit.Coefficients;

        for (var sample = 1; (sample <= 20); sample++) {
            var predicted = fit.Predict(features: [1.0, sample, (2.0 * sample)]);

            if (Math.Abs(value: (predicted - (5.0 + (9.0 * sample)))) > 1e-3) { return $"a collinear fit predicts {predicted} at sample {sample}, not {5.0 + (9.0 * sample)}"; }
        }
        // Along the direction the samples cannot see, (0, 2, -1), the prior's (0, 1, 1) decides: the split of
        // c1 + 2 c2 = 9 nearest the prior with each coefficient weighed by its feature's own square (s and 4 s) minimises
        // (c1 - 1)^2 + 4 (c2 - 1)^2, at c1 = 4 and c2 = 2.5.
        if ((Math.Abs(value: (coefficients[1] - 4.0)) > 1e-2) || (Math.Abs(value: (coefficients[2] - 2.5)) > 1e-2)) {
            return $"a collinear fit splits 9 as {coefficients[1]} and {coefficients[2]}, not as the prior's pull puts it, 4 and 2.5";
        }

        var empty = new RobustDecayedRegression(capacity: 4, keep: 1.0, prior: [0.25, 2.0]);

        if (!empty.Coefficients.SequenceEqual(other: [0.25, 2.0]) || empty.Trusted || (empty.PivotRatio != 0.0)) { return "a fit of no samples is not its prior, or is trusted"; }

        var flat = new RobustDecayedRegression(capacity: 8, keep: 1.0, prior: [0.0, 7.0]);

        for (var sample = 0; (sample < 4); sample++) { flat.Add(features: [1.0, 0.0], y: 2.0); }
        if (flat.Trusted || (Math.Abs(value: (flat.Coefficients[0] - 2.0)) > 1e-3) || (Math.Abs(value: (flat.Coefficients[1] - 7.0)) > 1e-9)) {
            return $"a feature no sample holds is not the prior's: {flat.Coefficients[0]}, {flat.Coefficients[1]}";
        }
        return null;
    }

    public static string? DecayAndPersistence() {
        var fit = new RobustDecayedRegression(capacity: 64, keep: 0.5, prior: [1.0]);

        for (var sample = 1; (sample <= 30); sample++) { fit.Add(features: [sample], y: sample); }
        for (var sample = 1; (sample <= 30); sample++) { fit.Add(features: [sample], y: (3.0 * sample)); }
        // The samples of the old slope keep a weight under a billionth, and the prior's pull a millionth of the feature's.
        if (Math.Abs(value: (fit.Coefficients[0] - 3.0)) > 1e-5) { return $"thirty samples of a new slope kept at one half fit {fit.Coefficients[0]}, not 3"; }
        if (fit.Count != 60) { return $"a fit of capacity 64 holds {fit.Count} of 60 samples"; }

        var bytes = new byte[fit.PersistedBytes];

        if (fit.WriteTo(destination: bytes) != bytes.Length) { return "the persisted form's length is not what it says"; }

        var read = new RobustDecayedRegression(capacity: 64, keep: 0.5, prior: [1.0]);

        if (!read.TryReadFrom(source: bytes) || !read.Coefficients.SequenceEqual(other: fit.Coefficients)) { return "samples read back do not fit as they were written"; }
        if (new RobustDecayedRegression(capacity: 4, keep: 0.5, prior: [1.0, 1.0]).TryReadFrom(source: bytes)) { return "samples of one feature read into a fit of two"; }
        // The last sample's weight made a NaN.
        bytes.AsSpan(start: (bytes.Length - sizeof(double))).Fill(value: 0xff);
        if (new RobustDecayedRegression(capacity: 64, keep: 0.5, prior: [1.0]) is var damaged && (damaged.TryReadFrom(source: bytes) || (damaged.Count != 0))) { return "a non-finite sample read back"; }

        var small = new RobustDecayedRegression(capacity: 3, keep: 1.0, prior: [0.0]);

        for (var sample = 1; (sample <= 5); sample++) { small.Add(features: [sample], y: sample); }

        Span<double> first = stackalloc double[1];

        if ((small.Count != 3) || (small.Sample(features: first, index: 0, weight: out _) != 3.0)) { return "a full fit does not drop its oldest sample"; }
        return Refusals();
    }

    private static string? Refusals() {
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new RobustDecayedRegression(capacity: 4, keep: 1.0, prior: []))) { return "no features is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new RobustDecayedRegression(capacity: 4, keep: 1.0, prior: new double[RobustDecayedRegression.MostFeatures + 1]))) { return "too many features is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new RobustDecayedRegression(capacity: 4, keep: 1.0, prior: [-1.0]))) { return "a negative prior is not refused"; }
        foreach (var keep in (double[])[0.0, -0.5, 1.5, double.NaN]) {
            if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new RobustDecayedRegression(capacity: 4, keep: keep, prior: [1.0]))) { return $"a keep of {keep} is not refused"; }
        }
        if (!Throws<ArgumentOutOfRangeException>(action: () => _ = new RobustDecayedRegression(capacity: 0, keep: 1.0, prior: [1.0]))) { return "no capacity is not refused"; }

        var fit = new RobustDecayedRegression(capacity: 4, keep: 1.0, prior: [1.0]);

        if (!Throws<ArgumentException>(action: () => fit.Add(features: [1.0, 2.0], y: 1.0))) { return "a sample of another feature count is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => fit.Add(features: [double.NaN], y: 1.0))) { return "a NaN feature is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => fit.Add(features: [1.0], y: double.PositiveInfinity))) { return "an infinite value is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => fit.Add(features: [1.0], weight: 0.0, y: 1.0))) { return "a weight of zero is not refused"; }
        fit.Add(features: [2.0], y: 4.0);
        fit.Clear();
        if ((fit.Count != 0) || (fit.Coefficients[0] != 1.0)) { return "a cleared fit is not its prior"; }
        return null;
    }

    // Checks a fit against the dense oracle: the coefficients its own Huber weights give, solved by QR over the features
    // it kept free, and the KKT sign of the gradient on those it held at zero.
    private static string? Check(RobustDecayedRegression fit) {
        var coefficients = fit.Coefficients.ToArray();
        var features = fit.Features;
        var free = 0;

        for (var feature = 0; (feature < features); feature++) {
            if (coefficients[feature] < 0.0) { return $"coefficient {feature} is negative: {coefficients[feature]}"; }
            if (coefficients[feature] > 0.0) { free |= (1 << feature); }
        }

        var huber = HuberWeights(fit: fit, coefficients: coefficients);
        var solved = DenseSolve(fit: fit, huber: huber, free: free, scale: out var gradientScale);
        var largest = Math.Max(val1: 1e-12, val2: coefficients.Max(selector: Math.Abs));

        for (var feature = 0; (feature < features); feature++) {
            if (Math.Abs(value: (solved[feature] - coefficients[feature])) > (FixedPointTolerance * largest)) {
                return $"coefficient {feature} is {coefficients[feature]}, the dense solve at its own Huber weights {solved[feature]} (free {free:b})";
            }
        }

        var gradient = Gradient(fit: fit, huber: huber, coefficients: coefficients);

        for (var feature = 0; (feature < features); feature++) {
            if (((free & (1 << feature)) == 0) && (gradient[feature] < (-FixedPointTolerance * gradientScale))) {
                return $"coefficient {feature} held at zero has a descent direction: gradient {gradient[feature]} (scale {gradientScale})";
            }
        }
        return null;
    }

    // Each sample's Huber weight at the given coefficients: its residual scaled by the square root of its own weight,
    // against 1.345 times the spread the fit settled on.
    private static double[] HuberWeights(RobustDecayedRegression fit, double[] coefficients) {
        var count = fit.Count;
        var spread = new double[count];
        var row = new double[fit.Features];

        for (var index = 0; (index < count); index++) {
            var y = fit.Sample(features: row, index: index, weight: out var weight);
            var residual = y;

            for (var feature = 0; (feature < fit.Features); feature++) { residual -= (coefficients[feature] * row[feature]); }
            spread[index] = Math.Abs(value: (residual * Math.Sqrt(d: weight)));
        }

        // The spread the fit settled its weights against; its first passes read it from their residuals, which the oracle
        // checks only through the fixed point it gives.
        var scale = fit.ResidualSpread;

        return [.. spread.Select(selector: value => (((scale <= 0.0) || (value <= (RobustDecayedRegression.HuberThreshold * scale))) ? 1.0 : ((RobustDecayedRegression.HuberThreshold * scale) / value)))];
    }

    // The fit's whole design matrix, each sample's row weighted by the square root of its decay, own and Huber weights,
    // with one ridge row a feature pulling its coefficient toward the prior at PriorShare of its own weighted square.
    private static (double[][] Matrix, double[] Target) Design(RobustDecayedRegression fit, double[] huber) {
        var count = fit.Count;
        var features = fit.Features;
        var matrix = new double[count + features][];
        var target = new double[count + features];
        var own = new double[features];
        var row = new double[features];

        for (var index = 0; (index < count); index++) {
            var y = fit.Sample(features: row, index: index, weight: out var weight);
            var root = Math.Sqrt(d: (Math.Pow(x: fit.Keep, y: (count - 1 - index)) * weight * huber[index]));

            matrix[index] = [.. row.Select(selector: value => (root * value))];
            target[index] = (root * y);
            for (var feature = 0; (feature < features); feature++) { own[feature] += (matrix[index][feature] * matrix[index][feature]); }
        }
        for (var feature = 0; (feature < features); feature++) {
            var pull = Math.Sqrt(d: (RobustDecayedRegression.PriorShare * ((own[feature] > 0.0) ? own[feature] : 1.0)));

            matrix[count + feature] = new double[features];
            matrix[count + feature][feature] = pull;
            target[count + feature] = (pull * fit.Prior[feature]);
        }
        return (matrix, target);
    }

    // Solves the design's least squares over the free features (the rest at zero) by Householder QR.
    private static double[] DenseSolve(RobustDecayedRegression fit, double[] huber, int free, out double scale) {
        var (matrix, target) = Design(fit: fit, huber: huber);
        var columns = Enumerable.Range(start: 0, count: fit.Features).Where(predicate: feature => ((free & (1 << feature)) != 0)).ToArray();
        var rows = matrix.Length;
        var a = new double[rows, columns.Length];
        var b = (double[])target.Clone();

        // A gradient entry's natural size: the target's length times the longest column's.
        scale = (Math.Sqrt(d: target.Sum(selector: value => (value * value))) * Enumerable.Range(start: 0, count: fit.Features).Max(selector: feature => Math.Sqrt(d: matrix.Sum(selector: row => (row[feature] * row[feature])))));
        for (var i = 0; (i < rows); i++) {
            for (var j = 0; (j < columns.Length); j++) { a[i, j] = matrix[i][columns[j]]; }
        }
        for (var k = 0; (k < columns.Length); k++) {
            var norm = 0.0;

            for (var i = k; (i < rows); i++) { norm += (a[i, k] * a[i, k]); }
            norm = Math.Sqrt(d: norm);

            var alpha = ((a[k, k] > 0.0) ? -norm : norm);
            var v = new double[rows];

            v[k] = (a[k, k] - alpha);
            for (var i = (k + 1); (i < rows); i++) { v[i] = a[i, k]; }

            var vv = 0.0;

            for (var i = k; (i < rows); i++) { vv += (v[i] * v[i]); }
            if (vv == 0.0) { continue; }
            for (var j = k; (j < columns.Length); j++) {
                var dot = 0.0;

                for (var i = k; (i < rows); i++) { dot += (v[i] * a[i, j]); }
                for (var i = k; (i < rows); i++) { a[i, j] -= ((2.0 * dot * v[i]) / vv); }
            }

            var dotB = 0.0;

            for (var i = k; (i < rows); i++) { dotB += (v[i] * b[i]); }
            for (var i = k; (i < rows); i++) { b[i] -= ((2.0 * dotB * v[i]) / vv); }
        }

        var solution = new double[columns.Length];

        for (var k = (columns.Length - 1); (k >= 0); k--) {
            var value = b[k];

            for (var j = (k + 1); (j < columns.Length); j++) { value -= (a[k, j] * solution[j]); }
            solution[k] = (value / a[k, k]);
        }

        var full = new double[fit.Features];

        for (var j = 0; (j < columns.Length); j++) { full[columns[j]] = solution[j]; }
        return full;
    }

    // The gradient of half the design's squared residual, Mᵀ(Mβ − t): at the nonnegative optimum its entry is at or above
    // zero for every coefficient held at zero, since raising one from zero would otherwise lower the objective.
    private static double[] Gradient(RobustDecayedRegression fit, double[] huber, double[] coefficients) {
        var (matrix, target) = Design(fit: fit, huber: huber);
        var gradient = new double[fit.Features];

        for (var i = 0; (i < matrix.Length); i++) {
            var residual = -target[i];

            for (var j = 0; (j < fit.Features); j++) { residual += (matrix[i][j] * coefficients[j]); }
            for (var j = 0; (j < fit.Features); j++) { gradient[j] += (matrix[i][j] * residual); }
        }
        return gradient;
    }

    private static double[] Ones(int count) => Enumerable.Repeat(element: 1.0, count: count).ToArray();
    private static double Uniform(ref Pcg32XshRr random) => (random.NextUInt32() / 4294967296.0);
}
