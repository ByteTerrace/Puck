using System.Runtime.InteropServices;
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

    private readonly Dictionary<(long X, long Z), int[]> m_cells;
    private readonly int[] m_unbounded;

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

    /// <summary>Lists the colliders whose bounds meet a region grown by the contact skin, ascending and distinct, for a
    /// query whose body stays inside <paramref name="region"/>; the solver checks every collider once the body's
    /// bounds leave it, so the region trades only speed, never the result.</summary>
    /// <param name="boxes">The set's bounds the grid was built over.</param>
    /// <param name="region">The region a query's body stays inside.</param>
    /// <param name="skin">The contact skin a collider acts across.</param>
    /// <param name="scratch">The caller's list the indices are written into; the result reads it until the next call.</param>
    /// <returns>The candidates, or the default value (every collider) when the region is empty, the whole world, or
    /// spans more than <see cref="CellLimit"/> cells.</returns>
    public FixedColliderCandidates Candidates(ReadOnlySpan<FixedAabb> boxes, FixedAabb region, FixedQ4816 skin, List<int> scratch) {
        ArgumentNullException.ThrowIfNull(argument: scratch);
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
                if (!m_cells.TryGetValue(key: (x, z), value: out var cell)) { continue; }
                foreach (var index in cell) {
                    if (boxes[index].Intersects(other: in reach)) {
                        scratch.Add(item: index);
                    }
                }
            }
        }
        scratch.Sort();
        var span = CollectionsMarshal.AsSpan(list: scratch);
        var count = 0;

        for (var read = 0; (read < span.Length); read++) {
            if ((count == 0) || (span[(count - 1)] != span[read])) { span[count++] = span[read]; }
        }
        return new FixedColliderCandidates(indices: span[..count], region: region);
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
