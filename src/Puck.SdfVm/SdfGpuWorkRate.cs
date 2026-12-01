using Puck.Maths;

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
/// plus a part a unit, by least squares over its measurements (<see cref="DecayedLineFit"/>), each older one weighed down
/// by <see cref="Fall"/>. A job's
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
    // A mean-following rate's line through its measurements, seconds over units.
    private DecayedLineFit m_fit = new(keep: (1.0 - Fall));
    // The units of the latest measurement a mean-following rate fit, and whether its fit then left the part a unit
    // unknown: its measurements did not spread enough in units to tell it from a job's fixed part (DecayedLineFit.TryLine),
    // or the line's slope fell under the floor the part a unit is held to, so the floor, not a measurement, priced it.
    private long m_lastUnits;
    private bool m_exploring;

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
        get { lock (m_gate) { return (m_fit.Weight > 0.0) || m_measured; } }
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
            units = ((seconds - m_fixed) / m_perUnit);
            least = LeastUnitsLocked(bound: bound);
        }
        return ((units >= bound) ? bound : Math.Max(val1: least, val2: (double.IsNaN(d: units) ? 1L : (long)units)));
    }
    /// <summary>Returns the fewest units a job is sized to (<see cref="UnitsWithin"/>), at most <paramref name="most"/>:
    /// one, except for a mean-following rate whose fit does not know the part a unit. That is a rate whose measurements are
    /// all of one size, which cannot tell a job's fixed part from its part a unit and so charges the whole time to the
    /// units, or one whose line's slope falls under the floor of half the measured time a unit, so the floor prices the
    /// unit. Its next job holds at least twice the units of the latest one measured, so the measurements reach the sizes
    /// that show the part a unit. Without that floor such a rate keeps its jobs as small as the ones it measured: a job
    /// whose fixed part fills the span (a bake window's dispatch, mask and copy under a millisecond's allowance) prices
    /// one more unit at about that whole part, sizes the next job at a unit or two, and measures the same again.</summary>
    /// <param name="most">The most units a job holds, at least one.</param>
    /// <returns>The units.</returns>
    public long LeastUnits(long most) {
        lock (m_gate) { return LeastUnitsLocked(bound: Math.Max(val1: 1L, val2: most)); }
    }
    // LeastUnits, under the gate.
    private long LeastUnitsLocked(long bound) {
        if ((m_rise >= 1.0) || !m_exploring || (m_lastUnits <= 0L)) { return 1L; }
        return Math.Min(val1: bound, val2: ((m_lastUnits > (long.MaxValue / 2L)) ? long.MaxValue : (2L * m_lastUnits)));
    }
    /// <summary>Folds a completed job's measured GPU time into the rate.</summary>
    /// <param name="units">The job's units; a job of none measures nothing.</param>
    /// <param name="seconds">The job's measured GPU time, in seconds.</param>
    /// <param name="estimate">The submitted estimate, or infinity to keep the normal decay. A job that took more
    /// than twice both its submitted and current estimates restarts the fit at that reading.</param>
    public void Observe(long units, double seconds, double estimate = double.PositiveInfinity) {
        if ((units <= 0) || !(seconds > 0.0) || !double.IsFinite(d: seconds)) { return; }
        lock (m_gate) {
            if (m_rise < 1.0) {
                if (seconds > 2.0 * Math.Max(estimate, m_fixed + units * m_perUnit)) {
                    m_fit = new(keep: m_fit.Keep);
                }
                Fit(units: units, seconds: seconds);
                return;
            }

            var measured = (seconds / units);
            var share = ((measured >= m_perUnit) ? m_rise : Fall);

            m_perUnit = (m_measured ? (m_perUnit + ((measured - m_perUnit) * share)) : measured);
            m_measured = true;
        }
    }
    // Folds a measurement into a mean-following rate's line and reads its fixed and per-unit parts again. Under the gate.
    private void Fit(long units, double seconds) {
        m_fit.Add(x: units, y: seconds);

        var ratio = (m_fit.SumY / m_fit.SumX);
        // Jobs of nearly one size cannot tell a job's part from its units': the whole time goes to the units.
        var line = m_fit.TryLine(intercept: out _, slope: out var slope);
        var perUnit = (line ? slope : ratio);
        // Half the measured time a unit over every measurement is the floor of the part a unit.
        var floor = (0.5 * ratio);

        // Where no measurement priced the unit, the next job is sized larger (LeastUnits).
        m_exploring = (!line || (slope < floor));
        m_lastUnits = units;
        m_perUnit = Math.Max(val1: perUnit, val2: floor);
        m_fixed = Math.Max(val1: 0.0, val2: ((m_fit.SumY - (m_perUnit * m_fit.SumX)) / m_fit.Weight));
    }
}
