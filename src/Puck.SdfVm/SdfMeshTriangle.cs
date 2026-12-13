using System.Numerics;

using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

// Shared nearest-point primitive for the offline bake audit, the retained live scene and the trace judge.
internal static class SdfMeshTriangle {
    // A triangle's three corners.
    public static (Vector3 A, Vector3 B, Vector3 C) Corners(ReadOnlySpan<uint> indices, ReadOnlySpan<Vector3> positions, int triangle) =>
        (positions[((int)indices[(3 * triangle)])], positions[((int)indices[((3 * triangle) + 1)])], positions[((int)indices[((3 * triangle) + 2)])]);
    // The point of a triangle nearest p, by the triangle's Voronoi regions.
    public static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c) {
        var ab = (b - a);
        var ac = (c - a);
        var ap = (p - a);
        var d1 = Vector3.Dot(vector1: ab, vector2: ap);
        var d2 = Vector3.Dot(vector1: ac, vector2: ap);

        if ((d1 <= 0f) && (d2 <= 0f)) { return a; }

        var bp = (p - b);
        var d3 = Vector3.Dot(vector1: ab, vector2: bp);
        var d4 = Vector3.Dot(vector1: ac, vector2: bp);

        if ((d3 >= 0f) && (d4 <= d3)) { return b; }

        var vc = ((d1 * d4) - (d3 * d2));

        if ((vc <= 0f) && (d1 >= 0f) && (d3 <= 0f)) { return (a + (ab * (d1 / (d1 - d3)))); }

        var cp = (p - c);
        var d5 = Vector3.Dot(vector1: ab, vector2: cp);
        var d6 = Vector3.Dot(vector1: ac, vector2: cp);

        if ((d6 >= 0f) && (d5 <= d6)) { return c; }

        var vb = ((d5 * d2) - (d1 * d6));

        if ((vb <= 0f) && (d2 >= 0f) && (d6 <= 0f)) { return (a + (ac * (d2 / (d2 - d6)))); }

        var va = ((d3 * d6) - (d5 * d4));

        if ((va <= 0f) && ((d4 - d3) >= 0f) && ((d5 - d6) >= 0f)) { return (b + ((c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6))))); }

        var denominator = (1f / ((va + vb) + vc));

        return ((a + (ab * (vb * denominator))) + (ac * (vc * denominator)));
    }
}
// A mesh's triangles bucketed by the cells of a uniform grid their boxes overlap, which answers the distance from a point
// to the nearest triangle within a reach. It keeps triangle numbers only: each query is handed the positions and indices
// it was built from. The buckets are one flat run of triangle numbers with each occupied cell's start, found through one
// open-addressed map from the cell's index in the mesh's cell box, all rented storage the grid returns when disposed: the
// trace judge builds two for every floor it checks, and a list per cell made most of a bake's small-object garbage.
// Within a cell its triangles stand in ascending order, so a query visits what a list per cell gave it. A grid is built in
// steps (Build), each given the mesh's planes and a budget, so the trace judge on a pool worker stops near its unit's bound
// (SdfMeshTraceJudge.Judging); a grid built with one unbounded call is the same grid, cell for cell and run for run.
internal sealed class SdfMeshTriangleGrid : IDisposable {
    // The cell visits a build's step makes between readings of its budget: a visit is a map probe and a count or a write.
    private const int VisitsPerCheck = 4096;

    private readonly float m_cellSize;
    private readonly int m_triangleCount;
    private (int X, int Y, int Z) m_low;
    private (int X, int Y, int Z) m_high;
    private long m_spanX;
    private long m_spanY;
    private readonly OwnedLongMap<int> m_cells;
    // Each occupied cell's first triangle in m_triangles, by the slot m_cells maps the cell to, then the run's end.
    private readonly OwnedBuffer<int> m_starts = new(allocator: null);
    private readonly OwnedBuffer<int> m_triangles = new(allocator: null);
    // The build: its phase, the triangle (or slot) its pass stands at, the mesh's box so far, and the first pass's counts,
    // which the starts phase turns into each run's next place for the second.
    private BuildPhase m_phase;
    private int m_cursor;
    private Vector3 m_boxLow;
    private Vector3 m_boxHigh;
    private OwnedBuffer<int>? m_counts;
    private int m_occupied;
    private int m_total;
    private int m_at;

    private enum BuildPhase { Box, Count, Starts, Lay, Built }

    // Builds the grid of a mesh's triangles at once.
    public SdfMeshTriangleGrid(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, float cellSize) : this(cellSize: cellSize, triangleCount: (indices.Length / 3)) {
        _ = Build(budget: Puck.Abstractions.Jobs.WorkBudget.Unbounded, indices: indices, positions: positions);
    }
    // An empty grid of a mesh of `triangleCount` triangles, which Build fills.
    public SdfMeshTriangleGrid(float cellSize, int triangleCount) {
        m_cellSize = cellSize;
        m_triangleCount = triangleCount;
        m_cells = new OwnedLongMap<int>(allocator: null, capacity: triangleCount);
    }

    // Builds the grid on from where the last step stopped, over the planes every step is given (the mesh it was made for),
    // until it is built or the budget is spent between triangles; true once built. The first pass finds the mesh's box,
    // the second numbers each occupied cell in the order a triangle first reaches it and counts its triangles, the counts
    // become the runs' starts, and the third lays each triangle into its cells' runs.
    public bool Build(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, Puck.Abstractions.Jobs.WorkBudget budget) {
        var visits = 0;

        // Whether the step stops after an item that made `cells` visits, before the next of `left` items: the budget is
        // read once each VisitsPerCheck visits, never before the step's first item.
        bool Stops(int cells, bool left) {
            visits += cells;
            if (!left || (visits < VisitsPerCheck)) { return false; }
            visits = 0;
            return budget.Spent;
        }

        if (m_phase == BuildPhase.Box) {
            while (m_cursor < m_triangleCount) {
                var (a, b, c) = SdfMeshTriangle.Corners(indices: indices, positions: positions, triangle: m_cursor);
                var cornerLow = Vector3.Min(value1: a, value2: Vector3.Min(value1: b, value2: c));
                var cornerHigh = Vector3.Max(value1: a, value2: Vector3.Max(value1: b, value2: c));

                m_boxLow = ((m_cursor == 0) ? cornerLow : Vector3.Min(value1: m_boxLow, value2: cornerLow));
                m_boxHigh = ((m_cursor == 0) ? cornerHigh : Vector3.Max(value1: m_boxHigh, value2: cornerHigh));
                if (Stops(cells: 1, left: (++m_cursor < m_triangleCount))) { return false; }
            }
            m_low = Cell(point: m_boxLow);
            m_high = Cell(point: m_boxHigh);
            m_spanX = (((long)m_high.X - m_low.X) + 1L);
            m_spanY = (((long)m_high.Y - m_low.Y) + 1L);
            m_counts = new OwnedBuffer<int>(allocator: null, capacity: Math.Max(val1: 16, val2: m_triangleCount));
            (m_phase, m_cursor) = (BuildPhase.Count, 0);
        }
        if (m_phase == BuildPhase.Count) {
            var counts = m_counts!;

            while (m_cursor < m_triangleCount) {
                var (cellLow, cellHigh) = CellsOf(indices: indices, positions: positions, triangle: m_cursor);

                for (var z = cellLow.Z; (z <= cellHigh.Z); z++) {
                    for (var y = cellLow.Y; (y <= cellHigh.Y); y++) {
                        for (var x = cellLow.X; (x <= cellHigh.X); x++) {
                            var key = Key(x: x, y: y, z: z);

                            if (!m_cells.TryGetValue(key: key, value: out var slot)) {
                                slot = m_occupied++;
                                m_cells.Add(key: key, value: slot);
                                counts.Add(item: 0);
                            }
                            counts[slot]++;
                            m_total = checked(m_total + 1);
                        }
                    }
                }
                if (Stops(cells: VisitsOf(high: cellHigh, low: cellLow), left: (++m_cursor < m_triangleCount))) { return false; }
            }
            m_starts.Resize(clear: false, length: (m_occupied + 1));
            m_triangles.Resize(clear: false, length: m_total);
            (m_phase, m_cursor, m_at) = (BuildPhase.Starts, 0, 0);
        }
        if (m_phase == BuildPhase.Starts) {
            var counts = m_counts!;

            while (m_cursor < m_occupied) {
                m_starts[m_cursor] = m_at;
                m_at += counts[m_cursor];
                counts[m_cursor] = m_starts[m_cursor];
                if (Stops(cells: 1, left: (++m_cursor < m_occupied))) { return false; }
            }
            m_starts[m_occupied] = m_at;
            (m_phase, m_cursor) = (BuildPhase.Lay, 0);
        }
        if (m_phase == BuildPhase.Lay) {
            var counts = m_counts!;

            while (m_cursor < m_triangleCount) {
                var (cellLow, cellHigh) = CellsOf(indices: indices, positions: positions, triangle: m_cursor);

                for (var z = cellLow.Z; (z <= cellHigh.Z); z++) {
                    for (var y = cellLow.Y; (y <= cellHigh.Y); y++) {
                        for (var x = cellLow.X; (x <= cellHigh.X); x++) {
                            _ = m_cells.TryGetValue(key: Key(x: x, y: y, z: z), value: out var slot);
                            m_triangles[counts[slot]++] = m_cursor;
                        }
                    }
                }
                if (Stops(cells: VisitsOf(high: cellHigh, low: cellLow), left: (++m_cursor < m_triangleCount))) { return false; }
            }
            m_counts!.Dispose();
            m_counts = null;
            m_phase = BuildPhase.Built;
        }
        return true;
    }
    // The cells of a triangle's box, at least one: the visits a pass over it makes.
    private static int VisitsOf((int X, int Y, int Z) low, (int X, int Y, int Z) high) =>
        (int)Math.Min(val1: int.MaxValue, val2: ((((long)high.X - low.X) + 1L) * (((long)high.Y - low.Y) + 1L) * (((long)high.Z - low.Z) + 1L)));

    // The distance to the nearest triangle within the reach, or the reach when none lies within it.
    public float Nearest(Vector3 point, float reach, ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices) {
        var low = Cell(point: (point - new Vector3(value: reach)));
        var high = Cell(point: (point + new Vector3(value: reach)));
        var nearest = reach;

        // No triangle reaches a cell outside the mesh's own cell box.
        for (var z = Math.Max(val1: low.Z, val2: m_low.Z); (z <= Math.Min(val1: high.Z, val2: m_high.Z)); z++) {
            for (var y = Math.Max(val1: low.Y, val2: m_low.Y); (y <= Math.Min(val1: high.Y, val2: m_high.Y)); y++) {
                for (var x = Math.Max(val1: low.X, val2: m_low.X); (x <= Math.Min(val1: high.X, val2: m_high.X)); x++) {
                    if (!m_cells.TryGetValue(key: Key(x: x, y: y, z: z), value: out var slot)) { continue; }
                    for (var at = m_starts[slot]; (at < m_starts[(slot + 1)]); at++) {
                        var (a, b, c) = SdfMeshTriangle.Corners(indices: indices, positions: positions, triangle: m_triangles[at]);

                        nearest = MathF.Min(x: nearest, y: Vector3.Distance(value1: point, value2: SdfMeshTriangle.Closest(a: a, b: b, c: c, p: point)));
                    }
                }
            }
        }

        return nearest;
    }

    // Frees the grid's native storage, a build's unfinished counts included.
    public void Dispose() {
        m_counts?.Dispose();
        m_counts = null;
        m_cells.Dispose();
        m_starts.Dispose();
        m_triangles.Dispose();
    }

    private ((int X, int Y, int Z) Low, (int X, int Y, int Z) High) CellsOf(ReadOnlySpan<uint> indices, ReadOnlySpan<Vector3> positions, int triangle) {
        var (a, b, c) = SdfMeshTriangle.Corners(indices: indices, positions: positions, triangle: triangle);

        return (Cell(point: Vector3.Min(value1: a, value2: Vector3.Min(value1: b, value2: c))), Cell(point: Vector3.Max(value1: a, value2: Vector3.Max(value1: b, value2: c))));
    }
    // A cell's index in the mesh's cell box, which every triangle's cells lie inside.
    private long Key(int x, int y, int z) => ((x - (long)m_low.X) + (m_spanX * ((y - (long)m_low.Y) + (m_spanY * (z - (long)m_low.Z)))));
    private (int X, int Y, int Z) Cell(Vector3 point) => SdfMeshLattice.CellOf(cell: new Vector3(value: m_cellSize), point: point);
}
