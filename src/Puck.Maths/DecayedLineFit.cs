namespace Puck.Maths;

/// <summary>
/// A least-squares line <c>y = intercept + slope * x</c> over a stream of samples, each older sample weighed down by a
/// constant share per later one (<see cref="Keep"/>): the newest sample weighs one, the one before it
/// <see cref="Keep"/>, the one before that its square. It holds five running sums, so adding a sample and reading the
/// line are constant time and allocate nothing. A cost that is a fixed part plus a part a unit (a GPU job's
/// dispatches beside its rays) is its intended use: the line separates the two where one ratio of sums charges the
/// fixed part to the units. Floating-point arithmetic, for measurements; not for simulation state.
/// </summary>
public struct DecayedLineFit {
    /// <summary>The least spread of the samples' x, as a share of their weighted mean, at which <see cref="TryLine"/> fits
    /// a slope: a thousandth. Samples closer together than that cannot tell the slope from noise.</summary>
    public const double LeastRelativeSpread = 1e-3;

    private double m_weight;
    private double m_x;
    private double m_y;
    private double m_xx;
    private double m_xy;

    /// <summary>Initializes a new instance of the <see cref="DecayedLineFit"/> struct with no samples.</summary>
    /// <param name="keep">The share of its weight each sample keeps per later sample, above zero and at most one; one
    /// weighs every sample alike.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="keep"/> is not above zero and at most one, or is not a
    /// number.</exception>
    public DecayedLineFit(double keep) {
        if (!((keep > 0.0) && (keep <= 1.0))) { throw new ArgumentOutOfRangeException(paramName: nameof(keep), actualValue: keep, message: "A fit's samples keep a share of their weight above zero and at most one."); }
        Keep = keep;
    }

    /// <summary>Gets the share of its weight each sample keeps per later sample.</summary>
    public readonly double Keep { get; }
    /// <summary>Gets the samples' total weight: zero before the first.</summary>
    public readonly double Weight => m_weight;
    /// <summary>Gets the samples' weighted sum of x.</summary>
    public readonly double SumX => m_x;
    /// <summary>Gets the samples' weighted sum of y.</summary>
    public readonly double SumY => m_y;

    /// <summary>Adds a sample at weight one, weighing every earlier sample down by <see cref="Keep"/>.</summary>
    /// <param name="x">The sample's x; finite.</param>
    /// <param name="y">The sample's y; finite.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="x"/> or <paramref name="y"/> is not finite, or the
    /// fit was made by <see langword="default"/> rather than its constructor.</exception>
    public void Add(double x, double y) {
        if (!(Keep > 0.0)) { throw new ArgumentOutOfRangeException(paramName: nameof(Keep), message: "A default fit has no decay; make it with its constructor."); }
        if (!double.IsFinite(d: x)) { throw new ArgumentOutOfRangeException(paramName: nameof(x), actualValue: x, message: "A sample is finite."); }
        if (!double.IsFinite(d: y)) { throw new ArgumentOutOfRangeException(paramName: nameof(y), actualValue: y, message: "A sample is finite."); }
        m_weight = ((m_weight * Keep) + 1.0);
        m_x = ((m_x * Keep) + x);
        m_y = ((m_y * Keep) + y);
        m_xx = ((m_xx * Keep) + (x * x));
        m_xy = ((m_xy * Keep) + (x * y));
    }
    /// <summary>Returns the weighted least-squares line through the samples, when their x spread past
    /// <see cref="LeastRelativeSpread"/> of their weighted mean.</summary>
    /// <param name="intercept">The line's y at x of zero; zero when no line is fitted.</param>
    /// <param name="slope">The line's slope; zero when no line is fitted.</param>
    /// <returns><see langword="true"/> when a line is fitted; <see langword="false"/> with no samples or samples too
    /// close together in x.</returns>
    public readonly bool TryLine(out double intercept, out double slope) {
        intercept = 0.0;
        slope = 0.0;
        if (!(m_weight > 0.0)) { return false; }

        var meanX = (m_x / m_weight);
        var meanY = (m_y / m_weight);
        var variance = ((m_xx / m_weight) - (meanX * meanX));
        var least = (LeastRelativeSpread * meanX);

        if (!(variance > (least * least)) || !(variance > 0.0)) { return false; }
        slope = (((m_xy / m_weight) - (meanX * meanY)) / variance);
        intercept = (meanY - (slope * meanX));
        return true;
    }
}
