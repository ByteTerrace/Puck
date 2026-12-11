using System.Buffers;
using Puck.Abstractions.Collections;
using Puck.Maths;

namespace Puck.State;

/// <summary>The most work one <see cref="BoardQueries.Distances"/> does, from <see cref="BoardQueries.DistancesWork"/>.</summary>
/// <param name="Leased">The scratch elements its frontier leases.</param>
/// <param name="Operations">The register operations it performs over its scratch, the costs and the field.</param>
public readonly record struct DistanceSearchWork(long Leased, long Operations);
/// <summary>Deterministic discrete queries over immutable topology and caller-owned value spans.</summary>
public static class BoardQueries {
    private static readonly MultisetFingerprint EmptyBoardFingerprint = MultisetFingerprint.Empty(
        seed: 0x5075636B427264UL,
        stream: 2UL
    );

    // The least fingerprint of the board's values over every element: the same number for every board in one symmetry
    // orbit, so a ring of fingerprints answers repetition up to symmetry. Element 0 is the identity, so this is never
    // more than the board's own fingerprint.
    private static long CanonicalFingerprint(CompiledTopology topology, ReadOnlySpan<long> values) {
        var count = topology.CellCount;
        var least = ulong.MaxValue;
        ulong[]? rented = null;
        var pairs = ((count <= 256)
            ? stackalloc ulong[count]
            : (rented = ArrayPool<ulong>.Shared.Rent(minimumLength: count)).AsSpan(length: count, start: 0)
        );

        try {
            for (var element = 0; (element < topology.ElementCount); element++) {
                // The image board holds value[c] at image(c).
                for (var cell = 0; (cell < count); cell++) {
                    pairs[cell] = Pair(
                        ordinal: topology.Image(
                            cell: cell,
                            element: element
                        ),
                        value: values[cell]
                    );
                }

                least = Math.Min(
                    val1: least,
                    val2: EmptyBoardFingerprint.AddRange(elements: pairs).Value
                );
            }
        } finally {
            if (rented is not null) {
                ArrayPool<ulong>.Shared.Return(array: rented);
            }
        }

        return ((long)least);
    }
    // The board as it stands, through the identity: the canonical fold's identity term.
    private static long Fingerprint(CompiledTopology topology, ReadOnlySpan<long> values) {
        var count = topology.CellCount;
        ulong[]? rented = null;
        var pairs = ((count <= 256)
            ? stackalloc ulong[count]
            : (rented = ArrayPool<ulong>.Shared.Rent(minimumLength: count)).AsSpan(length: count, start: 0)
        );

        try {
            for (var cell = 0; (cell < count); cell++) {
                pairs[cell] = Pair(
                    ordinal: cell,
                    value: values[cell]
                );
            }

            return ((long)EmptyBoardFingerprint.AddRange(elements: pairs).Value);
        } finally {
            if (rented is not null) {
                ArrayPool<ulong>.Shared.Return(array: rented);
            }
        }
    }
    // One (ordinal, value) pair as one element word. A fingerprint is the Schwartz–Zippel multiset fingerprint of its
    // cells' pairs, so it depends only on the set of pairs and not on the order cells are walked.
    private static ulong Pair(int ordinal, long value) =>
        ((((ulong)ordinal) * SplitMix64.GoldenGamma) ^ ((ulong)value));
    /// <summary>Evaluates a component, boundary, boundary-at or enclosed-at query over the board's member and boundary
    /// cells, a cell a bit (<see cref="BitWords"/>): the cells whose value lies in the query's member range and in its
    /// boundary range, as a board's value planes answer them (<see cref="StateArena.TryReadBoardPlanes"/>) without a read
    /// of every cell. The answer is the one <see cref="Evaluate"/> gives over the board's values.</summary>
    /// <param name="query">The compiled query.</param>
    /// <param name="members">The cells whose value lies in the query's member range, <see cref="CompiledTopology.CellWords"/>
    /// words.</param>
    /// <param name="boundary">The cells whose value lies in the query's boundary range, as many words.</param>
    /// <param name="source">The key cell.</param>
    /// <param name="scratch">The working storage the flood borrows its marks and stack from.</param>
    /// <returns>The result in the query's documented integer domain.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> or <paramref name="scratch"/> is
    /// <see langword="null"/>.</exception>
    public static long EvaluateComponent(BoardComponentQuery query, ReadOnlySpan<ulong> members, ReadOnlySpan<ulong> boundary, int source, ArenaScratch scratch) {
        ArgumentNullException.ThrowIfNull(argument: query);
        ArgumentNullException.ThrowIfNull(argument: scratch);

        if (((uint)source) >= query.Topology.CellCount) {
            return -1;
        }

        var enclosed = query.Kind == BoardQueryKind.EnclosedAt;
        var placement = enclosed || query.Kind == BoardQueryKind.BoundaryAt;
        if (placement && !BitWords.Contains(words: boundary, index: source)) {
            return -1;
        }

        var count = query.Topology.CellCount;
        var words = BitWords.WordsFor(members: count);
        using var visited = scratch.Rent<ulong>(words);
        using var seen = scratch.Rent<ulong>(words);
        using var stack = scratch.Rent<int>(count);
        var flood = new BoardFlood(query.Topology, members, boundary, visited.Span[..words], seen.Span[..words], stack.Span, query.MaxVisits);

        if (enclosed) {
            return flood.EnclosedBeside(source, default);
        }
        if (!placement && !flood.CanStart(source)) {
            return 0;
        }
        var settled = flood.Visit(source, query.Kind != BoardQueryKind.Component, out var free);
        return ((settled < 0 || query.Kind == BoardQueryKind.Component) ? settled : free);
    }
    // A value span's member and boundary cells, as a board's planes would answer them, for a flood over values.
    private static long Component(BoardComponentQuery query, in BoardRanges ranges, ReadOnlySpan<long> values, int source, ArenaScratch scratch) {
        var words = query.Topology.CellWords;
        using var members = scratch.Rent<ulong>(words);
        using var boundary = scratch.Rent<ulong>(words);

        RangeCells(cells: members.Span, lower: ranges.Lower, upper: ranges.Upper, values: values[..query.Topology.CellCount]);
        RangeCells(cells: boundary.Span, lower: ranges.BoundaryLower, upper: ranges.BoundaryUpper, values: values[..query.Topology.CellCount]);

        return EvaluateComponent(boundary: boundary.Span, members: members.Span, query: query, scratch: scratch, source: source);
    }
    private static void RangeCells(ReadOnlySpan<long> values, long lower, long upper, Span<ulong> cells) {
        for (var cell = 0; (cell < values.Length); cell++) {
            if (InRange(values[cell], (lower, upper))) {
                BitWords.Add(index: cell, words: cells);
            }
        }
    }

    private static bool InRange(long value, (long Lower, long Upper) range) =>
        value >= range.Lower && value <= range.Upper;

    // A flood over word bitsets (BitWords): `members` and `boundary` are the cells whose value lies in each range (a
    // member is tested first, so a cell in both ranges is a member); `visited` marks every member settled, and the origin
    // of an enclosure test, across groups, so a group reached from two sides floods once; `seen` marks the boundary cells
    // one group counted, cleared when the next group starts, so a liberty beside two members counts once. The stack holds
    // a group's members in the order it settles them, which a caller collecting a group reads back.
    private ref struct BoardFlood(CompiledTopology topology, ReadOnlySpan<ulong> members, ReadOnlySpan<ulong> boundary,
        Span<ulong> visited, Span<ulong> seen, Span<int> stack, int budget) {
        private readonly ReadOnlySpan<ulong> m_members = members;
        private readonly ReadOnlySpan<ulong> m_boundary = boundary;
        private readonly Span<ulong> m_visited = visited;
        private readonly Span<ulong> m_seen = seen;
        private readonly Span<int> m_stack = stack;
        private int m_remaining = budget;

        public bool CanStart(int cell) => cell >= 0 && !BitWords.Contains(words: m_visited, index: cell) && BitWords.Contains(words: m_members, index: cell);

        // The members of every group beside the origin with no boundary cell, counted, and set in `cleared` when it is not
        // empty; negative when the visit budget ran out.
        public int EnclosedBeside(int origin, scoped Span<ulong> cleared) {
            BitWords.Add(words: m_visited, index: origin);
            var total = 0;

            for (var direction = 0; direction < topology.DirectionCount; direction++) {
                var start = topology.Neighbour(cell: origin, direction: direction);
                if (!CanStart(start)) {
                    continue;
                }
                var size = Visit(start, true, out var free);
                if (size < 0) {
                    return size;
                }
                if (free == 0) {
                    total += size;
                    if (!cleared.IsEmpty) {
                        foreach (var cell in m_stack[..size]) { BitWords.Add(words: cleared, index: cell); }
                    }
                }
            }
            return total;
        }

        // Floods the group holding `start`, leaving its members in the stack's first `settled` entries in the order it
        // settled them, and counts its boundary cells in `free` when `countsBoundary`.
        public int Visit(int start, bool countsBoundary, out int free) {
            var pending = 1;
            var settled = 0;
            free = 0;
            if (countsBoundary) { m_seen.Clear(); }
            BitWords.Add(words: m_visited, index: start);
            m_stack[0] = start;

            // The stack grows from the front as members are pushed and is read from `settled` up: a member, once
            // settled, stays at its settled position, so the group's members end in m_stack[0..settled).
            while (pending > settled) {
                var cell = m_stack[settled];
                if (m_remaining-- == 0) {
                    return -2;
                }
                settled++;

                for (var direction = 0; direction < topology.DirectionCount; direction++) {
                    var next = topology.Neighbour(cell: cell, direction: direction);
                    if (next < 0 || BitWords.Contains(words: m_visited, index: next)) {
                        continue;
                    }
                    if (BitWords.Contains(words: m_members, index: next)) {
                        BitWords.Add(words: m_visited, index: next);
                        m_stack[pending++] = next;
                    } else if (countsBoundary && !BitWords.Contains(words: m_seen, index: next) && BitWords.Contains(words: m_boundary, index: next)) {
                        BitWords.Add(words: m_seen, index: next);
                        free++;
                    }
                }
            }
            return settled;
        }
    }
    // Dijkstra over a binary heap keyed (distance, cell ordinal): the same settle order as a linear scan (least
    // distance, lowest ordinal on ties), at O((V + E) log V) instead of O(V²) per query. Stale heap entries are
    // skipped on pop; the visit budget counts settled cells.
    private static long PathCost(BoardPathCostQuery query, ReadOnlySpan<long> costs, int source, int target, ArenaScratch scratch) {
        var topology = query.Topology;
        var count = topology.CellCount;
        var capacity = (count * (topology.DirectionCount + 1));
        using var distanceLease = scratch.Rent<long>(length: count);
        using var heapLease = scratch.Rent<PathEntry>(length: capacity);
        using var settledLease = scratch.Rent<byte>(length: count);

        var distances = distanceLease.Span;
        var heap = heapLease.Span;
        var settled = settledLease.Span;
        var order = default(PathEntryOrder);

        distances.Fill(value: long.MaxValue);
        distances[source] = 0;
        var size = 0;

        BinaryHeap.Push(
            count: ref size,
            heap: heap,
            item: new PathEntry(Cell: source, Distance: 0),
            order: order
        );
        for (var visited = 0; (visited <= query.MaxVisits); visited++) {
            var best = -1;
            var distance = long.MaxValue;

            while (size > 0) {
                var candidate = BinaryHeap.Pop(
                    count: ref size,
                    heap: heap,
                    order: order
                );

                if (
                    (settled[candidate.Cell] != 0) ||
                    (candidate.Distance != distances[candidate.Cell])
                ) {
                    continue;
                }
                best = candidate.Cell;
                distance = candidate.Distance;
                break;
            }
            if (
                (best < 0) ||
                (distance > query.MaxCost)
            ) {
                return -1;
            }
            if (visited == query.MaxVisits) {
                return -2;
            }
            if (best == target) {
                return distance;
            }
            settled[best] = 1;
            for (var direction = 0; (direction < topology.DirectionCount); direction++) {
                var neighbour = topology.Neighbour(
                    cell: best,
                    direction: direction
                );

                if (
                    (neighbour < 0) ||
                    (settled[neighbour] != 0) ||
                    (costs[neighbour] < 0) ||
                    (costs[neighbour] > (query.MaxCost - distance))
                ) {
                    continue;
                }
                var relaxed = (distance + costs[neighbour]);

                if (relaxed < distances[neighbour]) {
                    distances[neighbour] = relaxed;
                    BinaryHeap.Push(
                        count: ref size,
                        heap: heap,
                        item: new PathEntry(Cell: neighbour, Distance: relaxed),
                        order: order
                    );
                }
            }
        }
        return -2;
    }
    // One path-cost frontier entry: a cell reached at a distance, possibly stale once a cheaper entry for it exists.
    private readonly record struct PathEntry(long Distance, int Cell);
    // Least distance first, lowest cell ordinal on ties: a total order, so the settle order is the linear scan's.
    private readonly struct PathEntryOrder : IComparer<PathEntry> {
        public int Compare(PathEntry x, PathEntry y) => LexicographicOrder.Compare(
            leftPrimary: x.Distance,
            leftSecondary: x.Cell,
            rightPrimary: y.Distance,
            rightSecondary: y.Cell
        );
    }
    /// <summary>Writes every cell's cheapest path cost to the nearest goal, under the entry-cost model of the
    /// <c>pathCost</c> query: a step enters a neighbour along any direction of the topology, a path costs the sum of the
    /// entry costs of the cells it steps onto (its origin's own cost is not paid), and a cell of negative cost is never
    /// entered. So each cell's answer is the least <c>pathCost</c> from it to any goal with <paramref name="limit"/> as
    /// the greatest cost and the whole board as the visit budget: a goal reads 0 whatever its own cost, an impassable
    /// cell that is no goal reads the cheapest step off it, and a cell no goal is reachable from within the limit reads
    /// <paramref name="unreached"/>.</summary>
    /// <remarks>
    /// <para>One reverse multi-source Dijkstra from the goals, relaxing from each settled cell to the cells that step
    /// onto it (<see cref="CompiledTopology.Predecessors"/>), so a one-way graph edge is followed only the way it
    /// points. Each cell settles once. Costs are never negative on a step, so a settled cell's distance is never above
    /// any offer it could receive later, and the improvement test alone keeps it settled.</para>
    /// <para>When <paramref name="costCeiling"/> is at most <see cref="MaxBucketCost"/>, the frontier is a monotone
    /// bucket queue (Dial's algorithm): a circle of <paramref name="costCeiling"/> plus one buckets, each a doubly
    /// linked list of cells at one distance, with one occupancy word to find the next non-empty bucket in constant
    /// time. Every queued distance lies within the ceiling of the one being settled, so each bucket holds one distance;
    /// a cell improved while queued moves between buckets, and nothing is sorted. Above the ceiling the frontier is a
    /// binary heap keyed (distance, cell), holding at most <see cref="CompiledTopology.CellCount"/> plus
    /// <see cref="CompiledTopology.StepCount"/> entries. Either way <see cref="DistancesWork"/> bounds the work.</para>
    /// <para>Cells of one distance settle in the bucket's link order, or the heap's ascending cell order; both follow
    /// from the inputs alone, and the distances are the same under any order. Arithmetic is integer only: a relaxation
    /// past the limit is skipped before it is added, so nothing overflows.</para>
    /// </remarks>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="costs">The entry cost of each cell, at least <see cref="CompiledTopology.CellCount"/> values; a
    /// negative cost is impassable.</param>
    /// <param name="goals">The goal cells, a cell a bit (<see cref="BitWords"/>), at least
    /// <see cref="CompiledTopology.CellWords"/> words.</param>
    /// <param name="limit">The greatest distance written, zero or more.</param>
    /// <param name="unreached">The value written to a cell no goal is reachable from within the limit.</param>
    /// <param name="costCeiling">The greatest cost any cell can hold, such as the cost row's declared upper bound, or
    /// <see cref="long.MaxValue"/> when none is known; it chooses the frontier.</param>
    /// <param name="distances">The answer, one value per cell, at least <see cref="CompiledTopology.CellCount"/>
    /// long.</param>
    /// <param name="scratch">The working storage the search borrows its frontier from.</param>
    /// <returns>How many cells reached a goal within the limit.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> or <paramref name="scratch"/> is
    /// <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A span is shorter than the topology needs, or a cost the search steps onto
    /// lies above a bucketed <paramref name="costCeiling"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is negative.</exception>
    public static int Distances(CompiledTopology topology, ReadOnlySpan<long> costs, ReadOnlySpan<ulong> goals, long limit, long unreached, long costCeiling, Span<long> distances, ArenaScratch scratch) {
        ArgumentNullException.ThrowIfNull(argument: topology);
        ArgumentNullException.ThrowIfNull(argument: scratch);
        ArgumentOutOfRangeException.ThrowIfNegative(value: limit);

        var count = topology.CellCount;
        var words = topology.CellWords;

        if ((costs.Length < count) || (goals.Length < words) || (distances.Length < count)) {
            throw new ArgumentException(message: $"a distance field over {count} cells needs {count} costs, {words} goal words and {count} distances");
        }

        var field = distances[..count];

        field.Fill(value: long.MaxValue);

        var reached = (CountsInBuckets(costCeiling: costCeiling)
            ? BucketDistances(buckets: (int)(Math.Max(val1: 0L, val2: costCeiling) + 1L), costs: costs, field: field, goals: goals[..words], limit: limit, scratch: scratch, topology: topology)
            : HeapDistances(costs: costs, field: field, goals: goals[..words], limit: limit, scratch: scratch, topology: topology));

        if (reached < count) {
            foreach (ref var value in field) {
                if (value == long.MaxValue) {
                    value = unreached;
                }
            }
        }

        return reached;
    }
    /// <summary>The greatest cost ceiling <see cref="Distances"/> searches with a bucket queue: one bucket per cost from
    /// zero to the ceiling, so the buckets' occupancy fits one 64-bit word.</summary>
    public const long MaxBucketCost = 63L;
    /// <summary>Returns whether <see cref="Distances"/> searches with a bucket queue for a cost ceiling, rather than a
    /// binary heap.</summary>
    /// <param name="costCeiling">The greatest cost any cell can hold, or <see cref="long.MaxValue"/> when none is
    /// known.</param>
    /// <returns><see langword="true"/> for a ceiling of at most <see cref="MaxBucketCost"/>.</returns>
    public static bool CountsInBuckets(long costCeiling) => (costCeiling <= MaxBucketCost);
    /// <summary>Returns the most work one <see cref="Distances"/> does under a cost ceiling, read from the topology
    /// alone, for the frontier the ceiling chooses (<see cref="CountsInBuckets"/>). The scratch it leases is counted in
    /// elements; the rest, which reads and writes only that scratch, the costs and the field, is counted in register
    /// operations (a compare, an add, a load or store of one scratch element). Both frontiers count the field's fill
    /// and final pass and three operations for each predecessor entry of each settled cell, at most one per direction.
    /// A bucket queue adds a constant per goal linked, per cell settled (the occupancy word's next bucket, the unlink,
    /// the cost tests) and per improvement (an unlink, a store and a link), and there are at most
    /// <see cref="CompiledTopology.StepCount"/> improvements, one per incoming step. A heap adds a push and a pop of
    /// every entry it can hold, each a sift over at most that many entries.</summary>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="costCeiling">The greatest cost any cell can hold, or <see cref="long.MaxValue"/> when none is
    /// known.</param>
    /// <returns>The scratch elements leased and the register operations.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="topology"/> is <see langword="null"/>.</exception>
    public static DistanceSearchWork DistancesWork(CompiledTopology topology, long costCeiling) {
        ArgumentNullException.ThrowIfNull(argument: topology);

        var count = (long)topology.CellCount;
        var common = ((2L * count) + (3L * (count * topology.DirectionCount)));

        if (CountsInBuckets(costCeiling: costCeiling)) {
            var buckets = (Math.Max(val1: 0L, val2: costCeiling) + 1L);

            return new DistanceSearchWork(
                Leased: (buckets + (2L * count)),
                Operations: (((common + (6L * count)) + (16L * count)) + (16L * topology.StepCount))
            );
        }

        var entries = (count + topology.StepCount);
        var sift = (System.Numerics.BitOperations.Log2(value: (ulong)Math.Max(val1: 1L, val2: entries)) + 1L);

        return new DistanceSearchWork(
            Leased: entries,
            Operations: ((common + (4L * count)) + (entries * ((5L * sift) + 6L)))
        );
    }
    // The bucket frontier: Dial's algorithm over a circle of buckets, each a cell's distance modulo the bucket count.
    private static int BucketDistances(CompiledTopology topology, ReadOnlySpan<long> costs, ReadOnlySpan<ulong> goals, long limit, int buckets, Span<long> field, ArenaScratch scratch) {
        var count = topology.CellCount;
        using var headLease = scratch.Rent<int>(length: buckets);
        using var nextLease = scratch.Rent<int>(length: count);
        using var previousLease = scratch.Rent<int>(length: count);
        var queue = new BucketQueue(buckets: buckets, head: headLease.Span, next: nextLease.Span, previous: previousLease.Span);
        var reached = 0;
        var distance = 0L;
        var bucket = 0;

        foreach (var goal in BitWords.Members(words: goals)) {
            if (goal >= count) {
                break;
            }
            field[goal] = 0L;
            queue.Link(bucket: 0, cell: goal);
        }
        while (!queue.IsEmpty) {
            var steps = queue.StepsToNext(bucket: bucket);

            distance += steps;
            bucket += steps;
            if (bucket >= buckets) {
                bucket -= buckets;
            }

            var cell = queue.Pop(bucket: bucket);

            reached++;

            // A step onto this cell pays its cost; an impassable cell is never stepped onto, and a step past the limit
            // is never taken.
            var cost = costs[cell];

            if ((cost < 0L) || (cost > (limit - distance))) {
                continue;
            }
            if (cost >= buckets) {
                throw new ArgumentException(message: $"cell {cell} costs {cost}, above the ceiling of {buckets - 1} its bucket queue was sized for");
            }

            var relaxed = (distance + cost);
            var landing = (bucket + (int)cost);

            if (landing >= buckets) {
                landing -= buckets;
            }
            foreach (var origin in topology.Predecessors(cell: cell)) {
                if ((origin < 0) || (relaxed >= field[origin])) {
                    continue;
                }
                // A queued cell's distance lies within the ceiling of this one, so its bucket is that far around.
                if (field[origin] != long.MaxValue) {
                    var held = (bucket + (int)(field[origin] - distance));

                    queue.Unlink(bucket: ((held >= buckets) ? (held - buckets) : held), cell: origin);
                }
                field[origin] = relaxed;
                queue.Link(bucket: landing, cell: origin);
            }
        }

        return reached;
    }
    // The heap frontier: entries keyed (distance, cell), a stale one skipped when it pops.
    private static int HeapDistances(CompiledTopology topology, ReadOnlySpan<long> costs, ReadOnlySpan<ulong> goals, long limit, Span<long> field, ArenaScratch scratch) {
        var count = topology.CellCount;
        using var heapLease = scratch.Rent<PathEntry>(length: (count + topology.StepCount));
        var heap = heapLease.Span;
        var order = default(PathEntryOrder);
        var size = 0;
        var reached = 0;

        foreach (var goal in BitWords.Members(words: goals)) {
            if (goal >= count) {
                break;
            }
            field[goal] = 0L;
            BinaryHeap.Push(count: ref size, heap: heap, item: new PathEntry(Cell: goal, Distance: 0L), order: order);
        }
        while (size > 0) {
            var (distance, cell) = BinaryHeap.Pop(count: ref size, heap: heap, order: order);

            if (distance != field[cell]) {
                continue;
            }
            reached++;

            var cost = costs[cell];

            if ((cost < 0L) || (cost > (limit - distance))) {
                continue;
            }

            var relaxed = (distance + cost);

            foreach (var origin in topology.Predecessors(cell: cell)) {
                if ((origin >= 0) && (relaxed < field[origin])) {
                    field[origin] = relaxed;
                    BinaryHeap.Push(count: ref size, heap: heap, item: new PathEntry(Cell: origin, Distance: relaxed), order: order);
                }
            }
        }

        return reached;
    }
    // A circle of buckets, each a doubly linked list of cells threaded through next and previous, with one occupancy
    // bit per bucket. A link holds its cell plus one, so a zeroed lease reads as no cell.
    private ref struct BucketQueue(Span<int> head, Span<int> next, Span<int> previous, int buckets) {
        private readonly Span<int> m_head = head;
        private readonly Span<int> m_next = next;
        private readonly Span<int> m_previous = previous;
        private readonly int m_buckets = buckets;
        private readonly ulong m_mask = ((buckets >= 64) ? ulong.MaxValue : ((1UL << buckets) - 1UL));
        private ulong m_occupied;

        public readonly bool IsEmpty => (m_occupied == 0UL);

        public void Link(int cell, int bucket) {
            var first = m_head[bucket];

            m_next[cell] = first;
            m_previous[cell] = 0;
            if (first != 0) {
                m_previous[(first - 1)] = (cell + 1);
            }
            m_head[bucket] = (cell + 1);
            m_occupied |= (1UL << bucket);
        }
        public void Unlink(int cell, int bucket) {
            var before = m_previous[cell];
            var after = m_next[cell];

            if (before == 0) {
                m_head[bucket] = after;
            } else {
                m_next[(before - 1)] = after;
            }
            if (after != 0) {
                m_previous[(after - 1)] = before;
            }
            if (m_head[bucket] == 0) {
                m_occupied &= ~(1UL << bucket);
            }
        }
        public int Pop(int bucket) {
            var cell = (m_head[bucket] - 1);

            Unlink(bucket: bucket, cell: cell);

            return cell;
        }
        // How many buckets forward of this one the next occupied bucket lies, zero for this one: the occupancy rotated
        // so this bucket is bit zero. A shift by the full width is a shift by zero, which the mask then leaves whole.
        public readonly int StepsToNext(int bucket) => System.Numerics.BitOperations.TrailingZeroCount(
            value: (((m_occupied >> bucket) | (m_occupied << (m_buckets - bucket))) & m_mask)
        );
    }

    /// <summary>Finds groups beside a filled cell that have no boundary cells, and sets their members in
    /// <paramref name="cleared"/>, a cell a bit (<see cref="BitWords"/>), so a caller reads them in ascending order
    /// without sorting.</summary>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="members">The cells a group may hold, a cell a bit: the cells whose value lies in the group range,
    /// <see cref="CompiledTopology.CellWords"/> words.</param>
    /// <param name="boundary">The cells that count as a group's boundary, as many words.</param>
    /// <param name="source">The filled cell the groups lie beside.</param>
    /// <param name="cleared">The cleared set, at least <see cref="CompiledTopology.CellWords"/> words, cleared.</param>
    /// <param name="scratch">The working storage the flood borrows its bitsets and stack from.</param>
    /// <returns>The members set.</returns>
    public static int FindEnclosed(CompiledTopology topology, ReadOnlySpan<ulong> members, ReadOnlySpan<ulong> boundary, int source,
        Span<ulong> cleared, ArenaScratch scratch) {
        ArgumentNullException.ThrowIfNull(argument: topology);
        ArgumentNullException.ThrowIfNull(argument: scratch);

        var count = topology.CellCount;
        var words = BitWords.WordsFor(members: count);
        using var visited = scratch.Rent<ulong>(words);
        using var seen = scratch.Rent<ulong>(words);
        using var stack = scratch.Rent<int>(count);
        var flood = new BoardFlood(topology, members, boundary, visited.Span[..words], seen.Span[..words], stack.Span, count);
        return flood.EnclosedBeside(source, cleared);
    }

    internal static long Attacks(BoardAttacksQuery query, ReadOnlySpan<long> values, long empty, int source, StateArena? arena = null, int rowOrdinal = -1) {
        if ((uint)source >= query.Topology.CellCount) {
            return -1;
        }
        foreach (var direction in query.Directions) {
            foreach (var cell in query.Topology.Ray(origin: source, direction: direction)) {
                long value;
                if (arena is null) {
                    value = values[cell];
                } else {
                    _ = arena.TryReadBoardCell(rowOrdinal, cell, out value);
                }
                if (value != empty) {
                    if (InRange(value, (query.Lower, query.Upper))) {
                        return 1;
                    }
                    break;
                }
            }
        }
        return 0;
    }
    /// <summary>Evaluates one preflighted query. A ray search never revisits its own wrapped origin.</summary>
    /// <param name="query">The compiled query.</param>
    /// <param name="values">One value per cell.</param>
    /// <param name="empty">The unoccupied value for a ray.</param>
    /// <param name="source">The source cell for neighbour, ray and path queries.</param>
    /// <param name="dynamicTarget">The live-resolved destination ordinal for a <see cref="BoardPathCostQuery"/>
    /// or <see cref="BoardJumpDistanceQuery"/> whose TargetIsLive is set; ignored otherwise. The caller
    /// resolves it (a tick-dependent state read) before this otherwise tick-agnostic
    /// evaluation runs.</param>
    /// <param name="scratch">The working storage a flood or search borrows its marks, stacks and queues from, normally
    /// the owning arena's; a throwaway one is made when it is <see langword="null"/>.</param>
    /// <param name="ranges">The value ranges a flood or mask reads, when its rule computed them while it ran;
    /// <see langword="null"/> reads the ranges the query was compiled with.</param>
    /// <returns>The result in the query's documented integer domain.</returns>
    public static long Evaluate(BoardQuery query, ReadOnlySpan<long> values, long empty, int source, int dynamicTarget = 0, ArenaScratch? scratch = null, BoardRanges? ranges = null) {
        var topology = query.Topology;

        if (query is BoardCanonicalQuery) {
            return CanonicalFingerprint(
                topology: topology,
                values: values
            );
        }
        if (query is BoardFingerprintQuery) {
            return Fingerprint(
                topology: topology,
                values: values
            );
        }
        if (query is BoardMaskQuery mask) {
            var range = (ranges ?? mask.Ranges);
            var result = 0L;

            for (var ordinal = 0; ((ordinal < topology.CellCount) && (ordinal < BoardMask.MaxCells)); ordinal++) {
                if (
                    (values[ordinal] >= range.Lower) &&
                    (values[ordinal] <= range.Upper)
                ) {
                    result |= (1L << ordinal);
                }
            }
            return result;
        }
        if (((uint)source) >= topology.CellCount) {
            return -1;
        }
        if (query is BoardNeighbourQuery neighbour) {
            return topology.Neighbour(
                cell: source,
                direction: neighbour.Direction
            );
        }
        scratch ??= new ArenaScratch();
        if (query is BoardComponentQuery component) {
            return Component(
                query: component,
                ranges: (ranges ?? component.Ranges),
                scratch: scratch,
                source: source,
                values: values
            );
        }
        if (query is BoardPathCostQuery pathCost) {
            return PathCost(
                pathCost,
                values,
                source,
                (pathCost.TargetIsLive
                ? dynamicTarget
                : pathCost.Target),
                scratch
            );
        }
        if (query is BoardJumpDistanceQuery jump) {
            return jump.Evaluate(values, empty, source, (jump.TargetIsLive ? dynamicTarget : jump.Target), scratch);
        }
        if (query is BoardAttacksQuery attacks) {
            return Attacks(attacks, values, empty, source);
        }
        throw new InvalidOperationException(message: $"unhandled board query kind {query.Kind}");
    }
    /// <summary>Returns the union of a mask and every repeated shift of it in the query's direction until no bit
    /// has a neighbour that way: a wrapped topology's ray is the whole cycle each seed bit lies on.</summary>
    /// <param name="query">The compiled topology and direction.</param>
    /// <param name="mask">The seed mask, one bit per cell ordinal.</param>
    public static long RayMask(BoardNeighbourQuery query, long mask) {
        ArgumentNullException.ThrowIfNull(query);
        var filled = mask;
        var frontier = mask;
        // Every step adds at least one new bit or stops, so at most one step per cell.
        for (var step = 0; ((step < query.Topology.CellCount) && (frontier != 0L)); step++) {
            frontier = ShiftMask(
                mask: frontier,
                query: query
            ) & ~filled;
            filled |= frontier;
        }
        return filled;
    }
    /// <summary>Returns the cells sliders attack in the query's direction: each slider's run through unoccupied cells
    /// and the first occupied cell ending it, the attack set of a rook, bishop or queen read off an occupancy mask. A
    /// direction whose neighbours all lie at one bit distance takes a Kogge-Stone fill
    /// (<see cref="Puck.Maths.OccludedFill.Slide"/>); any other repeats the shift once per step of the longest run.</summary>
    /// <param name="query">The compiled topology and direction.</param>
    /// <param name="sliders">The cells the runs start from, one bit per cell ordinal.</param>
    /// <param name="occupied">The occupied cells, one bit per cell ordinal.</param>
    /// <returns>The attacked cells.</returns>
    public static long SlideMask(BoardNeighbourQuery query, long sliders, long occupied) {
        ArgumentNullException.ThrowIfNull(query);
        if (sliders == 0L) {
            return 0L;
        }
        if (query.Topology.TryUniformStep(direction: query.Direction, landing: out var landing, step: out var step)) {
            return ((long)Puck.Maths.OccludedFill.Slide(empty: ~((ulong)occupied), landing: landing, sliders: ((ulong)sliders), step: step));
        }
        var attacked = 0L;
        var frontier = ShiftMask(mask: sliders, query: query);

        // Every step adds at least one new cell or stops, so a run ends within one step per cell, a wrapped one included.
        while ((frontier &= ~attacked) != 0L) {
            attacked |= frontier;
            frontier = ShiftMask(mask: (frontier & ~occupied), query: query);
        }
        return attacked;
    }
    /// <summary>Carries every set bit of a cell mask through a point-group element.</summary>
    /// <param name="topology">The compiled topology.</param>
    /// <param name="element">The element ordinal.</param>
    /// <param name="mask">Bit c set for cell ordinal c.</param>
    /// <returns>The image mask.</returns>
    public static long ImageOfMask(CompiledTopology topology, int element, long mask) {
        ArgumentNullException.ThrowIfNull(topology);
        if (mask == 0L) {
            return 0L;
        }

        // The mask is the first word of a cell set over the topology; a carried bit past the first 64 cells drops.
        Span<ulong> source = stackalloc ulong[topology.CellWords];
        Span<ulong> image = stackalloc ulong[topology.CellWords];

        source[0] = (ulong)mask;
        topology.ImageCells(destination: image, element: element, source: source);

        return (long)image[0];
    }
    /// <summary>Reads a board into scratch storage. Missing cells have the authored empty value.</summary>
    /// <param name="row">The validated board row.</param>
    /// <param name="topology">The compiled addressing.</param>
    /// <param name="values">Scratch storage with at least CellCount entries.</param>
    public static void Read(StateRow row, CompiledTopology topology, Span<long> values) {
        values[..topology.CellCount].Fill(value: ((StateDomain.CellsOf)row.EffectiveDomain).Empty);
        var cells = row.Cells;

        for (var cellIndex = 0; (cellIndex < (cells?.Count ?? 0)); cellIndex++) {
            var cell = cells![cellIndex];

            if (
                (cell.Value.Kind is (CellKind.Bool or CellKind.Fixed or CellKind.Int)) &&
                topology.TryCell(
                    cell.Key.Value,
                    out var index
                )
            ) {
                values[index] = cell.Value.Raw;
            }
        }
    }
    /// <summary>Moves every set bit of a cell mask to its neighbour in the query's direction, dropping a bit whose
    /// cell has no neighbour that way.</summary>
    /// <param name="query">The compiled topology and direction.</param>
    /// <param name="mask">Bit c set for cell ordinal c.</param>
    /// <returns>The shifted mask.</returns>
    public static long ShiftMask(BoardNeighbourQuery query, long mask) {
        ArgumentNullException.ThrowIfNull(query);
        if (mask == 0L) {
            return 0L;
        }

        var topology = query.Topology;
        Span<ulong> source = stackalloc ulong[topology.CellWords];
        Span<ulong> shifted = stackalloc ulong[topology.CellWords];

        source[0] = (ulong)mask;
        topology.ShiftCells(destination: shifted, direction: query.Direction, source: source);

        return (long)shifted[0];
    }
}
