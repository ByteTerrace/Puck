using Puck.Abstractions.Machines;

namespace Puck.World;

public static partial class WorldDefinitionLoader {
    /// <summary>Whether this process admitted the document from a file. A wire definition has no file provenance.</summary>
    public static bool IsFileAdmission(WorldDefinition definition) => definition.ReadFromFile;

    /// <summary>Parses composed bytes that came from no file and gives the definition the directory its relative paths
    /// resolve beside. Bytes carry no trace of where their document's assets live, so every byte-level door of this
    /// loader, and every reader of a release's published definitions, parses here and names that directory: a caller
    /// cannot read such a document without deciding where its voices, tunes and patches are. Only parses; validation and
    /// draws remain the caller's.</summary>
    /// <param name="utf8">The composed document's UTF-8 JSON.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>): for a hosted or released document, the host's layout of its
    /// documents (a silo's <c>documentDirectory</c>); <see langword="null"/> only for a document that authors no relative
    /// path, which then refuses one by name.</param>
    /// <param name="definition">The parsed definition carrying <paramref name="documentDirectory"/>, or
    /// <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named parse or schema failure, or empty on success.</param>
    /// <returns>Whether the bytes parsed.</returns>
    public static bool TryParseBeside(ReadOnlyMemory<byte> utf8, string sourceName, string? documentDirectory,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string reason) =>
        TryParseSourceBeside(utf8, sourceName, documentDirectory, null, out definition, out reason);

    internal static bool TryParseSourceBeside(ReadOnlyMemory<byte> utf8, string sourceName, string? documentDirectory, WorldEditSource? source,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string reason) {
        if (source is not null && source.Read(utf8, sourceName, documentDirectory, out definition)) {
            reason = string.Empty;
            return true;
        }
        var trace = source?.Trace() ?? default;
        try {
            if (!WorldDefinitionFileSource.TryParseSource(source: source, definition: out var parsed, reason: out reason, sourceName: sourceName, utf8: utf8)) {
                definition = null;
                return false;
            }
            definition = (parsed! with { DocumentDirectory = documentDirectory });
            return true;
        } finally {
            if (source is not null) { source.ParseReads = trace.End(); }
        }
    }

    /// <summary>Loads composed bytes and retains the final, draw-resolved document's validation and programs.</summary>
    /// <param name="utf8">The composed JSON bytes.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="admission">The final validation result, or null on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <param name="instanceIdentity">The instance identity used for first-fill draws.</param>
    /// <param name="neighbours">The resolver proving cross-document claims.</param>
    /// <param name="catalogFingerprint">The host's composition cache partition.</param>
    /// <param name="catalog">The selected catalog, or null to defer provider checks.</param>
    /// <param name="overrides">Rewrites the drawn document before its one admission, or null when the host
    /// overrides nothing the document carries.</param>
    /// <param name="compiled">The compiled world the drawn document is read from or written to, or null to draw the
    /// document without one.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>), or null for bytes that came from no file.</param>
    /// <returns>Whether the document loaded and validated.</returns>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    /// <param name="sourceContentHash">The content pin of the composition <paramref name="utf8"/> is
    /// (<see cref="WorldDefinitionFileSource.TryComposeChainBytes(IWorldDocumentSource, string, byte[], out byte[], out string, out string, string, IMachineValidationCatalog)"/>),
    /// carried on the admission as <see cref="WorldDefinitionAdmission.SourceContentHash"/>, or <see langword="null"/>
    /// for bytes no reload reads again.</param>
    public static bool TryLoadForAdmission(ReadOnlyMemory<byte> utf8, string sourceName,
        out WorldDefinitionAdmission? admission, out string reason, string instanceIdentity = BootInstanceName,
        IWorldNeighbourResolver? neighbours = null, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null,
        Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldRequest? compiled = null, string? documentDirectory = null, WorldDrawSampler? keys = null,
        string? sourceContentHash = null) {
        if (!TryLoadAdmitted(admission: out admission, catalog: catalog, compiled: compiled, documentDirectory: documentDirectory, instanceIdentity: instanceIdentity,
            keys: keys, neighbours: neighbours, overrides: overrides, reason: out reason, sourceName: sourceName, utf8: utf8)) {
            return false;
        }
        admission!.SourceContentHash = sourceContentHash;
        return true;
    }
    private static bool TryLoadAdmitted(ReadOnlyMemory<byte> utf8, string sourceName, out WorldDefinitionAdmission? admission, out string reason, string instanceIdentity,
        IWorldNeighbourResolver? neighbours, IMachineValidationCatalog? catalog, Func<WorldDefinition, WorldDefinition>? overrides, CompiledWorldRequest? compiled,
        string? documentDirectory, WorldDrawSampler? keys) {
        admission = null;
        if (!TryDecode(json: out var json, reason: out reason, sourceName: sourceName, utf8: utf8)) { return false; }
        var source = new WorldEditSource(instanceIdentity);
        if (compiled is null) {
            if (!TryParseSourceBeside(source: source, definition: out var parsed, documentDirectory: documentDirectory, utf8: json,
                reason: out reason, sourceName: sourceName)) { return false; }
            return TryPrepareAndAdmit(source: source, keys: keys, catalog: catalog, definition: parsed, instanceIdentity: instanceIdentity, neighbours: neighbours,
                overrides: overrides, reason: out reason, resolved: out admission, sourceName: sourceName);
        }
        // A compiled world keyed by these bytes answers the drawn definition, so the authored one is parsed only when
        // the compiled world misses.
        _ = source.Read(json, sourceName, documentDirectory, out _);
        var recording = source.Trace();
        WorldDocumentInputs inputs;
        WorldDefinition? prepared;
        try {
            compiled.DrawKeys = keys;
            if (!compiled.TryResolve(
                composed: utf8,
                documentDirectory: documentDirectory,
                drawn: out var drawn,
                instanceIdentity: instanceIdentity,
                parse: () => (TryParseBeside(definition: out var authored, documentDirectory: documentDirectory, utf8: json, reason: out var parseReason, sourceName: sourceName)
                    ? (authored, string.Empty)
                    : (null, parseReason)),
                reason: out reason,
                sourceName: sourceName
            ) || !TrySettleBootValues(documentDirectory: documentDirectory, drawn: drawn, overrides: overrides, reason: out reason, resolved: out prepared, sourceName: sourceName)) {
                return false;
            }
            WorldDefinitionFileSource.RememberSourceMembers(json.Span, drawn);
        } finally {
            inputs = recording.End();
        }
        source.Remember(prepared!, inputs, overrides is not null);
        if (!WorldDefinitionValidator.TryAdmitCore(admission: out admission, definition: prepared!, machines: catalog, neighbours: neighbours, proveNeighbours: true, reason: out var refusal)) {
            reason = $"{sourceName} document validation refused: {refusal}";
            return false;
        }
        return true;
    }
    /// <summary>Reads a composed definition a release publishes (<c>puck assemble worlds --hosted</c>, <c>puck deployment</c>,
    /// the official package scan, a release bootstrap) and returns it undrawn: draws are instance state, filled when an
    /// instance admits the published bytes under its own identity, so a published definition never carries one
    /// instance's cells. The read still proves the document admits: a copy is drawn for
    /// <see cref="BootInstanceName"/>, settled and admitted exactly as a boot admits it, validating the facts the
    /// document owns (its neighbours are published beside it and prove nothing yet); the drawn copy is discarded.
    /// What comes back is the parsed document, never an admission, so nothing reads it as a document to run.</summary>
    /// <param name="json">The composed JSON text.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="definition">The parsed, undrawn definition, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, classed as <see cref="TryLoadFileForAdmission"/> classes its own, or
    /// empty on success.</param>
    /// <param name="catalog">The selected catalog, or null to defer provider checks.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>), or null for a document that came from no file.</param>
    /// <returns>Whether the document parsed and a drawn copy of it was admitted.</returns>
    public static bool TryReadPublishable(string json, string sourceName,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string reason,
        IMachineValidationCatalog? catalog = null, string? documentDirectory = null) {
        definition = null;
        if (!TryParseBeside(definition: out var parsed, documentDirectory: documentDirectory, reason: out reason, sourceName: sourceName, utf8: System.Text.Encoding.UTF8.GetBytes(s: json))) {
            return false;
        }
        if (!TryProvePublishable(catalog: catalog, definition: parsed, reason: out reason, sourceName: sourceName)) {
            return false;
        }
        definition = parsed;
        return true;
    }
    /// <summary>Proves a published, undrawn definition admits, the proof <see cref="TryReadPublishable"/> runs after
    /// it parses: a copy is drawn for <see cref="BootInstanceName"/>, settled and admitted exactly as a boot admits
    /// it, validating the facts the document owns (its neighbours are published beside it and prove nothing yet);
    /// the drawn copy is discarded and <paramref name="definition"/> is never modified. A caller holding a parsed
    /// published definition, such as a release transition comparing two packages, proves it here rather than
    /// validating it undrawn.</summary>
    /// <param name="definition">The parsed, undrawn definition.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="reason">The named refusal, classed as <see cref="TryLoadFileForAdmission"/> classes its own, or
    /// empty on success.</param>
    /// <param name="catalog">The selected catalog, or null to defer provider checks.</param>
    /// <returns>Whether a drawn copy of the definition was admitted.</returns>
    public static bool TryProvePublishable(WorldDefinition definition, string sourceName, out string reason, IMachineValidationCatalog? catalog = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        try {
            return TryPrepareAndAdmit(source: null, keys: WorldDrawSampler.Preview, catalog: catalog, definition: definition, instanceIdentity: BootInstanceName, neighbours: null,
                proveNeighbours: false, reason: out reason, resolved: out _, sourceName: sourceName);
        } catch (Exception exception) {
            reason = $"{sourceName} is not a valid {WorldDefinition.SchemaVersion} document: {exception.Message.ReplaceLineEndings(replacementText: " ")}";
            return false;
        }
    }
    /// <summary>Reads a file as an edit of a running world: composes it, fills its first-fill draw sites for
    /// <paramref name="instanceIdentity"/> and settles its boot values, exactly as <see cref="TryLoadFileForAdmission"/>
    /// prepares a document, but admits nothing. The authority the edit is sent to validates what it installs once; a
    /// sender validating the same document first would only repeat that work.</summary>
    /// <param name="path">The document file.</param>
    /// <param name="definition">The drawn, settled definition; <see langword="null"/> on refusal and when the file still
    /// composes to <paramref name="unchangedFrom"/>.</param>
    /// <param name="contentHash">The content-address pin of the composition read
    /// (<see cref="WorldDefinitionFileSource.ComputeContentHash"/>); empty on refusal.</param>
    /// <param name="reason">The named refusal, classed as <see cref="TryLoadFileForAdmission"/> classes its own but for
    /// validation, which this read never runs; empty on success.</param>
    /// <param name="unchangedFrom">The pin of the source revision the caller holds, or <see langword="null"/>: a file
    /// that composes to it is not parsed or drawn, and the read succeeds with no definition.</param>
    /// <param name="instanceIdentity">The instance identity used for first-fill draws.</param>
    /// <param name="documents">The source the root and every basis/import reference read through, or
    /// <see langword="null"/> for <see cref="WorldDefinitionFileSource.LocalDocuments"/>.</param>
    /// <param name="catalog">The selected catalog, or null to defer provider checks.</param>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    /// <param name="previous">The installed source revision whose unchanged sections the parser can reuse.</param>
    /// <returns>Whether the file composed, and drew and settled unless it was unchanged.</returns>
    public static bool TryLoadFileForEdit(string path, out WorldDefinition? definition, out string contentHash, out string reason, string? unchangedFrom = null,
        string instanceIdentity = BootInstanceName, IWorldDocumentSource? documents = null, IMachineValidationCatalog? catalog = null, WorldDrawSampler? keys = null, WorldDefinition? previous = null) {
        definition = null;
        contentHash = string.Empty;
        try {
            var source = new WorldEditSource(instanceIdentity, previous);
            if (!WorldDefinitionFileSource.TryLoadParsed(catalog: catalog, catalogFingerprint: string.Empty, contentHash: out var parsedHash,
                    definition: out var parsed, documents: documents, path: path, reason: out reason, unchangedFrom: unchangedFrom, source: source)) {
                return false;
            }
            if (parsed is not null && !TryPrepareEdit(source, parsed, path, instanceIdentity, keys, true, out definition, out reason)) { return false; }

            contentHash = parsedHash;
            return true;
        } catch (Exception exception) {
            definition = null;
            reason = $"{path} is not a valid {WorldDefinition.SchemaVersion} document: {WorldJsonPayload.Reason(exception: exception)}";
            return false;
        }
    }
    /// <summary>Reads already-composed bytes as an edit of a running world, the bytes-level twin of
    /// <see cref="TryLoadFileForEdit"/> for a document that arrived from somewhere other than a local file: parses
    /// them, fills the document's first-fill draw sites for <paramref name="instanceIdentity"/> and settles its boot
    /// values, and admits nothing. A refusal never throws.</summary>
    /// <param name="utf8">The document's already-composed UTF-8 JSON bytes.</param>
    /// <param name="sourceName">The bytes' own source name, echoed in every refusal.</param>
    /// <param name="definition">The drawn, settled definition; <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <param name="instanceIdentity">The instance identity used for first-fill draws.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside, which bytes carry no
    /// trace of; <see langword="null"/> for a document that has none.</param>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    /// <param name="previous">The installed source revision whose unchanged sections the parser can reuse.</param>
    /// <returns>Whether the bytes parsed, drew and settled.</returns>
    public static bool TryLoadForEdit(ReadOnlyMemory<byte> utf8, string sourceName, out WorldDefinition? definition, out string reason,
        string instanceIdentity = BootInstanceName, string? documentDirectory = null, WorldDrawSampler? keys = null, WorldDefinition? previous = null) {
        definition = null;
        try {
            var source = new WorldEditSource(instanceIdentity, previous);
            return TryDecode(json: out var json, reason: out reason, sourceName: sourceName, utf8: utf8) &&
                TryParseSourceBeside(json, sourceName, documentDirectory, source, out var parsed, out reason) &&
                TryPrepareEdit(source, parsed, sourceName, instanceIdentity, keys, false, out definition, out reason);
        } catch (Exception exception) {
            definition = null;
            reason = $"{sourceName} is not a valid {WorldDefinition.SchemaVersion} document: {WorldJsonPayload.Reason(exception: exception)}";
            return false;
        }
    }
    private static bool TryPrepareEdit(WorldEditSource source, WorldDefinition parsed, string sourceName,
        string instanceIdentity, WorldDrawSampler? keys, bool file, out WorldDefinition? definition, out string reason) {
        var input = parsed.ReadFromFile == file ? parsed : parsed with { ReadFromFile = file };
        if (source.Reused) {
            WorldEditSource.Carry(parsed, input);
            definition = input;
            reason = string.Empty;
            return true;
        }
        var trace = source.Trace();
        WorldDocumentInputs reads;
        try {
            if (!TryPrepareBootValues(input, sourceName, instanceIdentity, out definition, out reason, keys: keys)) { return false; }
        } finally {
            reads = trace.End();
        }
        source.Remember(definition!, reads);
        return true;
    }
    /// <summary>Loads a file and retains the final, draw-resolved document's validation and programs — the one door
    /// every document file is admitted through: the boot, an instance start, a transfer's destination,
    /// <c>world.load</c>/<c>world.reload</c> with the replay drive's re-read of what they pinned, the owned-world
    /// catalog and its cloud-sync gate, and the CLI's inspections. It composes the file, fills its first-fill draw
    /// sites for <paramref name="instanceIdentity"/>, settles its boot values, and admits the result, so a document
    /// whose references read a drawn cell is never admitted, or carried anywhere, unfilled.
    /// <para>A refusal never throws; <paramref name="reason"/>'s opening words name its class: <c>no file at</c>,
    /// <c>cannot read</c>, <c>cannot decode</c>, <c>&lt;path&gt; composition refused</c>, <c>&lt;path&gt; draw
    /// refused</c>, <c>&lt;path&gt; could not resolve a state reference</c>, <c>&lt;path&gt; document validation
    /// refused</c>, or <c>&lt;path&gt; is not a valid puck.world.definition.v1 document</c>. Only <c>cannot decode</c>
    /// and the last are verdicts on the bytes alone; the others rest on the moment (a lock, a vanished file), on files
    /// beside this one (a composition link or adjacency neighbour not in place yet), or on the drawing identity, so a
    /// caller acting destructively on a refusal classifies it first.</para></summary>
    /// <param name="path">The document file.</param>
    /// <param name="admission">The final validation result, or null on refusal.</param>
    /// <param name="contentHash">The content-address pin of the document read
    /// (<see cref="WorldDefinitionFileSource.ComputeContentHash"/>), taken before any draw so a draw's outcome never
    /// moves it; empty on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <param name="instanceIdentity">The instance identity used for first-fill draws.</param>
    /// <param name="neighbours">The resolver proving cross-document claims.</param>
    /// <param name="proveNeighbours">Whether cross-document claims are proved through <paramref name="neighbours"/>;
    /// <see langword="false"/> validates only the facts the document owns, for a read on the tick path, which never
    /// reaches a transport.</param>
    /// <param name="catalogFingerprint">The host's composition cache partition.</param>
    /// <param name="catalog">The selected catalog, or null to defer provider checks.</param>
    /// <param name="overrides">Rewrites the drawn document before its one admission, or null when the host
    /// overrides nothing the document carries.</param>
    /// <param name="compiled">The compiled world the drawn document is read from or written to, or null to draw the
    /// document without one.</param>
    /// <param name="documents">The source the root and every basis/import reference read through, or
    /// <see langword="null"/> for <see cref="WorldDefinitionFileSource.LocalDocuments"/>. A source that lowers
    /// <c>.puck</c> makes <paramref name="contentHash"/> pin the lowered document.</param>
    /// <param name="displayName">What every refusal calls the document, or <see langword="null"/> to call it by its path. A
    /// host that must not name the file's directory (the owned-world catalog) passes the file name.</param>
    /// <returns>Whether the document loaded and validated.</returns>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    public static bool TryLoadFileForAdmission(string path, out WorldDefinitionAdmission? admission, out string contentHash, out string reason,
        string instanceIdentity = BootInstanceName, IWorldNeighbourResolver? neighbours = null, bool proveNeighbours = true,
        string catalogFingerprint = "", IMachineValidationCatalog? catalog = null,
        Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldRequest? compiled = null, IWorldDocumentSource? documents = null, string? displayName = null, WorldDrawSampler? keys = null) {
        var shown = (displayName ?? path);

        admission = null;
        contentHash = string.Empty;
        try {
            if (documents is null && catalog is not null && catalog.CompositionFingerprint == catalogFingerprint &&
                compiled?.ReadRelease(path, instanceIdentity, catalogFingerprint, keys) is { } release) {
                var directory = WorldDocumentPaths.DirectoryOf(path);
                if (!TrySettleBootValues(release.Drawn, directory, shown, out var prepared, out reason, overrides)) { return false; }
                var changes = overrides is null ? WorldDocumentInputs.None :
                    WorldDocumentInputs.Changed(WorldStateSettlement.SettleBeforeAdmission(release.Drawn), prepared!);
                var plan = WorldDefinitionValidator.PlanRelease(release.Passed, changes);
                if (!WorldDefinitionValidator.TryAdmitCore(prepared!, catalog, neighbours, proveNeighbours, out admission, out var refusal, plan)) {
                    reason = $"{shown} document validation refused: {refusal}";
                    return false;
                }
                admission.SourceContentHash = contentHash = release.ContentPin;
                return true;
            }
            var source = new WorldEditSource(instanceIdentity);
            if (!WorldDefinitionFileSource.TryLoadParsed(source: source, catalog: catalog, catalogFingerprint: catalogFingerprint, contentHash: out var parsedHash,
                    definition: out var parsed, displayName: displayName, documents: documents, path: path, reason: out reason) ||
                !TryPrepareAndAdmit(source: source, keys: keys, catalog: catalog, compiled: compiled, definition: parsed! with { ReadFromFile = true }, instanceIdentity: instanceIdentity, neighbours: neighbours,
                    overrides: overrides, proveNeighbours: proveNeighbours, reason: out reason, resolved: out admission, sourceName: shown)) {
                return false;
            }

            admission!.SourceContentHash = parsedHash;
            contentHash = parsedHash;
            return true;
        } catch (Exception exception) {
            admission = null;
            reason = $"{shown} is not a valid {WorldDefinition.SchemaVersion} document: {WorldJsonPayload.Reason(exception: exception)}";
            return false;
        }
    }
}
