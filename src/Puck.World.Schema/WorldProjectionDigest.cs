using Puck.Abstractions.Documents;
using Puck.Maths;

namespace Puck.World;

/// <summary>The parts of a projection (<see cref="WorldProjectionDocument"/>) that a check names a divergence by.</summary>
[Flags]
public enum WorldProjectionParts : byte {
    /// <summary>No part.</summary>
    None = 0,

    /// <summary>Every member that is none of the others: the presented document (creations, placements, screens, views,
    /// registers and the rest).</summary>
    Document = 1,

    /// <summary>The disclosed state rows and cells.</summary>
    Observations = 2,

    /// <summary>The vector spaces the observed rows name.</summary>
    Spaces = 4,

    /// <summary>The clocks, with the anchors that predict them.</summary>
    Timeline = 8,

    /// <summary>A tick's whole image as the wire carries it: the bodies, the net nodes, the field cells, the solid sizes
    /// and the cues. Not a part of a projection: its digest rides the snapshot record, and a reader that rebuilt the image
    /// from changes compares it.</summary>
    Snapshot = 16,
}
/// <summary>One digest per part of a projection, as the authority composed it: what its recipient must hold once it has
/// applied the delivery that carries this (<see cref="WorldProjectionProvenance.Check"/>). Each is sixteen lowercase
/// hexadecimal digits of the part's canonical bytes.</summary>
/// <param name="Document">The digest of <see cref="WorldProjectionParts.Document"/>.</param>
/// <param name="Observations">The digest of <see cref="WorldProjectionParts.Observations"/>.</param>
/// <param name="Spaces">The digest of <see cref="WorldProjectionParts.Spaces"/>.</param>
/// <param name="Timeline">The digest of <see cref="WorldProjectionParts.Timeline"/>.</param>
public sealed record WorldProjectionCheck(string Document, string Observations, string Spaces, string Timeline) {
    /// <summary>Names the parts whose digests differ from another check's.</summary>
    /// <param name="held">The check of what the recipient holds.</param>
    /// <returns>The parts that differ, <see cref="WorldProjectionParts.None"/> when every digest is the same.</returns>
    public WorldProjectionParts DiffersFrom(WorldProjectionCheck held) {
        ArgumentNullException.ThrowIfNull(argument: held);

        var parts = WorldProjectionParts.None;

        if (!string.Equals(a: Document, b: held.Document, comparisonType: StringComparison.Ordinal)) { parts |= WorldProjectionParts.Document; }
        if (!string.Equals(a: Observations, b: held.Observations, comparisonType: StringComparison.Ordinal)) { parts |= WorldProjectionParts.Observations; }
        if (!string.Equals(a: Spaces, b: held.Spaces, comparisonType: StringComparison.Ordinal)) { parts |= WorldProjectionParts.Spaces; }
        if (!string.Equals(a: Timeline, b: held.Timeline, comparisonType: StringComparison.Ordinal)) { parts |= WorldProjectionParts.Timeline; }

        return parts;
    }
}
/// <summary>Digests a projection by part, from its canonical bytes, the one definition both ends of a delivery use: the
/// authority's feed seals each delivery with the digest of the projection the delivery brings its recipient to, and the
/// recipient's hold digests what it holds and compares.
/// <para>A projection's provenance (its revision and its check) is no part: it names the delivery, not the world. A row's
/// digest is kept against the row's identity, and the document part against the projection's other members, so a
/// delivery that moved one observed cell digests that row and the fold, and no more. Not thread-safe: one stream's
/// deliveries run in order.</para></summary>
public sealed class WorldProjectionDigest {
    private WorldProjectionDocument? m_document;
    private ulong m_documentHash;
    private IReadOnlyList<WorldObservedRow>? m_rows;
    private ulong[] m_rowHashes = [];

    /// <summary>Digests a projection.</summary>
    /// <param name="projection">The projection a recipient holds.</param>
    /// <returns>The projection's check.</returns>
    public WorldProjectionCheck Of(WorldProjectionDocument projection) {
        ArgumentNullException.ThrowIfNull(argument: projection);

        var document = (projection with { Provenance = (projection.Provenance with { Revision = 0, Check = null }), Observations = null, Spaces = null, Timeline = null });

        if ((m_document is null) || (document != m_document)) {
            m_documentHash = Fnv1aHash.Compute(values: WorldProjection.SerializeCompact(projection: document));
            m_document = document;
        }

        return new WorldProjectionCheck(
            Document: Hex(value: m_documentHash),
            Observations: Hex(value: Fold(rows: projection.Observations)),
            Spaces: Hex(value: ((projection.Spaces is { } spaces)
                ? Fnv1aHash.Compute(values: CanonicalJsonDocument.SerializeCompact(spaces.ToArray(), WorldJsonContext.Default.For<StateSpace[]>()))
                : 0UL)),
            Timeline: Hex(value: ((projection.Timeline is { } timeline)
                ? Fnv1aHash.Compute(values: CanonicalJsonDocument.SerializeCompact(timeline, WorldJsonContext.Default.WorldTimelineSection))
                : 0UL))
        );
    }

    // The rows in order, each by its own digest, which is read again only when the row is not the one held at its place.
    private ulong Fold(IReadOnlyList<WorldObservedRow>? rows) {
        var count = (rows?.Count ?? 0);
        var hashes = new ulong[count];
        var previous = m_rows;
        var fold = Fnv1aHash.Create();

        fold.Add(value: ((ulong)count));
        for (var index = 0; (index < count); index++) {
            var row = rows![index];

            hashes[index] = (((previous is not null) && (index < previous.Count) && ReferenceEquals(objA: previous[index], objB: row))
                ? m_rowHashes[index]
                : Fnv1aHash.Compute(values: CanonicalJsonDocument.SerializeCompact(row, WorldJsonContext.Default.For<WorldObservedRow>())));
            fold.Add(value: hashes[index]);
        }
        m_rows = rows;
        m_rowHashes = hashes;

        return fold.Value;
    }

    private static string Hex(ulong value) => value.ToString(format: "x16", provider: System.Globalization.CultureInfo.InvariantCulture);
}
