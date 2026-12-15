using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>
/// The measured GPU time a kind of background job costs for what it holds (rays, probes, field evaluations), learned from
/// the timestamps of the kind's completed jobs (<see cref="SdfGpuWorkReadback.GpuSeconds"/>): what a client of the
/// background GPU work (<see cref="SdfGpuWork"/>) charges a job before its timestamps measure it, and how many units it
/// puts in one job so that the job fits one frame's allowance (<see cref="SdfGpuWorkBudget.FrameAllowanceSeconds"/>).
/// <para>A rate that rises at once (the default <c>rise</c>) is one figure a unit: it falls toward a lower measurement by
/// <see cref="Fall"/> of the gap a measurement and rises to a higher one at once, so a kind whose units vary in cost (a
/// probe ray toward one sun or toward eighty lamps) is sized for its costly jobs until cheaper ones have run for a
/// while.</para>
/// <para>A rate that follows the mean (<c>rise</c> below one, or the multivariate constructor: a kind whose jobs each mix
/// units of many costs, a bake batch of several groups' lattices, a relight of probes near and far from lamps) fits a
/// job's time as a fixed part a job plus a part for each feature the job holds (its units, or the bake's taps and the
/// instructions they walk), by an outlier-resistant least-squares fit over its latest <see cref="Window"/> measurements,
/// each older one weighed down by <see cref="Fall"/> and each weighed by the reciprocal of its square, so the fit
/// minimises each job's relative error rather than letting the longest jobs decide it
/// (<see cref="RobustDecayedRegression"/>). A job's fixed part (its dispatches, barriers and copies) is otherwise charged
/// to its units: a kind whose jobs range from a few units to millions then prices its large jobs at many times their
/// measured time, and the budget holds them for room they never use. Where the measurements cannot tell the features
/// apart, the fit keeps the prior's coefficients along that direction.</para>
/// <para>A job is sized in units of its last feature (<see cref="UnitsWithin"/>): a job's units are that feature plus
/// each other feature times what one of it costs in units (<see cref="Exchange"/>), so a scalar allowance sizes a job of
/// several features. Until a positive slope is identifiable, half the observed mean time per unit bounds job
/// growth. A trusted fit retains its intercept even when a slow outlier raises the raw mean.</para>
/// <para>Reads and measurements may come from different threads (a coordinator sizing a job, the recording thread
/// answering one); both take the rate's gate.</para>
/// </summary>
public sealed class SdfGpuWorkRate {
    /// <summary>The share of the gap to a lower measurement the rate falls by with each measurement, and the weight a
    /// mean-following rate's measurements lose with each later one.</summary>
    public const double Fall = 0.125;
    /// <summary>The measurements a mean-following rate's fit holds: 64, past which a measurement's weight is under
    /// two ten-thousandths of the newest's.</summary>
    public const int Window = 64;

    private readonly Lock m_gate = new();
    private readonly double m_rise;
    // A mean-following rate's fit, over one a job and then its features; null for a rate that rises at once.
    private readonly RobustDecayedRegression? m_fit;
    // The most units one of each feature other than the unit's may cost (Exchange), one a feature before the last: the
    // unit's coefficient is held to at least each other feature's over its own most.
    private readonly double[] m_mostExchange;
    // The fit: seconds = m_fixed + (units * m_perUnit), a job's units its last feature plus each other feature times its
    // exchange. A rate that rises at once keeps m_fixed at zero and has no other feature.
    private double m_fixed;
    private double m_perUnit;
    private readonly double[] m_exchange;
    // A mean-following rate's measured seconds and units, each older measurement weighed down by Fall: the floor of the
    // part a unit is half their ratio.
    private double m_sumSeconds;
    private double m_sumUnits;
    private double m_sumWeight;
    // The units of the latest measurement a mean-following rate fit, and whether its fit then left the part a unit
    // unknown: its measurements did not tell its features apart (RobustDecayedRegression.Trusted), or the fit priced the
    // unit under the floor the part a unit is held to, so the floor, not a measurement, priced it.
    private long m_lastUnits;
    // The latest measurement's seconds and the one before it (LeastUnitsLocked).
    private double m_lastSeconds;
    private long m_previousUnits;
    private double m_previousSeconds;
    // A mean-following rate's costliest part a unit lately measured past its fixed part, which sizes its jobs
    // (UnitsWithin) while the mean prices them (SecondsOf); zero for a rate that rises at once.
    private double m_peakPerUnit;
    private bool m_exploring;
    private bool m_measured;

    /// <summary>Initializes a new instance of the <see cref="SdfGpuWorkRate"/> class at a prior rate, which the first
    /// measurement replaces.</summary>
    /// <param name="priorSecondsPerUnit">The GPU time, in seconds, one unit is assumed to cost before any job of the kind
    /// has been measured, and on a queue without timestamps; positive.</param>
    /// <param name="rise">The share of the gap to a higher measurement the rate rises by with each measurement, above
    /// zero and at most one: one rises at once, a share below one follows the mean as a fit of a job's fixed part and its
    /// part a unit.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="priorSecondsPerUnit"/> is not positive, or
    /// <paramref name="rise"/> is not above zero and at most one.</exception>
    public SdfGpuWorkRate(double priorSecondsPerUnit, double rise = 1.0) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: priorSecondsPerUnit);
        if (!((rise > 0.0) && (rise <= 1.0))) { throw new ArgumentOutOfRangeException(paramName: nameof(rise), actualValue: rise, message: "A rate rises by a share above zero and at most one."); }
        m_perUnit = priorSecondsPerUnit;
        m_rise = rise;
        m_exchange = [];
        m_mostExchange = [];
        if (rise < 1.0) { m_fit = new(capacity: Window, keep: (1.0 - Fall), prior: [0.0, priorSecondsPerUnit]); }
    }
    /// <summary>Initializes a new instance of the <see cref="SdfGpuWorkRate"/> class that follows the mean of jobs of
    /// several features, sized in units of the last (<see cref="Exchange"/>).</summary>
    /// <param name="priorSecondsPerJob">The GPU time, in seconds, a job is assumed to cost whatever it holds before any
    /// job of the kind has been measured; at or above zero.</param>
    /// <param name="priorSecondsPerFeature">The GPU time, in seconds, one of each feature is assumed to cost before any
    /// job has been measured, one to <see cref="RobustDecayedRegression.MostFeatures"/> less one of them, each at or
    /// above zero and the last positive: the last is the unit a job is sized in.</param>
    /// <param name="mostExchange">The most units one of each feature before the last may cost, one a feature, each at
    /// least one, so a fit that prices the unit at nearly nothing still sizes a job by its other features.</param>
    /// <exception cref="ArgumentOutOfRangeException">A prior is negative or not finite, the last is not positive, the
    /// features are none or too many, <paramref name="mostExchange"/> does not hold one value a feature before the last,
    /// or one of its values is under one.</exception>
    public SdfGpuWorkRate(double priorSecondsPerJob, ReadOnlySpan<double> priorSecondsPerFeature, ReadOnlySpan<double> mostExchange) {
        if (priorSecondsPerFeature.IsEmpty || (priorSecondsPerFeature.Length >= RobustDecayedRegression.MostFeatures)) {
            throw new ArgumentOutOfRangeException(paramName: nameof(priorSecondsPerFeature), actualValue: priorSecondsPerFeature.Length, message: $"A rate holds one to {RobustDecayedRegression.MostFeatures - 1} features.");
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: priorSecondsPerFeature[^1]);
        if (mostExchange.Length != (priorSecondsPerFeature.Length - 1)) { throw new ArgumentOutOfRangeException(paramName: nameof(mostExchange), actualValue: mostExchange.Length, message: "A rate holds one most exchange a feature before the last."); }
        foreach (var most in mostExchange) {
            if (!(most >= 1.0)) { throw new ArgumentOutOfRangeException(paramName: nameof(mostExchange), actualValue: most, message: "A feature costs at most one unit or more."); }
        }

        double[] prior = [priorSecondsPerJob, .. priorSecondsPerFeature];

        m_fit = new(capacity: Window, keep: (1.0 - Fall), prior: prior);
        m_rise = Fall;
        m_mostExchange = mostExchange.ToArray();
        m_exchange = new double[priorSecondsPerFeature.Length - 1];
        lock (m_gate) { Read(); }
    }

    /// <summary>Gets whether a completed job has been measured since the prior.</summary>
    public bool Measured {
        get { lock (m_gate) { return m_measured; } }
    }
    /// <summary>Gets the GPU time, in seconds, one more unit is estimated to cost.</summary>
    public double SecondsPerUnit {
        get { lock (m_gate) { return m_perUnit; } }
    }
    /// <summary>Gets the GPU time, in seconds, a job is estimated to cost whatever its units: zero for a rate that rises at
    /// once.</summary>
    public double SecondsPerJob {
        get { lock (m_gate) { return m_fixed; } }
    }
    /// <summary>Returns the units one of a feature other than the last costs: what a job's units count it at beside the
    /// last feature's own, at most the feature's value in the constructor's <c>mostExchange</c>.</summary>
    /// <param name="feature">The feature, from zero to one less than the last.</param>
    /// <returns>The units.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="feature"/> is not a feature before the last.</exception>
    public double Exchange(int feature) {
        lock (m_gate) { return m_exchange[feature]; }
    }

    /// <summary>Returns the GPU time, in seconds, a job of <paramref name="units"/> units is estimated to take: zero for a
    /// job of none.</summary>
    /// <param name="units">The job's units.</param>
    /// <returns>The estimate, in seconds.</returns>
    public double SecondsOf(long units) {
        if (units <= 0L) { return 0.0; }
        lock (m_gate) { return (m_fixed + (units * m_perUnit)); }
    }
    /// <summary>Returns the most units a job may hold whose estimate fits <paramref name="seconds"/>: at least
    /// <see cref="LeastUnits"/>, so a unit costlier than the whole span still runs alone, and at most
    /// <paramref name="most"/>, which an unbounded span (<see cref="double.PositiveInfinity"/>, a held frame's own work)
    /// gives.</summary>
    /// <param name="seconds">The GPU time, in seconds, the job is to fit.</param>
    /// <param name="most">The most units a job holds whatever its estimate, at least one.</param>
    /// <returns>The units.</returns>
    public long UnitsWithin(double seconds, long most) {
        var bound = Math.Max(val1: 1L, val2: most);
        double units;
        long least;

        lock (m_gate) {
            // A mean-following rate sizes by the costliest part a unit it measured lately (m_peakPerUnit), and charges
            // the mean (SecondsOf): its jobs mix units of many costs, and one sized for the mean that holds costly units
            // (a probe's rays into a forest rather than the open sky) runs many times its share on the queue every frame
            // waits behind, where relights priced at 1.2 ms ran 75 ms on the RTX 2060.
            units = ((seconds - m_fixed) / Math.Max(val1: m_perUnit, val2: m_peakPerUnit));
            least = LeastUnitsLocked(bound: bound, span: seconds);
        }
        return ((units >= bound) ? bound : Math.Max(val1: least, val2: (double.IsNaN(d: units) ? 1L : (long)units)));
    }
    /// <summary>Returns the fewest units a job is sized to (<see cref="UnitsWithin"/>), at most <paramref name="most"/>:
    /// one, except for a mean-following rate whose fit does not know the part a unit. That is a rate whose measurements
    /// cannot tell a job's fixed part from its units (all of one size, say), or one whose fit prices the unit under the
    /// floor of half the measured time a unit, so the floor prices it. Its next job holds at least twice the units of the
    /// latest one measured, so the measurements reach the sizes that show the part a unit. Without that floor such a rate
    /// keeps its jobs as small as the ones it measured: a job whose fixed part fills the span (a bake window's dispatch,
    /// mask and copy under a millisecond's allowance) prices one more unit at about that whole part, sizes the next job at
    /// a unit or two, and measures the same again. A caller that sizes its jobs to a span names it: once the latest job
    /// measured the whole span it grows no further.</summary>
    /// <param name="most">The most units a job holds, at least one.</param>
    /// <param name="span">The GPU time, in seconds, the caller's jobs are sized to; unbounded by default.</param>
    /// <returns>The units.</returns>
    public long LeastUnits(long most, double span = double.PositiveInfinity) {
        lock (m_gate) { return LeastUnitsLocked(bound: Math.Max(val1: 1L, val2: most), span: span); }
    }
    // LeastUnits, under the gate. A rate grows its jobs only while a larger job measured less than a larger share of time:
    // a fixed part the measurements cannot yet tell from the units (all of one size, or jobs whose cost does not follow
    // their units). Once the latest job held more units than the one before it and its time grew by at least
    // ProportionalShare of their ratio, its units carry its cost, so jobs go back to what fits the span: grown without that
    // test, an exploring probe relight on the RTX 2060 doubled every job past the allowance to 8192 origins priced at
    // 44 ms. Nor does a job grow once the latest outran the span and took OutranGrowth of the smaller one's time or more:
    // its units cost time, which more of them add to a job already past the span. A relight's rays cost what their scene
    // does, so the proportional test may never pass, and on the RTX 2060 jobs doubled to 8192 origins that ran 60 to
    // 170 ms; a job whose fixed part fills the span takes about the same time at any size and keeps growing.
    // The size outran is remembered (m_outranUnits) while the fit explores, so a smaller job answering later does not
    // double back up to it.
    private long LeastUnitsLocked(long bound, double span) {
        if ((m_fit is null) || !m_exploring || (m_lastUnits <= 0L)) { return 1L; }
        if ((m_previousUnits > 0L) && (m_lastUnits > m_previousUnits) && (m_previousSeconds > 0.0)) {
            var grew = (m_lastSeconds / m_previousSeconds);

            if (grew >= (ProportionalShare * ((double)m_lastUnits / m_previousUnits))) { return 1L; }
            if ((m_lastSeconds > span) && (grew >= OutranGrowth)) {
                m_outranUnits = ((m_outranUnits == 0L) ? m_lastUnits : Math.Min(val1: m_outranUnits, val2: m_lastUnits));
                return 1L;
            }
        }

        var doubled = Math.Min(val1: bound, val2: ((m_lastUnits > (long.MaxValue / 2L)) ? long.MaxValue : (2L * m_lastUnits)));

        return (((m_outranUnits != 0L) && (doubled >= m_outranUnits)) ? 1L : doubled);
    }
    // The fewest units a job held that outran its span and took OutranGrowth of the smaller job's time while the fit
    // explored, zero for none; cleared once the fit stops exploring (Read).
    private long m_outranUnits;
    // The share of a larger job's unit ratio its time must grow by to show that its units carry its cost (LeastUnitsLocked).
    private const double ProportionalShare = 0.75;
    // The growth of a larger job's time over the smaller one's that, past the span, shows its units cost time (LeastUnitsLocked).
    private const double OutranGrowth = 1.25;
    /// <summary>Folds a completed job's measured GPU time into a rate of one feature, its units.</summary>
    /// <param name="units">The job's units; a job of none measures nothing.</param>
    /// <param name="seconds">The job's measured GPU time, in seconds.</param>
    /// <exception cref="InvalidOperationException">The rate fits several features.</exception>
    public void Observe(long units, double seconds) {
        if (m_exchange.Length != 0) { throw new InvalidOperationException(message: "A rate of several features is measured by its features."); }
        Observe(features: [units], seconds: seconds, units: units);
    }
    /// <summary>Folds a completed job's measured GPU time into the rate.</summary>
    /// <param name="features">What the job held, one value a feature the rate was made with; one for a rate of one
    /// feature, which is its units.</param>
    /// <param name="units">The job's units as it was sized (<see cref="UnitsWithin"/>); a job of none measures nothing.</param>
    /// <param name="seconds">The job's measured GPU time, in seconds.</param>
    /// <exception cref="ArgumentException"><paramref name="features"/> does not hold one value a feature.</exception>
    public void Observe(ReadOnlySpan<double> features, long units, double seconds) {
        if (features.Length != (m_exchange.Length + 1)) { throw new ArgumentException(message: $"A job of this rate holds {m_exchange.Length + 1} features, not {features.Length}.", paramName: nameof(features)); }
        if ((units <= 0) || !(seconds > 0.0) || !double.IsFinite(d: seconds)) { return; }
        lock (m_gate) {
            var earlier = m_measured;

            m_measured = true;
            if (m_fit is null) {
                var measured = (seconds / units);
                var share = ((measured >= m_perUnit) ? m_rise : Fall);

                m_perUnit = (earlier ? (m_perUnit + ((measured - m_perUnit) * share)) : measured);
                return;
            }

            Span<double> row = stackalloc double[features.Length + 1];

            row[0] = 1.0;
            features.CopyTo(destination: row[1..]);
            m_fit.Add(features: row, weight: (1.0 / (seconds * seconds)), y: seconds);
            m_sumSeconds = ((m_sumSeconds * m_fit.Keep) + seconds);
            m_sumUnits = ((m_sumUnits * m_fit.Keep) + units);
            m_sumWeight = ((m_sumWeight * m_fit.Keep) + 1.0);
            m_previousUnits = m_lastUnits;
            m_previousSeconds = m_lastSeconds;
            m_lastUnits = units;
            m_lastSeconds = seconds;
            Read();
            // The part a unit this job measured past the fit's fixed part: the peak rises to it at once and otherwise
            // falls toward the mean by Fall of the gap a measurement. A rate of several features counts the job's units
            // from its features at the exchange the fit now holds, not the one its submission was sized at, which this
            // measurement may have moved. A fixed part the fit under-prices reads as a costly unit, and sizing by it
            // shrinks jobs whose time stays the fixed part's; the peak stays within MostPeakRatio of the mean, which bounds
            // that shrinking. A fit that explores (its jobs' costs do not follow their units, as a relight's rays into a
            // forest and into open sky do not) keeps its peak all the same: those are the jobs the mean prices short.
            var current = features[^1];

            for (var feature = 0; (feature < m_exchange.Length); feature++) { current += (features[feature] * m_exchange[feature]); }

            var measuredPerUnit = ((current > 0.0) ? (Math.Max(val1: 0.0, val2: (seconds - m_fixed)) / current) : 0.0);

            m_peakPerUnit = Math.Min(val1: (MostPeakRatio * m_perUnit), val2: Math.Max(val1: measuredPerUnit, val2: (m_peakPerUnit + ((m_perUnit - m_peakPerUnit) * Fall))));
        }
    }
    // The most a mean-following rate's peak part a unit may stand above its mean (m_peakPerUnit).
    private const double MostPeakRatio = 16.0;
    /// <summary>Returns a mean-following rate's measurements (<see cref="RobustDecayedRegression.WriteTo"/>), so a later
    /// run of the same kind starts from them (<see cref="TryWarm"/>).</summary>
    /// <returns>The measurements' bytes: none for a rate that rises at once or has measured nothing.</returns>
    public byte[] Persist() {
        lock (m_gate) {
            if ((m_fit is null) || (m_fit.Count == 0)) { return []; }

            var bytes = new byte[m_fit.PersistedBytes];

            _ = m_fit.WriteTo(destination: bytes);
            return bytes;
        }
    }
    /// <summary>Starts a mean-following rate from measurements an earlier run wrote (<see cref="Persist"/>), as if it had
    /// measured them, ahead of any it measures itself; bytes that are not such measurements change nothing, and the rate
    /// starts from its prior.</summary>
    /// <param name="source">The bytes.</param>
    /// <returns><see langword="true"/> when the measurements were read.</returns>
    public bool TryWarm(ReadOnlySpan<byte> source) {
        lock (m_gate) {
            if ((m_fit is null) || (m_fit.Count != 0) || !m_fit.TryReadFrom(source: source) || (m_fit.Count == 0)) { return false; }
            m_measured = true;
            Read();
            return true;
        }
    }
    /// <summary>Describes a mean-following rate's fit: its seconds a job and a unit, each other feature's exchange, the
    /// measurements it holds and whether it tells its features apart.</summary>
    /// <returns>One line of comma-separated fields.</returns>
    public string Describe() {
        lock (m_gate) {
            var exchange = string.Join(separator: '/', values: m_exchange.Select(selector: static value => value.ToString(format: "G4", provider: System.Globalization.CultureInfo.InvariantCulture)));

            return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"job:{(m_fixed * 1e3):0.0000}ms,unit:{m_perUnit:G4}s,peak:{m_peakPerUnit:G4}s,exchange:{((exchange.Length == 0) ? "none" : exchange)},held:{(m_fit?.Count ?? 0)},pivot:{(m_fit?.PivotRatio ?? 0.0):G3},{(m_exploring ? "exploring" : "trusted")}");
        }
    }

    // Reads a mean-following rate's fixed part, part a unit and exchanges from its fit. Under the gate.
    private void Read() {
        var fit = m_fit!;
        var coefficients = fit.Coefficients;
        var unit = coefficients[^1];
        var perUnit = unit;

        for (var feature = 1; (feature < (coefficients.Length - 1)); feature++) { perUnit = Math.Max(val1: perUnit, val2: (coefficients[feature] / m_mostExchange[feature - 1])); }

        // Half the measured time a unit over every measurement is the floor of the part a unit while the fit leaves it
        // unknown; the floor prices the unit where it is higher, and the next job is sized larger (LeastUnits).
        var floor = ((m_sumUnits > 0.0) ? (0.5 * (m_sumSeconds / m_sumUnits)) : 0.0);

        m_exploring = (m_measured && (!fit.Trusted || (unit < floor)));
        if (!m_exploring) { m_outranUnits = 0L; }
        m_fixed = coefficients[0];
        // A flat or underdetermined fit still needs a sizing floor. Once the samples identify
        // a positive slope the robust estimate must survive a slow outlier in the raw mean.
        // Exploration and peak-based batch sizing remain conservative independently of price.
        if ((!fit.Trusted || !(unit > 0.0)) && (floor > perUnit)) {
            perUnit = floor;
            m_fixed = Math.Max(val1: 0.0, val2: ((m_sumSeconds - (perUnit * m_sumUnits)) / m_sumWeight));
        }
        // A fit with no unit priced at all keeps the prior's, so a job is never sized without bound.
        m_perUnit = ((perUnit > 0.0) ? perUnit : fit.Prior[^1]);
        for (var feature = 0; (feature < m_exchange.Length); feature++) { m_exchange[feature] = (coefficients[feature + 1] / m_perUnit); }
    }
}
