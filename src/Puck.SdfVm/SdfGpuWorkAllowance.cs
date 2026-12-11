namespace Puck.SdfVm;

/// <summary>
/// What one job of background GPU work may take (<see cref="ISdfGpuWorkClient.TryTake"/>): the GPU time left before the
/// frame's deadline, and whether the job must fit it. The queue runs every job submitted before a frame whole before that
/// frame, so the jobs queued ahead of one frame together fit one frame allowance
/// (<see cref="SdfGpuWorkBudget.FrameAllowanceSeconds"/>): <see cref="Seconds"/> is that allowance less the priced length
/// of the jobs already queued.
/// <para>Invariant: while the job must fit (<see cref="Queued"/>) a client hands over no job priced past
/// <see cref="Seconds"/>. A client prices its job through <see cref="UnitsWithin"/> or <see cref="Admits"/> before it takes
/// anything, since a job once taken cannot always be handed back unchanged (a probe query handed back is cancelled). An
/// ordinary job must fit however little is queued; a unit costlier than the whole allowance waits for the share to pay
/// for it (<see cref="SdfGpuWorkBudget.Hold"/>), and then runs alone, unbounded. The service counts a job that breaks the
/// invariant (<see cref="SdfGpuWork.Describe"/>'s <c>over-deadline</c>).</para>
/// </summary>
/// <param name="Seconds">The GPU time, in seconds, the job is to fit: what is left of the frame allowance after the jobs
/// already queued, or <see cref="double.PositiveInfinity"/> for a held frame's own work, which queues no frame behind
/// it.</param>
/// <param name="Queued">Whether the job must fit <see cref="Seconds"/>, so a job past it must wait rather than run: true
/// but for a held frame's own work, a holder's job the share has paid for, and an owed holder's job the owed credit has
/// paid for with nothing in flight (<see cref="SdfGpuWorkBudget.OwedAllowance"/>).</param>
/// <param name="Exact">Whether a client takes only once none of its own producers has work queued, running or unanswered,
/// so that what a take holds never depends on when its answers happened to arrive: a measurement option of a held frame's
/// drive (<see cref="SdfGpuWork.ExactDrive"/>), costing wall time.</param>
public readonly record struct SdfGpuWorkAllowance(double Seconds, bool Queued, bool Exact = false) {
    /// <summary>Gets the allowance of a held frame's own work: no bound, since no frame is queued behind it.</summary>
    public static SdfGpuWorkAllowance Unbounded => new(Queued: false, Seconds: double.PositiveInfinity);
    /// <summary>Gets the allowance of a held frame's own work taken exactly (<see cref="Exact"/>).</summary>
    public static SdfGpuWorkAllowance UnboundedExact => new(Queued: false, Seconds: double.PositiveInfinity, Exact: true);

    /// <summary>Returns whether a job priced at <paramref name="seconds"/> may be taken: always with nothing queued, and
    /// otherwise when it fits <see cref="Seconds"/>.</summary>
    /// <param name="seconds">The job's priced GPU time, in seconds.</param>
    /// <returns><see langword="true"/> when the job may be taken.</returns>
    public bool Admits(double seconds) => (!Queued || (seconds <= Seconds));
    /// <summary>Returns the most units of a kind a job may hold within the allowance at the kind's measured rate
    /// (<see cref="SdfGpuWorkRate.UnitsWithin"/>): at least the rate's least job (<see cref="SdfGpuWorkRate.LeastUnits"/>)
    /// with nothing queued, and none while work is queued and that job does not fit, in which case the client takes no
    /// job.</summary>
    /// <param name="rate">The kind's rate.</param>
    /// <param name="most">The most units a job holds whatever its price, at least one.</param>
    /// <returns>The units, zero when no job of the kind may be taken.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="rate"/> is <see langword="null"/>.</exception>
    public long UnitsWithin(SdfGpuWorkRate rate, long most) {
        ArgumentNullException.ThrowIfNull(argument: rate);

        return (Admits(seconds: rate.SecondsOf(units: rate.LeastUnits(most: most, span: Seconds))) ? rate.UnitsWithin(most: most, seconds: Seconds) : 0L);
    }
}
