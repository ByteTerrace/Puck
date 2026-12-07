using System.Runtime.InteropServices;

namespace Puck.SdfVm;

/// <summary>
/// A window of a world's ground lattice as a frame carries it: the height of the highest surface over every column of a
/// rectangle of world columns, which the render passes read to tell what stands over a point (a particle that lands, a
/// shading program's <c>surface.overhead</c>). Presentation only, and immutable: a producer hands the frame a new
/// instance when a height or the window changes (<see cref="SdfFrameContent.Ground"/>), and the frame's sampled table
/// packs it again only then (<see cref="SdfFrameSampled"/>'s ground layout, <c>frame/sdf-ground-lattice.hlsli</c>).
/// </summary>
public sealed class SdfGroundLattice {
    private readonly float[] m_heights;

    /// <summary>Initializes a new instance of the <see cref="SdfGroundLattice"/> class, copying the heights.</summary>
    /// <param name="minX">The window's west edge, in metres.</param>
    /// <param name="minZ">The window's north edge, in metres.</param>
    /// <param name="cell">The edge of one column, in metres; positive.</param>
    /// <param name="columns">The columns east, at least one.</param>
    /// <param name="rows">The columns south, at least one.</param>
    /// <param name="heights">Each column's height in metres, a row at a time from the north, west first:
    /// <paramref name="columns"/> times <paramref name="rows"/> of them. A column no surface stands in, or whose height
    /// is not yet known, is NaN, and reads as <see cref="SdfFrameSampled.GroundNone"/>.</param>
    /// <exception cref="ArgumentOutOfRangeException">The column edge is not positive, a count is below one, or the
    /// heights are not one a column.</exception>
    public SdfGroundLattice(float minX, float minZ, float cell, int columns, int rows, ReadOnlySpan<float> heights) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: cell);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: columns, other: 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: rows, other: 1);
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: heights.Length, other: checked(columns * rows));
        MinX = minX;
        MinZ = minZ;
        Cell = cell;
        Columns = columns;
        Rows = rows;
        m_heights = heights.ToArray();
        Highest = SdfFrameSampled.GroundNone;
        for (var index = 0; (index < m_heights.Length); index++) {
            if (!float.IsFinite(f: m_heights[index])) { m_heights[index] = SdfFrameSampled.GroundNone; }
            Highest = MathF.Max(x: Highest, y: m_heights[index]);
        }
    }

    /// <summary>Gets the window's west edge, in metres.</summary>
    public float MinX { get; }
    /// <summary>Gets the window's north edge, in metres.</summary>
    public float MinZ { get; }
    /// <summary>Gets the edge of one column, in metres.</summary>
    public float Cell { get; }
    /// <summary>Gets the columns east.</summary>
    public int Columns { get; }
    /// <summary>Gets the columns south.</summary>
    public int Rows { get; }
    /// <summary>Gets each column's height, a row at a time from the north, west first;
    /// <see cref="SdfFrameSampled.GroundNone"/> where no surface stands.</summary>
    public ReadOnlySpan<float> Heights => m_heights;
    /// <summary>Gets the height of the window's highest surface; <see cref="SdfFrameSampled.GroundNone"/> where no column
    /// holds one.</summary>
    public float Highest { get; }
    /// <summary>Gets the words the window takes in the frame's sampled table.</summary>
    public int Words => (SdfFrameSampled.GroundHeaderWords + m_heights.Length);

    /// <summary>Returns the height of the highest surface over a point's column.</summary>
    /// <param name="x">The point's X, in metres.</param>
    /// <param name="z">The point's Z, in metres.</param>
    /// <returns>The height, or <see cref="SdfFrameSampled.GroundNone"/> outside the window or where no surface
    /// stands.</returns>
    public float HeightAt(float x, float z) {
        var column = MathF.Floor(x: ((x - MinX) / Cell));
        var row = MathF.Floor(x: ((z - MinZ) / Cell));

        return (((column >= 0f) && (row >= 0f) && (column < Columns) && (row < Rows)) ? m_heights[((((int)row) * Columns) + ((int)column))] : SdfFrameSampled.GroundNone);
    }
    /// <summary>Writes the window's words (<see cref="SdfFrameSampled"/>'s ground layout).</summary>
    /// <param name="words">The window's <see cref="Words"/> words.</param>
    public void Write(Span<uint> words) {
        var floats = MemoryMarshal.Cast<uint, float>(span: words);

        floats[SdfFrameSampled.GroundMinXWord] = MinX;
        floats[SdfFrameSampled.GroundMinZWord] = MinZ;
        floats[SdfFrameSampled.GroundCellWord] = Cell;
        words[SdfFrameSampled.GroundColumnsWord] = (uint)Columns;
        words[SdfFrameSampled.GroundRowsWord] = (uint)Rows;
        floats[SdfFrameSampled.GroundHighestWord] = Highest;
        m_heights.CopyTo(destination: floats.Slice(start: SdfFrameSampled.GroundHeaderWords, length: m_heights.Length));
    }
}
