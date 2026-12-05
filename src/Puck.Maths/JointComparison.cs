namespace Puck.Maths;

/// <summary>The outcome of a joint multivariate comparison over paired difference vectors.</summary>
public enum JointComparisonStatus {
    /// <summary>The sample held enough effective units and a positive-definite regularized covariance to judge the
    /// vector as a whole.</summary>
    Decided,
    /// <summary>Fewer effective paired units were present than the test requires, so no joint verdict was issued.</summary>
    InsufficientUnits,
    /// <summary>The regularized covariance was numerically singular (possible when shrinkage is zero and figures are
    /// collinear), so no joint verdict was issued.</summary>
    SingularCovariance,
}

/// <summary>Parameters of a regularized Hotelling joint comparison and its paired or block bootstrap intervals:
/// authored choices with neutral defaults.</summary>
/// <param name="Confidence">The confidence level for per-figure intervals and the joint test
/// (<c>alpha = 1 - Confidence</c>), strictly between zero and one (default <see cref="DefaultConfidence"/>).</param>
/// <param name="Shrinkage">The diagonal shrinkage intensity <c>lambda</c> in <c>[0, 1]</c>, forming
/// <c>(1 - lambda)·S + lambda·diag(S)</c>: zero is the unregularized sample covariance, one is the diagonal alone
/// (default <see cref="DefaultShrinkage"/>).</param>
/// <param name="Resamples">The number of bootstrap and null-calibration resamples, at least one (default
/// <see cref="DefaultResamples"/>).</param>
/// <param name="BlockLength">The contiguous block length for circular block bootstrap resampling and batch-mean
/// autocorrelation accounting: one for independent paired units, above one for ordered serially correlated units such
/// as consecutive pairs or chapters (default <see cref="DefaultBlockLength"/>).</param>
/// <param name="Seed">The 64-bit seed for the <see cref="Pcg32XshRr"/> resampling streams, so every verdict reproduces
/// bit for bit (default <see cref="DefaultSeed"/>).</param>
public readonly record struct JointComparisonOptions(
    double Confidence = JointComparisonOptions.DefaultConfidence,
    double Shrinkage = JointComparisonOptions.DefaultShrinkage,
    int Resamples = JointComparisonOptions.DefaultResamples,
    int BlockLength = JointComparisonOptions.DefaultBlockLength,
    ulong Seed = JointComparisonOptions.DefaultSeed
) {
    /// <summary>The neutral default confidence level: 95 % (<c>alpha = 0.05</c>).</summary>
    public const double DefaultConfidence = 0.95;
    /// <summary>The neutral default shrinkage intensity: 0.5, halfway between the full sample covariance and its
    /// diagonal.</summary>
    public const double DefaultShrinkage = 0.5;
    /// <summary>The neutral default resample count: 2,000.</summary>
    public const int DefaultResamples = 2000;
    /// <summary>The neutral default block length: 1 (paired bootstrap over independent units).</summary>
    public const int DefaultBlockLength = 1;
    /// <summary>The neutral default resampling seed: 1.</summary>
    public const ulong DefaultSeed = 1UL;

    /// <summary>Gets the neutral defaults for a joint comparison.</summary>
    public static JointComparisonOptions Default => new(
        BlockLength: DefaultBlockLength,
        Confidence: DefaultConfidence,
        Resamples: DefaultResamples,
        Seed: DefaultSeed,
        Shrinkage: DefaultShrinkage
    );
}

/// <summary>One figure's paired summary inside a <see cref="JointComparisonResult"/>.</summary>
/// <param name="MeanDifference">The mean paired difference across all units.</param>
/// <param name="StandardError">The standard error of the mean across effective units; zero when the figure did not
/// vary across effective units or fewer than two effective units were available.</param>
/// <param name="IntervalLower">The lower bound of the resampled confidence interval for the mean difference at the
/// requested confidence level.</param>
/// <param name="IntervalUpper">The upper bound of the resampled confidence interval for the mean difference at the
/// requested confidence level.</param>
/// <param name="TStatistic">The univariate paired <c>t</c>-statistic across effective units; zero when identically
/// zero or unavailable, or <see langword="null"/> when every effective unit shifted by the same nonzero constant.</param>
/// <param name="Contribution">The figure's signed contribution <c>t_j · (R_lambda^{-1} t)_j</c> to
/// <see cref="JointComparisonResult.Statistic"/> (summing over varying figures to that statistic); zero when
/// identically zero or undecided, or <see langword="null"/> on a constant nonzero shift.</param>
/// <param name="ExactShift"><see langword="true"/> when every effective unit showed the same nonzero difference (zero
/// variance, nonzero mean).</param>
/// <param name="IntervalExcludesZero"><see langword="true"/> when the resampled confidence interval lies strictly above
/// or strictly below zero.</param>
/// <param name="CarriesChange"><see langword="true"/> when the joint verdict is changed and this figure carries the
/// change.</param>
public readonly record struct JointFigureSummary(
    double MeanDifference,
    double StandardError,
    double IntervalLower,
    double IntervalUpper,
    double? TStatistic,
    double? Contribution,
    bool ExactShift,
    bool IntervalExcludesZero,
    bool CarriesChange
);

/// <summary>The joint multivariate verdict and per-figure intervals returned by
/// <see cref="JointComparison.Evaluate(ReadOnlySpan{double}, int, int, JointComparisonOptions)"/>.</summary>
/// <param name="Status">Whether the test decided a verdict or declined for too few units or singular covariance.</param>
/// <param name="Units">The number of paired units supplied.</param>
/// <param name="EffectiveUnits">The number of contiguous blocks (<c>Units / BlockLength</c>) the joint covariance and
/// test degrees of freedom rest on.</param>
/// <param name="RequiredUnits">The minimum number of units required under the requested shrinkage and block length.</param>
/// <param name="Figures">The number of figures in each unit vector.</param>
/// <param name="VaryingFigures">How many figures varied across effective units and entered the Hotelling matrix.</param>
/// <param name="ExactShiftFigures">How many figures showed an identical nonzero difference in every effective unit.</param>
/// <param name="Options">The options used to compute this verdict.</param>
/// <param name="Statistic">The regularized Hotelling statistic <c>T²_lambda</c> over the varying figures; zero when no
/// figure varied or the test could not decide.</param>
/// <param name="CriticalValue">The <see cref="JointComparisonOptions.Confidence"/> quantile of the simulated null
/// distribution of <c>T²_lambda</c>; zero when no figure varied or the test could not decide.</param>
/// <param name="PValue">The joint <c>p</c>-value under the null hypothesis of zero mean difference; zero when any
/// figure has an exact nonzero shift across sufficient units, one when all differences are zero or the test could not
/// decide.</param>
/// <param name="Changed"><see langword="true"/> when <paramref name="Status"/> is
/// <see cref="JointComparisonStatus.Decided"/> and the joint null is rejected at the requested confidence level.</param>
/// <param name="PerFigure">One summary per figure, in the caller's figure order.</param>
/// <param name="CarrierIndices">Zero-based indices of the figures that carry a detected change, ordered from largest
/// carrier first; empty when <paramref name="Changed"/> is <see langword="false"/>.</param>
public sealed record JointComparisonResult(
    JointComparisonStatus Status,
    int Units,
    int EffectiveUnits,
    int RequiredUnits,
    int Figures,
    int VaryingFigures,
    int ExactShiftFigures,
    JointComparisonOptions Options,
    double Statistic,
    double CriticalValue,
    double PValue,
    bool Changed,
    JointFigureSummary[] PerFigure,
    int[] CarrierIndices
);

/// <summary>
/// Regularized Hotelling-style multivariate paired comparison and paired or circular-block bootstrap intervals over
/// vectors of paired differences (after minus before). Floating-point arithmetic for measurement verdicts; outside the
/// determinism contract.
/// <para><b>Shrinkage covariance.</b> Given <c>n</c> unit difference vectors in <c>R^p</c> with sample covariance
/// <c>S</c>, the diagonal-shrunk covariance is <c>Sigma_lambda = (1 - lambda)·S + lambda·diag(S)</c> for
/// <c>lambda ∈ [0, 1]</c>. Shrinking toward <c>diag(S)</c> is exactly invariant under arbitrary positive per-figure
/// unit rescaling: writing <c>t_j = sqrt(n)·mean_j / s_j</c> and <c>R_lambda = (1 - lambda)·R + lambda·I</c> over the
/// varying figures, <c>T²_lambda = n·meanᵀ·Sigma_lambda⁻¹·mean = tᵀ·R_lambda⁻¹·t</c>. For <c>lambda &gt; 0</c>,
/// <c>R_lambda</c> is strictly positive definite even when <c>n &lt;= p</c>, and when <c>lambda &gt;= 0.01</c> and
/// <c>n &lt; p</c> the solve uses the Woodbury identity over the <c>n × n</c> Gram matrix through
/// <see cref="SymmetricCholesky"/> rather than factoring a <c>p × p</c> matrix.</para>
/// <para><b>Resampling and null calibration.</b> Per-figure confidence intervals come from circular block bootstrap
/// resampling of the paired units (which reduces to the standard paired bootstrap when
/// <see cref="JointComparisonOptions.BlockLength"/> is one), using <see cref="Pcg32XshRr"/> and
/// <see cref="OrderStatistics.Quantile(ReadOnlySpan{double}, double)"/>. The joint <c>p</c>-value and critical value
/// come from finite-sample parametric null draws of <c>m</c> effective block vectors from <c>N(0, R_lambda)</c> using
/// <see cref="Pcg32XshRr.NextGaussianPair"/>, preserving exact <c>F_{1, m-1}</c> calibration at <c>p = 1</c> and exact
/// <c>F_{p, m-p}</c> calibration at <c>lambda = 0</c> with <c>m &gt; p</c>, and requiring at least
/// <see cref="MinimumEffectiveUnits"/> effective units so small samples are never guessed.</para>
/// </summary>
public static class JointComparison {
    /// <summary>The fewest effective paired units a regularized joint verdict requires: three, because two units have
    /// only one covariance degree of freedom and force every sample correlation to plus or minus one.</summary>
    public const int MinimumEffectiveUnits = 3;

    // Distinct Pcg32XshRr streams for bootstrap intervals and null calibration.
    private const ulong BootstrapStream = 1UL;
    private const ulong NullCalibrationStream = 2UL;
    // Below this shrinkage, direct Cholesky on R_lambda keeps full double precision where Woodbury would cancel.
    private const double WoodburyMinimumShrinkage = 0.01;

    /// <summary>Computes the sample mean vector and diagonal-shrunk covariance matrix
    /// <c>Sigma_lambda = (1 - lambda)·S + lambda·diag(S)</c> of row-major difference vectors.</summary>
    /// <param name="differences">The row-major difference matrix (<paramref name="units"/> rows by
    /// <paramref name="figures"/> columns), every entry finite.</param>
    /// <param name="units">The number of paired units, at least two.</param>
    /// <param name="figures">The number of figures per unit, at least one.</param>
    /// <param name="shrinkage">The diagonal shrinkage intensity in <c>[0, 1]</c>.</param>
    /// <param name="mean">Receives the sample mean vector, at least <paramref name="figures"/> elements.</param>
    /// <param name="covariance">Receives the symmetric row-major shrinkage covariance matrix, at least
    /// <c>figures * figures</c> elements.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="units"/> is below two, <paramref name="figures"/>
    /// is below one, <paramref name="shrinkage"/> is not finite in <c>[0, 1]</c>, or an entry of
    /// <paramref name="differences"/> is not finite.</exception>
    /// <exception cref="ArgumentException">A span's length does not match <paramref name="units"/> and
    /// <paramref name="figures"/>.</exception>
    public static void ShrinkageCovariance(
        ReadOnlySpan<double> differences,
        int units,
        int figures,
        double shrinkage,
        Span<double> mean,
        Span<double> covariance
    ) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: units, other: 2);
        ValidateDifferences(differences: differences, figures: figures, units: units);
        ValidateShrinkage(shrinkage: shrinkage);
        if (mean.Length < figures) { throw new ArgumentException(message: $"Mean buffer needs at least {figures} elements.", paramName: nameof(mean)); }
        if (covariance.Length < (figures * figures)) { throw new ArgumentException(message: $"Covariance buffer needs at least {figures * figures} elements.", paramName: nameof(covariance)); }

        var centered = new double[units * figures];

        ComputeMeanAndCentered(centered: centered, differences: differences, figures: figures, mean: mean, units: units);

        var scale = (1.0 / (units - 1));
        var offScale = (1.0 - shrinkage);

        for (var j = 0; (j < figures); j++) {
            var variance = 0.0;

            for (var i = 0; (i < units); i++) {
                var value = centered[(i * figures) + j];

                variance += (value * value);
            }
            covariance[(j * figures) + j] = (variance * scale);
            for (var k = 0; (k < j); k++) {
                var entry = 0.0;

                if (offScale > 0.0) {
                    var sum = 0.0;

                    for (var i = 0; (i < units); i++) { sum += (centered[(i * figures) + j] * centered[(i * figures) + k]); }
                    entry = (sum * scale * offScale);
                }
                covariance[(j * figures) + k] = entry;
                covariance[(k * figures) + j] = entry;
            }
        }
    }

    /// <summary>Computes the regularized Hotelling statistic <c>T²_lambda</c> over the varying figures, each figure's
    /// univariate <c>t</c>-statistic and its signed contribution <c>t_j · (R_lambda⁻¹ t)_j</c> to
    /// <c>T²_lambda</c>.</summary>
    /// <param name="differences">The row-major difference matrix (<paramref name="units"/> rows by
    /// <paramref name="figures"/> columns), every entry finite.</param>
    /// <param name="units">The number of paired units, at least two.</param>
    /// <param name="figures">The number of figures per unit, at least one.</param>
    /// <param name="shrinkage">The diagonal shrinkage intensity in <c>[0, 1]</c>.</param>
    /// <param name="statistic">Receives <c>T²_lambda</c> over the varying figures on success; zero otherwise.</param>
    /// <param name="tStatistics">Receives each figure's paired <c>t</c>-statistic (zero for constant-zero figures,
    /// signed infinity for constant-nonzero figures), at least <paramref name="figures"/> elements.</param>
    /// <param name="contributions">Receives each figure's signed contribution to <paramref name="statistic"/> (zero for
    /// constant-zero figures, positive infinity for constant-nonzero figures), at least <paramref name="figures"/>
    /// elements.</param>
    /// <param name="varyingFigures">Receives the count of figures with strictly positive sample variance.</param>
    /// <param name="exactShiftFigures">Receives the count of figures with zero variance and nonzero mean.</param>
    /// <returns><see langword="true"/> when the regularized correlation matrix over varying figures factored cleanly;
    /// <see langword="false"/> when it is singular (such as zero shrinkage with collinear figures or
    /// <c>units &lt;= varyingFigures</c>).</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="units"/> is below two, <paramref name="figures"/>
    /// is below one, <paramref name="shrinkage"/> is not finite in <c>[0, 1]</c>, or an entry of
    /// <paramref name="differences"/> is not finite.</exception>
    /// <exception cref="ArgumentException">A span's length does not match <paramref name="units"/> and
    /// <paramref name="figures"/>.</exception>
    public static bool TryHotellingStatistic(
        ReadOnlySpan<double> differences,
        int units,
        int figures,
        double shrinkage,
        out double statistic,
        Span<double> tStatistics,
        Span<double> contributions,
        out int varyingFigures,
        out int exactShiftFigures
    ) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: units, other: 2);
        ValidateDifferences(differences: differences, figures: figures, units: units);
        ValidateShrinkage(shrinkage: shrinkage);
        if (tStatistics.Length < figures) { throw new ArgumentException(message: $"t-statistic buffer needs at least {figures} elements.", paramName: nameof(tStatistics)); }
        if (contributions.Length < figures) { throw new ArgumentException(message: $"Contribution buffer needs at least {figures} elements.", paramName: nameof(contributions)); }

        statistic = 0.0;
        tStatistics[..figures].Clear();
        contributions[..figures].Clear();

        var mean = new double[figures];
        var standardError = new double[figures];
        var standardized = new double[units * figures];
        var varyingMap = new int[figures];

        ClassifyAndStandardize(
            differences: differences,
            exactShiftFigures: out exactShiftFigures,
            figures: figures,
            mean: mean,
            standardError: standardError,
            standardized: standardized,
            units: units,
            varyingFigures: out varyingFigures,
            varyingMap: varyingMap
        );

        var activeT = new double[varyingFigures];

        for (var j = 0; (j < figures); j++) {
            var active = varyingMap[j];

            if (active >= 0) {
                var t = (mean[j] / standardError[j]);

                tStatistics[j] = t;
                activeT[active] = t;
            } else if (mean[j] != 0.0) {
                tStatistics[j] = ((mean[j] > 0.0) ? double.PositiveInfinity : double.NegativeInfinity);
                contributions[j] = double.PositiveInfinity;
            }
        }
        if (varyingFigures == 0) { return true; }
        if ((shrinkage == 0.0) && (units <= varyingFigures)) { return false; }

        var workspace = new HotellingWorkspace(units: units, varyingFigures: varyingFigures, shrinkage: shrinkage);
        var activeContributions = new double[varyingFigures];

        if (!TrySolveHotelling(
            activeContributions: activeContributions,
            shrinkage: shrinkage,
            standardized: standardized,
            statistic: out statistic,
            t: activeT,
            units: units,
            varyingFigures: varyingFigures,
            workspace: workspace
        )) {
            statistic = 0.0;
            contributions[..figures].Clear();
            return false;
        }
        for (var j = 0; (j < figures); j++) {
            var active = varyingMap[j];

            if (active >= 0) { contributions[j] = activeContributions[active]; }
        }
        return true;
    }

    /// <summary>Computes resampled confidence intervals for each figure's mean difference using circular block
    /// bootstrap resampling over the paired units (which reduces to the paired bootstrap when
    /// <paramref name="blockLength"/> is one).</summary>
    /// <param name="differences">The row-major difference matrix (<paramref name="units"/> rows by
    /// <paramref name="figures"/> columns), every entry finite.</param>
    /// <param name="units">The number of paired units, at least one.</param>
    /// <param name="figures">The number of figures per unit, at least one.</param>
    /// <param name="confidence">The confidence level, strictly between zero and one.</param>
    /// <param name="resamples">The number of bootstrap resamples, at least one.</param>
    /// <param name="blockLength">The contiguous block length, from one to <paramref name="units"/>.</param>
    /// <param name="seed">The 64-bit seed of the <see cref="Pcg32XshRr"/> resampling stream.</param>
    /// <param name="lower">Receives each figure's lower interval bound, at least <paramref name="figures"/> elements.</param>
    /// <param name="upper">Receives each figure's upper interval bound, at least <paramref name="figures"/> elements.</param>
    /// <exception cref="ArgumentOutOfRangeException">A count, confidence level, block length or input entry is out of
    /// range or not finite.</exception>
    /// <exception cref="ArgumentException">A span's length does not match <paramref name="units"/> and
    /// <paramref name="figures"/>.</exception>
    public static void ResampleMeanIntervals(
        ReadOnlySpan<double> differences,
        int units,
        int figures,
        double confidence,
        int resamples,
        int blockLength,
        ulong seed,
        Span<double> lower,
        Span<double> upper
    ) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: units, other: 1);
        ValidateDifferences(differences: differences, figures: figures, units: units);
        ValidateConfidence(confidence: confidence);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: resamples, other: 1);
        if ((blockLength < 1) || (blockLength > units)) {
            throw new ArgumentOutOfRangeException(actualValue: blockLength, message: $"Block length must lie in 1..{units}.", paramName: nameof(blockLength));
        }
        if (lower.Length < figures) { throw new ArgumentException(message: $"Lower-bound buffer needs at least {figures} elements.", paramName: nameof(lower)); }
        if (upper.Length < figures) { throw new ArgumentException(message: $"Upper-bound buffer needs at least {figures} elements.", paramName: nameof(upper)); }

        var origins = new double[figures];

        for (var j = 0; (j < figures); j++) { origins[j] = differences[j]; }

        var indices = new int[units];
        var draws = new double[figures * resamples];
        var random = Pcg32XshRr.Create(state: seed, stream: BootstrapStream);
        var invUnits = (1.0 / units);
        var maxStart = ((uint)(units - 1));

        for (var resample = 0; (resample < resamples); resample++) {
            var filled = 0;

            while (filled < units) {
                var start = ((int)random.NextUInt32(maximum: maxStart, minimum: 0U));
                var take = Math.Min(val1: blockLength, val2: (units - filled));

                for (var offset = 0; (offset < take); offset++) { indices[filled++] = ((start + offset) % units); }
            }
            for (var j = 0; (j < figures); j++) {
                var origin = origins[j];
                var sum = 0.0;

                for (var k = 0; (k < units); k++) { sum += (differences[(indices[k] * figures) + j] - origin); }
                draws[(j * resamples) + resample] = (origin + (sum * invUnits));
            }
        }

        var tail = (0.5 * (1.0 - confidence));

        for (var j = 0; (j < figures); j++) {
            var column = draws.AsSpan(start: (j * resamples), length: resamples);

            column.Sort();
            lower[j] = OrderStatistics.Quantile(ascending: column, fraction: tail);
            upper[j] = OrderStatistics.Quantile(ascending: column, fraction: (1.0 - tail));
        }
    }

    /// <summary>Evaluates the joint multivariate verdict and per-figure resampled intervals over paired difference
    /// vectors using <see cref="JointComparisonOptions.Default"/>.</summary>
    /// <param name="differences">The row-major difference matrix (<paramref name="units"/> rows by
    /// <paramref name="figures"/> columns), every entry finite.</param>
    /// <param name="units">The number of paired units, at least zero.</param>
    /// <param name="figures">The number of figures per unit, at least one.</param>
    /// <returns>The joint verdict and per-figure summaries.</returns>
    public static JointComparisonResult Evaluate(ReadOnlySpan<double> differences, int units, int figures) =>
        Evaluate(differences: differences, figures: figures, options: JointComparisonOptions.Default, units: units);

    /// <summary>Evaluates the joint multivariate verdict and per-figure resampled intervals over paired difference
    /// vectors.</summary>
    /// <param name="differences">The row-major difference matrix (<paramref name="units"/> rows by
    /// <paramref name="figures"/> columns), every entry finite.</param>
    /// <param name="units">The number of paired units, at least zero.</param>
    /// <param name="figures">The number of figures per unit, at least one.</param>
    /// <param name="options">The confidence level, shrinkage, resample count, block length and seed.</param>
    /// <returns>The joint verdict and per-figure summaries; returns <see cref="JointComparisonStatus.InsufficientUnits"/>
    /// or <see cref="JointComparisonStatus.SingularCovariance"/> rather than guessing when the sample cannot support
    /// the test.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="units"/> is negative, <paramref name="figures"/>
    /// is below one, an option is out of range, or an entry of <paramref name="differences"/> is not finite.</exception>
    /// <exception cref="ArgumentException"><paramref name="differences"/> does not have length
    /// <c>units * figures</c>.</exception>
    public static JointComparisonResult Evaluate(ReadOnlySpan<double> differences, int units, int figures, JointComparisonOptions options) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: units);
        ValidateDifferences(differences: differences, figures: figures, units: units);
        ValidateOptions(options: options);

        var blockLength = options.BlockLength;
        var effectiveUnits = (units / blockLength);
        var requiredUnits = (MinimumEffectiveUnits * blockLength);

        var rawMeans = new double[figures];
        var lower = new double[figures];
        var upper = new double[figures];

        if (units > 0) {
            ComputeMeans(differences: differences, figures: figures, mean: rawMeans, units: units);
            ResampleMeanIntervals(
                blockLength: Math.Min(val1: blockLength, val2: units),
                confidence: options.Confidence,
                differences: differences,
                figures: figures,
                lower: lower,
                resamples: options.Resamples,
                seed: options.Seed,
                units: units,
                upper: upper
            );
        }

        // Partition units into m = units / blockLength contiguous blocks for the joint covariance and degrees of freedom
        // so serial autocorrelation within blocks never inflates effective sample size.
        var batch = BuildBatchMeans(differences: differences, effectiveUnits: effectiveUnits, figures: figures, units: units);
        var batchMeans = new double[figures];
        var standardError = new double[figures];
        var standardized = ((effectiveUnits >= 2) ? new double[effectiveUnits * figures] : []);
        var varyingMap = new int[figures];
        var varyingFigures = 0;
        var exactShiftFigures = 0;

        if (effectiveUnits >= 2) {
            ClassifyAndStandardize(
                differences: batch,
                exactShiftFigures: out exactShiftFigures,
                figures: figures,
                mean: batchMeans,
                standardError: standardError,
                standardized: standardized,
                units: effectiveUnits,
                varyingFigures: out varyingFigures,
                varyingMap: varyingMap
            );
        } else {
            Array.Copy(destinationArray: batchMeans, length: figures, sourceArray: rawMeans);
            Array.Fill(array: varyingMap, value: -1);
        }

        if ((options.Shrinkage == 0.0) && (varyingFigures > 0)) {
            requiredUnits = Math.Max(val1: requiredUnits, val2: ((varyingFigures + 1) * blockLength));
        }

        if ((effectiveUnits < MinimumEffectiveUnits) || ((options.Shrinkage == 0.0) && (varyingFigures > 0) && (effectiveUnits <= varyingFigures))) {
            return Undecided(JointComparisonStatus.InsufficientUnits, units, effectiveUnits, requiredUnits, figures, varyingFigures, exactShiftFigures, options, rawMeans, standardError, lower, upper);
        }

        var activeT = new double[varyingFigures];

        for (var j = 0; (j < figures); j++) {
            var active = varyingMap[j];

            if (active >= 0) { activeT[active] = (batchMeans[j] / standardError[j]); }
        }

        var observedStatistic = 0.0;
        var activeContributions = new double[varyingFigures];
        HotellingWorkspace? workspace = null;

        if (varyingFigures > 0) {
            workspace = new HotellingWorkspace(shrinkage: options.Shrinkage, units: effectiveUnits, varyingFigures: varyingFigures);
            if (!TrySolveHotelling(
                activeContributions: activeContributions,
                shrinkage: options.Shrinkage,
                standardized: standardized,
                statistic: out observedStatistic,
                t: activeT,
                units: effectiveUnits,
                varyingFigures: varyingFigures,
                workspace: workspace
            )) {
                return Undecided(JointComparisonStatus.SingularCovariance, units, effectiveUnits, requiredUnits, figures, varyingFigures, exactShiftFigures, options, rawMeans, standardError, lower, upper);
            }
        }

        var criticalValue = 0.0;
        var pValue = 1.0;
        var changed = false;

        if (varyingFigures == 0) {
            if (exactShiftFigures > 0) {
                pValue = 0.0;
                changed = true;
            }
        } else {
            SimulateNull(
                confidence: options.Confidence,
                criticalValue: out criticalValue,
                effectiveUnits: effectiveUnits,
                observedFactor: workspace!.Factor,
                observedStandardized: standardized,
                observedStatistic: observedStatistic,
                pValue: out var varyingPValue,
                resamples: options.Resamples,
                seed: options.Seed,
                shrinkage: options.Shrinkage,
                varyingFigures: varyingFigures
            );
            if (exactShiftFigures > 0) {
                pValue = 0.0;
                changed = true;
            } else {
                pValue = varyingPValue;
                changed = (pValue <= (1.0 - options.Confidence));
            }
        }

        var perFigure = new JointFigureSummary[figures];
        var carrierFlags = new bool[figures];

        for (var j = 0; (j < figures); j++) {
            var active = varyingMap[j];
            var exactShift = ((active < 0) && (batchMeans[j] != 0.0));
            var excludesZero = ((lower[j] > 0.0) || (upper[j] < 0.0));
            var carries = (changed && (exactShift || excludesZero));

            carrierFlags[j] = carries;
            perFigure[j] = new JointFigureSummary(
                CarriesChange: carries,
                Contribution: (exactShift ? null : ((active >= 0) ? activeContributions[active] : 0.0)),
                ExactShift: exactShift,
                IntervalExcludesZero: excludesZero,
                IntervalLower: lower[j],
                IntervalUpper: upper[j],
                MeanDifference: rawMeans[j],
                StandardError: standardError[j],
                TStatistic: (exactShift ? null : ((active >= 0) ? activeT[active] : 0.0))
            );
        }

        // A correlated multivariate shift can reject H0 even when no individual bootstrap interval excludes zero: name
        // the leading positive contributors to T²_lambda so the carrier list is never empty on a changed verdict.
        if (changed && !carrierFlags.Any(predicate: static flag => flag) && (varyingFigures > 0)) {
            var threshold = (observedStatistic / varyingFigures);
            var bestIndex = -1;
            var bestContribution = double.NegativeInfinity;

            for (var j = 0; (j < figures); j++) {
                if (perFigure[j].Contribution is not { } contribution) { continue; }
                if (contribution > bestContribution) {
                    bestContribution = contribution;
                    bestIndex = j;
                }
                if ((contribution > 0.0) && (contribution >= threshold)) { carrierFlags[j] = true; }
            }
            if (!carrierFlags.Any(predicate: static flag => flag) && (bestIndex >= 0)) { carrierFlags[bestIndex] = true; }
            for (var j = 0; (j < figures); j++) {
                if (carrierFlags[j]) { perFigure[j] = perFigure[j] with { CarriesChange = true }; }
            }
        }

        var carriers = Enumerable.Range(start: 0, count: figures)
            .Where(predicate: j => carrierFlags[j])
            .OrderByDescending(keySelector: j => perFigure[j].ExactShift)
            .ThenByDescending(keySelector: j => (perFigure[j].ExactShift ? Math.Abs(value: perFigure[j].MeanDifference) : (perFigure[j].Contribution ?? double.NegativeInfinity)))
            .ThenByDescending(keySelector: j => (perFigure[j].TStatistic is { } t ? Math.Abs(value: t) : double.PositiveInfinity))
            .ThenBy(keySelector: static j => j)
            .ToArray();

        return new JointComparisonResult(
            CarrierIndices: carriers,
            Changed: changed,
            CriticalValue: criticalValue,
            EffectiveUnits: effectiveUnits,
            ExactShiftFigures: exactShiftFigures,
            Figures: figures,
            Options: options,
            PerFigure: perFigure,
            PValue: pValue,
            RequiredUnits: requiredUnits,
            Statistic: observedStatistic,
            Status: JointComparisonStatus.Decided,
            Units: units,
            VaryingFigures: varyingFigures
        );
    }

    private static JointComparisonResult Undecided(
        JointComparisonStatus status,
        int units,
        int effectiveUnits,
        int requiredUnits,
        int figures,
        int varyingFigures,
        int exactShiftFigures,
        JointComparisonOptions options,
        double[] means,
        double[] standardError,
        double[] lower,
        double[] upper
    ) {
        var perFigure = new JointFigureSummary[figures];

        for (var j = 0; (j < figures); j++) {
            var exactShift = ((effectiveUnits >= 2) && (standardError[j] == 0.0) && (means[j] != 0.0));
            var excludesZero = ((units > 0) && ((lower[j] > 0.0) || (upper[j] < 0.0)));

            perFigure[j] = new JointFigureSummary(
                CarriesChange: false,
                Contribution: null,
                ExactShift: exactShift,
                IntervalExcludesZero: excludesZero,
                IntervalLower: lower[j],
                IntervalUpper: upper[j],
                MeanDifference: means[j],
                StandardError: standardError[j],
                TStatistic: ((effectiveUnits >= 2) ? (exactShift ? null : ((standardError[j] > 0.0) ? (means[j] / standardError[j]) : 0.0)) : null)
            );
        }

        return new JointComparisonResult(
            CarrierIndices: [],
            Changed: false,
            CriticalValue: 0.0,
            EffectiveUnits: effectiveUnits,
            ExactShiftFigures: exactShiftFigures,
            Figures: figures,
            Options: options,
            PerFigure: perFigure,
            PValue: 1.0,
            RequiredUnits: requiredUnits,
            Statistic: 0.0,
            Status: status,
            Units: units,
            VaryingFigures: varyingFigures
        );
    }

    private static double[] BuildBatchMeans(ReadOnlySpan<double> differences, int units, int figures, int effectiveUnits) {
        if (effectiveUnits <= 0) { return []; }
        if (effectiveUnits == units) { return differences.ToArray(); }

        var batch = new double[effectiveUnits * figures];

        for (var block = 0; (block < effectiveUnits); block++) {
            var start = ((block * units) / effectiveUnits);
            var end = (((block + 1) * units) / effectiveUnits);
            var count = (end - start);
            var invCount = (1.0 / count);

            for (var j = 0; (j < figures); j++) {
                var origin = differences[(start * figures) + j];
                var sum = 0.0;

                for (var i = start; (i < end); i++) { sum += (differences[(i * figures) + j] - origin); }
                batch[(block * figures) + j] = (origin + (sum * invCount));
            }
        }
        return batch;
    }

    private static void ComputeMeans(ReadOnlySpan<double> differences, int units, int figures, Span<double> mean) {
        var invUnits = (1.0 / units);

        for (var j = 0; (j < figures); j++) {
            var origin = differences[j];
            var sum = 0.0;

            for (var i = 0; (i < units); i++) { sum += (differences[(i * figures) + j] - origin); }
            mean[j] = (origin + (sum * invUnits));
        }
    }

    // Reads column j of a row-major matrix, returning its mean, deviations (in deltas) and unbiased sample variance.
    // Shifting by the first entry preserves constant columns (such as repeated 0.3) with zero variance and avoids
    // catastrophic cancellation on large offsets.
    private static double CenterColumn(ReadOnlySpan<double> matrix, int units, int stride, int column, Span<double> deltas, out double mean) {
        var origin = matrix[column];
        var allEqual = true;
        var sum = 0.0;

        for (var i = 0; (i < units); i++) {
            var value = matrix[(i * stride) + column];

            if (value != origin) { allEqual = false; }
            var delta = (value - origin);

            deltas[i] = delta;
            sum += delta;
        }
        if (allEqual) {
            mean = origin;
            deltas[..units].Clear();
            return 0.0;
        }

        var deltaMean = (sum / units);

        mean = (origin + deltaMean);

        var sumSquares = 0.0;

        for (var i = 0; (i < units); i++) {
            var dev = (deltas[i] - deltaMean);

            deltas[i] = dev;
            sumSquares += (dev * dev);
        }
        return (sumSquares / (units - 1));
    }

    private static void ComputeMeanAndCentered(ReadOnlySpan<double> differences, int units, int figures, Span<double> mean, Span<double> centered) {
        var deltas = new double[units];

        for (var j = 0; (j < figures); j++) {
            _ = CenterColumn(matrix: differences, units: units, stride: figures, column: j, deltas: deltas, mean: out mean[j]);
            for (var i = 0; (i < units); i++) { centered[(i * figures) + j] = deltas[i]; }
        }
    }

    // Classifies figures into varying, constant-zero and constant-nonzero, filling standardized (units x varyingFigures)
    // with Z_{i,a} = (x_{i,j} - mean_j) / s_j so (1 / (units - 1)) * Z^T Z = R.
    private static void ClassifyAndStandardize(
        ReadOnlySpan<double> differences,
        int units,
        int figures,
        Span<double> mean,
        Span<double> standardError,
        Span<double> standardized,
        Span<int> varyingMap,
        out int varyingFigures,
        out int exactShiftFigures
    ) {
        var invRootUnits = (1.0 / Math.Sqrt(d: units));
        var deltas = new double[units];
        var active = 0;

        exactShiftFigures = 0;
        for (var j = 0; (j < figures); j++) {
            var variance = CenterColumn(matrix: differences, units: units, stride: figures, column: j, deltas: deltas, mean: out mean[j]);

            if (!(variance > 0.0)) {
                standardError[j] = 0.0;
                varyingMap[j] = -1;
                if (mean[j] != 0.0) { exactShiftFigures++; }
                continue;
            }

            var std = Math.Sqrt(d: variance);
            var invStd = (1.0 / std);

            standardError[j] = (std * invRootUnits);
            varyingMap[j] = active;
            for (var i = 0; (i < units); i++) { standardized[(i * figures) + active] = (deltas[i] * invStd); }
            active++;
        }

        varyingFigures = active;
        CompactRows(buffer: standardized, units: units, sourceStride: figures, targetStride: varyingFigures);
    }

    private static void CompactRows(Span<double> buffer, int units, int sourceStride, int targetStride) {
        if ((targetStride <= 0) || (targetStride >= sourceStride)) { return; }
        for (var i = 1; (i < units); i++) {
            buffer.Slice(start: (i * sourceStride), length: targetStride)
                .CopyTo(destination: buffer.Slice(start: (i * targetStride), length: targetStride));
        }
    }

    private static bool UseWoodbury(int units, int varyingFigures, double shrinkage) =>
        ((shrinkage >= WoodburyMinimumShrinkage) && (shrinkage < 1.0) && (units < varyingFigures));

    // Evaluates T²_lambda = t^T R_lambda^{-1} t where R_lambda = lambda*I + ((1 - lambda)/(units - 1)) * Z^T Z.
    // On the direct path, workspace.Factor retains L (L*L^T = R_lambda) for null draws.
    private static bool TrySolveHotelling(
        ReadOnlySpan<double> standardized,
        int units,
        int varyingFigures,
        double shrinkage,
        ReadOnlySpan<double> t,
        HotellingWorkspace workspace,
        out double statistic,
        Span<double> activeContributions
    ) {
        var wantContributions = !activeContributions.IsEmpty;

        if (shrinkage == 1.0) {
            var sum = 0.0;

            for (var j = 0; (j < varyingFigures); j++) {
                var sq = (t[j] * t[j]);

                sum += sq;
                if (wantContributions) { activeContributions[j] = sq; }
            }
            statistic = sum;
            return true;
        }
        if (workspace.UseWoodbury) {
            var alpha = ((units - 1.0) / (1.0 - shrinkage));
            var beta = (1.0 / shrinkage);
            var gram = workspace.Gram.AsSpan();

            // Lower triangle of G = alpha*I_m + beta*Z*Z^T.
            for (var a = 0; (a < units); a++) {
                var rowA = standardized.Slice(start: (a * varyingFigures), length: varyingFigures);

                for (var b = 0; (b <= a); b++) {
                    var rowB = standardized.Slice(start: (b * varyingFigures), length: varyingFigures);
                    var dot = 0.0;

                    for (var j = 0; (j < varyingFigures); j++) { dot += (rowA[j] * rowB[j]); }
                    gram[(a * units) + b] = ((beta * dot) + ((a == b) ? alpha : 0.0));
                }
            }
            if (!SymmetricCholesky.TryFactor(leastSquaredPivot: out _, matrix: gram, order: units, stride: units)) {
                statistic = 0.0;
                return false;
            }

            var u = workspace.U.AsSpan();
            var v = workspace.V.AsSpan();

            for (var a = 0; (a < units); a++) {
                var rowA = standardized.Slice(start: (a * varyingFigures), length: varyingFigures);
                var dot = 0.0;

                for (var j = 0; (j < varyingFigures); j++) { dot += (rowA[j] * t[j]); }
                u[a] = dot;
            }

            if (wantContributions) {
                SymmetricCholesky.SolveFactored(factor: gram, order: units, solution: v, stride: units, vector: u);

                var sum = 0.0;

                for (var j = 0; (j < varyingFigures); j++) {
                    var proj = 0.0;

                    for (var a = 0; (a < units); a++) { proj += (standardized[(a * varyingFigures) + j] * v[a]); }

                    var w = (beta * (t[j] - (beta * proj)));
                    var contrib = (t[j] * w);

                    activeContributions[j] = contrib;
                    sum += contrib;
                }
                statistic = Math.Max(val1: 0.0, val2: sum);
            } else {
                SymmetricCholesky.SolveLower(factor: gram, order: units, solution: v, stride: units, vector: u);

                var normT = 0.0;
                var normV = 0.0;

                for (var j = 0; (j < varyingFigures); j++) { normT += (t[j] * t[j]); }
                for (var a = 0; (a < units); a++) { normV += (v[a] * v[a]); }
                statistic = Math.Max(val1: 0.0, val2: ((beta * normT) - (beta * beta * normV)));
            }
            return true;
        }

        var factor = workspace.Factor.AsSpan();
        var offScale = ((1.0 - shrinkage) / (units - 1.0));

        // Lower triangle of R_lambda = lambda*I + ((1 - lambda)/(m - 1)) * Z^T Z.
        for (var j = 0; (j < varyingFigures); j++) {
            factor[(j * varyingFigures) + j] = 1.0;
            for (var k = 0; (k < j); k++) {
                var dot = 0.0;

                for (var i = 0; (i < units); i++) {
                    var row = (i * varyingFigures);

                    dot += (standardized[row + j] * standardized[row + k]);
                }
                factor[(j * varyingFigures) + k] = (offScale * dot);
            }
        }
        if (!SymmetricCholesky.TryFactor(leastSquaredPivot: out _, matrix: factor, order: varyingFigures, stride: varyingFigures)) {
            statistic = 0.0;
            return false;
        }

        var y = workspace.Y.AsSpan();

        SymmetricCholesky.SolveLower(factor: factor, order: varyingFigures, solution: y, stride: varyingFigures, vector: t);

        var total = 0.0;

        for (var j = 0; (j < varyingFigures); j++) { total += (y[j] * y[j]); }
        statistic = total;
        if (wantContributions) {
            var w = workspace.W.AsSpan();

            SymmetricCholesky.SolveUpperTranspose(factor: factor, order: varyingFigures, solution: w, stride: varyingFigures, vector: y);
            for (var j = 0; (j < varyingFigures); j++) { activeContributions[j] = (t[j] * w[j]); }
        }
        return true;
    }

    // Simulates the finite-sample null distribution of T²_lambda by drawing m effective unit vectors from
    // N(0, R_lambda) and evaluating T²_lambda with the same shrinkage on each draw.
    private static void SimulateNull(
        ReadOnlySpan<double> observedStandardized,
        double[] observedFactor,
        int effectiveUnits,
        int varyingFigures,
        double shrinkage,
        double confidence,
        int resamples,
        ulong seed,
        double observedStatistic,
        out double criticalValue,
        out double pValue
    ) {
        var random = Pcg32XshRr.Create(state: seed, stream: NullCalibrationStream);
        var nullStats = new double[resamples];
        var exceedances = 0;
        var sim = new double[effectiveUnits * varyingFigures];
        var simZ = new double[effectiveUnits * varyingFigures];
        var simT = new double[varyingFigures];
        var epsP = new double[varyingFigures];
        var epsM = new double[effectiveUnits];
        var deltas = new double[effectiveUnits];
        var workspace = new HotellingWorkspace(shrinkage: shrinkage, units: effectiveUnits, varyingFigures: varyingFigures);
        var lowRank = UseWoodbury(shrinkage: shrinkage, units: effectiveUnits, varyingFigures: varyingFigures);
        var rootLambda = Math.Sqrt(d: shrinkage);
        var rootFactor = Math.Sqrt(d: ((1.0 - shrinkage) / (effectiveUnits - 1.0)));
        var rootUnits = Math.Sqrt(d: effectiveUnits);

        for (var resample = 0; (resample < resamples); resample++) {
            if (shrinkage == 1.0) {
                FillStandardNormal(destination: sim, random: ref random);
            } else if (lowRank) {
                // z* = sqrt(lambda)*eps1 + sqrt((1 - lambda)/(m - 1))*Z_obs^T*eps2 has covariance R_lambda exactly.
                for (var i = 0; (i < effectiveUnits); i++) {
                    var row = sim.AsSpan(start: (i * varyingFigures), length: varyingFigures);

                    FillStandardNormal(destination: epsP, random: ref random);
                    FillStandardNormal(destination: epsM, random: ref random);
                    for (var j = 0; (j < varyingFigures); j++) { row[j] = (rootLambda * epsP[j]); }
                    for (var k = 0; (k < effectiveUnits); k++) {
                        var scale = (rootFactor * epsM[k]);
                        var obsRow = observedStandardized.Slice(start: (k * varyingFigures), length: varyingFigures);

                        for (var j = 0; (j < varyingFigures); j++) { row[j] += (scale * obsRow[j]); }
                    }
                }
            } else {
                // Direct Cholesky factor L of R_lambda: z* = L * eps has covariance L*L^T = R_lambda exactly.
                for (var i = 0; (i < effectiveUnits); i++) {
                    var row = sim.AsSpan(start: (i * varyingFigures), length: varyingFigures);

                    FillStandardNormal(destination: epsP, random: ref random);
                    for (var j = 0; (j < varyingFigures); j++) {
                        var sum = 0.0;
                        var factorRow = (j * varyingFigures);

                        for (var k = 0; (k <= j); k++) { sum += (observedFactor[factorRow + k] * epsP[k]); }
                        row[j] = sum;
                    }
                }
            }

            // Standardize the simulated draw and compute T²_lambda on its active columns.
            var simVarying = 0;
            var hasConstantNonzero = false;

            for (var j = 0; (j < varyingFigures); j++) {
                var variance = CenterColumn(matrix: sim, units: effectiveUnits, stride: varyingFigures, column: j, deltas: deltas, mean: out var mean);

                if (!(variance > 0.0)) {
                    if (mean != 0.0) { hasConstantNonzero = true; break; }
                    continue;
                }

                var invStd = (1.0 / Math.Sqrt(d: variance));

                simT[simVarying] = (rootUnits * mean * invStd);
                for (var i = 0; (i < effectiveUnits); i++) { simZ[(i * varyingFigures) + simVarying] = (deltas[i] * invStd); }
                simVarying++;
            }

            double stat;

            if (hasConstantNonzero) {
                stat = double.PositiveInfinity;
            } else if (simVarying == 0) {
                stat = 0.0;
            } else {
                CompactRows(buffer: simZ, units: effectiveUnits, sourceStride: varyingFigures, targetStride: simVarying);
                stat = (TrySolveHotelling(
                    activeContributions: [],
                    shrinkage: shrinkage,
                    standardized: simZ.AsSpan(start: 0, length: (effectiveUnits * simVarying)),
                    statistic: out var solved,
                    t: simT.AsSpan(start: 0, length: simVarying),
                    units: effectiveUnits,
                    varyingFigures: simVarying,
                    workspace: workspace
                ) ? solved : double.PositiveInfinity);
            }
            nullStats[resample] = stat;
            if (stat >= observedStatistic) { exceedances++; }
        }

        Array.Sort(array: nullStats);
        criticalValue = OrderStatistics.Quantile(ascending: nullStats, fraction: confidence);
        pValue = ((1.0 + exceedances) / (resamples + 1.0));
    }

    private static void FillStandardNormal(ref Pcg32XshRr random, Span<double> destination) {
        var index = 0;

        while ((index + 1) < destination.Length) {
            var (first, second) = random.NextGaussianPair();

            destination[index++] = (double)first;
            destination[index++] = (double)second;
        }
        if (index < destination.Length) { destination[index] = (double)random.NextGaussian(); }
    }

    private static void ValidateDifferences(ReadOnlySpan<double> differences, int units, int figures) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: figures, other: 1);
        if (differences.Length != (units * figures)) {
            throw new ArgumentException(message: $"Expected {units * figures} entries for {units} units of {figures} figures, got {differences.Length}.", paramName: nameof(differences));
        }
        foreach (var value in differences) {
            if (!double.IsFinite(d: value)) {
                throw new ArgumentOutOfRangeException(actualValue: value, message: "Every paired difference must be finite.", paramName: nameof(differences));
            }
        }
    }

    private static void ValidateShrinkage(double shrinkage) {
        if (!double.IsFinite(d: shrinkage) || (shrinkage < 0.0) || (shrinkage > 1.0)) {
            throw new ArgumentOutOfRangeException(actualValue: shrinkage, message: "Shrinkage must be finite and lie in 0 to 1.", paramName: nameof(shrinkage));
        }
    }

    private static void ValidateConfidence(double confidence) {
        if (!double.IsFinite(d: confidence) || (confidence <= 0.0) || (confidence >= 1.0)) {
            throw new ArgumentOutOfRangeException(actualValue: confidence, message: "Confidence must be finite and lie strictly between 0 and 1.", paramName: nameof(confidence));
        }
    }

    private static void ValidateOptions(JointComparisonOptions options) {
        ValidateConfidence(confidence: options.Confidence);
        ValidateShrinkage(shrinkage: options.Shrinkage);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: options.Resamples, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: options.BlockLength, other: 1);
    }

    private sealed class HotellingWorkspace {
        public readonly bool UseWoodbury;
        public readonly double[] Factor;
        public readonly double[] Y;
        public readonly double[] W;
        public readonly double[] Gram;
        public readonly double[] U;
        public readonly double[] V;

        public HotellingWorkspace(int units, int varyingFigures, double shrinkage) {
            UseWoodbury = JointComparison.UseWoodbury(shrinkage: shrinkage, units: units, varyingFigures: varyingFigures);
            Factor = ((UseWoodbury || (shrinkage == 1.0)) ? [] : new double[varyingFigures * varyingFigures]);
            Y = ((UseWoodbury || (shrinkage == 1.0)) ? [] : new double[varyingFigures]);
            W = ((UseWoodbury || (shrinkage == 1.0)) ? [] : new double[varyingFigures]);
            Gram = (UseWoodbury ? new double[units * units] : []);
            U = (UseWoodbury ? new double[units] : []);
            V = (UseWoodbury ? new double[units] : []);
        }
    }
}
