using System.Buffers.Binary;

namespace Puck.Maths;

/// <summary>
/// A least-squares fit of <c>y = c0 * x0 + c1 * x1 + ...</c> over a few features (at most <see cref="MostFeatures"/>)
/// and a stream of samples, which weighs older samples down, resists outliers, keeps every coefficient at or above zero,
/// and says when its samples cannot tell its features apart. It is meant for costs: a job's measured time against what
/// it holds (one a dispatch, its samples, the instructions they walk), where every part costs something and no part
/// gives time back. Floating-point arithmetic, for measurements; not for simulation state.
/// <para><b>Weights.</b> Each sample carries a weight of its own (a cost fitted for its relative error weighs a sample
/// by the reciprocal of its square), times <see cref="Keep"/> per later sample: the newest weighs its own weight, the
/// one before it that times <see cref="Keep"/>. The fit holds the latest <see cref="Capacity"/> samples, so a sample
/// older than that weighs nothing; a capacity of about <c>ln(1e-4) / ln(Keep)</c> drops samples whose weight is already
/// under a ten-thousandth.</para>
/// <para><b>Outliers.</b> The fit is a Huber M-estimate by iterated reweighting: each sample's residual, scaled by the
/// square root of its own weight, is compared with the residuals' spread (their median absolute value over 0.6745, so a
/// normal noise's standard deviation), and a sample further out than <see cref="HuberThreshold"/> of it is weighed down
/// in proportion, so one reading many times the rest moves the fit by a bounded amount rather than in proportion to how
/// far out it is. The spread is read again each pass but only ever falls (<see cref="ResidualSpread"/>), so it settles,
/// and with it the passes, which then minimise one convex Huber objective; the reweighting stops when no sample's Huber
/// weight moves by more than a billionth, or after <see cref="MostIterations"/>.</para>
/// <para><b>Collinearity and the prior.</b> The coefficients minimise the weighted squared residuals plus
/// <see cref="PriorShare"/> of each feature's own weighted square times its coefficient's squared distance from the prior's
/// (a ridge toward the prior, scaled feature by feature so it reads alike whatever a feature's units). Along every
/// direction the samples tell apart that pull is negligible; along a direction they cannot (two features that move
/// together, or a feature that never varies from another), the prior decides. So the fit falls back to the prior
/// exactly where its samples say nothing, and with no samples it is the prior. <see cref="PivotRatio"/> measures that
/// separation: the least pivot of the Cholesky factor of the samples' normal matrix scaled to a unit diagonal, which is
/// one for features the samples hold orthogonal and zero for features they hold collinear; a fit whose ratio falls under
/// <see cref="LeastPivot"/>, or that holds fewer samples than features, is not <see cref="Trusted"/>.</para>
/// <para><b>Signs.</b> No coefficient falls under zero: the fit is the least of the objective over coefficients at or
/// above zero, found exactly by solving it over every subset of features held free (the rest at zero) and keeping the
/// least objective among the solutions whose coefficients are all at or above zero. That subset's solution is the
/// constrained optimum, since the optimum is the free solution on its own nonzero features, and every candidate is a
/// feasible point; with <see cref="MostFeatures"/> features that is at most 64 small solves.</para>
/// <para>Not thread-safe: a caller that adds and reads from several threads takes its own lock.</para>
/// </summary>
public sealed class RobustDecayedRegression {
    /// <summary>The most features a fit holds: six, so its exact search over the subsets of free features stays at 64
    /// solves of at most six unknowns.</summary>
    public const int MostFeatures = 6;
    /// <summary>The scaled residual, in the residuals' spread, past which the Huber weight falls below one: 1.345, which
    /// keeps 95 % of the plain least-squares efficiency on normal noise.</summary>
    public const double HuberThreshold = 1.345;
    /// <summary>The least pivot ratio (<see cref="PivotRatio"/>) of a trusted fit: a ten-thousandth, under which the
    /// samples' normal matrix has a condition number past about ten thousand along its worst direction.</summary>
    public const double LeastPivot = 1e-4;
    /// <summary>The prior's pull, as a share of each feature's own weighted square: a millionth, so the prior decides the
    /// directions the samples cannot tell apart, and moves a direction they hold at a pivot of <see cref="LeastPivot"/>
    /// or more by about a hundredth of its coefficient at most.</summary>
    public const double PriorShare = 1e-6;
    /// <summary>The most reweighting passes a fit makes.</summary>
    public const int MostIterations = 256;

    // The ratio of a normal distribution's standard deviation to its median absolute deviation.
    private const double NormalSpread = 1.482602218505602;
    // The least spread the reweighting trusts, as a share of the samples' weighted root-mean-square y: under it the
    // residuals are rounding, and every sample keeps its weight.
    private const double LeastSpread = 1e-9;
    // The most any Huber weight may move in a pass for the reweighting to have settled.
    private const double Settled = 1e-9;
    // The persisted form's first eight bytes.
    private const ulong Magic = 0x3176_7473_6f63_6b70UL;

    private readonly double[] m_prior;
    // The held samples, oldest first from m_first, a row of Features features, the y and the sample's own weight.
    private readonly double[] m_rows;
    private readonly double[] m_coefficients;
    // A fit's working rows, one a held sample: its decayed weight, its Huber weight, its scaled residual and a copy of
    // those residuals the median selection reorders.
    private readonly double[] m_decayed;
    private readonly double[] m_huber;
    private readonly double[] m_spread;
    private readonly double[] m_scaled;
    private int m_first;
    private int m_count;
    private bool m_fitted;
    private double m_pivotRatio;
    private double m_residualSpread;

    /// <summary>Initializes a new instance of the <see cref="RobustDecayedRegression"/> class with no samples, its
    /// coefficients the prior's.</summary>
    /// <param name="prior">The coefficients the fit falls back to where its samples say nothing, one a feature, each
    /// finite and at or above zero; their count is the fit's features, one to <see cref="MostFeatures"/>.</param>
    /// <param name="keep">The share of its weight each sample keeps per later sample, above zero and at most one.</param>
    /// <param name="capacity">The most samples the fit holds, at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="prior"/> holds no features, more than
    /// <see cref="MostFeatures"/>, or a coefficient that is negative or not finite; <paramref name="keep"/> is not above
    /// zero and at most one; or <paramref name="capacity"/> is under one.</exception>
    public RobustDecayedRegression(ReadOnlySpan<double> prior, double keep, int capacity) {
        if (prior.IsEmpty || (prior.Length > MostFeatures)) { throw new ArgumentOutOfRangeException(paramName: nameof(prior), actualValue: prior.Length, message: $"A fit holds one to {MostFeatures} features."); }
        foreach (var coefficient in prior) {
            if (!double.IsFinite(d: coefficient) || (coefficient < 0.0)) { throw new ArgumentOutOfRangeException(paramName: nameof(prior), actualValue: coefficient, message: "A prior coefficient is finite and at or above zero."); }
        }
        if (!((keep > 0.0) && (keep <= 1.0))) { throw new ArgumentOutOfRangeException(paramName: nameof(keep), actualValue: keep, message: "A fit's samples keep a share of their weight above zero and at most one."); }
        ArgumentOutOfRangeException.ThrowIfLessThan(value: capacity, other: 1);

        m_prior = prior.ToArray();
        m_coefficients = prior.ToArray();
        m_rows = new double[capacity * (prior.Length + 2)];
        m_decayed = new double[capacity];
        m_huber = new double[capacity];
        m_spread = new double[capacity];
        m_scaled = new double[capacity];
        Keep = keep;
        Capacity = capacity;
        m_fitted = true;
    }

    /// <summary>Gets the features each sample holds.</summary>
    public int Features => m_prior.Length;
    /// <summary>Gets the share of its weight each sample keeps per later sample.</summary>
    public double Keep { get; }
    /// <summary>Gets the most samples the fit holds.</summary>
    public int Capacity { get; }
    /// <summary>Gets the samples the fit holds: the latest, at most <see cref="Capacity"/>.</summary>
    public int Count => m_count;
    /// <summary>Gets the prior's coefficients.</summary>
    public ReadOnlySpan<double> Prior => m_prior;

    /// <summary>Gets the fitted coefficients, one a feature, each at or above zero: the prior's with no samples.</summary>
    public ReadOnlySpan<double> Coefficients {
        get {
            Refit();
            return m_coefficients;
        }
    }
    /// <summary>Gets how well the samples tell the features apart: the least pivot of the Cholesky factor of their
    /// weighted normal matrix scaled to a unit diagonal, from zero (a feature the others determine, or one never nonzero)
    /// to one (features held orthogonal).</summary>
    public double PivotRatio {
        get {
            Refit();
            return m_pivotRatio;
        }
    }
    /// <summary>Gets the spread the fit judged its residuals against: the median absolute residual, each scaled by the
    /// square root of its sample's own weight, over 0.6745, the least any pass of the reweighting read; zero with no
    /// samples. A sample whose scaled residual is past <see cref="HuberThreshold"/> times it is weighed down.</summary>
    public double ResidualSpread {
        get {
            Refit();
            return m_residualSpread;
        }
    }
    /// <summary>Gets whether the fit holds at least as many samples as features and its <see cref="PivotRatio"/> reaches
    /// <see cref="LeastPivot"/>: where it does not, some direction of the coefficients is the prior's rather than the
    /// samples'.</summary>
    public bool Trusted => (m_count >= Features) && (PivotRatio >= LeastPivot);

    /// <summary>Adds a sample at its own weight, weighing every earlier sample down by <see cref="Keep"/>; past
    /// <see cref="Capacity"/> the oldest is dropped.</summary>
    /// <param name="features">The sample's features, <see cref="Features"/> of them, each finite.</param>
    /// <param name="y">The sample's value; finite.</param>
    /// <param name="weight">The sample's own weight; finite and above zero.</param>
    /// <exception cref="ArgumentException"><paramref name="features"/> does not hold <see cref="Features"/> values.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A feature or <paramref name="y"/> is not finite, or
    /// <paramref name="weight"/> is not finite and above zero.</exception>
    public void Add(ReadOnlySpan<double> features, double y, double weight = 1.0) {
        if (features.Length != Features) { throw new ArgumentException(message: $"A sample holds {Features} features, not {features.Length}.", paramName: nameof(features)); }
        foreach (var feature in features) {
            if (!double.IsFinite(d: feature)) { throw new ArgumentOutOfRangeException(paramName: nameof(features), actualValue: feature, message: "A feature is finite."); }
        }
        if (!double.IsFinite(d: y)) { throw new ArgumentOutOfRangeException(paramName: nameof(y), actualValue: y, message: "A sample is finite."); }
        if (!(double.IsFinite(d: weight) && (weight > 0.0))) { throw new ArgumentOutOfRangeException(paramName: nameof(weight), actualValue: weight, message: "A sample's weight is finite and above zero."); }

        int slot;

        if (m_count < Capacity) {
            slot = ((m_first + m_count) % Capacity);
            m_count++;
        } else {
            slot = m_first;
            m_first = ((m_first + 1) % Capacity);
        }

        var row = m_rows.AsSpan(start: (slot * Stride), length: Stride);

        features.CopyTo(destination: row);
        row[Features] = y;
        row[Features + 1] = weight;
        m_fitted = false;
    }
    /// <summary>Drops every sample, so the coefficients are the prior's again.</summary>
    public void Clear() {
        m_first = 0;
        m_count = 0;
        m_fitted = false;
    }
    /// <summary>Returns the fit's value at a sample's features: the sum of each feature times its coefficient.</summary>
    /// <param name="features">The features, <see cref="Features"/> of them.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ArgumentException"><paramref name="features"/> does not hold <see cref="Features"/> values.</exception>
    public double Predict(ReadOnlySpan<double> features) {
        if (features.Length != Features) { throw new ArgumentException(message: $"A sample holds {Features} features, not {features.Length}.", paramName: nameof(features)); }

        var coefficients = Coefficients;
        var value = 0.0;

        for (var feature = 0; (feature < Features); feature++) { value += (coefficients[feature] * features[feature]); }
        return value;
    }
    /// <summary>Returns a held sample, oldest first: its features, its value and its own weight.</summary>
    /// <param name="index">The sample's place, from zero (the oldest held) to <see cref="Count"/>.</param>
    /// <param name="features">Receives the sample's <see cref="Features"/> features.</param>
    /// <param name="weight">The sample's own weight, before its decay.</param>
    /// <returns>The sample's value.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the held samples.</exception>
    /// <exception cref="ArgumentException"><paramref name="features"/> holds fewer than <see cref="Features"/> values.</exception>
    public double Sample(int index, Span<double> features, out double weight) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: index, other: m_count);
        if (features.Length < Features) { throw new ArgumentException(message: $"A sample holds {Features} features.", paramName: nameof(features)); }

        var row = RowAt(index: index);

        row[..Features].CopyTo(destination: features);
        weight = row[Features + 1];
        return row[Features];
    }

    /// <summary>Gets the bytes <see cref="WriteTo"/> writes for the samples held now.</summary>
    public int PersistedBytes => (16 + (m_count * Stride * sizeof(double)));
    /// <summary>Writes the held samples, oldest first, so a later fit of the same features reads them back
    /// (<see cref="TryReadFrom"/>) and starts where this one stands: a learned model kept as a warm prior.</summary>
    /// <param name="destination">At least <see cref="PersistedBytes"/> bytes.</param>
    /// <returns>The bytes written.</returns>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="PersistedBytes"/>.</exception>
    public int WriteTo(Span<byte> destination) {
        var bytes = PersistedBytes;

        if (destination.Length < bytes) { throw new ArgumentException(message: $"The samples take {bytes} bytes.", paramName: nameof(destination)); }
        BinaryPrimitives.WriteUInt64LittleEndian(destination: destination, value: Magic);
        BinaryPrimitives.WriteInt32LittleEndian(destination: destination[8..], value: Features);
        BinaryPrimitives.WriteInt32LittleEndian(destination: destination[12..], value: m_count);

        var at = 16;

        for (var index = 0; (index < m_count); index++) {
            foreach (var value in RowAt(index: index)) {
                BinaryPrimitives.WriteDoubleLittleEndian(destination: destination[at..], value: value);
                at += sizeof(double);
            }
        }
        return bytes;
    }
    /// <summary>Adds the samples another fit wrote (<see cref="WriteTo"/>), oldest first, as if each had been added here
    /// in turn; bytes that are not such samples, or are another count of features, add nothing.</summary>
    /// <param name="source">The bytes.</param>
    /// <returns><see langword="true"/> when the bytes were samples of this fit's features and every one was added.</returns>
    public bool TryReadFrom(ReadOnlySpan<byte> source) {
        if ((source.Length < 16) || (BinaryPrimitives.ReadUInt64LittleEndian(source: source) != Magic) || (BinaryPrimitives.ReadInt32LittleEndian(source: source[8..]) != Features)) { return false; }

        var count = BinaryPrimitives.ReadInt32LittleEndian(source: source[12..]);

        if ((count < 0) || ((source.Length - 16) != (((long)count) * Stride * sizeof(double)))) { return false; }

        Span<double> row = stackalloc double[MostFeatures + 2];
        var at = 16;

        for (var index = 0; (index < count); index++) {
            for (var value = 0; (value < Stride); value++) {
                row[value] = BinaryPrimitives.ReadDoubleLittleEndian(source: source[at..]);
                at += sizeof(double);
            }
            if (!IsSample(row: row[..Stride])) { return false; }
        }
        at = 16;
        for (var index = 0; (index < count); index++) {
            for (var value = 0; (value < Stride); value++) {
                row[value] = BinaryPrimitives.ReadDoubleLittleEndian(source: source[at..]);
                at += sizeof(double);
            }
            Add(features: row[..Features], weight: row[Features + 1], y: row[Features]);
        }
        return true;
    }

    // A row's values: its features, its y and its weight.
    private int Stride => (Features + 2);
    private Span<double> RowAt(int index) => m_rows.AsSpan(start: (((m_first + index) % Capacity) * Stride), length: Stride);
    private bool IsSample(ReadOnlySpan<double> row) {
        foreach (var value in row) {
            if (!double.IsFinite(d: value)) { return false; }
        }
        return (row[Features + 1] > 0.0);
    }

    // Fits the held samples when one was added or dropped since the last fit.
    private void Refit() {
        if (m_fitted) { return; }
        m_fitted = true;

        var features = Features;

        if (m_count == 0) {
            m_prior.CopyTo(array: m_coefficients, index: 0);
            m_pivotRatio = 0.0;
            m_residualSpread = 0.0;
            return;
        }

        var decayed = m_decayed.AsSpan(start: 0, length: m_count);
        var huber = m_huber.AsSpan(start: 0, length: m_count);
        var spread = m_spread.AsSpan(start: 0, length: m_count);
        var scaled = m_scaled.AsSpan(start: 0, length: m_count);
        Span<double> normal = stackalloc double[MostFeatures * MostFeatures];
        Span<double> moment = stackalloc double[MostFeatures];
        Span<double> coefficients = stackalloc double[MostFeatures];

        // The newest sample weighs its own weight; each one before it Keep times the next.
        var decay = 1.0;

        for (var index = (m_count - 1); (index >= 0); index--) {
            decayed[index] = (decay * RowAt(index: index)[features + 1]);
            decay *= Keep;
        }
        huber.Fill(value: 1.0);

        var scale = 0.0;

        for (var iteration = 0; (iteration < MostIterations); iteration++) {
            var squares = Normal(decayed: decayed, huber: huber, moment: moment, normal: normal);

            SolveNonNegative(coefficients: coefficients[..features], moment: moment[..features], normal: normal);

            // The residuals, each scaled by the square root of its sample's own weight.
            var weighed = 0.0;

            for (var index = 0; (index < m_count); index++) {
                var row = RowAt(index: index);
                var residual = row[features];

                for (var feature = 0; (feature < features); feature++) { residual -= (coefficients[feature] * row[feature]); }
                spread[index] = Math.Abs(value: (residual * Math.Sqrt(d: row[features + 1])));
                weighed += (decayed[index] * huber[index]);
            }
            // Their spread only ever falls from the first pass's, so it settles, where a spread re-read every pass can jump
            // with the median and cycle; once it stands, the passes minimise one convex Huber objective and settle too.
            spread.CopyTo(destination: scaled);

            var read = Math.Max(val1: (NormalSpread * OrderStatistics.Select(values: scaled, rank: (m_count / 2))), val2: (LeastSpread * Math.Sqrt(d: (squares / weighed))));

            scale = ((iteration == 0) ? read : Math.Min(val1: scale, val2: read));

            var moved = 0.0;

            for (var index = 0; (index < m_count); index++) {
                var limit = (HuberThreshold * scale);
                var weight = ((spread[index] <= limit) ? 1.0 : (limit / spread[index]));

                moved = Math.Max(val1: moved, val2: Math.Abs(value: (weight - huber[index])));
                huber[index] = weight;
            }
            if (moved <= Settled) { break; }
        }

        _ = Normal(decayed: decayed, huber: huber, moment: moment, normal: normal);
        SolveNonNegative(coefficients: coefficients[..features], moment: moment[..features], normal: normal);
        coefficients[..features].CopyTo(destination: m_coefficients);
        m_pivotRatio = PivotRatioOf(normal: normal, features: features);
        m_residualSpread = scale;
    }
    // The samples' weighted normal matrix (row-major, MostFeatures a row) and moment, each sample at its decayed weight
    // times its Huber weight; returns the weighted sum of y squared.
    private double Normal(ReadOnlySpan<double> decayed, ReadOnlySpan<double> huber, Span<double> moment, Span<double> normal) {
        var features = Features;
        var squares = 0.0;

        normal.Clear();
        moment.Clear();
        for (var index = 0; (index < m_count); index++) {
            var row = RowAt(index: index);
            var weight = (decayed[index] * huber[index]);
            var y = row[features];

            squares += (weight * y * y);
            for (var i = 0; (i < features); i++) {
                moment[i] += (weight * row[i] * y);
                for (var j = 0; (j <= i); j++) { normal[(i * MostFeatures) + j] += (weight * row[i] * row[j]); }
            }
        }
        for (var i = 0; (i < features); i++) {
            for (var j = 0; (j < i); j++) { normal[(j * MostFeatures) + i] = normal[(i * MostFeatures) + j]; }
        }
        return squares;
    }
    // The coefficients at or above zero that minimise the samples' squared residuals plus the prior's pull: each subset of
    // features solved free, the rest at zero, keeping the least objective among the solutions at or above zero. Solved in
    // the coordinates that scale the regularised matrix to a unit diagonal.
    private void SolveNonNegative(Span<double> coefficients, ReadOnlySpan<double> moment, ReadOnlySpan<double> normal) {
        var features = Features;
        Span<double> scale = stackalloc double[MostFeatures];
        Span<double> regular = stackalloc double[MostFeatures * MostFeatures];
        Span<double> right = stackalloc double[MostFeatures];
        Span<double> free = stackalloc double[MostFeatures];
        Span<double> system = stackalloc double[MostFeatures * MostFeatures];
        Span<double> solution = stackalloc double[MostFeatures];

        for (var i = 0; (i < features); i++) {
            var own = normal[(i * MostFeatures) + i];
            // A feature no sample holds is pulled toward its prior at a unit weight of its own.
            var pull = (PriorShare * ((own > 0.0) ? own : 1.0));

            scale[i] = Math.Sqrt(d: (own + pull));
            right[i] = ((moment[i] + (pull * m_prior[i])) / scale[i]);
        }
        for (var i = 0; (i < features); i++) {
            for (var j = 0; (j < features); j++) {
                var value = (normal[(i * MostFeatures) + j] / (scale[i] * scale[j]));

                regular[(i * MostFeatures) + j] = ((i == j) ? 1.0 : value);
            }
        }

        var best = 0.0;

        coefficients.Clear();
        for (var subset = ((1 << features) - 1); (subset > 0); subset--) {
            var size = 0;

            for (var i = 0; (i < features); i++) {
                if ((subset & (1 << i)) == 0) { continue; }
                var column = 0;

                for (var j = 0; (j < features); j++) {
                    if ((subset & (1 << j)) != 0) { system[(size * MostFeatures) + column++] = regular[(i * MostFeatures) + j]; }
                }
                free[size++] = right[i];
            }
            if (!Cholesky.TrySolve(matrix: system, order: size, solution: solution, stride: MostFeatures, vector: free)) { continue; }

            var objective = 0.0;
            var feasible = true;

            for (var k = 0; (k < size); k++) {
                feasible &= (solution[k] >= 0.0);
                objective -= (free[k] * solution[k]);
            }
            if (!feasible || !(objective < best)) { continue; }
            best = objective;
            coefficients.Clear();
            for (int i = 0, k = 0; (i < features); i++) {
                if ((subset & (1 << i)) != 0) { coefficients[i] = (solution[k++] / scale[i]); }
            }
        }
    }
    // The least pivot of the Cholesky factor of the normal matrix scaled to a unit diagonal; zero when a feature no sample
    // holds leaves the diagonal at zero.
    private static double PivotRatioOf(ReadOnlySpan<double> normal, int features) {
        Span<double> scaled = stackalloc double[MostFeatures * MostFeatures];

        for (var i = 0; (i < features); i++) {
            if (!(normal[(i * MostFeatures) + i] > 0.0)) { return 0.0; }
        }
        for (var i = 0; (i < features); i++) {
            for (var j = 0; (j < features); j++) {
                scaled[(i * MostFeatures) + j] = (normal[(i * MostFeatures) + j] / Math.Sqrt(d: (normal[(i * MostFeatures) + i] * normal[(j * MostFeatures) + j])));
            }
        }
        return Cholesky.LeastPivot(matrix: scaled, order: features, stride: MostFeatures);
    }

    // A Cholesky factorization of a small symmetric matrix, in place over the lower triangle of a row-major block.
    private static class Cholesky {
        // Factors and solves matrix * solution = vector; false when a pivot is not above zero.
        public static bool TrySolve(Span<double> matrix, int order, int stride, ReadOnlySpan<double> vector, Span<double> solution) {
            if (!Factor(matrix: matrix, order: order, stride: stride, least: out _)) { return false; }
            for (var i = 0; (i < order); i++) {
                var value = vector[i];

                for (var k = 0; (k < i); k++) { value -= (matrix[(i * stride) + k] * solution[k]); }
                solution[i] = (value / matrix[(i * stride) + i]);
            }
            for (var i = (order - 1); (i >= 0); i--) {
                var value = solution[i];

                for (var k = (i + 1); (k < order); k++) { value -= (matrix[(k * stride) + i] * solution[k]); }
                solution[i] = (value / matrix[(i * stride) + i]);
            }
            return true;
        }
        // The least squared pivot of the factor (each pivot's square is the share of its row's diagonal the earlier rows
        // leave unexplained); zero when one is not above zero.
        public static double LeastPivot(Span<double> matrix, int order, int stride) => (Factor(matrix: matrix, order: order, stride: stride, least: out var least) ? least : 0.0);
        private static bool Factor(Span<double> matrix, int order, int stride, out double least) {
            least = double.PositiveInfinity;
            for (var j = 0; (j < order); j++) {
                var diagonal = matrix[(j * stride) + j];

                for (var k = 0; (k < j); k++) { diagonal -= (matrix[(j * stride) + k] * matrix[(j * stride) + k]); }
                if (!(diagonal > 0.0)) {
                    least = 0.0;
                    return false;
                }
                least = Math.Min(val1: least, val2: diagonal);

                var pivot = Math.Sqrt(d: diagonal);

                matrix[(j * stride) + j] = pivot;
                for (var i = (j + 1); (i < order); i++) {
                    var value = matrix[(i * stride) + j];

                    for (var k = 0; (k < j); k++) { value -= (matrix[(i * stride) + k] * matrix[(j * stride) + k]); }
                    matrix[(i * stride) + j] = (value / pivot);
                }
            }
            return true;
        }
    }
}
