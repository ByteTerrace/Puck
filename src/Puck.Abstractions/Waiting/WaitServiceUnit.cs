namespace Puck.Abstractions.Waiting;

/// <summary>
/// The time one unit of a serviced wait's work lately took (<see cref="HostWaits.Serve"/>): the least a service needs to
/// be handed. A service that cannot split a unit declines it when the time it was handed is shorter, so no unit runs past
/// the deadline of the wait that runs it. The estimate is the longest recent unit, decaying by a sixteenth each time a
/// unit takes less, so one slow unit is not held against the service for long. Read and written on the serving thread
/// alone.
/// </summary>
public sealed class WaitServiceUnit {
    private TimeSpan m_unit;

    /// <summary>Gets the estimate; zero before any unit is noted, so a service's first unit always runs.</summary>
    public TimeSpan Estimate => m_unit;

    /// <summary>Returns whether the time left holds one unit.</summary>
    /// <param name="remaining">The time left before the deadline the service was handed.</param>
    /// <returns><see langword="true"/> when <paramref name="remaining"/> is at least the estimate.</returns>
    public bool Fits(TimeSpan remaining) => (remaining >= m_unit);
    /// <summary>Folds in how long a unit took.</summary>
    /// <param name="took">The unit's time on the serving thread.</param>
    public void Note(TimeSpan took) => m_unit = ((took > m_unit) ? took : (m_unit - (m_unit / 16)));
}
