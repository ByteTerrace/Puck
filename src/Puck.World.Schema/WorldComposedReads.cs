using System.Text.Json.Nodes;
using Puck.Assets.Documents;

namespace Puck.World;

/// <summary>The documents one composition read (its chain), each by its resolved path and its bytes as the composition
/// read them, read back to find which document wrote a value of the composed tree without composing again.</summary>
/// <remarks>Each document's root member is cut from its bytes and parsed at most once, and only when it can hold what a
/// question asks about. An instance is not safe for concurrent use.</remarks>
/// <param name="documents">Every document the composition read, each once. A caller that cannot supply every one has
/// no instance to ask.</param>
public sealed class WorldComposedReads(IReadOnlyList<(string Path, byte[] Json)> documents) {
    private readonly WorldDefinitionFileSource.Member[]?[] m_members = new WorldDefinitionFileSource.Member[]?[documents.Count];
    private readonly Dictionary<(int Document, string Member), JsonNode?> m_trees = [];

    /// <summary>Finds the one document that writes the deepest node of <paramref name="composed"/> on the way to
    /// <paramref name="pointer"/> (the node <see cref="DocumentJsonPointer.Nearest"/> answers). The node is traced into
    /// each document by the merge's rules (<see cref="WorldDocumentBasis.TraceToLayer"/>), and a document writes it when
    /// it holds a node at the whole traced pointer. The answer is that document only when it is the one document that
    /// writes there and its node equals the composed one, so the composed node is its node as it wrote it; any other
    /// outcome (no writer, two, a composed node that differs from its writer's, as a renamed or relocated value does)
    /// answers nothing, and a caller that must place the node composes with <see cref="WorldDocumentOrigins"/>.</summary>
    /// <param name="composed">The composed tree the composition produced from these documents.</param>
    /// <param name="pointer">The JSON pointer into <paramref name="composed"/>.</param>
    /// <param name="path">The writing document's resolved path, or empty.</param>
    /// <param name="documentPointer">The pointer into that document naming the node, or empty.</param>
    /// <returns><see langword="true"/> when exactly one document writes the node, below a root member, as composed.</returns>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public bool TryFindSoleWriter(JsonObject composed, string pointer, out string path, out string documentPointer) {
        ArgumentNullException.ThrowIfNull(argument: composed);
        ArgumentNullException.ThrowIfNull(argument: pointer);

        path = string.Empty;
        documentPointer = string.Empty;

        if (!DocumentJsonPointer.TrySegments(pointer: pointer, segments: out var segments)) {
            return false;
        }

        // The deepest node on the way that the composed tree holds, as DocumentJsonPointer.Nearest reads it.
        JsonNode? target = composed;
        var depth = 0;

        while ((depth < segments.Length) && DocumentJsonPointer.TryChild(child: out var child, node: target, segment: segments[depth]) && (child is not null)) {
            target = child;
            depth++;
        }
        if (depth < 2) {
            return false;
        }

        var member = segments[0];
        var composedMember = composed[propertyName: member];
        var below = string.Empty;

        for (var index = 1; (index < depth); index++) {
            below = DocumentJsonPointer.Child(name: segments[index], pointer: below);
        }

        var filter = RowFilter(member: composedMember, segment: segments[1]);
        var writers = 0;

        for (var document = 0; (document < documents.Count); document++) {
            if ((Tree(document: document, filter: filter, member: member) is not { } layer) ||
                (WorldDocumentBasis.TraceToLayer(composed: composedMember, layer: layer, pointer: below) is not { } traced) ||
                !DocumentJsonPointer.TrySegments(pointer: traced, segments: out var tracedSegments) ||
                (tracedSegments.Length != (depth - 1)) ||
                !DocumentJsonPointer.TryAt(node: out var written, pointer: traced, root: layer)) {
                continue;
            }
            if (++writers > 1) {
                return false;
            }
            if (JsonNode.DeepEquals(node1: written, node2: target)) {
                path = documents[document].Path;
                documentPointer = (DocumentJsonPointer.Child(name: member, pointer: string.Empty) + traced);
            }
        }

        if (writers != 1) {
            path = string.Empty;
            documentPointer = string.Empty;
        }

        return (path.Length > 0);
    }

    // The document's root member parsed, or null when the document holds no such member or, under a filter, cannot hold
    // the row the filter names.
    private JsonNode? Tree(int document, string member, byte[]? filter) {
        var json = documents[document].Json;
        var members = (m_members[document] ??= (WorldDefinitionFileSource.MembersOf(json: json) ?? []));
        var at = Array.FindIndex(array: members, match: candidate => string.Equals(a: candidate.Name, b: member, comparisonType: StringComparison.Ordinal));

        if (at < 0) {
            return null;
        }

        var bytes = json.AsSpan(start: members[at].Start, length: members[at].Length);

        // Only a \u escape can spell a letter, digit or the filter's punctuation, so a member holding none is passed over
        // for lacking the identity's plain bytes; one holding any is parsed.
        if ((filter is not null) && (bytes.IndexOf(value: filter) < 0) && (bytes.IndexOf(value: "\\u"u8) < 0)) {
            return null;
        }
        if (!m_trees.TryGetValue(key: (document, member), value: out var tree)) {
            tree = JsonNode.Parse(utf8Json: bytes);
            m_trees[(document, member)] = tree;
        }

        return tree;
    }

    // The UTF-8 bytes every document that writes the keyed row the segment indexes must hold: the row's identity when it
    // is one string of characters no JSON writer escapes, so a document lacking them cannot hold the row. Null when there
    // is no such filter, and every document's member is parsed.
    private static byte[]? RowFilter(JsonNode? member, string segment) {
        if ((member is not JsonArray rows) || !DocumentJsonPointer.TryIndex(count: rows.Count, index: out var index, segment: segment) ||
            !WorldDocumentBasis.TryFindRowKey(ambiguity: out _, basis: rows, key: out var key, overlay: rows) ||
            (WorldDocumentBasis.RowIdentity(key: key, row: rows[index]) is not JsonValue identity) || !identity.TryGetValue<string>(value: out var text) || (text.Length == 0)) {
            return null;
        }
        foreach (var character in text) {
            if (!(char.IsAsciiLetterOrDigit(c: character) || (character is '-' or '_' or '.' or ':' or ' '))) {
                return null;
            }
        }

        return System.Text.Encoding.UTF8.GetBytes(s: text);
    }
}
