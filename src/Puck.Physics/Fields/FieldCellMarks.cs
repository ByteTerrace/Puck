using System.Numerics;
using Puck.Maths;

namespace Puck.Physics.Fields;

/// <summary>The cells of each field of one lattice marked since the marks were last cleared, a bit a cell, with each
/// field's count: what changed since a reader last looked. A lattice notes its own writes here for its next take, read in
/// cell order a word at a time; a reader that keeps products of a lattice's values (a scatter cell's stamp over its
/// footprint) asks whether a box of cells (<see cref="FieldCellRange"/>) holds a mark, a row of cells at a time, to redo
/// only the products whose cells moved.</summary>
public sealed class FieldCellMarks {
    private readonly ulong[][] m_words;
    private readonly int[] m_counts;
    private readonly int m_width;
    private readonly int m_layers;
    private readonly int m_cells;

    /// <summary>Initializes a new instance of the <see cref="FieldCellMarks"/> class shaped for a lattice, with no cell
    /// marked.</summary>
    /// <param name="lattice">The lattice whose cell indices (z, then layer, then x) the marks address.</param>
    /// <exception cref="ArgumentNullException"><paramref name="lattice"/> is <see langword="null"/>.</exception>
    public FieldCellMarks(FieldLattice lattice) : this(depth: (lattice ?? throw new ArgumentNullException(paramName: nameof(lattice))).Depth,
        fields: lattice.FieldCount, layers: lattice.Layers, width: lattice.Width) { }
    /// <summary>Initializes a new instance of the <see cref="FieldCellMarks"/> class for a lattice of a shape, with no cell
    /// marked.</summary>
    /// <param name="fields">The lattice's field count.</param>
    /// <param name="width">The lattice's width in cells.</param>
    /// <param name="layers">The lattice's layer count.</param>
    /// <param name="depth">The lattice's depth in cells.</param>
    public FieldCellMarks(int fields, int width, int layers, int depth) {
        m_width = width;
        m_layers = layers;
        m_cells = checked((width * layers) * depth);
        m_words = new ulong[fields][];
        m_counts = new int[fields];
        for (var field = 0; (field < fields); field++) { m_words[field] = new ulong[BitWords.WordsFor(members: m_cells)]; }
    }

    /// <summary>Returns how many cells of a field are marked.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <returns>The marked cell count.</returns>
    public int Count(int field) => m_counts[field];
    /// <summary>Returns the marked cells of a field in ascending order, read a word at a time.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <returns>The enumerator, usable in a <see langword="foreach"/>.</returns>
    public BitWords.WordMembers Members(int field) => BitWords.Members(words: m_words[field]);
    /// <summary>Marks one cell of a field.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="cell">The cell, inside the lattice.</param>
    public void Mark(int field, int cell) {
        ref var word = ref m_words[field][cell >> 6];
        var bit = (1UL << (cell & 63));

        if ((word & bit) != 0UL) { return; }
        word |= bit;
        m_counts[field]++;
    }
    /// <summary>Marks a run of cells of one field, a word at a time.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <param name="start">The run's first cell.</param>
    /// <param name="count">The run's cell count; the run lies inside the lattice.</param>
    public void MarkRun(int field, int start, int count) {
        var words = m_words[field];
        var end = (start + count);

        for (var at = start; (at < end);) {
            var span = Math.Min(val1: (64 - (at & 63)), val2: (end - at));
            var mask = ((span == 64) ? ulong.MaxValue : (((1UL << span) - 1UL) << (at & 63)));
            ref var word = ref words[at >> 6];

            m_counts[field] += BitOperations.PopCount(value: (mask & ~word));
            word |= mask;
            at += span;
        }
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
        if (m_counts[field] == 0) { return false; }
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
            if (m_counts[field] == 0) { continue; }
            Array.Clear(array: m_words[field]);
            m_counts[field] = 0;
        }
    }
}
