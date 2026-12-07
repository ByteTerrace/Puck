namespace Puck.Abstractions.Gpu;

/// <summary>A bounded journal of changed table rows. Each consumer collects the frames after its own cursor through
/// an explicitly captured serial; a missing, expired or full frame requires a complete refresh. Runs may conservatively
/// include unchanged gaps when their fixed capacity coarsens them. The producer and consumers use one owning thread.</summary>
public sealed class GpuChangedRows {
    private readonly bool[] m_everything;
    private readonly GpuUploadRuns?[] m_frames;
    private readonly GpuUploadRuns?[]? m_reseats;
    private readonly long[] m_serials;
    private readonly int[] m_rows;
    private readonly int m_capacity;

    private int m_slot;

    /// <summary>Initializes a bounded row journal. Run storage is allocated only when a frame first owes rows, then
    /// reused when that frame's ring slot comes around again.</summary>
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
        m_frames = new GpuUploadRuns?[history];
        m_reseats = (trackReseats ? new GpuUploadRuns?[history] : null);
        m_serials = new long[history];
        m_rows = new int[history];
        if (reserveRuns) {
            for (var slot = 0; (slot < history); slot++) { m_frames[slot] = new GpuUploadRuns(capacity: capacity); }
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
            var bytes = (((((((long)m_everything.Length) * sizeof(bool)) + (((long)m_serials.Length) * sizeof(long))) +
                (((long)m_frames.Length) * IntPtr.Size)) + (((long)m_rows.Length) * sizeof(int))) + (((long)(m_reseats?.Length ?? 0)) * IntPtr.Size));

            for (var index = 0; (index < m_frames.Length); index++) {
                bytes += (m_frames[index]?.StorageBytes ?? 0L);
                bytes += (m_reseats?[index]?.StorageBytes ?? 0L);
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
        m_frames[m_slot]?.Clear();
        m_reseats?[m_slot]?.Clear();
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

        (m_frames[m_slot] ??= new GpuUploadRuns(capacity: m_capacity)).Add(length: count, start: start);
        if (reseat) { (m_reseats![m_slot] ??= new GpuUploadRuns(capacity: m_capacity)).Add(length: count, start: start); }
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
        m_frames[m_slot]?.Clear();
        m_reseats?[m_slot]?.Clear();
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

            if (!Fits(m_frames[slot], bound) || !Fits(rows: bound, runs: m_reseats?[slot])) { return false; }
        }
        for (var serial = since; (serial < through);) {
            serial++;
            var slot = ((int)(serial % m_frames.Length));

            into?.Append(m_frames[slot], rows);
            reseated?.Append(limit: rows, source: m_reseats?[slot]);
        }
        return true;
    }

    private static bool Fits(GpuUploadRuns? runs, int rows) {
        if (runs is null) { return true; }
        for (var run = 0; (run < runs.Count); run++) {
            if ((runs.Start(index: run) < 0) || (runs.Length(index: run) > (rows - runs.Start(index: run)))) { return false; }
        }
        return true;
    }
}
