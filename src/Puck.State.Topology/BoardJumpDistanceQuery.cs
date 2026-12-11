namespace Puck.State;

/// <summary>A non-capturing hop follows the same direction twice, over one occupied cell onto an empty
/// cell. Chains may change direction. The mover's source is vacated throughout the chain.</summary>
public sealed class BoardJumpDistanceQuery : BoardQuery {
    /// <param name="topology">The board's direction slots and adjacency.</param>
    /// <param name="target">The destination ordinal, unless resolved live.</param>
    /// <param name="targetIsLive">Whether the caller supplies the destination at evaluation time.</param>
    public BoardJumpDistanceQuery(CompiledTopology topology, int target, bool targetIsLive = false)
        : base(BoardQueryKind.JumpDistance, topology) {
        Target = target;
        TargetIsLive = targetIsLive;
    }

    /// <summary>Gets the literal destination ordinal.</summary>
    public int Target { get; }
    /// <summary>Gets whether the destination is read from live state.</summary>
    public bool TargetIsLive { get; }
    /// <inheritdoc/>
    public override long Visits => (((long)Topology.CellCount) * ((2 * Topology.DirectionCount) + 1));

    /// <summary>Returns the shortest chain length, zero for the source itself, or -1 for an invalid or
    /// unreachable destination. Each cell enters the queue once: O(cells × directions), including cycles.</summary>
    /// <param name="values">One occupancy value per topology cell.</param>
    /// <param name="empty">The board's unoccupied value.</param>
    /// <param name="source">The moving token's initial cell.</param>
    /// <param name="target">The resolved destination cell.</param>
    /// <param name="scratch">The working storage the search borrows its distances and queue from.</param>
    public long Evaluate(ReadOnlySpan<long> values, long empty, int source, int target, ArenaScratch scratch) {
        var count = Topology.CellCount;

        if ((((uint)source) >= count) || (((uint)target) >= count)) {
            return -1;
        }
        if (source == target) {
            return 0;
        }
        if (values[target] != empty) {
            return -1;
        }
        using var distanceLease = scratch.Rent<int>(length: count);

        return Hops(distances: distanceLease.Span[..count], empty: empty, scratch: scratch, source: source, stopAt: target, topology: Topology, values: values);
    }
    /// <summary>Fills every cell's fewest hops from a source: 0 at the source, the chain length at each cell a chain of
    /// hops reaches, and -1 elsewhere. The search the query answers one destination from and the <c>boardHops</c>
    /// transform writes whole; each cell enters the queue once, O(cells × directions).</summary>
    /// <param name="topology">The board's direction slots and adjacency.</param>
    /// <param name="values">One occupancy value per topology cell.</param>
    /// <param name="empty">The board's unoccupied value.</param>
    /// <param name="source">The moving token's initial cell, counted as vacated throughout.</param>
    /// <param name="distances">One entry per topology cell, written whole.</param>
    /// <param name="scratch">The working storage the search borrows its queue from.</param>
    /// <param name="stopAt">A cell whose reaching ends the search early, or -1 to search every cell.</param>
    /// <returns>The hops to <paramref name="stopAt"/>, or -1 when it is not reached or none is named.</returns>
    /// <exception cref="ArgumentException"><paramref name="distances"/> or <paramref name="values"/> is shorter than the
    /// topology's cells, or <paramref name="source"/> names none of them.</exception>
    public static long Hops(CompiledTopology topology, ReadOnlySpan<long> values, long empty, int source, Span<int> distances, ArenaScratch scratch, int stopAt = -1) {
        ArgumentNullException.ThrowIfNull(argument: topology);
        ArgumentNullException.ThrowIfNull(argument: scratch);

        var count = topology.CellCount;

        if ((distances.Length < count) || (values.Length < count) || (((uint)source) >= count)) {
            throw new ArgumentException(message: "the spans must cover every cell and the source must name one.");
        }

        using var queueLease = scratch.Rent<int>(length: count);
        var queue = queueLease.Span;

        distances[..count].Fill(value: -1);
        distances[source] = 0;
        queue[0] = source;
        var tail = 1;

        for (var head = 0; (head < tail); head++) {
            var cell = queue[head];

            for (var direction = 0; (direction < topology.DirectionCount); direction++) {
                var middle = topology.Neighbour(cell: cell, direction: direction);

                if ((middle < 0) || (middle == source) || (values[middle] == empty)) {
                    continue;
                }
                var landing = topology.Neighbour(cell: middle, direction: direction);

                if ((landing < 0) || (distances[landing] >= 0) || (values[landing] != empty)) {
                    continue;
                }
                distances[landing] = (distances[cell] + 1);
                if (landing == stopAt) {
                    return distances[landing];
                }
                queue[tail++] = landing;
            }
        }
        return -1;
    }
}
