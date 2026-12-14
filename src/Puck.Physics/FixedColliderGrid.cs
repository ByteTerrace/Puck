using System.Diagnostics.CodeAnalysis;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics;

/// <summary>A uniform grid over world X and Z of a static collider set's bounds, so a query visits the colliders near
/// its region rather than all of them: the one broad phase every static contact provider narrows its candidates with
/// (<see cref="FixedColliderCandidates"/>). A collider without bounds, or one spanning more than
/// <see cref="CellLimit"/> cells, joins every query. The grid never changes once built and may be read from any
/// number of threads at once; each caller hands <see cref="Candidates"/> its own scratch list.</summary>
public sealed class FixedColliderGrid {
    // Each cell is 4 m of Q48.16 raw units.
    private const int CellShift = 18;
    /// <summary>The most cells a collider or a query region may span before it falls back: a collider joins every
    /// query, a region queries every collider.</summary>
    public const int CellLimit = 64;

    private readonly Dictionary<(long X, long Z), int[]>? m_baseCells;
    private readonly Dictionary<(long X, long Z), int[]> m_cells;
    private int[] m_unbounded;

    private FixedColliderGrid(Dictionary<(long X, long Z), int[]>? baseCells, Dictionary<(long X, long Z), int[]> cells, int[] unbounded) {
        m_baseCells = baseCells;
        m_cells = cells;
        m_unbounded = unbounded;
    }

    internal FixedColliderGrid Fork() =>
        ((m_baseCells is null)
            ? new FixedColliderGrid(baseCells: m_cells, cells: [], unbounded: m_unbounded)
            : new FixedColliderGrid(baseCells: m_baseCells, cells: new Dictionary<(long X, long Z), int[]>(collection: m_cells), unbounded: m_unbounded));

    private bool TryGetCell((long X, long Z) key, [NotNullWhen(true)] out int[]? cell) {
        if (m_cells.TryGetValue(key: key, value: out cell)) {
            return (cell.Length > 0);
        }
        return ((m_baseCells is not null) && m_baseCells.TryGetValue(key: key, value: out cell) && (cell.Length > 0));
    }

    /// <summary>Initializes a new instance of the <see cref="FixedColliderGrid"/> class over a set's bounds.</summary>
    /// <param name="boxes">Each collider's bounds, at its index (<see cref="FixedStaticColliderSet.Boxes"/>).</param>
    public FixedColliderGrid(ReadOnlySpan<FixedAabb> boxes) {
        var cells = new Dictionary<(long X, long Z), List<int>>();
        var unbounded = new List<int>();

        for (var index = 0; (index < boxes.Length); index++) {
            ref readonly var box = ref boxes[index];

            // An empty box meets nothing, so it joins no cell; any box the grid cannot hold in its cell limit (the
            // whole world's included) joins every query.
            if (box.IsEmpty) {
                continue;
            }
            if (!TryCellRange(box: in box, range: out var range)) {
                unbounded.Add(item: index);
                continue;
            }
            for (var x = range.X0; (x <= range.X1); x++) {
                for (var z = range.Z0; (z <= range.Z1); z++) {
                    if (!cells.TryGetValue(key: (x, z), value: out var list)) {
                        list = [];
                        cells.Add(key: (x, z), value: list);
                    }
                    list.Add(item: index);
                }
            }
        }
        m_cells = new Dictionary<(long X, long Z), int[]>(capacity: cells.Count);
        foreach (var (cell, list) in cells) {
            m_cells.Add(key: cell, value: [.. list]);
        }
        m_unbounded = [.. unbounded];
    }

    // Keep the same ascending cell lists as the constructor. A collider moving
    // inside its old cells only changes its exact box in the owner's set.
    internal void Refit(int index, FixedAabb before, FixedAabb after) {
        var wasFinite = TryCellRange(in before, out var old);
        var finite = TryCellRange(in after, out var next);
        if (before.IsEmpty == after.IsEmpty && wasFinite == finite && (!finite || old == next)) { return; }
        Change(before, old, wasFinite, add: false);
        Change(after, next, finite, add: true);

        void Change(FixedAabb box, (long X0, long X1, long Z0, long Z1) range, bool bounded, bool add) {
            if (box.IsEmpty) { return; }
            if (!bounded) {
                m_unbounded = Edit(m_unbounded, add);
                return;
            }
            for (var x = range.X0; x <= range.X1; x++) {
                for (var z = range.Z0; z <= range.Z1; z++) {
                    var key = (x, z);
                    var cell = Edit((TryGetCell(key: key, cell: out var existing) ? existing : []), add);
                    if (cell.Length == 0) {
                        if ((m_baseCells is not null) && m_baseCells.ContainsKey(key: key)) { m_cells[key] = []; }
                        else { m_cells.Remove(key); }
                    } else { m_cells[key] = cell; }
                }
            }
        }

        int[] Edit(int[] cell, bool add) {
            var at = Array.BinarySearch(cell, index);
            if (add) { at = ~at; }
            var edited = new int[cell.Length + (add ? 1 : -1)];
            cell.AsSpan(0, at).CopyTo(edited);
            if (add) { edited[at] = index; }
            cell.AsSpan(at + (add ? 0 : 1)).CopyTo(edited.AsSpan(at + (add ? 1 : 0)));
            return edited;
        }
    }

    /// <summary>Lists the colliders whose bounds meet a region grown by the contact skin, ascending and distinct, for a
    /// query whose body stays inside <paramref name="region"/>; the solver checks every collider once the body's
    /// bounds leave it, so the region trades only speed, never the result.</summary>
    /// <param name="boxes">The set's bounds the grid was built over.</param>
    /// <param name="region">The region a query's body stays inside.</param>
    /// <param name="skin">The contact skin a collider acts across.</param>
    /// <param name="scratch">The caller's borrowed list the indices are written into, over what it held; the result reads
    /// it while the borrow is open and until the list is next written.</param>
    /// <returns>The candidates, or the default value (every collider) when the region is empty, the whole world, or
    /// spans more than <see cref="CellLimit"/> cells.</returns>
    public FixedColliderCandidates Candidates(ReadOnlySpan<FixedAabb> boxes, FixedAabb region, FixedQ4816 skin, ScratchList<int> scratch) {
        if (region.IsEmpty || region.IsEverywhere) { return default; }
        var reach = region.Grow(margin: skin);

        if (!TryCellRange(box: in reach, range: out var range)) { return default; }
        scratch.Clear();
        foreach (var index in m_unbounded) {
            if (boxes[index].Intersects(other: in reach)) {
                scratch.Add(item: index);
            }
        }
        for (var x = range.X0; (x <= range.X1); x++) {
            for (var z = range.Z0; (z <= range.Z1); z++) {
                if (!TryGetCell(key: (x, z), cell: out var cell)) { continue; }
                foreach (var index in cell) {
                    if (boxes[index].Intersects(other: in reach)) {
                        scratch.Add(item: index);
                    }
                }
            }
        }
        var span = scratch.Span;
        var count = 0;

        span.Sort();
        for (var read = 0; (read < span.Length); read++) {
            if ((count == 0) || (span[(count - 1)] != span[read])) { span[count++] = span[read]; }
        }
        scratch.Truncate(count: count);
        return new FixedColliderCandidates(indices: scratch.Span, region: region);
    }

    internal FixedColliderCandidates CandidatesForSet(FixedStaticColliderSet set, FixedAabb region, FixedQ4816 skin, ScratchList<int> scratch) {
        if (!set.HasOverrides) { return Candidates(boxes: set.Boxes, region: region, scratch: scratch, skin: skin); }
        if (region.IsEmpty || region.IsEverywhere) { return default; }
        var reach = region.Grow(margin: skin);

        if (!TryCellRange(box: in reach, range: out var range)) { return default; }
        scratch.Clear();
        foreach (var index in m_unbounded) {
            if (set.BoxAt(index: index).Intersects(other: in reach)) {
                scratch.Add(item: index);
            }
        }
        for (var x = range.X0; (x <= range.X1); x++) {
            for (var z = range.Z0; (z <= range.Z1); z++) {
                if (!TryGetCell(key: (x, z), cell: out var cell)) { continue; }
                foreach (var index in cell) {
                    if (set.BoxAt(index: index).Intersects(other: in reach)) {
                        scratch.Add(item: index);
                    }
                }
            }
        }
        var span = scratch.Span;
        var count = 0;

        span.Sort();
        for (var read = 0; (read < span.Length); read++) {
            if ((count == 0) || (span[(count - 1)] != span[read])) { span[count++] = span[read]; }
        }
        scratch.Truncate(count: count);
        return new FixedColliderCandidates(indices: scratch.Span, region: region);
    }
    /// <summary>Walks the colliders <see cref="Candidates"/> lists for a region without writing them anywhere: each
    /// index comes once for every cell of the region that holds it, in no order a caller may read, so a query that only
    /// counts or tests what it meets (one exact piece of a partition, or none) needs no list.</summary>
    /// <param name="boxes">The set's bounds the grid was built over.</param>
    /// <param name="region">The region a query's body stays inside.</param>
    /// <param name="skin">The contact skin a collider acts across.</param>
    /// <param name="walk">The walk, when the method returns <see langword="true"/>.</param>
    /// <returns><see langword="false"/> where <see cref="Candidates"/> answers every collider: an empty region, the
    /// whole world, or one wider than <see cref="CellLimit"/> cells.</returns>
    public bool TryWalk(ReadOnlySpan<FixedAabb> boxes, FixedAabb region, FixedQ4816 skin, out Walk walk) {
        walk = default;
        if (region.IsEmpty || region.IsEverywhere) { return false; }
        var reach = region.Grow(margin: skin);

        if (!TryCellRange(box: in reach, range: out var range)) { return false; }
        walk = new Walk(boxes: boxes, grid: this, range: range, reach: reach);
        return true;
    }

    /// <summary>One <see cref="TryWalk"/>: the unbounded colliders, then each cell of the region in turn, every index
    /// whose bounds meet the region grown by the skin. Enumerated once, by value.</summary>
    public ref struct Walk {
        private readonly FixedColliderGrid m_grid;
        private readonly ReadOnlySpan<FixedAabb> m_boxes;
        private readonly FixedAabb m_reach;
        private readonly (long X0, long X1, long Z0, long Z1) m_range;
        private int[] m_cell;
        private int m_at;
        private long m_x;
        private long m_z;

        internal Walk(FixedColliderGrid grid, ReadOnlySpan<FixedAabb> boxes, FixedAabb reach, (long X0, long X1, long Z0, long Z1) range) {
            m_grid = grid;
            m_boxes = boxes;
            m_reach = reach;
            m_range = range;
            m_cell = grid.m_unbounded;
            m_at = 0;
            m_x = range.X0;
            // The first cell is the one after (X0, Z0 - 1). Z0 is a raw shifted down by CellShift, far above long.MinValue,
            // so the step back cannot wrap.
            m_z = (range.Z0 - 1L);
            Current = 0;
        }

        /// <summary>Gets the collider index the walk stands on.</summary>
        public int Current { readonly get; private set; }

        /// <summary>Gets the walk to enumerate.</summary>
        /// <returns>This walk.</returns>
        public readonly Walk GetEnumerator() => this;
        /// <summary>Moves to the next collider whose bounds meet the region.</summary>
        /// <returns><see langword="false"/> once every cell is walked.</returns>
        public bool MoveNext() {
            if (m_grid is null) { return false; }
            while (true) {
                while (m_at < m_cell.Length) {
                    var index = m_cell[m_at++];

                    if (m_boxes[index].Intersects(other: in m_reach)) {
                        Current = index;
                        return true;
                    }
                }
                // The range's ends never lie past long.MaxValue >> CellShift (TryCellRange), so neither step wraps.
                int[]? cell;

                do {
                    if (m_z < m_range.Z1) {
                        m_z++;
                    } else {
                        m_z = m_range.Z0;
                        m_x++;
                    }
                    if (m_x > m_range.X1) { return false; }
                } while (!m_grid.TryGetCell(key: (m_x, m_z), cell: out cell));
                m_cell = cell;
                m_at = 0;
            }
        }
    }

    // The cells a world-axis box covers, inclusive, on the full raw carrier: a cell coordinate is the raw shifted down,
    // never narrowed, so no box wraps to another cell. False for a box no cell range of at most CellLimit cells holds
    // (an inverted one included); each axis's span is bounded before the two are multiplied, so the product cannot wrap,
    // and a range never ends past long.MaxValue >> CellShift, so its loop's increment cannot wrap either.
    private static bool TryCellRange(in FixedAabb box, out (long X0, long X1, long Z0, long Z1) range) {
        range = ((box.Minimum.X.Value >> CellShift), (box.Maximum.X.Value >> CellShift),
            (box.Minimum.Z.Value >> CellShift), (box.Maximum.Z.Value >> CellShift));

        var spanX = ((Int128)range.X1 - range.X0);
        var spanZ = ((Int128)range.Z1 - range.Z0);

        return ((spanX >= 0) && (spanZ >= 0) && (spanX < CellLimit) && (spanZ < CellLimit) &&
            (((spanX + 1) * (spanZ + 1)) <= CellLimit));
    }
}
