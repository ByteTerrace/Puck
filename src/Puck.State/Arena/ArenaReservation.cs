namespace Puck.State;

/// <summary>A proposed change to the cells some rows of an arena reserve, judged before any storage moves: by the
/// arena's own ceilings, then by its host (<see cref="StateArena.GrowthAdmission"/>).</summary>
/// <remarks>A reservation is planned against the arena's layout as it stands and commits to it at most once,
/// immediately after it is admitted. It carries logical figures only (the rows it changes, their capacities and the
/// entries the arena records), never where any row's slots stand, so whatever judges it judges the arena's state and
/// not its storage history.</remarks>
public sealed class ArenaReservation {
    private readonly ArenaPlacementStep[] m_steps;
    private bool m_admitted;
    private bool m_committed;

    internal ArenaReservation(ArenaLayout layout, ArenaPlacementStep[] steps, long bytes, long price, ArenaLayout? replacement = null) {
        Layout = layout;
        m_steps = steps;
        Bytes = bytes;
        Price = price;
        Replacement = replacement;
    }

    /// <summary>Gets the layout the reservation changes.</summary>
    public ArenaLayout Layout { get; }
    /// <summary>Gets the bytes the arena's layout measures once the reservation applies (<see cref="ArenaLayout.Bytes"/>).</summary>
    public long Bytes { get; }
    /// <summary>Gets the growth units admission charges for the reservation
    /// (<see cref="StateArena.ReservationPriceCharged"/>): the dearest way the changed rows' cells and components can
    /// be copied, cleared and re-addressed wherever those rows happen to sit, and their share of growing the arena's
    /// backing storage. It is a function of the rows' declarations, their capacities before and after, and the entries
    /// the arena records, so the same state and input price every reservation alike, on a live arena and on its
    /// compact restored twin. A rewind of it costs about as much again.</summary>
    public long Price { get; }
    internal ReadOnlySpan<ArenaPlacementStep> Steps => m_steps;
    // A whole layout that replaces the arena's (a checkpoint restore), rather than steps over the one it holds.
    internal ArenaLayout? Replacement { get; }
    // Whether the reservation changes nothing: no step and no replacement, which needs no admission.
    internal bool IsEmpty => ((Replacement is null) && (m_steps.Length == 0));

    internal void Admit() => m_admitted = true;
    // The commit door's check (StateArena.CommitReservation): a reservation that changes something lands only once,
    // only after it was admitted, and only on the layout it was planned against.
    internal void Consume(ArenaLayout layout) {
        if (!ReferenceEquals(objA: layout, objB: Layout) || m_committed || (!m_admitted && !IsEmpty)) {
            throw new InvalidOperationException(message: "A reservation commits once, after its admission, to the layout it was planned against.");
        }
        m_committed = true;
    }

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
