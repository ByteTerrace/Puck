namespace Puck.State;

/// <summary>A proposed change to the cells some rows of an arena reserve, judged before any storage moves: by the
/// arena's own ceilings, then by its host (<see cref="StateArena.GrowthAdmission"/>).</summary>
/// <remarks>A reservation is planned against the arena's layout as it stands and applies only to it, immediately
/// after it is admitted.</remarks>
public sealed class ArenaReservation {
    private readonly ArenaPlacementStep[] m_steps;
    private readonly long[] m_stepWork;

    internal ArenaReservation(ArenaLayout layout, ArenaPlacementStep[] steps, long[] stepWork, long bytes, long work, ArenaLayout? replacement = null) {
        Layout = layout;
        m_steps = steps;
        m_stepWork = stepWork;
        Bytes = bytes;
        Work = work;
        Replacement = replacement;
    }

    /// <summary>Gets the layout the reservation changes.</summary>
    public ArenaLayout Layout { get; }
    /// <summary>Gets the bytes the arena's layout measures once the reservation applies (<see cref="ArenaLayout.Bytes"/>).</summary>
    public long Bytes { get; }
    /// <summary>Gets the deterministic work applying the reservation costs, in growth units
    /// (<see cref="StateArena.ReservationWorkCharged"/>): what the changed rows copy, clear and remap, and their share
    /// of growing the arena's backing storage. A rewind of it costs about as much again.</summary>
    public long Work { get; }
    internal ReadOnlySpan<ArenaPlacementStep> Steps => m_steps;
    // The work each step was admitted at, which applying it charges.
    internal ReadOnlySpan<long> StepWork => m_stepWork;
    // A whole layout that replaces the arena's (a checkpoint restore), rather than steps over the one it holds.
    internal ArenaLayout? Replacement { get; }

    /// <summary>Returns the cells a row reserves once the reservation applies.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <returns>The capacity.</returns>
    /// <exception cref="IndexOutOfRangeException"><paramref name="rowOrdinal"/> addresses no row.</exception>
    public int CellCapacity(int rowOrdinal) {
        if (Replacement is { } whole) { return whole[rowOrdinal].CellCapacity; }
        foreach (var step in m_steps) {
            if (step.Row == rowOrdinal) { return step.To.CellCapacity; }
        }
        return Layout[rowOrdinal].CellCapacity;
    }
}
