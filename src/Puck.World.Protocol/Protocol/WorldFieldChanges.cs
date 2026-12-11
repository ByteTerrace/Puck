using Puck.Abstractions.Memory;

namespace Puck.World.Protocol;

/// <summary>One physical field a stream's lattice runs name: its region's topology identity and its field's row
/// identity, which is unique across the world's rows.</summary>
/// <param name="Region">The physical region's authored name.</param>
/// <param name="Field">The field's row name.</param>
public readonly record struct WorldFieldAddress(string Region, string Field);

/// <summary>The physical fields a stream's lattice runs name by ordinal (<see cref="WorldFieldRun.Field"/>), each once,
/// in ordinal order. An authority's catalog lists every field of its regions, region by region in the order its document
/// declares them, and stands for as long as its population, whose regions never change after their first install; a
/// stream that withholds fields carries a catalog of its own listing only fields it disclosed. A reader resolves each
/// address against the document it holds once a catalog, so applying a run costs an array index, never a name.</summary>
public sealed class WorldFieldCatalog {
    private readonly WorldFieldAddress[] m_addresses;

    /// <summary>Initializes a new instance of the <see cref="WorldFieldCatalog"/> class over its addresses.</summary>
    /// <param name="addresses">The addresses, in ordinal order; copied.</param>
    public WorldFieldCatalog(ReadOnlySpan<WorldFieldAddress> addresses) => m_addresses = addresses.ToArray();

    /// <summary>Gets the catalog that names no field.</summary>
    public static WorldFieldCatalog Empty { get; } = new(addresses: []);

    /// <summary>Gets how many fields the catalog names.</summary>
    public int Count => m_addresses.Length;
    /// <summary>Gets the addresses, in ordinal order.</summary>
    public ReadOnlySpan<WorldFieldAddress> Addresses => m_addresses;

    /// <summary>Gets the address of one ordinal.</summary>
    /// <param name="ordinal">The field ordinal.</param>
    /// <returns>The address.</returns>
    public WorldFieldAddress this[int ordinal] => m_addresses[ordinal];

    /// <summary>Returns a catalog naming these fields followed by one more.</summary>
    /// <param name="address">The appended address, whose ordinal is this catalog's <see cref="Count"/>.</param>
    /// <returns>The longer catalog; this one is unchanged.</returns>
    public WorldFieldCatalog Append(WorldFieldAddress address) {
        var addresses = new WorldFieldAddress[(m_addresses.Length + 1)];

        m_addresses.CopyTo(array: addresses, index: 0);
        addresses[^1] = address;
        return new WorldFieldCatalog(addresses: addresses);
    }
}

/// <summary>The cells of one field a snapshot carries: a dense plane of every cell in cell order, or a sparse list of
/// cells in ascending order. Offsets index the owning <see cref="WorldFieldChanges"/>' columns.</summary>
/// <param name="Field">The field's ordinal in the stream's <see cref="WorldFieldCatalog"/>.</param>
/// <param name="Count">How many cells the run carries; a dense run carries every cell of its field.</param>
/// <param name="ValueStart">The run's first value in <see cref="WorldFieldChanges.Values"/>.</param>
/// <param name="CellStart">The run's first cell index in <see cref="WorldFieldChanges.Cells"/>, or -1 for a dense run,
/// whose value <c>i</c> is cell <c>i</c>.</param>
public readonly record struct WorldFieldRun(int Field, int Count, int ValueStart, int CellStart = -1) {
    /// <summary>Gets whether the run is a dense plane of every cell of its field.</summary>
    public bool Dense => (CellStart < 0);
}

/// <summary>The lattice cells one snapshot moved, as runs keyed by field ordinal over two columns: the runs' cell
/// indices (sparse runs only) and their raw Q48.16 values. Every field appears in at most one run, and a sparse run's
/// cells ascend.</summary>
/// <param name="Catalog">The catalog the runs' ordinals name, or <see langword="null"/> when the stream's catalog is
/// the one its last snapshot carried: a stream sends its catalog once a generation and again whenever it changes,
/// and with every full image.</param>
/// <param name="Runs">The runs.</param>
/// <param name="Cells">The sparse runs' cell indices.</param>
/// <param name="Values">The runs' raw values.</param>
/// <param name="Full">Whether the runs start the reader's image over: from an authority, every cell of every field (a
/// primer or a resync); from a stream that discloses only some of what it reads, the stream's own start or restart,
/// with every cell it discloses, whatever the authority's resyncs.</param>
/// <param name="Serial">The authority's tick-stream serial these runs were taken at, or zero for runs that are not one
/// of the authority's own tick takes (a sampled, disclosed or decoded stream's). A tick take moves the serial once; a
/// primer carries the serial of the last tick take its values include. Readers in one process that are handed the
/// authority's own runs apply them once by it (<see cref="Puck.World.Client.WorldFieldImage"/>); no wire carries it.</param>
/// <param name="Sequence">The authority's take sequence: every take, a primer's included, takes the next within the
/// catalog's life (an authority renews its catalog before the sequence or the serial could wrap), so full images are
/// ordered by when they were taken, and two at one serial (a primer after a restore, or after writes since the last
/// tick take) are told apart. Zero beside a zero serial; no wire carries it.</param>
/// <param name="Primer">Whether the runs are a primer: every cell, taken for one reader that starts its image over (an
/// attach, a cut), as opposed to a take every reader of the stream shares. A stream that discloses only some of what
/// it reads starts its own image over on a primer and on nothing else. No wire carries it.</param>
/// <remarks>The columns are borrowed: whoever built them reuses them for its next snapshot, so a consumer copies what it
/// keeps.</remarks>
public readonly record struct WorldFieldChanges(
    WorldFieldCatalog? Catalog,
    ReadOnlyMemory<WorldFieldRun> Runs,
    ReadOnlyMemory<int> Cells,
    ReadOnlyMemory<long> Values,
    bool Full = false,
    long Serial = 0L,
    long Sequence = 0L,
    bool Primer = false
) {
    /// <summary>Gets whether the snapshot moved no lattice cell.</summary>
    public bool IsEmpty => Runs.IsEmpty;

    /// <summary>Returns the changes a list of cell writes makes, under a catalog of the fields they name in the order
    /// each is first named: one sparse run a field, its cells ascending, the last write of a cell winning. A writer that
    /// is not an authority's tick (a tool, a fixture) builds its runs here.</summary>
    /// <param name="writes">The writes: each field's address, the lattice cell and its raw Q48.16 value.</param>
    /// <param name="full">Whether the writes carry every cell the stream discloses.</param>
    /// <returns>The changes, over newly allocated columns.</returns>
    public static WorldFieldChanges Of(ReadOnlySpan<(WorldFieldAddress Field, int Cell, long Raw)> writes, bool full = false) {
        var addresses = new List<WorldFieldAddress>();
        var cells = new List<SortedDictionary<int, long>>();

        foreach (var (field, cell, raw) in writes) {
            var ordinal = addresses.IndexOf(item: field);

            if (ordinal < 0) {
                ordinal = addresses.Count;
                addresses.Add(item: field);
                cells.Add(item: []);
            }
            cells[ordinal][cell] = raw;
        }

        var buffer = new WorldFieldChangeBuffer();

        for (var ordinal = 0; (ordinal < addresses.Count); ordinal++) {
            var values = buffer.AppendSparse(cells: out var indices, count: cells[ordinal].Count, field: ordinal);
            var index = 0;

            foreach (var (cell, raw) in cells[ordinal]) {
                indices[index] = cell;
                values[index++] = raw;
            }
        }
        return buffer.ToChanges(catalog: new WorldFieldCatalog(addresses: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: addresses)), full: full);
    }
    /// <summary>Gets how many cells the runs carry.</summary>
    public int CellCount => Values.Length;
}

/// <summary>Reusable columns a <see cref="WorldFieldChanges"/> is built into: runs are appended in ordinal order, each
/// with its cells and values, and the result borrows the columns until the next <see cref="Clear"/>.</summary>
public sealed class WorldFieldChangeBuffer {
    private WorldFieldRun[] m_runs = [];
    private int[] m_cells = [];
    private long[] m_values = [];
    private int m_runCount;
    private int m_cellCount;
    private int m_valueCount;

    /// <summary>Gets the bytes the columns retain, excluding array headers.</summary>
    public long StorageBytes => ((((long)m_runs.Length) * 16L) + (((long)m_cells.Length) * sizeof(int))) + (((long)m_values.Length) * sizeof(long));
    /// <summary>Gets how many cells the runs appended since the last <see cref="Clear"/> carry.</summary>
    public int CellCount => m_valueCount;

    /// <summary>Forgets every run, keeping the columns' storage.</summary>
    public void Clear() {
        m_runCount = 0;
        m_cellCount = 0;
        m_valueCount = 0;
    }
    /// <summary>Appends a dense run and returns its value column for the caller to fill.</summary>
    /// <param name="field">The field ordinal, which no run appended since the last <see cref="Clear"/> names.</param>
    /// <param name="count">The field's cell count.</param>
    /// <returns>The run's values, one a cell in cell order.</returns>
    public Span<long> AppendDense(int field, int count) {
        ArrayCapacity.EnsureLength(ref m_values, checked(m_valueCount + count));
        AddRun(run: new WorldFieldRun(Field: field, Count: count, ValueStart: m_valueCount));

        var values = m_values.AsSpan(start: m_valueCount, length: count);

        m_valueCount += count;
        return values;
    }
    /// <summary>Appends a sparse run of at most <paramref name="count"/> cells and returns its columns for the caller to
    /// fill in ascending cell order; <see cref="TrimLast"/> shortens it when fewer are written.</summary>
    /// <param name="field">The field ordinal, which no run appended since the last <see cref="Clear"/> names.</param>
    /// <param name="count">The most cells the run carries.</param>
    /// <param name="cells">The run's cell indices.</param>
    /// <returns>The run's values, one a cell.</returns>
    public Span<long> AppendSparse(int field, int count, out Span<int> cells) {
        ArrayCapacity.EnsureLength(ref m_values, checked(m_valueCount + count));
        ArrayCapacity.EnsureLength(ref m_cells, checked(m_cellCount + count));
        AddRun(run: new WorldFieldRun(Field: field, Count: count, ValueStart: m_valueCount, CellStart: m_cellCount));
        cells = m_cells.AsSpan(start: m_cellCount, length: count);

        var values = m_values.AsSpan(start: m_valueCount, length: count);

        m_cellCount += count;
        m_valueCount += count;
        return values;
    }
    /// <summary>Shortens the last run appended, which is sparse, to its first <paramref name="count"/> cells, dropping it
    /// when none remain.</summary>
    /// <param name="count">The cells the run keeps, no more than it holds.</param>
    /// <exception cref="InvalidOperationException">No run was appended, or the last is dense.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or more than the run
    /// holds.</exception>
    public void TrimLast(int count) {
        ref var run = ref LastSparse();
        var dropped = (run.Count - count);

        if ((dropped < 0) || (count < 0)) { throw new ArgumentOutOfRangeException(paramName: nameof(count)); }
        m_valueCount -= dropped;
        m_cellCount -= dropped;
        if (count == 0) {
            m_runCount--;
            return;
        }
        run = run with { Count = count };
    }
    /// <summary>Turns the last run appended, a sparse run whose cells are every cell of its field in order, into a dense
    /// plane of the same values.</summary>
    /// <exception cref="InvalidOperationException">No run was appended, or the last is dense.</exception>
    public void DensifyLast() {
        ref var run = ref LastSparse();

        m_cellCount -= run.Count;
        run = run with { CellStart = -1 };
    }
    /// <summary>Gives the last run appended, which is sparse, another field ordinal.</summary>
    /// <param name="field">The field ordinal.</param>
    /// <exception cref="InvalidOperationException">No run was appended, or the last is dense.</exception>
    public void RenameLast(int field) {
        ref var run = ref LastSparse();

        run = run with { Field = field };
    }
    /// <summary>Lets the columns go when they stand past <paramref name="kept"/> cells and the runs appended since the last
    /// <see cref="Clear"/> filled less than one part in <paramref name="slack"/> of them, so a buffer that once carried a
    /// whole image does not hold one for the life of its owner.</summary>
    /// <param name="kept">The cells the columns may stand at whatever their use.</param>
    /// <param name="slack">The fraction of the columns the last use must fill to keep them.</param>
    /// <param name="whatever">Whether to let columns past <paramref name="kept"/> go however full the last use left
    /// them, as after a first use that carried a whole image.</param>
    public void TrimExcess(int kept, int slack, bool whatever = false) {
        if ((m_values.Length <= kept) || (!whatever && (m_valueCount >= (m_values.Length / slack)))) { return; }
        m_runs = [];
        m_cells = [];
        m_values = [];
        Clear();
    }
    /// <summary>Returns the runs appended since the last <see cref="Clear"/>, borrowing the columns until then.</summary>
    /// <param name="catalog">The catalog the ordinals name, or <see langword="null"/> for the stream's last.</param>
    /// <param name="full">Whether the runs carry every cell the stream discloses.</param>
    /// <param name="serial">The authority tick-stream serial, or zero.</param>
    /// <param name="sequence">The authority's take sequence, or zero.</param>
    /// <param name="primer">Whether the runs are a primer for one reader starting over.</param>
    /// <returns>The changes.</returns>
    public WorldFieldChanges ToChanges(WorldFieldCatalog? catalog, bool full, long serial = 0L, long sequence = 0L, bool primer = false) => new(
        Catalog: catalog,
        Cells: m_cells.AsMemory(start: 0, length: m_cellCount),
        Full: full,
        Primer: primer,
        Sequence: sequence,
        Runs: m_runs.AsMemory(start: 0, length: m_runCount),
        Serial: serial,
        Values: m_values.AsMemory(start: 0, length: m_valueCount)
    );
    /// <summary>Copies changes into these columns, replacing what they held, and returns the copy, which keeps the
    /// changes' catalog, fullness and serial.</summary>
    /// <param name="changes">The changes to copy.</param>
    /// <returns>The copy, borrowing these columns until the next <see cref="Clear"/>.</returns>
    public WorldFieldChanges CopyOf(in WorldFieldChanges changes) {
        Clear();
        ArrayCapacity.EnsureLength(ref m_runs, changes.Runs.Length);
        ArrayCapacity.EnsureLength(ref m_cells, changes.Cells.Length);
        ArrayCapacity.EnsureLength(ref m_values, changes.Values.Length);
        changes.Runs.Span.CopyTo(destination: m_runs);
        changes.Cells.Span.CopyTo(destination: m_cells);
        changes.Values.Span.CopyTo(destination: m_values);
        m_runCount = changes.Runs.Length;
        m_cellCount = changes.Cells.Length;
        m_valueCount = changes.Values.Length;
        return ToChanges(catalog: changes.Catalog, full: changes.Full, primer: changes.Primer, sequence: changes.Sequence, serial: changes.Serial);
    }
    /// <summary>Returns whether changes borrow these columns.</summary>
    /// <param name="changes">The changes.</param>
    /// <returns><see langword="true"/> when the changes' runs live in this buffer.</returns>
    public bool Lends(in WorldFieldChanges changes) =>
        !changes.Runs.IsEmpty && System.Runtime.InteropServices.MemoryMarshal.TryGetArray(memory: changes.Runs, segment: out var segment) &&
        ReferenceEquals(objA: segment.Array, objB: m_runs);

    private void AddRun(in WorldFieldRun run) {
        ArrayCapacity.EnsureLength(ref m_runs, (m_runCount + 1));
        m_runs[m_runCount++] = run;
    }
    private ref WorldFieldRun LastSparse() {
        if ((m_runCount == 0) || m_runs[(m_runCount - 1)].Dense) { throw new InvalidOperationException(message: "The last run appended is not a sparse run."); }
        return ref m_runs[(m_runCount - 1)];
    }
}
