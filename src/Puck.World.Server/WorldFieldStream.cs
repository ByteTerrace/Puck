using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One stream's lattice disclosure: which of an authority's runs (<see cref="WorldFieldChanges"/>) its recipient
/// is handed, under which catalog.</summary>
/// <remarks>
/// <para>A field grid is disclosed whole or not at all (the Disclosure section of
/// <c>docs/decisions/state-and-language.md</c>): a recipient's document carries a field only when it reads the field's
/// row whole (<c>WorldStateDisclosure.FieldProjection</c>), and the document validator refuses a cell policy on a field
/// row. So a field the recipient reads whole travels as the authority took it, and any other never reaches the stream: no
/// run, no catalog entry, nothing its full marker or bytes could carry.</para>
/// <para>A stream names fields through a catalog: the authority's own while its recipient reads every field whole,
/// whose runs it is then handed untouched, serial included, which is what lets readers in one process apply them once
/// (<see cref="Puck.World.Client.WorldFieldImage"/>); otherwise one listing exactly the fields it reads whole, in the
/// authority's order, over the authority's own cell and value columns. A field the recipient stops reading is dropped
/// at once. The catalog is made again only with a full image, on the stream's first runs, or when the authority renews
/// its catalog's identity: a change in the fields read whole changes the recipient's disclosed document, which owes it a
/// primer carrying every field it now reads (<c>WorldDeliveryCursor.Completion</c>), so a field starts arriving in the
/// primer that carries it whole.</para>
/// <para><b>Invariant: a field the recipient does not read whole changes nothing the stream is handed.</b> Enforced here:
/// such a field's runs are dropped before anything is copied, and the stream's catalog and runs are a function of the
/// fields read whole alone. An authority's full marker is set only by primers, construction and reseeds, none of which
/// depend on a hidden field's cells (a restore owes only the cells it moved, <c>FieldLattice.Restore</c>).</para>
/// </remarks>
public sealed class WorldFieldStream {
    private WorldFieldRun[] m_runs = [];
    private WorldFieldCatalog? m_authorityCatalog;
    private WorldFieldCatalog? m_catalog;
    // Whether the recipient reads each authority field whole now, and as the stream's catalog was made for, and each
    // authority ordinal's ordinal in that catalog (-1 for a field it did not read then).
    private bool[] m_reads = [];
    private bool[] m_cataloged = [];
    private int[] m_streamOrdinals = [];

    /// <summary>Gets the stream's catalog, or <see langword="null"/> before its first runs.</summary>
    public WorldFieldCatalog? Catalog => m_catalog;

    /// <summary>Discloses one snapshot's lattice runs to the stream: the runs of the fields its recipient reads whole,
    /// renamed into the stream's catalog, and nothing of any other field.</summary>
    /// <param name="disclosure">The recipient's disclosure, answering for this one delivery.</param>
    /// <param name="fields">The authority's runs, under its catalog.</param>
    /// <returns>The authority's own runs when the recipient reads every field whole; otherwise runs whose headers are
    /// borrowed from this stream until its next call, over the authority's columns.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="disclosure"/> is <see langword="null"/>.</exception>
    public WorldFieldChanges Advance(IWorldFieldDisclosure disclosure, in WorldFieldChanges fields) {
        ArgumentNullException.ThrowIfNull(argument: disclosure);
        var authority = (fields.Catalog ?? m_authorityCatalog);

        if (authority is null) { return default; }
        if (Reshape(authority: authority, disclosure: disclosure, full: fields.Full)) { return fields; }

        var runs = fields.Runs.Span;
        var count = 0;

        if (m_runs.Length < runs.Length) { m_runs = new WorldFieldRun[runs.Length]; }
        foreach (ref readonly var run in runs) {
            var stream = m_streamOrdinals[run.Field];

            if ((stream >= 0) && m_reads[run.Field]) { m_runs[count++] = run with { Field = stream }; }
        }
        return new WorldFieldChanges(Catalog: m_catalog, Cells: fields.Cells, Full: fields.Full,
            Runs: m_runs.AsMemory(start: 0, length: count), Values: fields.Values);
    }

    // Reads which fields the recipient reads whole now; true when the stream is handed the authority's runs as they
    // came (its catalog is the authority's and it reads every field whole). A field it stops reading is dropped at once.
    // The catalog is made again only with a full image (the primer an admission owes, which carries every field the
    // recipient now reads), on the stream's first runs, or when the authority's catalog changes identity, so a field
    // starts arriving only in the primer that carries it whole.
    private bool Reshape(WorldFieldCatalog authority, IWorldFieldDisclosure disclosure, bool full) {
        var renewed = !ReferenceEquals(objA: authority, objB: m_authorityCatalog);
        var every = true;

        if (m_reads.Length != authority.Count) { m_reads = new bool[authority.Count]; }
        for (var ordinal = 0; (ordinal < authority.Count); ordinal++) {
            m_reads[ordinal] = disclosure.ReadsWhole(row: authority[ordinal].Field);
            every &= m_reads[ordinal];
        }
        m_authorityCatalog = authority;
        if (!full && !renewed && (m_catalog is not null)) { return (every && ReferenceEquals(objA: m_catalog, objB: authority)); }
        // A full image over the fields the catalog already names keeps it, so its readers resolve nothing again.
        if (!renewed && (m_catalog is not null) && m_cataloged.AsSpan().SequenceEqual(other: m_reads)) { return (every && ReferenceEquals(objA: m_catalog, objB: authority)); }
        m_cataloged = (bool[])m_reads.Clone();
        m_streamOrdinals = new int[authority.Count];
        if (every) {
            for (var ordinal = 0; (ordinal < authority.Count); ordinal++) { m_streamOrdinals[ordinal] = ordinal; }
            m_catalog = authority;
            return true;
        }

        var addresses = new List<WorldFieldAddress>();

        for (var ordinal = 0; (ordinal < authority.Count); ordinal++) {
            m_streamOrdinals[ordinal] = (m_reads[ordinal] ? addresses.Count : -1);
            if (m_reads[ordinal]) { addresses.Add(item: authority[ordinal]); }
        }
        m_catalog = new WorldFieldCatalog(addresses: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: addresses));
        return false;
    }
}
