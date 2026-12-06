using System.Text.Json.Nodes;
using Puck.Abstractions.Machines;

namespace Puck.World;

public static partial class WorldDefinitionFileSource {
    /// <summary>Composes <paramref name="rootBytes"/>' imports over <paramref name="source"/> as a load composes them,
    /// with no machine catalog, and hands back every document the composition read. The caller has already read the
    /// root document's own bytes (a directory caller via <c>File.ReadAllBytes</c>, a storage caller via its own blob
    /// read).</summary>
    /// <param name="source">The document byte source import references resolve against.</param>
    /// <param name="rootResolvedName">The root's own canonical resolved name (see
    /// <see cref="IWorldDocumentSource.TryRead"/>'s <c>resolvedName</c> contract) — seeds cycle detection.</param>
    /// <param name="rootBytes">The root document's own already-read raw bytes.</param>
    /// <param name="composed">The composed tree (imports member stripped) when the root names imports and every
    /// document composed; <see langword="null"/> when the root names none, or its bytes are not a parseable JSON object
    /// at all — in either case the caller's own strict parse of its own already-decoded bytes owns the refusal wording,
    /// and must never dereference this as non-null.</param>
    /// <param name="chain">Each document the composition read, once, by its resolved name: the root first, then each
    /// imported document in the order it was first read. Just the root whenever <paramref name="composed"/> is
    /// <see langword="null"/>.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the imports composed (or the root names none).</returns>
    public static bool TryComposeChain(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, out JsonObject? composed, out IReadOnlyList<(string Name, byte[] Bytes)> chain, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: source);

        // The recorder resolves no files, so the composition holds no image and serves none: every document it reaches
        // is read through the recorder, which therefore sees each one.
        var recorder = new RecordingDocumentSource(inner: source);
        var composedOk = TryComposeGraph(
            catalog: null,
            catalogFingerprint: string.Empty,
            chain: out _,
            composed: out composed,
            composedJson: out _,
            origins: null,
            parse: true,
            reason: out reason,
            retainRoot: false,
            rootBytes: rootBytes,
            rootResolvedName: rootResolvedName,
            source: recorder
        );

        chain = (((composed is null) || !composedOk) ? [(rootResolvedName, rootBytes)] : [(rootResolvedName, rootBytes), .. recorder.Read]);
        if (!composedOk) { composed = null; }

        return composedOk;
    }

    // Reads through another source, keeping each document it reads once, by resolved name, in first-read order.
    private sealed class RecordingDocumentSource(IWorldDocumentSource inner) : IWorldDocumentSource {
        private readonly HashSet<string> m_seen = new(comparer: StringComparer.OrdinalIgnoreCase);

        public List<(string Name, byte[] Bytes)> Read { get; } = [];

        public bool TryRead(string name, string referrerName, out string resolvedName, out byte[]? content, out string reason) {
            if (!inner.TryRead(content: out content, name: name, reason: out reason, referrerName: referrerName, resolvedName: out resolvedName)) { return false; }
            if (m_seen.Add(item: resolvedName)) { Read.Add(item: (resolvedName, content!)); }
            return true;
        }
    }
    /// <summary>Composes <paramref name="rootBytes"/>' whole imports graph over <paramref name="source"/>, resolving
    /// the root's (and every imported document's) own <c>imports</c> list (see <see cref="WorldDocumentBasis"/>'s
    /// remarks). The caller has already read the root document's own bytes.</summary>
    /// <param name="source">The document byte source import references resolve against.</param>
    /// <param name="rootResolvedName">The root's own canonical resolved name — seeds cycle detection.</param>
    /// <param name="rootBytes">The root document's own already-read raw bytes.</param>
    /// <param name="composed">The composed tree (imports member stripped) when the root names imports and every
    /// reference composed; <see langword="null"/> when the root names none, or its bytes are not a parseable JSON
    /// object at all — in either case the caller's own strict parse of its own already-decoded bytes owns the refusal
    /// wording, and must never dereference this as non-null.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="catalogFingerprint">Stable metadata fingerprint used to partition the composition cache.</param>
    /// <param name="catalog">The explicit machine catalog used for metadata rewriting, or <see langword="null"/> for structural composition without provider metadata rewriting.</param>
    /// <returns><see langword="true"/> when the graph composed (or the root names no imports).</returns>
    /// <param name="origins">Optional authored scalar origins. A flat root returns its tracked tree when supplied;
    /// reused images must carry origins so every retained scalar identifies the document and value that authored it.</param>
    /// <param name="retainRoot">Whether to retain the root image after composition. Imported documents are retained either way.</param>
    public static bool TryComposeChainWithImports(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, out JsonObject? composed, out string reason, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldDocumentOrigins? origins = null, bool retainRoot = true) =>
        TryComposeChainWithImports(catalog: catalog, catalogFingerprint: catalogFingerprint, chain: out _, composed: out composed, origins: origins, reason: out reason, retainRoot: retainRoot,
            rootBytes: rootBytes, rootResolvedName: rootResolvedName, source: source);
    /// <summary>Composes <paramref name="rootBytes"/>' whole imports graph exactly as the overload without a chain
    /// does, and hands back every document the composition read.</summary>
    /// <param name="source">The document byte source import references resolve against.</param>
    /// <param name="rootResolvedName">The root's own canonical resolved name — seeds cycle detection.</param>
    /// <param name="rootBytes">The root document's own already-read raw bytes.</param>
    /// <param name="composed">The composed tree, as the overload without a chain hands it back.</param>
    /// <param name="chain">Every document the composition read, each once, the root first, or <see langword="null"/>
    /// when nothing composed (the root names no imports, or does not parse).</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="catalogFingerprint">Stable metadata fingerprint used to partition the composition cache.</param>
    /// <param name="catalog">The explicit machine catalog used for metadata rewriting, or <see langword="null"/>.</param>
    /// <param name="origins">Optional authored scalar origins, as the overload without a chain takes them.</param>
    /// <param name="retainRoot">Whether to retain the root image after composition.</param>
    /// <returns><see langword="true"/> when the graph composed (or the root names no imports).</returns>
    public static bool TryComposeChainWithImports(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, out JsonObject? composed, out IReadOnlyList<WorldComposedLink>? chain, out string reason, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldDocumentOrigins? origins = null, bool retainRoot = true) => TryComposeGraph(
        catalog: catalog,
        catalogFingerprint: catalogFingerprint,
        chain: out chain,
        composed: out composed,
        composedJson: out _,
        origins: origins,
        parse: true,
        reason: out reason,
        retainRoot: retainRoot,
        rootBytes: rootBytes,
        rootResolvedName: rootResolvedName,
        source: source
    );
    /// <summary>Composes <paramref name="rootBytes"/>' whole imports graph exactly as
    /// <see cref="TryComposeChainWithImports(IWorldDocumentSource, string, byte[], out JsonObject, out string, string, IMachineValidationCatalog, WorldDocumentOrigins, bool)"/>
    /// does, and hands back the composed document as its compact UTF-8 JSON:
    /// the held image's own bytes when one answers, never parsed into a tree, and otherwise the composed tree written
    /// once. A loader reads the document from these bytes.</summary>
    /// <param name="source">The document byte source import references resolve against.</param>
    /// <param name="rootResolvedName">The root's own canonical resolved name — seeds cycle detection.</param>
    /// <param name="rootBytes">The root document's own already-read raw bytes.</param>
    /// <param name="composedJson">The composed document's compact UTF-8 JSON when the root names imports and every
    /// reference composed; <see langword="null"/> exactly where the composed tree of
    /// <see cref="TryComposeChainWithImports(IWorldDocumentSource, string, byte[], out JsonObject, out string, string, IMachineValidationCatalog, WorldDocumentOrigins, bool)"/>
    /// is. A
    /// held image's array is shared and is never to be written.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="catalogFingerprint">Stable metadata fingerprint used to partition the composition cache.</param>
    /// <param name="catalog">The explicit machine catalog used for metadata rewriting, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the graph composed (or the root names no imports).</returns>
    public static bool TryComposeChainBytes(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, out byte[]? composedJson, out string reason, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null) =>
        TryComposeChainBytes(catalog: catalog, catalogFingerprint: catalogFingerprint, composedJson: out composedJson, contentPin: out _, reason: out reason, rootBytes: rootBytes, rootResolvedName: rootResolvedName, source: source);
    /// <summary>Composes <paramref name="rootBytes"/>' graph exactly as the overload without a pin does, and hands back
    /// the composition's content pin: what a reload compares to learn that a source still composes to the revision it
    /// holds.</summary>
    /// <param name="source">The document byte source import references resolve against.</param>
    /// <param name="rootResolvedName">The root's own canonical resolved name — seeds cycle detection.</param>
    /// <param name="rootBytes">The root document's own already-read raw bytes.</param>
    /// <param name="composedJson">The composed document's compact UTF-8 JSON, as the overload without a pin hands it
    /// back.</param>
    /// <param name="contentPin">The pin: over the root's bytes alone when nothing composed
    /// (<see cref="ComputeContentHash"/>), and otherwise over the digest of every document the composition read, each
    /// once, the root first. Empty on refusal.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="catalogFingerprint">Stable metadata fingerprint used to partition the composition cache.</param>
    /// <param name="catalog">The explicit machine catalog used for metadata rewriting, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the graph composed (or the root names no imports).</returns>
    public static bool TryComposeChainBytes(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, out byte[]? composedJson, out string contentPin, out string reason, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null) {
        ArgumentNullException.ThrowIfNull(argument: rootBytes);

        var composedOk = TryComposeGraph(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            chain: out var chain,
            composed: out var composed,
            composedJson: out var bytes,
            origins: null,
            parse: false,
            reason: out reason,
            retainRoot: true,
            rootBytes: rootBytes,
            rootResolvedName: rootResolvedName,
            source: source
        );

        composedJson = (bytes ?? ((composed is null) ? null : Compact(members: out _, tree: composed)));
        contentPin = (!composedOk
            ? string.Empty
            : (((composedJson is null) || (chain is null) || (chain.Count == 1))
                ? ComputeContentHash(content: rootBytes)
                : HashLengthPrefixedParts(parts: chain.Select(selector: static link => link.Digest))));

        return composedOk;
    }
    // With `parse` false, a composition whose image holds its bytes answers them in `composedJson` and leaves `composed`
    // null; otherwise `composed` is the tree and `composedJson` is null.
    private static bool TryComposeGraph(IWorldDocumentSource source, string rootResolvedName, byte[] rootBytes, bool parse, out JsonObject? composed, out byte[]? composedJson, out IReadOnlyList<WorldComposedLink>? chain, out string reason, string catalogFingerprint, IMachineValidationCatalog? catalog, WorldDocumentOrigins? origins, bool retainRoot) {
        ArgumentNullException.ThrowIfNull(argument: source);

        composed = null;
        composedJson = null;
        chain = null;
        reason = string.Empty;

        // Whether the root composes anything is read off its root members' names; a tree is parsed only for a flat root
        // whose provenance is asked for.
        if (MembersOf(json: Puck.Confinement.FileContent.Utf8(content: rootBytes).Span) is not { } members) {
            return true;
        }

        if (!members.Any(predicate: static member => member.Name is WorldDocumentBasis.ImportsMemberName)) {
            if ((origins is not null) && (ParseJson(bytes: rootBytes) is JsonObject root)) {
                origins.Capture(node: root, documentPath: rootResolvedName);
                composed = root;
            }
            return true;
        }

        if (!TryComposeLayersHeld(
            ancestors: [],
            bytes: rootBytes,
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            composed: out var result,
            image: out var image,
            origins: origins,
            parseHeld: parse,
            reach: out _,
            reason: out reason,
            resolvedPath: rootResolvedName,
            retainImage: retainRoot,
            serveHeldImage: true,
            source: source,
            stack: out _,
            touched: out var touched
        )) {
            return false;
        }

        var tree = (parse || (image is null));

        composed = (tree ? result : null);
        composedJson = (tree ? null : image!.ComposedJson);
        chain = touched.Links;

        return true;
    }
}
