namespace Puck.Maths;

/// <summary>Exact integer cell addressing and zero-bitset deduplication for items spanning axis-aligned cell boxes in a
/// bounded 3D grid. An item inserted into every cell of <c>[itemLow..itemHigh]</c> and queried over
/// <c>[queryLow..queryHigh]</c> meets <see cref="IsFirstVisit"/> at <c>max(queryLow, itemLow)</c> alone: once when the
/// boxes overlap, and at no cell when they do not.</summary>
public static class BoxCells3 {
    /// <summary>Clamps signed cell coordinates into <c>[0, dims - 1]</c> along each axis.</summary>
    /// <param name="dims">The grid dimensions, each positive.</param>
    /// <param name="cell">The cell coordinates to clamp.</param>
    /// <returns>The clamped coordinates inside the grid.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension of <paramref name="dims"/> is zero or negative.</exception>
    public static (int X, int Y, int Z) Clamp((int X, int Y, int Z) dims, (int X, int Y, int Z) cell) {
        ValidateDims(dims: dims);

        return (
            Math.Clamp(value: cell.X, min: 0, max: (dims.X - 1)),
            Math.Clamp(value: cell.Y, min: 0, max: (dims.Y - 1)),
            Math.Clamp(value: cell.Z, min: 0, max: (dims.Z - 1))
        );
    }
    /// <summary>Returns the linear cell index in X-fastest order: <c>x + dims.X * (y + dims.Y * z)</c>.</summary>
    /// <param name="dims">The grid dimensions, each positive.</param>
    /// <param name="cell">The cell coordinates inside <c>[0, dims - 1]</c>.</param>
    /// <returns>The non-negative linear cell index.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A dimension is non-positive or a coordinate lies outside the grid.</exception>
    /// <exception cref="OverflowException">The linear index or grid size exceeds <see cref="int.MaxValue"/>.</exception>
    public static int IndexOf((int X, int Y, int Z) dims, (int X, int Y, int Z) cell) {
        ValidateDims(dims: dims);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)cell.X, other: (uint)dims.X, paramName: nameof(cell));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)cell.Y, other: (uint)dims.Y, paramName: nameof(cell));
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: (uint)cell.Z, other: (uint)dims.Z, paramName: nameof(cell));
        _ = checked(dims.X * dims.Y * dims.Z);

        return checked(cell.X + (dims.X * (cell.Y + (dims.Y * cell.Z))));
    }
    /// <summary>Returns the linear index of <c>(x, y, z)</c> in X-fastest order, <c>x + width * (y + height * z)</c>,
    /// unchecked: the hot-path form of <see cref="IndexOf"/> for a caller whose grid already holds the cell (a lattice's
    /// sample, a cell's sign block).</summary>
    /// <param name="x">The X coordinate, in <c>[0, width)</c>.</param>
    /// <param name="y">The Y coordinate, in <c>[0, height)</c>.</param>
    /// <param name="z">The Z coordinate.</param>
    /// <param name="width">The grid's extent along X.</param>
    /// <param name="height">The grid's extent along Y.</param>
    /// <returns>The linear index.</returns>
    [System.Runtime.CompilerServices.MethodImpl(methodImplOptions: System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    public static int Flatten(int x, int y, int z, int width, int height) => (x + (width * (y + (height * z))));
    /// <summary>Returns whether <paramref name="cell"/> is the unique first overlapping cell <c>max(queryLow, itemLow)</c>
    /// of an item spanning from <paramref name="itemLow"/> and a query starting at <paramref name="queryLow"/>.</summary>
    /// <param name="cell">The cell currently visited by the query.</param>
    /// <param name="queryLow">The inclusive low corner of the query's cell range.</param>
    /// <param name="itemLow">The inclusive low corner of the item's cell range.</param>
    /// <returns><see langword="true"/> at the single cell where the query first meets the item.</returns>
    public static bool IsFirstVisit((int X, int Y, int Z) cell, (int X, int Y, int Z) queryLow, (int X, int Y, int Z) itemLow) =>
        ((cell.X == Math.Max(val1: queryLow.X, val2: itemLow.X)) &&
        (cell.Y == Math.Max(val1: queryLow.Y, val2: itemLow.Y)) &&
        (cell.Z == Math.Max(val1: queryLow.Z, val2: itemLow.Z)));
    /// <summary>Returns the cells of the box from <paramref name="low"/> to <paramref name="high"/>, inclusive along each
    /// axis, in X-fastest order. A box whose high corner lies below its low corner along any axis holds no cell.</summary>
    /// <param name="low">The box's inclusive low corner.</param>
    /// <param name="high">The box's inclusive high corner.</param>
    /// <returns>The box's cells, which <see langword="foreach"/> enumerates without allocating.</returns>
    public static RangeCells Range((int X, int Y, int Z) low, (int X, int Y, int Z) high) => new(high: high, low: low);

    /// <summary>The cells of an inclusive box in X-fastest order (<see cref="Range"/>), and their enumerator.</summary>
    public struct RangeCells {
        private readonly int m_lowX;
        private readonly int m_lowY;
        private readonly int m_highX;
        private readonly int m_highY;
        private readonly int m_highZ;
        private int m_x;
        private int m_y;
        private int m_z;

        internal RangeCells((int X, int Y, int Z) low, (int X, int Y, int Z) high) {
            (m_lowX, m_lowY, m_highX, m_highY, m_highZ) = (low.X, low.Y, high.X, high.Y, high.Z);
            // An empty box starts at its high corner, from which the first step passes the end of every axis.
            (m_x, m_y, m_z) = (((high.X < low.X) || (high.Y < low.Y) || (high.Z < low.Z)) ? high : ((low.X - 1), low.Y, low.Z));
        }

        /// <summary>Gets the cell the enumeration stands at.</summary>
        public readonly (int X, int Y, int Z) Current => (m_x, m_y, m_z);

        /// <summary>Returns the box as its own enumerator, standing before its first cell.</summary>
        /// <returns>A copy of the box.</returns>
        public readonly RangeCells GetEnumerator() => this;
        /// <summary>Steps to the next cell, X fastest.</summary>
        /// <returns><see langword="true"/> while the box holds a cell not yet visited.</returns>
        public bool MoveNext() {
            if (++m_x <= m_highX) { return true; }
            m_x = m_lowX;
            if (++m_y <= m_highY) { return true; }
            m_y = m_lowY;

            return (++m_z <= m_highZ);
        }
    }

    private static void ValidateDims((int X, int Y, int Z) dims) {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value: dims.X, other: 0, paramName: nameof(dims));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value: dims.Y, other: 0, paramName: nameof(dims));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value: dims.Z, other: 0, paramName: nameof(dims));
    }
}
