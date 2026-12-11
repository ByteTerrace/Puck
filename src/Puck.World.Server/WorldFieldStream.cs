using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One stream's lattice disclosure: what of an authority's runs (<see cref="WorldFieldChanges"/>) its recipient
/// is handed, under which catalog.</summary>
/// <remarks>
/// <para>A stream whose recipient reads whole every field the runs carry is handed the authority's runs as they came.
/// Any other stream keeps an image of what it last handed its recipient and hands on, for every field, only the cells
/// the recipient may read whose value differs from that image (or that it was never handed); its full marker
/// (<see cref="WorldFieldChanges.Full"/>) is its own, set on its first delivery and on a primer (an attach or a cut),
/// which start its image over, and never by an authority's resync, whose runs it compares like any other. A stream names fields through a catalog of its
/// own: the authority's, when its recipient reads every field whole as the stream first carries one or carries a full
/// image, and otherwise one that lists a field the first time the stream hands on a cell of it, so no catalog names a
/// field its stream never disclosed. Runs a stream reads whole under the authority's catalog are handed on as they came,
/// serial included, which is what lets readers in one process apply them once
/// (<see cref="Puck.World.Client.WorldFieldImage"/>).</para>
/// <para><b>Invariant: what a restricted stream hands on depends only on what its recipient may read.</b> Enforced here,
/// after disclosure: a cell goes only when its readable value differs from the one the stream last handed on, the full
/// marker follows only the stream's own start and primers, and the catalog grows only with cells that go, so neither an
/// authority's full image nor cells written beside the readable ones change the stream's runs, bytes, marker or catalog.
/// The producer keeps its runs exact as well (<see cref="WorldFieldTakes.Take"/>: a run that is not a full image lists
/// exactly the cells written, and a restore owes only the cells it moved), and samplers compose the same shape, so a
/// stream's first comparison after it stops reading everything whole sees only cells that moved. Where it stops: a cell
/// that becomes readable without being written is handed on at its next write or the stream's next primer.</para>
/// </remarks>
public sealed class WorldFieldStream {
    // The stream's lattice runs, the authority catalog they were last mapped from, this stream's catalog, and each
    // authority ordinal's ordinal in it (-1 for a field the stream has not disclosed).
    private readonly WorldFieldChangeBuffer m_fields = new();
    private WorldFieldCatalog? m_authorityCatalog;
    private WorldFieldCatalog? m_catalog;
    private int[] m_streamOrdinals = [];
    // What the stream last handed its recipient of each field (by authority ordinal) while it disclosed only some of what
    // it reads; whether that image is current (a delivery handed on whole leaves it behind); and whether the stream has
    // delivered at all.
    private Image?[] m_images = [];
    private bool m_imageKept;
    private bool m_started;

    // One field's delivered cells: each cell's raw value and whether the recipient was ever handed it.
    private sealed class Image {
        private long[] m_values = [];
        private ulong[] m_known = [];

        public void Reserve(int cells) {
            if (cells <= m_values.Length) { return; }
            Array.Resize(array: ref m_values, newSize: cells);
            Array.Resize(array: ref m_known, newSize: Puck.Maths.BitWords.WordsFor(members: cells));
        }
        // Records a cell's value; true when the recipient did not hold it.
        public bool Take(int cell, long raw) {
            ref var word = ref m_known[cell >> 6];
            var bit = (1UL << (cell & 63));

            if (((word & bit) != 0UL) && (m_values[cell] == raw)) { return false; }
            word |= bit;
            m_values[cell] = raw;
            return true;
        }
        public void Forget() => Array.Clear(array: m_known);
    }

    private Image ImageOf(int authorityOrdinal, int cells) {
        var image = (m_images[authorityOrdinal] ??= new Image());

        image.Reserve(cells: cells);
        return image;
    }
    private void ForgetImage() {
        foreach (var image in m_images) { image?.Forget(); }
    }

    /// <summary>Gets the stream's catalog, or <see langword="null"/> before its first runs.</summary>
    public WorldFieldCatalog? Catalog => m_catalog;

    /// <summary>Discloses one snapshot's lattice runs to the stream: a field the recipient reads whole travels whole, any
    /// other carries only the cells the recipient's disclosure admits, and each run is renamed into the stream's
    /// catalog.</summary>
    /// <param name="disclosure">The recipient's disclosure, answering for this one delivery.</param>
    /// <param name="fields">The authority's runs, under its catalog.</param>
    /// <returns>The stream's runs: the authority's own when every run is read whole under its catalog, and otherwise
    /// runs borrowed from this stream until its next call.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="disclosure"/> is <see langword="null"/>.</exception>
    public WorldFieldChanges Advance(IWorldFieldDisclosure disclosure, in WorldFieldChanges fields) {
        ArgumentNullException.ThrowIfNull(argument: disclosure);
        var authority = (fields.Catalog ?? m_authorityCatalog);

        if (authority is null) { return default; }
        if (!ReferenceEquals(objA: authority, objB: m_authorityCatalog)) { MapCatalog(authority: authority); }
        if (((m_catalog is null) || (fields.Full && !ReferenceEquals(objA: m_catalog, objB: authority))) && ReadsEveryField(disclosure: disclosure, authority: authority)) {
            m_catalog = authority;
            for (var ordinal = 0; (ordinal < m_streamOrdinals.Length); ordinal++) { m_streamOrdinals[ordinal] = ordinal; }
        }
        m_catalog ??= WorldFieldCatalog.Empty;

        var runs = fields.Runs.Span;
        var whole = ReferenceEquals(objA: m_catalog, objB: authority);

        for (var index = 0; (whole && (index < runs.Length)); index++) { whole = disclosure.ReadsWhole(row: authority[runs[index].Field].Field); }
        if (whole) {
            // The recipient reads everything these runs carry, so nothing they reveal is withheld from it; the image this
            // stream keeps for restricted deliveries no longer holds what the recipient holds.
            m_imageKept = false;
            m_started = true;
            return fields;
        }

        // The stream starts its image over on its first delivery and on a primer (an attach or a cut), and on nothing
        // else: an authority's full image is input, compared like any other.
        var restart = (fields.Primer || !m_started);

        if (restart || !m_imageKept) { ForgetImage(); }
        m_imageKept = true;
        m_started = true;

        var cells = fields.Cells.Span;
        var values = fields.Values.Span;

        m_fields.Clear();
        foreach (ref readonly var run in runs) {
            var address = authority[run.Field];

            if ((run.Count == 0) || !disclosure.TryResolveRow(ordinal: out var row, row: address.Field)) { continue; }
            var reads = disclosure.ReadsWhole(row: row);
            var source = values.Slice(start: run.ValueStart, length: run.Count);
            var stream = m_streamOrdinals[run.Field];
            var image = ImageOf(authorityOrdinal: run.Field, cells: (run.Dense ? run.Count : (cells[(run.CellStart + run.Count - 1)] + 1)));
            // Every cell the recipient may read is compared with what the stream last handed it, and only a cell that
            // differs, or one it was never handed, goes.
            var kept = m_fields.AppendSparse(cells: out var keptCells, count: run.Count, field: Math.Max(val1: stream, val2: 0));
            var count = 0;

            for (var index = 0; (index < run.Count); index++) {
                var cell = (run.Dense ? index : cells[(run.CellStart + index)]);
                var raw = source[index];

                if (!reads && !disclosure.Discloses(key: IndexKeyCache.Get(index: cell), row: row)) { continue; }
                if (!image.Take(cell: cell, raw: raw)) { continue; }
                keptCells[count] = cell;
                kept[count++] = raw;
            }
            m_fields.TrimLast(count: count);
            if (count == 0) { continue; }
            if (stream < 0) { m_fields.RenameLast(field: Ordinal(address: address, authorityOrdinal: run.Field, stream: stream)); }
            if (run.Dense && (count == run.Count)) { m_fields.DensifyLast(); }
        }
        return m_fields.ToChanges(catalog: m_catalog, full: restart);
    }
    /// <summary>Lets the stream's columns go when they stand at a size its deliveries do not use
    /// (<see cref="WorldFieldChangeBuffer.TrimExcess"/>).</summary>
    /// <param name="kept">The cells the columns may stand at whatever their use.</param>
    /// <param name="slack">The fraction of the columns the last delivery must fill to keep them.</param>
    /// <param name="whatever">Whether to let large columns go however full the last delivery left them.</param>
    public void TrimExcess(int kept, int slack, bool whatever) => m_fields.TrimExcess(kept: kept, slack: slack, whatever: whatever);

    // Maps a new authority catalog onto the stream's: by address into a catalog of the stream's own, or afresh when the
    // stream named fields by the authority's previous catalog.
    private void MapCatalog(WorldFieldCatalog authority) {
        if (ReferenceEquals(objA: m_catalog, objB: m_authorityCatalog)) { m_catalog = null; }
        m_authorityCatalog = authority;
        m_streamOrdinals = new int[authority.Count];
        // The image is kept by authority ordinal, so a new catalog starts it over.
        m_images = new Image?[authority.Count];
        m_imageKept = false;
        for (var ordinal = 0; (ordinal < m_streamOrdinals.Length); ordinal++) {
            m_streamOrdinals[ordinal] = ((m_catalog is { } held) ? held.Addresses.IndexOf(value: authority[ordinal]) : -1);
        }
    }
    private static bool ReadsEveryField(IWorldFieldDisclosure disclosure, WorldFieldCatalog authority) {
        foreach (var address in authority.Addresses) {
            if (!disclosure.ReadsWhole(row: address.Field)) { return false; }
        }
        return true;
    }
    // The stream ordinal of an authority field the stream now discloses, listing it in the stream's catalog the first
    // time.
    private int Ordinal(WorldFieldAddress address, int authorityOrdinal, int stream) {
        if (stream >= 0) { return stream; }
        m_catalog = (m_catalog ?? WorldFieldCatalog.Empty).Append(address: address);
        return (m_streamOrdinals[authorityOrdinal] = (m_catalog.Count - 1));
    }
}
