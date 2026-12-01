using Puck.Maths;

namespace Puck.Abstractions.Waiting;

/// <summary>
/// The time one kind of unit of a serviced wait's work lately took (<see cref="HostWaits.Serve"/>): the least a service
/// needs to be handed to run a unit of that kind. A service that cannot split a unit declines it when the time it was
/// handed is shorter, so no unit runs past the deadline of the wait that runs it. The estimate is the longest of the last
/// <see cref="Window"/> units, so a rare long unit keeps gating its kind for as long as it stays in the window, and a kind
/// with no history yet is held to a prior. Read and written on the serving thread alone.
/// </summary>
/// <param name="prior">The estimate before any unit of the kind has run.</param>
public sealed class WaitServiceUnit(TimeSpan prior = default) {
    /// <summary>The units the estimate looks back over.</summary>
    public const int Window = 256;

    // Each unit's time in ticks.
    private readonly SlidingAggregate<MaxMonoid<long>, long, long> m_recent = new(capacity: Window);

    /// <summary>Gets the estimate: the longest recent unit, or the prior before any unit has run.</summary>
    public TimeSpan Estimate => ((m_recent.Count == 0) ? prior : TimeSpan.FromTicks(value: m_recent.Aggregate));

    /// <summary>Returns whether the time left holds one unit.</summary>
    /// <param name="remaining">The time left before the deadline the service was handed.</param>
    /// <returns><see langword="true"/> when <paramref name="remaining"/> is at least the estimate.</returns>
    public bool Fits(TimeSpan remaining) => (remaining >= Estimate);
    /// <summary>Folds in how long a unit took.</summary>
    /// <param name="took">The unit's time on the serving thread.</param>
    public void Note(TimeSpan took) => m_recent.Push(value: took.Ticks);
}
