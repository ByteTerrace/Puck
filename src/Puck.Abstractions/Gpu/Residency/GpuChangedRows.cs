using System.Runtime.CompilerServices;

namespace Puck.Abstractions.Gpu;

/// <summary>A bounded journal of changed table rows. Each consumer collects the frames after its own cursor through
/// an explicitly captured serial; a missing, expired or full frame requires a complete refresh. Runs may conservatively
/// include unchanged gaps when their fixed capacity coarsens them. The producer and consumers use one owning thread.</summary>
public sealed class GpuChangedRows {
    private readonly bool[] m_everything;
    private readonly FrameRuns[] m_frames;
    private readonly FrameRuns[]? m_reseats;
    private readonly long[] m_serials;
    private readonly int[] m_rows;
    private readonly int m_capacity;

    private int m_slot;

    /// <summary>Initializes a bounded row journal. Each frame slot holds a contiguous span inline. A slot that
    /// needs disjoint runs retains their storage for later frames.</summary>
    /// <param name="history">The number of retained frame slots.</param>
    /// <param name="capacity">The maximum changed runs per frame, before conservative coarsening.</param>
    /// <param name="trackReseats">Whether to retain a separate stream of rows whose interpretation changed.</param>
    /// <param name="stableRows">Whether row addresses retain their meaning across extent changes. Removed suffixes
    /// are consumed by extent; journal runs are bounded to the captured endpoint.</param>
    /// <param name="reserveRuns">Whether to allocate the changed runs for every history slot at construction.</param>
    public GpuChangedRows(int history = 64, int capacity = GpuRegion.MaxCopyRuns, bool trackReseats = false, bool stableRows = false, bool reserveRuns = false) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: history, other: 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: capacity, other: 2);
        m_capacity = capacity;
        StableRows = stableRows;
        m_everything = new bool[history];
        m_frames = new FrameRuns[history];
        m_reseats = (trackReseats ? new FrameRuns[history] : null);
        m_serials = new long[history];
        m_rows = new int[history];
        if (reserveRuns) {
            for (var slot = 0; (slot < history); slot++) { m_frames[slot] = new FrameRuns(capacity: capacity); }
        }
        Reader = new(owner: this);
    }

    /// <summary>Gets the stable read-only face to publish to consumers.</summary>
    public GpuRowChanges Reader { get; }

    internal bool StableRows { get; }

    /// <summary>Gets the latest produced serial, starting at one; zero before the first frame.</summary>
    public long Serial { get; private set; }
    /// <summary>Gets the latest frame's table row count.</summary>
    public int RowCount { get; private set; }
    /// <summary>Gets whether the latest frame owes the entire table.</summary>
    public bool Everything => m_everything[m_slot];
    /// <summary>Gets logical retained array payload bytes, including allocated run storage but excluding object and
    /// array headers. This is storage attribution, not a physical allocation claim.</summary>
    public long StorageBytes {
        get {
            var bytes = (((long)m_frames.Length) * (sizeof(bool) + sizeof(long) + sizeof(int)));

            for (var index = 0; (index < m_frames.Length); index++) {
                bytes += m_frames[index].StorageBytes;
                bytes += (m_reseats?[index].StorageBytes ?? 0L);
            }
            return bytes;
        }
    }

    /// <summary>Starts the next frame, clearing that ring slot's previous runs without freeing their storage.</summary>
    /// <param name="everything">Whether consumers must refresh every row for this frame.</param>
    /// <param name="rows">The table's current row count.</param>
    public void Begin(bool everything, int rows) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: rows);
        Serial = checked((Serial + 1L));
        m_slot = ((int)(Serial % m_frames.Length));
        m_everything[m_slot] = everything;
        m_frames[m_slot].Clear();
        m_reseats?[m_slot].Clear();
        m_serials[m_slot] = Serial;
        m_rows[m_slot] = rows;
        RowCount = rows;
    }
    /// <summary>Owes rows of the current frame, optionally reseating their previous interpretation. A frame already
    /// owing everything needs no run storage.</summary>
    /// <param name="start">The first row.</param>
    /// <param name="count">The number of rows; zero or less records nothing.</param>
    /// <param name="reseat">Whether these rows also start a new interpretation.</param>
    /// <exception cref="InvalidOperationException">No frame began, or reseats were requested without tracking them.</exception>
    public void Owe(int start, int count, bool reseat = false) {
        if (count <= 0) { return; }
        if (Serial == 0) { throw new InvalidOperationException(message: "Begin a frame before owing its rows."); }
        if (reseat && (m_reseats is null)) { throw new InvalidOperationException(message: "This row journal does not track reseats."); }
        ArgumentOutOfRangeException.ThrowIfNegative(value: start);
        if (count > (RowCount - start)) { throw new ArgumentOutOfRangeException(paramName: nameof(count), message: "An owed range must lie inside the current table."); }
        if (Everything) { return; }

        m_frames[m_slot].Add(capacity: m_capacity, count: count, start: start);
        if (reseat) { m_reseats![m_slot].Add(capacity: m_capacity, count: count, start: start); }
    }
    /// <summary>Lengthens the current frame's table, for a producer whose table grew after the frame began: the frame then
    /// owes every row, since no consumer holds a row past the extent it last read.</summary>
    /// <param name="rows">The table's new row count, no fewer than <see cref="RowCount"/>; the same count changes nothing.</param>
    /// <exception cref="InvalidOperationException">No frame began.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="rows"/> is fewer than <see cref="RowCount"/>.</exception>
    public void Grow(int rows) {
        if (Serial == 0) { throw new InvalidOperationException(message: "Begin a frame before growing its table."); }
        ArgumentOutOfRangeException.ThrowIfLessThan(value: rows, other: RowCount);
        if (rows == RowCount) { return; }

        m_rows[m_slot] = rows;
        RowCount = rows;
        m_everything[m_slot] = true;
        m_frames[m_slot].Clear();
        m_reseats?[m_slot].Clear();
    }

    /// <summary>Collects the conservative union of rows changed in <c>(since, through]</c>. Clears the supplied changed output,
    /// appends reseats without clearing them, and changes neither consumer cursor. On failure the supplied changed output is
    /// empty and reseats are untouched: the consumer must refresh the complete table.</summary>
    /// <param name="since">The serial the consumer last consumed.</param>
    /// <param name="through">The serial captured with the table being consumed.</param>
    /// <param name="rows">The captured table extent; every returned run must fit it.</param>
    /// <param name="into">The changed-row output, cleared on entry, or null when only reseats are needed.</param>
    /// <param name="reseated">Optional reseat output, appended on success.</param>
    /// <returns>Whether the entire requested window is retained and incremental.</returns>
    internal bool TryCollect(long since, long through, int rows, GpuUploadRuns? into, GpuUploadRuns? reseated = null) {
        into?.Clear();
        if ((since < 0L) || (through < since) || (through > Serial)) { return false; }
        if (Serial == 0L) { return ((since == 0L) && (through == 0L)); }
        if ((since <= 0L) || ((Serial - since) >= m_frames.Length)) { return false; }
        if (m_serials[((int)(through % m_frames.Length))] != through) { return false; }
        if (m_rows[((int)(through % m_frames.Length))] != rows) { return false; }

        // Validate first: a later full or missing frame must not append partial reseats to the caller's live set.
        for (var serial = since; (serial < through);) {
            serial++;
            var slot = ((int)(serial % m_frames.Length));

            if ((m_serials[slot] != serial) || m_everything[slot]) { return false; }
            var bound = (StableRows ? m_rows[slot] : rows);

            if (!m_frames[slot].Fits(rows: bound) || ((m_reseats is not null) && !m_reseats[slot].Fits(rows: bound))) { return false; }
        }
        for (var serial = since; (serial < through);) {
            serial++;
            var slot = ((int)(serial % m_frames.Length));

            if (into is not null) { m_frames[slot].AppendTo(into: into, rows: rows); }
            if (reseated is not null) { m_reseats?[slot].AppendTo(into: reseated, rows: rows); }
        }
        return true;
    }

    // Most frames move a single owner. The first move can hit a previously idle history slot long after startup.
    // Keep an empty or contiguous half-open range here until a gap needs the sorted, bounded run set.
    private struct FrameRuns {
        private GpuUploadRuns? m_runs;
        private int m_start;
        private int m_end;

        public FrameRuns(int capacity) => m_runs = new GpuUploadRuns(capacity: capacity);

        public readonly long StorageBytes => (Unsafe.SizeOf<FrameRuns>() + (m_runs?.StorageBytes ?? 0L));

        public void Clear() {
            m_start = m_end = 0;
            m_runs?.Clear();
        }

        public void Add(int capacity, int count, int start) {
            if (m_runs is null) {
                var end = (start + count);

                if (m_end == 0) {
                    m_start = start;
                    m_end = end;
                    return;
                }
                if ((start <= m_end) && (end >= m_start)) {
                    m_start = Math.Min(m_start, start);
                    m_end = Math.Max(m_end, end);
                    return;
                }

                m_runs = new GpuUploadRuns(capacity: capacity);
                m_runs.Add(start: m_start, length: (m_end - m_start));
            }
            m_runs.Add(start: start, length: count);
        }

        public readonly bool Fits(int rows) {
            if (m_runs is null) { return (m_end <= rows); }
            for (var run = 0; (run < m_runs.Count); run++) {
                if ((m_runs.Start(index: run) < 0) || (m_runs.Length(index: run) > (rows - m_runs.Start(index: run)))) { return false; }
            }
            return true;
        }

        public readonly void AppendTo(GpuUploadRuns into, int rows) {
            if (m_runs is not null) { into.Append(limit: rows, source: m_runs); }
            else if (m_end > m_start) { into.Add(start: m_start, length: (Math.Min(m_end, rows) - m_start)); }
        }
    }
}
