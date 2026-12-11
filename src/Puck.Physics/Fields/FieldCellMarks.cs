using Puck.Maths;

namespace Puck.Physics.Fields;

/// <summary>The cells of each field of one lattice marked since the marks were last cleared, a bit a cell, answering
/// whether a box of cells (<see cref="FieldCellRange"/>) holds a mark a row of cells at a time: what a reader that keeps
/// products of a lattice's values (a scatter cell's stamp over its footprint) asks to redo only the products whose cells
/// moved.</summary>
public sealed class FieldCellMarks {
    private readonly ulong[][] m_words;
    // Whether each field holds a mark.
    private readonly bool[] m_marked;
    private readonly int m_width;
    private readonly int m_layers;
    private readonly int m_cells;

    /// <summary>Initializes a new instance of the <see cref="FieldCellMarks"/> class shaped for a lattice, with no cell
    /// marked.</summary>
    /// <param name="lattice">The lattice whose cell indices (z, then layer, then x) the marks address.</param>
    /// <exception cref="ArgumentNullException"><paramref name="lattice"/> is <see langword="null"/>.</exception>
    public FieldCellMarks(FieldLattice lattice) {
        ArgumentNullException.ThrowIfNull(argument: lattice);
        m_width = lattice.Width;
        m_layers = lattice.Layers;
        m_cells = lattice.CellCount;
        m_words = new ulong[lattice.FieldCount][];
        m_marked = new bool[lattice.FieldCount];
        for (var field = 0; (field < m_words.Length); field++) { m_words[field] = new ulong[BitWords.WordsFor(members: m_cells)]; }
    }

    /// <summary>Gets whether any cell of any field is marked.</summary>
    public bool Any => m_marked.AsSpan().Contains(value: true);

    /// <summary>Marks a run of cells of one field.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="start">The run's first cell.</param>
    /// <param name="count">The run's cell count; the run lies inside the lattice.</param>
    public void MarkRun(int field, int start, int count) {
        if (count <= 0) { return; }
        BitWords.AddRun(words: m_words[field], start: start, count: count);
        m_marked[field] = true;
    }
    /// <summary>Marks every cell of one field.</summary>
    /// <param name="field">The field ordinal.</param>
    public void MarkAll(int field) => MarkRun(count: m_cells, field: field, start: 0);
    /// <summary>Returns whether a box of one field's cells holds a mark, reading a word of each of the box's rows of
    /// cells at a time.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="range">The box, inside the lattice.</param>
    /// <returns><see langword="true"/> when a cell of the box is marked.</returns>
    public bool AnyIn(int field, in FieldCellRange range) {
        if (!m_marked[field]) { return false; }
        var words = m_words[field];
        var length = ((range.X1 - range.X0) + 1);

        for (var z = range.Z0; (z <= range.Z1); z++) {
            for (var y = range.Y0; (y <= range.Y1); y++) {
                var start = ((((z * m_layers) + y) * m_width) + range.X0);

                if (BitWords.NextMember(end: (start + length), from: start, words: words) >= 0) { return true; }
            }
        }
        return false;
    }
    /// <summary>Clears every mark.</summary>
    public void Clear() {
        for (var field = 0; (field < m_words.Length); field++) {
            if (!m_marked[field]) { continue; }
            Array.Clear(array: m_words[field]);
            m_marked[field] = false;
        }
    }
}
