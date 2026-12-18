using Puck.Abstractions.Machines;
using Puck.Assets;
using Puck.World.Transpiler.Composition;

namespace Puck.World.Transpiler;

// Admitting a single-document `.puck` world source the way the game boots one: its compiled document's
// basis-and-imports graph composed beside the source through the session, then one load and admission that proves its
// adjacency claims against the documents beside it. The game's boot loader and the laws that pin a boot's work both go
// through here.
public sealed partial class WorldCompileSession {
    /// <summary>Composes and admits <paramref name="document"/>, the document <paramref name="path"/> compiled to.</summary>
    /// <param name="path">The full path of the <c>.puck</c> source; its basis, imports and neighbours resolve beside
    /// it.</param>
    /// <param name="document">The source's compiled document, UTF-8 (<see cref="WorldCompiledSource.Document"/>).</param>
    /// <param name="admission">The admitted document and its retained programs, or <see langword="null"/> on
    /// refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog used for provider composition and validation, or
    /// <see langword="null"/> to defer provider checks.</param>
    /// <param name="overrides">Rewrites the loaded document before its one admission, or <see langword="null"/> when
    /// the host overrides nothing the document carries.</param>
    /// <param name="compiled">The compiled world the drawn document is read from or written to, or
    /// <see langword="null"/> to draw the document without one.</param>
    /// <param name="sourceCompilation">The already compiled root and its input facts, when available.</param>
    /// <returns><see langword="true"/> when the document composed, loaded and was admitted.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    /// <param name="keys">The installed world sampler, or null for an authoring preview.</param>
    public bool TryLoadForAdmission(string path, byte[] document, out WorldDefinitionAdmission? admission, out string reason, string catalogFingerprint = "",
        IMachineValidationCatalog? catalog = null, Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldRequest? compiled = null, WorldCompiledSource? sourceCompilation = null, WorldDrawSampler? keys = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);
        ArgumentNullException.ThrowIfNull(argument: document);

        admission = null;

        if (!TryComposeBytes(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            contentPin: out var contentPin,
            document: document,
            json: out var json,
            path: path,
            reason: out reason,
            sourceCompilation: sourceCompilation
        )) {
            return false;
        }

        var directory = WorldDocumentPaths.DirectoryOf(documentPath: path);

        return WorldDefinitionLoader.TryLoadForAdmission(
            keys: keys,
            admission: out admission,
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            documentDirectory: directory,
            instanceIdentity: WorldDefinitionLoader.BootInstanceName,
            neighbours: new WorldFileNeighbourResolver(
                baseDirectory: () => directory,
                catalog: catalog,
                catalogFingerprint: catalogFingerprint
            ),
            overrides: overrides,
            compiled: compiled,
            reason: out reason,
            sourceContentHash: contentPin,
            sourceName: path,
            utf8: json
        );
    }
    /// <summary>Composes <paramref name="document"/> beside <paramref name="path"/> and parses the result: the
    /// authored definition a boot of the document keys its compiled world by (<see cref="CompiledWorld.HeaderFor"/>),
    /// before any draw.</summary>
    /// <param name="path">The full path the document is read as: its <c>.puck</c> source or its <c>.world.json</c>
    /// file; its basis and imports resolve beside it.</param>
    /// <param name="document">The document, UTF-8.</param>
    /// <param name="authored">The parsed, composed, undrawn definition, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or <see langword="null"/> to defer provider checks.</param>
    /// <param name="sourceCompilation">The already compiled root and its input facts, when available.</param>
    /// <returns><see langword="true"/> when the document composed and parsed.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public bool TryReadAuthored(string path, byte[] document, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? authored, out string reason,
        string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldCompiledSource? sourceCompilation = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);
        ArgumentNullException.ThrowIfNull(argument: document);

        return TryComposeAndParse(authored: out authored, catalog: catalog, catalogFingerprint: catalogFingerprint, composed: out _,
            document: document, path: path, reason: out reason, sourceCompilation: sourceCompilation);
    }

    // Composes the document and parses the composition beside the document's directory, keeping the composed bytes a
    // compiled world's header pins.
    private bool TryComposeAndParse(string path, byte[] document, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? authored,
        out byte[] composed, out string reason, string catalogFingerprint, IMachineValidationCatalog? catalog, WorldCompiledSource? sourceCompilation) {
        authored = null;

        return (TryComposeBytes(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            contentPin: out _,
            document: document,
            json: out composed,
            path: path,
            reason: out reason,
            sourceCompilation: sourceCompilation
        ) && WorldDefinitionLoader.TryParseBeside(
            definition: out authored,
            documentDirectory: WorldDocumentPaths.DirectoryOf(documentPath: path),
            reason: out reason,
            sourceName: path,
            utf8: composed
        ));
    }

    /// <summary>Composes and parses <paramref name="document"/> (<see cref="TryReadAuthored"/>) and derives its
    /// compiled world fresh for the boot instance (<see cref="CompiledWorld.TryCompile"/>): the file <c>puck compile</c>
    /// and the build write beside a document, carrying the standard chunks.</summary>
    /// <param name="path">The full path the document is read as; its basis and imports resolve beside it.</param>
    /// <param name="document">The document, UTF-8.</param>
    /// <param name="compiledWorld">The compiled world, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">Why the document has no compiled world, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or <see langword="null"/> to defer provider checks.</param>
    /// <param name="sourceCompilation">The already compiled root and its input facts, when available.</param>
    /// <returns><see langword="true"/> when the document composed, parsed, drew, and every chunk derived.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public bool TryCompileWorld(string path, byte[] document, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out byte[]? compiledWorld, out string reason,
        string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldCompiledSource? sourceCompilation = null) {
        ArgumentNullException.ThrowIfNull(argument: document);

        compiledWorld = null;

        // The header records the composed bytes' hash, which a boot composing the same bytes keys the compiled world by
        // before it parses anything.
        return (TryComposeAndParse(
            authored: out var parsed,
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            composed: out var json,
            document: document,
            path: path,
            reason: out reason,
            sourceCompilation: sourceCompilation
        ) && CompiledWorld.TryCompile(
            authored: parsed,
            bytes: out compiledWorld,
            catalogFingerprint: catalogFingerprint,
            chunks: CompiledWorldChunks.Standard,
            instanceIdentity: WorldDefinitionLoader.BootInstanceName,
            reason: out reason,
            sourceHash: AssetContentHash.Compute(content: json),
            sourceName: path
        ));
    }
    /// <summary>Derives the compiled world of a document already composed and parsed
    /// (<see cref="Validation.WorldSemanticValidator.ValidateComposedWorld"/>), as <see cref="TryCompileWorld"/> derives
    /// it from the document it composes: the header pins <paramref name="composed"/>, the bytes a boot composing the same
    /// document keys the compiled world by.</summary>
    /// <param name="path">The full path the document is read as.</param>
    /// <param name="composed">The composed document's compact UTF-8 JSON.</param>
    /// <param name="authored">The definition parsed from <paramref name="composed"/> beside <paramref name="path"/>'s
    /// directory.</param>
    /// <param name="compiledWorld">The compiled world, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">Why the document has no compiled world, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <returns><see langword="true"/> when every chunk derived.</returns>
    public static bool TryCompileComposed(string path, byte[] composed, WorldDefinition authored, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out byte[]? compiledWorld, out string reason,
        string catalogFingerprint = "") {
        ArgumentNullException.ThrowIfNull(argument: composed);
        ArgumentNullException.ThrowIfNull(argument: authored);

        return CompiledWorld.TryCompile(
            authored: authored,
            bytes: out compiledWorld,
            catalogFingerprint: catalogFingerprint,
            chunks: CompiledWorldChunks.Standard,
            instanceIdentity: WorldDefinitionLoader.BootInstanceName,
            reason: out reason,
            sourceHash: AssetContentHash.Compute(content: composed),
            sourceName: path
        );
    }
    /// <summary>Composes <paramref name="document"/>' basis-and-imports graph through this session as
    /// <see cref="TryCompose"/> does, taking the composed document as its bytes: a held composition's image, which is
    /// shared and never to be written, or the composed tree written once; no tree is built for a held image. Hands back
    /// the composition's content pin, the pin a reload's edit read of the same source computes
    /// (<see cref="WorldDefinitionFileSource.TryComposeChainBytes(IWorldDocumentSource, string, byte[], out byte[], out string, out string, string, IMachineValidationCatalog)"/>),
    /// so a boot can hold it as its source revision's.</summary>
    /// <param name="path">The document's resolved path.</param>
    /// <param name="document">The document's bytes.</param>
    /// <param name="json">The composed document's compact UTF-8 JSON, or <paramref name="document"/> itself when it
    /// names neither a basis nor imports.</param>
    /// <param name="contentPin">The composition's content pin, or empty on refusal.</param>
    /// <param name="reason">The refusal, naming <paramref name="path"/>, or empty on success.</param>
    /// <param name="catalogFingerprint">Stable metadata fingerprint used to partition the composition cache.</param>
    /// <param name="catalog">The explicit machine catalog used for metadata rewriting, or <see langword="null"/>.</param>
    /// <param name="sourceCompilation">The compile of the root's own source, whose facts the composition keeps, or
    /// <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the graph composed.</returns>
    public bool TryComposeBytes(string path, byte[] document, out byte[] json, out string contentPin, out string reason, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldCompiledSource? sourceCompilation = null) {
        json = document;

        using var pass = CompileInputs.Pass();

        if (!WorldDefinitionFileSource.TryComposeChainBytes(
            catalog: catalog,
            catalogFingerprint: catalogFingerprint,
            composedJson: out var composed,
            contentPin: out contentPin,
            reason: out var composeReason,
            rootBytes: document,
            rootResolvedName: Puck.Abstractions.PuckPaths.Slashed(path: path),
            source: ((sourceCompilation is null) ? this : WithRoot(sourceCompilation: sourceCompilation))
        )) {
            reason = $"{path} composition refused: {composeReason}";

            return false;
        }

        if (composed is not null) {
            json = composed;
        }

        reason = string.Empty;
        return true;
    }
}
