using Puck.Abstractions.Memory;

namespace Puck.State;

// A numeric column that keeps storage only for the rows it reaches, as ArenaColumnBuffer does, in native blocks: one
// OwnedBuffer per materialized row, from the arena's column storage. The column is registered with that storage as one
// block and frees its rows together; journal indices stay layout-relative and each row's values are indexed from the
// row's own start, so writing one timed cell never allocates clocks for every other row. A row's block follows its
// capacity in place where the allocator can, its new positions zero as an array's would be.
internal sealed class ArenaNumberColumn<T> : IDisposable where T : unmanaged {
    private readonly NativeStorage m_storage;
    private readonly ArenaColumn m_column;
    private readonly OwnedBuffer<T>?[] m_rows;
    private ArenaLayout m_layout;

    // A column over a layout, registered with the storage its rows are taken from.
    public static ArenaNumberColumn<T> Of(NativeStorage storage, ArenaLayout layout, ArenaColumn column) =>
        storage.Hold(held: new ArenaNumberColumn<T>(column: column, layout: layout, storage: storage));

    private ArenaNumberColumn(NativeStorage storage, ArenaLayout layout, ArenaColumn column) {
        m_storage = storage;
        m_column = column;
        m_layout = layout;
        m_rows = new OwnedBuffer<T>?[(layout.RowCount + 1)];
    }

    public bool HasRow(int row) => (m_rows[row] is not null);

    public T this[int index] {
        get {
            Address(index: index, row: out var row, position: out var position, size: out _);
            return (((m_rows[row] is { } values) && (position < values.Length)) ? values[position] : default);
        }
        set {
            Address(index: index, row: out var row, position: out var position, size: out var size);
            (m_rows[row] ??= OwnedBuffer<T>.OfLength(allocator: m_storage.Allocator, clear: true, length: size, observer: m_storage.Observer))[position] = value;
        }
    }

    public void ChangeLayout(ArenaLayout next) {
        m_layout = next;
        for (var row = 0; row < next.RowCount; row++) { ChangeRow(row: row); }
    }
    // One row's room changed in the layout this column reads: a cell column's values for the row follow its capacity,
    // and every other row's stay as they are, since they are indexed from the row's own start.
    public void ChangeRow(int row) {
        if ((m_rows[row] is { } values) && (ArenaColumns.Space(column: m_column) == ArenaIndexSpace.Cell) && (values.Length != m_layout[row].CellCapacity)) {
            values.Resize(length: m_layout[row].CellCapacity);
        }
    }
    // Frees every materialized row; the storage the column is registered with calls this once.
    public void Dispose() {
        for (var row = 0; (row < m_rows.Length); row++) {
            m_rows[row]?.Dispose();
            m_rows[row] = null;
        }
    }

    private void Address(int index, out int row, out int position, out int size) {
        row = m_layout.RowOf(column: m_column, index: index);
        if (row < 0) {
            row = m_layout.RowCount;
            position = index;
            size = m_layout.LaneRosterCount;
            return;
        }
        ref readonly var plan = ref m_layout[row];
        (position, size) = ArenaColumns.Space(column: m_column) switch {
            ArenaIndexSpace.Cell => ((index - plan.CellStart), plan.CellCapacity),
            ArenaIndexSpace.MaskWord => ((index - plan.MaskWordStart), (plan.MaskCount * 4)),
            ArenaIndexSpace.LaneSlot => ((index - plan.LaneSlotStart), plan.LaneCapacity),
            _ => (0, 1),
        };
    }
}
