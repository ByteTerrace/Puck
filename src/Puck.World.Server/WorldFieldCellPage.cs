using Puck.Maths;

namespace Puck.World.Server;

// One field's cells as a stream holds them between deliveries: each held cell's raw value and a bit a held cell, grown to
// the highest cell set. A sampler holds the cells written over an interval in one; a restricted stream holds what it
// last handed its recipient in another.
internal sealed class WorldFieldCellPage {
    private long[] m_values = [];
    private ulong[] m_held = [];

    // How many cells are held, and the field's cell count once a dense run told it (zero before).
    public int Count { get; private set; }
    public int Cells { get; set; }
    // The held cells' values, by cell, and the held cells in ascending order.
    public ReadOnlySpan<long> Values => m_values;
    public BitWords.WordMembers Members => BitWords.Members(words: m_held);

    // Holds a cell's value; true when the cell was not held or held another value.
    public bool Set(int cell, long raw) {
        if (cell >= m_values.Length) {
            var length = Math.Max(val1: (cell + 1), val2: (2 * m_values.Length));

            Array.Resize(array: ref m_values, newSize: length);
            Array.Resize(array: ref m_held, newSize: BitWords.WordsFor(members: length));
        }
        ref var word = ref m_held[cell >> 6];
        var bit = (1UL << (cell & 63));

        if ((word & bit) == 0UL) {
            word |= bit;
            Count++;
        } else if (m_values[cell] == raw) {
            return false;
        }
        m_values[cell] = raw;
        return true;
    }
    // Lets every cell go, keeping the storage.
    public void Clear() {
        if (Count == 0) { return; }
        Array.Clear(array: m_held);
        Count = 0;
    }
}
