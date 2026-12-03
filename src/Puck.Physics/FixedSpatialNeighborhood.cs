using Puck.Abstractions.Collections;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>A position keyed by a stable, nonnegative caller-owned slot.</summary>
/// <param name="Index">The slot, smaller than the neighborhood's capacity.</param>
/// <param name="Position">The sampled position, frozen until the next rebuild.</param>
public readonly record struct FixedSpatialPoint(int Index, FixedVector3 Position);
/// <summary>A perceived neighbor ranked by exact squared distance, then stable slot.</summary>
/// <param name="Index">The caller-owned slot.</param>
/// <param name="SquaredDistanceRaw">Squared Q48.16 raw coordinates, without a rounding or narrowing step.</param>
public readonly record struct FixedSpatialNeighbor(int Index, UInt128 SquaredDistanceRaw);
/// <summary>Deterministic structural work for one neighborhood query.</summary>
/// <param name="CellLookups">Cell searches performed, at most 27.</param>
/// <param name="CandidatesExamined">Points inspected, including self and points outside the sphere.</param>
/// <param name="AvailableCandidates">Points in the intersected grid cells, before spherical filtering.</param>
/// <param name="NeighborsWritten">Results retained in the caller's buffer.</param>
public readonly record struct FixedNeighborhoodWork(int CellLookups, int CandidatesExamined, int AvailableCandidates, int NeighborsWritten) {
    /// <summary>Whether the work budget left some cell occupants unexamined. This does not assert that an unseen
    /// occupant would have passed the spherical filter.</summary>
    public bool BudgetLimited => (CandidatesExamined < AvailableCandidates);
}
/// <summary>A reusable fixed-point grid for bounded local perception, not a collision broadphase.</summary>
/// <remarks>
/// Rebuild copies the input before ordering it by cell and stable slot, in work linear in the count: each point's cell
/// and slot pack, offset from the image's least cell, into a key no wider than the spread needs, and a stable radix sort
/// (<see cref="RadixSort"/>) orders the keys a word at a time. Queries examine at most 27 cells and the
/// caller's candidate budget, including in a coincident crowd. A deterministic round-robin across occupied cells
/// prevents a dense first cell consuming all attention. The sample ordinal's remainder selects the first cell;
/// its quotient by the occupied-cell count rotates starting occupants independently. Using the same remainder
/// for both would permanently hide some occupants at small budgets. Advancing the ordinal is a simulation
/// decision and must be checkpointed if it is not derived from taped time.
/// Results are the nearest retained members of the examined sample, not necessarily the globally nearest members.
/// Neither rebuild nor query allocates after construction. This mutable workspace is not thread-safe.
/// </remarks>
public sealed class FixedSpatialNeighborhood {
    // The fields a point's sort key packs, least significant first: its slot, then its cell's Z, Y and X offsets.
    private const int KeyFields = 4;

    private readonly Cell[] m_cells;
    private readonly Point[] m_points;
    // Rebuild's workspace: each input ordinal's cell, the packed key words and the order they sort the ordinals into.
    private readonly Key[] m_cellOf;
    private readonly ulong[] m_keys;
    private readonly ulong[] m_keyScratch;
    private readonly int[] m_order;
    private readonly int[] m_orderScratch;
    private readonly MarkedIndexSet m_seen = new();

    private int m_cellCount;
    private int m_count;

    /// <summary>Allocates the complete workspace. The cell width bounds the radius accepted by each query.</summary>
    /// <param name="capacity">Maximum input count and exclusive upper bound on stable slots.</param>
    /// <param name="cellWidth">A strictly positive grid width.</param>
    /// <exception cref="ArgumentOutOfRangeException">Capacity is negative or cell width is not positive.</exception>
    public FixedSpatialNeighborhood(int capacity, FixedQ4816 cellWidth) {
        ArgumentOutOfRangeException.ThrowIfNegative(capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(
            cellWidth,
            FixedQ4816.Zero
        );
        CellWidth = cellWidth;
        m_points = new Point[capacity];
        m_cells = new Cell[capacity];
        m_cellOf = new Key[capacity];
        m_keys = new ulong[capacity];
        m_keyScratch = new ulong[capacity];
        m_order = new int[capacity];
        m_orderScratch = new int[capacity];
    }

    /// <summary>Gets the allocated slot bound.</summary>
    public int Capacity => m_points.Length;
    /// <summary>Gets the grid width and maximum query radius.</summary>
    public FixedQ4816 CellWidth { get; }
    /// <summary>Gets the number of points in the current frozen image.</summary>
    public int Count => m_count;

    private Key CellFor(in FixedVector3 position) => new(
        X: Floor(raw: position.X.Value),
        Y: Floor(raw: position.Y.Value),
        Z: Floor(raw: position.Z.Value)
    );
    private static int Compare(in FixedSpatialNeighbor left, in FixedSpatialNeighbor right) {
        return LexicographicOrder.Compare(
            leftPrimary: left.SquaredDistanceRaw,
            leftSecondary: left.Index,
            rightPrimary: right.SquaredDistanceRaw,
            rightSecondary: right.Index
        );
    }
    private int FindCell(Key key) {
        var found = m_cells.AsSpan(length: m_cellCount, start: 0).BinarySearch(comparable: new CellKey(Key: key));

        return ((found >= 0) ? found : -1);
    }
    private long Floor(long raw) => raw.FloorDivide(divisor: CellWidth.Value);
    // The nearest neighbours kept so far, as a heap whose first item is the farthest of them, so a nearer candidate
    // replaces it.
    private static void Retain(FixedSpatialNeighbor candidate, Span<FixedSpatialNeighbor> heap, ref int count) {
        if (count < heap.Length) {
            BinaryHeap.Push(count: ref count, heap: heap, item: candidate, order: default(FarthestFirst));
        } else if (Compare(left: candidate, right: heap[0]) < 0) {
            BinaryHeap.ReplaceFirst(count: count, heap: heap, item: candidate, order: default(FarthestFirst));
        }
    }
    private static bool TryDistance(in FixedVector3 left, in FixedVector3 right, UInt128 radius, UInt128 limit, out UInt128 squared) {
        var x = ((UInt128)Int128.Abs(value: (((Int128)left.X.Value) - right.X.Value)));
        var y = ((UInt128)Int128.Abs(value: (((Int128)left.Y.Value) - right.Y.Value)));
        var z = ((UInt128)Int128.Abs(value: (((Int128)left.Z.Value) - right.Z.Value)));

        squared = 0;
        if (
            (x > radius) ||
            (y > radius) ||
            (z > radius)
        ) { return false; }
        // Each term is below 2^126 after the axis checks, so all three fit UInt128 together.
        squared = (((x * x) + (y * y)) + (z * z));
        return (squared <= limit);
    }
    private static bool TryOffset(long value, int offset, out long result) {
        result = unchecked((value + offset));
        return !(((offset < 0) && (value == long.MinValue)) || ((offset > 0) && (value == long.MaxValue)));
    }

    /// <summary>Samples nearby cells under a hard inspection budget and returns the nearest sampled points.</summary>
    /// <param name="origin">The query center, not necessarily present in the image.</param>
    /// <param name="radius">Inclusive spherical radius in [0, CellWidth].</param>
    /// <param name="excludedIndex">A slot to exclude, or -1 for none.</param>
    /// <param name="candidateBudget">Maximum inspected points, including filtered or excluded points.</param>
    /// <param name="sampleOrdinal">Deterministic attention phase, normally derived from observer and sensing step.</param>
    /// <param name="destination">Retained neighbors, sorted by exact distance then slot; unused tail is unspecified.</param>
    /// <returns>Structural work and the number of valid destination entries.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Radius or budget is outside its admitted range.</exception>
    public FixedNeighborhoodWork Query(in FixedVector3 origin, FixedQ4816 radius, int excludedIndex,
        int candidateBudget, ulong sampleOrdinal, Span<FixedSpatialNeighbor> destination) {
        ArgumentOutOfRangeException.ThrowIfNegative(candidateBudget);
        if (
            (radius < FixedQ4816.Zero) ||
            (radius > CellWidth)
        ) {
            throw new ArgumentOutOfRangeException(paramName: nameof(radius));
        }
        // Constant-sized query workspace, independent of population and of destination length.
        Span<Cell> cells = stackalloc Cell[27];
        Span<int> consumed = stackalloc int[27];

        consumed.Clear();
        var center = CellFor(position: origin);
        var found = 0;
        var lookups = 0;
        var available = 0;

        for (var x = -1; (x <= 1); x++) {
            for (var y = -1; (y <= 1); y++) {
                for (var z = -1; (z <= 1); z++) {
                    // At raw-coordinate extrema a neighboring cell can lie outside Int64's coordinate space.
                    if (
                        !TryOffset(
                        center.X,
                        x,
                        out var cx
                    ) ||
                        !TryOffset(
                        center.Y,
                        y,
                        out var cy
                    ) ||
                        !TryOffset(
                        center.Z,
                        z,
                        out var cz
                    )
                    ) {
                        continue;
                    }
                    lookups++;
                    var cellIndex = FindCell(key: new Key(
                        X: cx,
                        Y: cy,
                        Z: cz
                    ));

                    if (cellIndex >= 0) {
                        cells[found++] = m_cells[cellIndex];
                        available += m_cells[cellIndex].Count;
                    }
                }
            }
        }
        var examined = 0;
        var written = 0;

        if (
            (found == 0) ||
            destination.IsEmpty
        ) {
            return new FixedNeighborhoodWork(
                AvailableCandidates: available,
                CandidatesExamined: examined,
                CellLookups: lookups,
                NeighborsWritten: written
            );
        }
        var cursor = ((int)(sampleOrdinal % ((ulong)found)));
        var radiusRaw = ((UInt128)((ulong)radius.Value));
        var radiusSquared = (radiusRaw * radiusRaw);

        while (
            (examined < candidateBudget) &&
            (examined < available)
        ) {
            ref readonly var cell = ref cells[cursor];

            if (consumed[cursor] < cell.Count) {
                var start = ((int)((sampleOrdinal / ((ulong)found)) % ((ulong)cell.Count)));
                var offset = ((int)((((long)start) + consumed[cursor]++) % cell.Count));
                ref readonly var point = ref m_points[(cell.Start + offset)];

                examined++;
                if (
                    (point.Index != excludedIndex) &&
                    TryDistance(
                    origin,
                    point.Position,
                    radiusRaw,
                    radiusSquared,
                    out var squared
                )
                ) {
                    Retain(
                        new FixedSpatialNeighbor(
                            Index: point.Index,
                            SquaredDistanceRaw: squared
                        ),
                        destination,
                        ref written
                    );
                }
            }
            cursor = (((cursor + 1) == found)
                ? 0
                : (cursor + 1)
            );
        }
        // Retain keeps the farthest first: sorting that heap last-first gives ascending results in place.
        BinaryHeap.SortDescending(count: written, heap: destination, order: default(FarthestFirst));
        return new FixedNeighborhoodWork(
            AvailableCandidates: available,
            CandidatesExamined: examined,
            CellLookups: lookups,
            NeighborsWritten: written
        );
    }
    /// <summary>Returns the slot at a position of the frozen image, which holds the points ordered by cell (X, then Y,
    /// then Z, each ascending) and, within a cell, by slot.</summary>
    /// <param name="position">The position, from zero to <see cref="Count"/>.</param>
    /// <returns>The slot.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is outside the image.</exception>
    public int OrderedSlot(int position) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)position, other: (uint)m_count, paramName: nameof(position));

        return m_points[position].Index;
    }
    /// <summary>Returns the most work <see cref="Rebuild"/> reports for <paramref name="count"/> points in a neighborhood
    /// of <paramref name="capacity"/> slots and cells <paramref name="cellWidth"/> wide, from the declarations alone: every
    /// cell coordinate a Q48.16 position can floor to, so the sort key is as wide as any spread of points can make it.</summary>
    /// <param name="count">The points.</param>
    /// <param name="capacity">The slot bound.</param>
    /// <param name="cellWidth">The cell width, strictly positive.</param>
    /// <returns>The work units.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> or <paramref name="capacity"/> is negative,
    /// or <paramref name="cellWidth"/> is not positive.</exception>
    public static long RebuildWork(long count, int capacity, FixedQ4816 cellWidth) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);
        ArgumentOutOfRangeException.ThrowIfNegative(value: capacity);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value: cellWidth, other: FixedQ4816.Zero);

        var width = cellWidth.Value;
        var axis = AxisBits(span: unchecked((ulong)(long.MaxValue.FloorDivide(divisor: width) - long.MinValue.FloorDivide(divisor: width))));

        return StagedWork(count: count, keyBits: (SlotBits(capacity: capacity) + (3 * axis)));
    }
    private static int AxisBits(ulong span) => (int)span.BitLength();
    private static int SlotBits(int capacity) => ((capacity <= 1) ? 0 : (int)((uint)(capacity - 1)).BitLength());
    // The work of a rebuild whose packed key is keyBits wide: staging every point, composing and sorting each key word,
    // placing every point and grouping it into its cell.
    private static long StagedWork(long count, int keyBits) {
        var work = (3L * count);

        for (var word = 0; ((word * 64) < keyBits); word++) {
            work += (count + RadixSort.Work(count: count, keyBits: Math.Min(val1: 64, val2: (keyBits - (word * 64)))));
        }
        return work;
    }
    // One 64-bit word of a point's packed key: its slot in the low bits, then its cell's Z, Y and X offsets from the
    // image's least cell, each as wide as widths names, so ordering the words most significant last orders by cell, then
    // slot. A field that straddles a word boundary contributes its low bits to one word and its high bits to the next.
    private static ulong KeyWord(int slot, in Key cell, in Key least, ReadOnlySpan<int> widths, int word) {
        Span<ulong> fields = [
            (ulong)slot,
            unchecked((ulong)(cell.Z - least.Z)),
            unchecked((ulong)(cell.Y - least.Y)),
            unchecked((ulong)(cell.X - least.X)),
        ];
        var low = (word * 64);
        var offset = 0;
        var result = 0UL;

        for (var field = 0; (field < KeyFields); field++) {
            var width = widths[field];

            if ((width > 0) && (offset < (low + 64)) && ((offset + width) > low)) {
                // The overlap guarantees the shift lies strictly inside a word in either direction.
                var shift = (offset - low);

                result |= ((shift >= 0) ? (fields[field] << shift) : (fields[field] >> -shift));
            }
            offset += width;
        }
        return result;
    }
    /// <summary>Replaces the image with the supplied points. Input order does not affect query results.</summary>
    /// <param name="points">Distinct stable slots and their positions; the input is never mutated.</param>
    /// <returns>The work units the rebuild did, at most <see cref="RebuildWork"/> for the same count, capacity and cell
    /// width: a unit for each point staged, each key word composed, each unit of <see cref="RadixSort.Sort"/>, each point
    /// placed and each point grouped into its cell.</returns>
    /// <exception cref="ArgumentException">Input exceeds capacity, repeats a slot, or names an out-of-range slot.
    /// A refused rebuild leaves an empty image.</exception>
    public long Rebuild(ReadOnlySpan<FixedSpatialPoint> points) {
        m_count = 0;
        m_cellCount = 0;
        if (points.Length > Capacity) {
            throw new ArgumentException(
                message: "Point count exceeds neighborhood capacity.",
                paramName: nameof(points)
            );
        }
        m_seen.Clear();

        var least = default(Key);
        var greatest = default(Key);

        for (var ordinal = 0; (ordinal < points.Length); ordinal++) {
            var point = points[ordinal];

            if (
                (((uint)point.Index) >= ((uint)Capacity)) ||
                !m_seen.Add(index: point.Index)
            ) {
                throw new ArgumentException(
                    message: "Neighborhood slots must be distinct and inside capacity.",
                    paramName: nameof(points)
                );
            }

            var cell = CellFor(position: point.Position);

            m_cellOf[ordinal] = cell;
            m_order[ordinal] = ordinal;
            (least, greatest) = ((ordinal == 0)
                ? (cell, cell)
                : (new Key(X: Math.Min(val1: least.X, val2: cell.X), Y: Math.Min(val1: least.Y, val2: cell.Y), Z: Math.Min(val1: least.Z, val2: cell.Z)),
                    new Key(X: Math.Max(val1: greatest.X, val2: cell.X), Y: Math.Max(val1: greatest.Y, val2: cell.Y), Z: Math.Max(val1: greatest.Z, val2: cell.Z))));
        }

        Span<int> widths = [
            SlotBits(capacity: Capacity),
            AxisBits(span: unchecked((ulong)(greatest.Z - least.Z))),
            AxisBits(span: unchecked((ulong)(greatest.Y - least.Y))),
            AxisBits(span: unchecked((ulong)(greatest.X - least.X))),
        ];
        var keyBits = (((widths[0] + widths[1]) + widths[2]) + widths[3]);
        var count = points.Length;
        var keys = m_keys.AsSpan(length: count, start: 0);
        var order = m_order.AsSpan(length: count, start: 0);
        var work = (3L * count);

        // Least significant word first: each pass is stable, so the last leaves the whole key in order.
        for (var word = 0; ((word * 64) < keyBits); word++) {
            for (var position = 0; (position < count); position++) {
                var ordinal = order[position];

                keys[position] = KeyWord(cell: in m_cellOf[ordinal], least: in least, slot: points[ordinal].Index, widths: widths, word: word);
            }
            work += (count + RadixSort.Sort(
                keyBits: Math.Min(val1: 64, val2: (keyBits - (word * 64))),
                keys: keys,
                keyScratch: m_keyScratch,
                values: order,
                valueScratch: m_orderScratch
            ));
        }
        for (var position = 0; (position < count); position++) {
            var ordinal = order[position];

            m_points[position] = new Point(
                m_cellOf[ordinal],
                points[ordinal].Index,
                points[ordinal].Position
            );
        }
        for (var ordinal = 0; (ordinal < points.Length);) {
            var start = ordinal;
            var key = m_points[ordinal++].Key;

            while (
                (ordinal < points.Length) &&
                (m_points[ordinal].Key == key)
            ) {
                ordinal++;
            }
            m_cells[m_cellCount++] = new Cell(
                Count: (ordinal - start),
                Key: key,
                Start: start
            );
        }
        m_count = points.Length;
        return work;
    }

    // The order a cell's binary search (FindCell) assumes is the order Rebuild's packed key sorts by: X, then Y, then Z.
    private readonly record struct Key(long X, long Y, long Z) : IComparable<Key> {
        public int CompareTo(Key other) {
            var order = X.CompareTo(value: other.X);

            if (order == 0) { order = Y.CompareTo(value: other.Y); }
            return ((order == 0)
                ? Z.CompareTo(value: other.Z)
                : order
            );
        }
    }
    private readonly record struct Point(Key Key, int Index, FixedVector3 Position);
    private readonly record struct Cell(Key Key, int Start, int Count);
    private readonly record struct CellKey(Key Key) : IComparable<Cell> {
        public int CompareTo(Cell other) => Key.CompareTo(other: other.Key);
    }
    private readonly struct FarthestFirst : IComparer<FixedSpatialNeighbor> {
        public int Compare(FixedSpatialNeighbor x, FixedSpatialNeighbor y) => FixedSpatialNeighborhood.Compare(left: y, right: x);
    }
}
