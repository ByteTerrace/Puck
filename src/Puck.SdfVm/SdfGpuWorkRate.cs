namespace Puck.SdfVm;

/// <summary>
/// The measured GPU time a kind of background job costs for its units (rays, probes, field evaluations), learned from
/// the timestamps of the kind's completed jobs (<see cref="SdfGpuWorkReadback.GpuSeconds"/>): what a client of the
/// background GPU work (<see cref="SdfGpuWork"/>) charges a job before its timestamps measure it, and how many units it
/// puts in one job so that the job fits one frame's allowance (<see cref="SdfGpuWorkBudget.FrameAllowanceSeconds"/>).
/// <para>A rate that rises at once (the default <c>rise</c>) is one figure a unit: it falls toward a lower measurement by
/// <see cref="Fall"/> of the gap a measurement and rises to a higher one at once, so a kind whose units vary in cost (a
/// probe ray toward one sun or toward eighty lamps) is sized for its costly jobs until cheaper ones have run for a
/// while.</para>
/// <para>A rate that follows the mean (<c>rise</c> below one: a kind whose jobs each mix units of many costs, a bake
/// batch of several groups' lattices, a relight of probes near and far from lamps) fits a job's time as a fixed part a job
/// plus a part a unit, by least squares over its measurements, each older one weighed down by <see cref="Fall"/>. A job's
/// fixed part (its dispatches, barriers and copies) is otherwise charged to its units: a kind whose jobs range from a few
/// units to millions then prices its large jobs at many times their measured time, and the budget holds them for room
/// they never use. The part a unit is never taken below half the measured time a unit over all the measurements
/// (their sums' ratio), so jobs that happen to measure alike whatever their size are not cut without bound.</para>
/// <para>Reads and measurements may come from different threads (a coordinator sizing a job, the recording thread
/// answering one); both take the rate's gate.</para>
/// </summary>
public sealed class SdfGpuWorkRate {
    /// <summary>The share of the gap to a lower measurement the rate falls by with each measurement, and the weight a
    /// mean-following rate's measurements lose with each later one.</summary>
    public const double Fall = 0.125;

    private readonly Lock m_gate = new();
    private readonly double m_rise;
    // The fit: seconds = m_fixed + (units * m_perUnit). A rate that rises at once keeps m_fixed at zero.
    private double m_fixed;
    private double m_perUnit;
    // A mean-following rate's decayed sums over its measurements: their weight, units, seconds, squared units and units
    // times seconds.
    private double m_weight;
    private double m_units;
    private double m_seconds;
    private double m_unitsSquared;
    private double m_unitSeconds;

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
    }

    /// <summary>Gets whether a completed job has been measured since the prior.</summary>
    public bool Measured {
        get { lock (m_gate) { return (m_weight > 0.0) || m_measured; } }
    }
    private bool m_measured;
    /// <summary>Gets the GPU time, in seconds, one more unit is estimated to cost.</summary>
    public double SecondsPerUnit {
        get { lock (m_gate) { return m_perUnit; } }
    }
    /// <summary>Gets the GPU time, in seconds, a job is estimated to cost whatever its units: zero for a rate that rises at
    /// once.</summary>
    public double SecondsPerJob {
        get { lock (m_gate) { return m_fixed; } }
    }

    /// <summary>Returns the GPU time, in seconds, a job of <paramref name="units"/> units is estimated to take: zero for a
    /// job of none.</summary>
    /// <param name="units">The job's units.</param>
    /// <returns>The estimate, in seconds.</returns>
    public double SecondsOf(long units) {
        if (units <= 0L) { return 0.0; }
        lock (m_gate) { return (m_fixed + (units * m_perUnit)); }
    }
    /// <summary>Returns the most units a job may hold whose estimate fits <paramref name="seconds"/>: at least one, so a
    /// unit costlier than the whole span still runs alone, and at most <paramref name="most"/>, which an unbounded span
    /// (<see cref="double.PositiveInfinity"/>, a held frame's own work) gives.</summary>
    /// <param name="seconds">The GPU time, in seconds, the job is to fit.</param>
    /// <param name="most">The most units a job holds whatever its estimate, at least one.</param>
    /// <returns>The units.</returns>
    public long UnitsWithin(double seconds, long most) {
        var bound = Math.Max(val1: 1L, val2: most);
        double units;

        lock (m_gate) { units = ((seconds - m_fixed) / m_perUnit); }
        return ((units >= bound) ? bound : Math.Max(val1: 1L, val2: (double.IsNaN(d: units) ? 1L : (long)units)));
    }
    /// <summary>Folds a completed job's measured GPU time into the rate.</summary>
    /// <param name="units">The job's units; a job of none measures nothing.</param>
    /// <param name="seconds">The job's measured GPU time, in seconds.</param>
    public void Observe(long units, double seconds) {
        if ((units <= 0) || !(seconds > 0.0) || !double.IsFinite(d: seconds)) { return; }
        lock (m_gate) {
            if (m_rise < 1.0) {
                Fit(units: units, seconds: seconds);
                return;
            }

            var measured = (seconds / units);
            var share = ((measured >= m_perUnit) ? m_rise : Fall);

            m_perUnit = (m_measured ? (m_perUnit + ((measured - m_perUnit) * share)) : measured);
            m_measured = true;
        }
    }
    // Folds a measurement into a mean-following rate's decayed sums and fits its fixed and per-unit parts again. Under the
    // gate.
    private void Fit(long units, double seconds) {
        const double Keep = (1.0 - Fall);
        var u = (double)units;

        m_weight = ((m_weight * Keep) + 1.0);
        m_units = ((m_units * Keep) + u);
        m_seconds = ((m_seconds * Keep) + seconds);
        m_unitsSquared = ((m_unitsSquared * Keep) + (u * u));
        m_unitSeconds = ((m_unitSeconds * Keep) + (u * seconds));

        var meanUnits = (m_units / m_weight);
        var meanSeconds = (m_seconds / m_weight);
        var variance = ((m_unitsSquared / m_weight) - (meanUnits * meanUnits));
        // Half the measured time a unit over every measurement, the floor of the part a unit.
        var least = (0.5 * (m_seconds / m_units));
        // Jobs of nearly one size cannot tell a job's part from its units': the whole time goes to the units.
        var perUnit = ((variance > (1e-6 * meanUnits * meanUnits)) ? (((m_unitSeconds / m_weight) - (meanUnits * meanSeconds)) / variance) : (2.0 * least));

        m_perUnit = Math.Max(val1: perUnit, val2: least);
        m_fixed = Math.Max(val1: 0.0, val2: (meanSeconds - (m_perUnit * meanUnits)));
    }
}
