using Puck.Abstractions;
using Puck.Abstractions.Machines;

namespace Puck.World;

/// <summary>The boot world document plus the console's tracked document origin — the DI singleton
/// <c>world.save</c> reads to learn its default target, <c>world.status</c> reads to report its source, and
/// <c>world.reload</c> reads to know what to re-read.</summary>
/// <remarks><see cref="SourcePath"/> is intentionally settable, not <c>init</c>: a runtime <c>world.load</c> that
/// installs a different document moves what the console considers "the current origin" for every later
/// <c>world.save</c>/<c>world.status</c>/<c>world.reload</c> — see <c>WorldPostBuildWiring.Install</c>'s
/// <c>Server.WorldServer.EchoTap</c> subscriber, the one writer, which updates it only after the server's own
/// echo confirms the rebuild actually applied (never eagerly at submit time, when the server might still refuse it).
/// <see cref="Definition"/> stays <c>init</c>-only: it is the boot document, read once during composition to seed
/// the initial <c>Server.WorldServer</c>/population — the running server's own live/base definitions are what
/// carry every later state, never this record.</remarks>
/// <param name="Definition">The boot world definition (read once, at composition).</param>
/// <param name="SourcePath">The file the current document origin resolves to.</param>
public sealed record WorldDefinitionSource(WorldDefinition Definition, string SourcePath) {
    /// <summary>Gets the boot operation's validation result. A changed definition must clear or replace it;
    /// post-build composition must complete its environment checks before the host starts.</summary>
    public WorldDefinitionAdmission? Admission { get; init; }
    /// <summary>The sampler for this boot when it installs a live authority.</summary>
    public WorldDrawSampler? DrawKeys { get; init; }
    /// <summary>The original composition and selected entry corresponding to its boot-private staged path.</summary>
    public (string StagedPath, string SavedDocument)? CompositionOrigin { get; init; }
    /// <summary>Owns the boot-private composition overlays until the host exits.</summary>
    public IDisposable? Staging { get; init; }
    /// <summary>The file the current document origin resolves to; see the class remarks for why this is settable and
    /// who the one writer is.</summary>
    public string SourcePath { get; set; } = SourcePath;
}
/// <summary>
/// Resolves the world definition at boot from the document a <c>--world &lt;path&gt;</c> argument names, loaded through
/// <see cref="WorldJsonContext"/>, schema-checked, and passed through <see cref="WorldDefinitionValidator"/>. The
/// engine has no default world: a boot is handed the world it runs.
/// </summary>
/// <remarks>Every resolved path is an assertion: absent, unreadable, or invalid, it fails the boot with a named reason
/// and a non-zero exit. A typo or missing shipped asset must never quietly run some other world. Boot prints exactly
/// one <c>[world] definition:</c> line naming the successfully loaded file.</remarks>
public static partial class WorldDefinitionLoader {
    /// <summary>The reserved name of the world the composition root's instance host boots with — the canonical
    /// spelling <c>Puck.World</c>'s <c>WorldInstanceHost.BootInstanceName</c> derives from, since this project
    /// cannot see that composition-root type.</summary>
    public const string BootInstanceName = "boot";

    /// <summary>Returns the subject a world's process signs its federation claims as when none is named for the run: its
    /// <c>host.authorityNamespace</c>, else the boot instance's name (an absent namespace means the world is colocated
    /// with its resolver).</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The subject.</returns>
    public static string FederationSubject(WorldDefinition definition) =>
        ((definition.Host.AuthorityNamespace is { Length: > 0 } authored) ? authored : BootInstanceName);

    /// <summary>Returns whether a world instance name is the boot world's (<see cref="BootInstanceName"/>), ordinally.</summary>
    /// <param name="name">The world instance name, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when <paramref name="name"/> is the boot world's name.</returns>
    public static bool IsBootInstance(string? name) => string.Equals(
        a: name,
        b: BootInstanceName,
        comparisonType: StringComparison.Ordinal
    );

    // Every byte-level load door decodes here, so the boot ledger counts each such load once; a file load counts in
    // WorldDefinitionFileSource.TryLoadParsed instead.
    // The document is read from its bytes as the text they decode to (Puck.Confinement.FileContent.Utf8), never decoded
    // into a string.
    private static bool TryDecode(ReadOnlyMemory<byte> utf8, string sourceName, out ReadOnlyMemory<byte> json, out string reason) {
        json = default;
        WorldBootWork.Count(kind: WorldBootWork.Loads);

        try {
            json = Puck.Confinement.FileContent.Utf8(content: utf8);
        } catch (Exception exception) {
            reason = $"cannot decode {sourceName}: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }

        reason = string.Empty;
        return true;
    }
    // Boot values settle before full admission. The preflight reuses the validators for inputs a draw can
    // consume or replace; only the final document earns a receipt and compiles its rules.
    private static bool TryPrepareAndAdmit(WorldEditSource? source, WorldDefinition definition, string sourceName, string instanceIdentity,
        IWorldNeighbourResolver? neighbours, out WorldDefinitionAdmission? resolved, out string reason, IMachineValidationCatalog? catalog = null,
        Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldRequest? compiled = null, bool proveNeighbours = true, WorldDrawSampler? keys = null) {
        resolved = null;
        var recording = source?.Trace() ?? default;
        WorldDocumentInputs inputs;
        WorldDefinition? prepared;
        try {
            if (!TryPrepareBootValues(keys: keys, compiled: compiled, definition: definition, instanceIdentity: instanceIdentity, overrides: overrides, reason: out reason, resolved: out prepared, sourceName: sourceName)) { return false; }
        } finally {
            inputs = recording.End();
        }
        source?.Remember(prepared!, inputs, overrides is not null);
        if (!WorldDefinitionValidator.TryAdmitCore(admission: out resolved, definition: prepared!, machines: catalog, neighbours: neighbours, proveNeighbours: proveNeighbours, reason: out var refusal)) {
            reason = $"{sourceName} document validation refused: {refusal}";
            return false;
        }
        return true;
    }

    /// <summary>Draws a parsed, composed document for one instance: checks the inputs a draw consumes, resolves every
    /// first-fill draw site from <paramref name="instanceIdentity"/>, and resolves the state references the draws
    /// filled. The result is the drawn, resolved definition a compiled world's <c>DEFN</c> chunk stores.</summary>
    /// <param name="definition">The parsed, composed document.</param>
    /// <param name="sourceName">The origin echoed in refusals.</param>
    /// <param name="instanceIdentity">The instance identity, the draw seed ladder's instance rung.</param>
    /// <param name="drawn">The drawn, resolved definition, or <see langword="null"/> on refusal.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the document drew and every reference resolved.</returns>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    public static bool TryDraw(WorldDefinition definition, string sourceName, string instanceIdentity,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? drawn, out string reason, WorldDrawSampler? keys = null) {
        drawn = null;
        if (!WorldDefinitionValidator.TryValidateBootInputs(definition: definition, reason: out var inputReason)) {
            reason = $"{sourceName} document validation refused: {inputReason}";
            return false;
        }
        if (!WorldDrawBootResolver.TryResolve(
            keys: keys,
            definition: definition,
            instanceIdentity: instanceIdentity,
            reason: out reason,
            resolved: out var resolved
        )) {
            reason = $"{sourceName} draw refused: {reason}";

            return false;
        }

        // A reference into a draw site could not fill at parse (the cell had no value yet); the drawn document
        // is the first one that can answer it.
        if (!WorldStateDocumentValues.TryResolve(
            definition: resolved,
            reason: out var referenceReason,
            resolved: out var referenced
        )) {
            reason = $"{sourceName} could not resolve a state reference after its draws resolved: {referenceReason}";

            return false;
        }

        drawn = referenced;
        reason = string.Empty;

        return true;
    }

    private static bool TryPrepareBootValues(WorldDefinition definition, string sourceName, string instanceIdentity,
        out WorldDefinition? resolved, out string reason, Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldRequest? compiled = null, WorldDrawSampler? keys = null) {
        resolved = null;

        WorldDefinition? drawn;

        if (compiled is not null) {
            compiled.DrawKeys = keys;
            if (!compiled.TryResolve(
                authored: definition,
                drawn: out drawn,
                instanceIdentity: instanceIdentity,
                reason: out reason,
                sourceName: sourceName
            )) {
                return false;
            }
        } else if (!TryDraw(
            keys: keys,
            definition: definition,
            drawn: out drawn,
            instanceIdentity: instanceIdentity,
            reason: out reason,
            sourceName: sourceName
        )) {
            return false;
        }

        if (definition.ReadFromFile && !drawn!.ReadFromFile) { drawn = drawn with { ReadFromFile = true }; }
        return TrySettleBootValues(documentDirectory: definition.DocumentDirectory, drawn: drawn!, overrides: overrides, reason: out reason, resolved: out resolved, sourceName: sourceName);
    }

    private static bool TrySettleBootValues(WorldDefinition drawn, string? documentDirectory, string sourceName,
        out WorldDefinition? resolved, out string reason, Func<WorldDefinition, WorldDefinition>? overrides) {
        // A host override rewrites the document before it is proved, never after: an overridden boot is admitted
        // and compiled exactly once, for the document it will run.
        if (overrides is not null) {
            drawn = (overrides(arg: drawn) ?? throw new InvalidOperationException(message: $"{sourceName} boot override returned no document."));
        }

        // The last step before the one admission: the rows the server installs are the rows validation reads.
        // A draw may rebuild the document from its JSON, which carries no directory; the one the load read is kept.
        resolved = (WorldStateSettlement.SettleBeforeAdmission(definition: drawn) with { DocumentDirectory = documentDirectory });
        reason = string.Empty;

        return true;
    }

    /// <summary>Loads composed bytes while asynchronously resolving the document's declared neighbours.</summary>
    /// <param name="utf8">The already composed document bytes.</param>
    /// <param name="sourceName">The source echoed in refusals.</param>
    /// <param name="instanceIdentity">The running instance's draw identity.</param>
    /// <param name="resolve">Reads each neighbour without blocking a scheduler thread.</param>
    /// <param name="cancellationToken">Cancels the load and neighbour reads.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or null when provider semantics are deferred.</param>
    /// <param name="documentDirectory">The directory the document's relative paths resolve beside
    /// (<see cref="WorldDefinition.DocumentDirectory"/>), which bytes carry no trace of; <see langword="null"/> for a
    /// document that has none.</param>
    /// <returns>The admitted document with its retained programs, or its named refusal.</returns>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    public static async ValueTask<(WorldDefinitionAdmission? Admission, string Reason)> LoadAsync(
        ReadOnlyMemory<byte> utf8, string sourceName, string instanceIdentity,
        Func<string, CancellationToken, ValueTask<WorldNeighbourResolution>> resolve, CancellationToken cancellationToken,
        string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, string? documentDirectory = null, WorldDrawSampler? keys = null
    ) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryLoadForEdit(definition: out var prepared, documentDirectory: documentDirectory, instanceIdentity: instanceIdentity, keys: keys, reason: out var reason, sourceName: sourceName, utf8: utf8)) {
            return (null, reason);
        }
        var neighbours = new ResolvedNeighbours();

        foreach (var reference in (prepared!.References ?? [])) {
            cancellationToken.ThrowIfCancellationRequested();
            if (reference is null) { continue; } // Full validation below names malformed reference rows.
            var key = reference.NeighbourKey;

            if (
                (key is not null) &&
                !neighbours.Values.ContainsKey(key: key)
            ) {
                neighbours.Values.Add(
                    key: key,
                    value: await resolve(
                        key,
                        cancellationToken
                    ).ConfigureAwait(continueOnCapturedContext: false)
                );
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!WorldDefinitionValidator.TryAdmit(
            admission: out var admission,
            definition: prepared,
            machines: catalog,
            neighbours: neighbours,
            reason: out reason
        )) { return (null, $"{sourceName} document validation refused: {reason}"); }
        return (admission, string.Empty);
    }
    /// <summary>Loads and validates a world document from already-read, already-composed UTF-8 JSON bytes — the
    /// bytes-level twin of <see cref="TryLoadFile"/>, for a document that arrived from somewhere other than a local
    /// file (a hosted world's blob-store read). The bytes must already be composed: validation refuses a surviving
    /// <c>imports</c> member by name, since this entry has no directory to resolve an import against.</summary>
    /// <param name="utf8">The document's raw, already-composed UTF-8 JSON bytes.</param>
    /// <param name="sourceName">The bytes' own source name, echoed in every refusal.</param>
    /// <param name="definition">The loaded, draw-resolved definition on success; <see langword="null"/> on failure.</param>
    /// <param name="reason">The one-line failure reason, or empty on success.</param>
    /// <param name="instanceIdentity">The running instance's own identity — the draw seed ladder's instance rung.</param>
    /// <param name="neighbours">The injected neighbour resolver a cross-document adjacency proof reads.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or null when provider semantics are deferred.</param>
    /// <returns><see langword="true"/> when the bytes loaded and validated.</returns>
    public static bool TryLoad(ReadOnlyMemory<byte> utf8, string sourceName, out WorldDefinition? definition, out string reason, string instanceIdentity = BootInstanceName, IWorldNeighbourResolver? neighbours = null, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null) {
        var accepted = TryLoadForAdmission(admission: out var admission, catalog: catalog, catalogFingerprint: catalogFingerprint, instanceIdentity: instanceIdentity,
            neighbours: neighbours, reason: out reason, sourceName: sourceName, utf8: utf8);

        definition = admission?.Definition;
        return accepted;
    }
    /// <summary>Loads and validates a world document from a file through <see cref="TryLoadFileForAdmission"/>,
    /// keeping only the admitted definition. Any failure yields a one-line reason (line endings collapsed) and
    /// <see langword="false"/>, and the three failure classes are named apart: an absent file, an unreadable file, and
    /// an invalid document. An incomplete document — one missing a section the canonical writer emits — is invalid
    /// like any other; the validator names every missing section. A broad catch is deliberate: a load boundary must
    /// never throw out of <see cref="TryLoadFile"/>. Every first-fill <see cref="Draw"/> site resolves
    /// (<see cref="WorldDrawBootResolver"/>) keyed off <paramref name="instanceIdentity"/>, so a fresh boot and a fresh
    /// <c>world.instance.start</c> draw independently while each stays reproducible.</summary>
    /// <param name="path">The file to load.</param>
    /// <param name="definition">The loaded, draw-resolved definition on success; <see langword="null"/> on failure.</param>
    /// <param name="reason">The one-line failure reason, or empty on success.</param>
    /// <param name="instanceIdentity">The running instance's own identity — the draw seed ladder's instance rung.
    /// Defaults to the boot instance's own name.</param>
    /// <param name="neighbours">The injected neighbour resolver a cross-document adjacency proof reads (see
    /// <see cref="WorldDefinitionValidator.Validate"/>). <see langword="null"/> (the default) is the honest answer
    /// for a caller with no reachable resolver — an authored adjacency then refuses by name
    /// for want of proof, exactly like every other call site of the underlying validator.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or null when provider semantics are deferred.</param>
    /// <returns><see langword="true"/> when the file loaded and validated.</returns>
    /// <param name="keys">The sampler for private draws, when the caller owns one.</param>
    public static bool TryLoadFile(string path, out WorldDefinition? definition, out string reason, string instanceIdentity = BootInstanceName, IWorldNeighbourResolver? neighbours = null, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null, WorldDrawSampler? keys = null) {
        var accepted = TryLoadFileForAdmission(keys: keys, admission: out var admission, catalog: catalog, catalogFingerprint: catalogFingerprint,
            contentHash: out _, instanceIdentity: instanceIdentity, neighbours: neighbours, path: path, reason: out reason);

        definition = admission?.Definition;
        return accepted;
    }
    /// <summary>Resolves the active world definition from a document file. Failure to load it refuses the
    /// boot.</summary>
    /// <param name="path">The document file, absolute or relative to the current directory.</param>
    /// <param name="source">The resolved definition and its origin, when this returns <see langword="true"/>.</param>
    /// <param name="failure">The one-line boot-failure message, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or null when provider semantics are deferred.</param>
    /// <param name="overrides">Rewrites the drawn document before its one admission, or <see langword="null"/> when
    /// the host overrides nothing the document carries.</param>
    /// <param name="compiledWorlds">The cache the boot reads its compiled world from and writes one into on a miss, or
    /// <see langword="null"/> to draw the document without one.</param>
    /// <returns><see langword="true"/> when the boot may proceed.</returns>
    /// <param name="keys">The installed world sampler, required for private draws.</param>
    public static bool TryResolve(string path, out WorldDefinitionSource source, out string failure, string catalogFingerprint = "", IMachineValidationCatalog? catalog = null,
        Func<WorldDefinition, WorldDefinition>? overrides = null, CompiledWorldCache? compiledWorlds = null, WorldDrawSampler? keys = null) {
        try {
            path = Path.GetFullPath(path: path);
        } catch (Exception exception) when ((exception is ArgumentException or NotSupportedException or PathTooLongException)) {
            source = null!;
            failure = $"[world] definition refused: cannot resolve path '{path}' ({exception.Message.ReplaceLineEndings(replacementText: " ")})";

            return false;
        }

        // This first validation pass reaches no DI container (WorldPostBuildWiring.Install has not run yet) and so
        // cannot see a wired storage neighbour resolver, but it can see the filesystem: a locally-authored quilt's
        // neighbours (WorldReference.Document, a bare file name) live beside the document naming them. Resolving
        // the boot document's own directory once, here, is enough for this pass — a live world.load/reload's later
        // re-validation reads WorldDefinitionSource.SourcePath itself, so it tracks a swap this pass never sees.
        var directory = WorldDocumentPaths.DirectoryOf(documentPath: path);
        var neighbours = new WorldFileNeighbourResolver(
            baseDirectory: () => directory,
            catalog: catalog,
            catalogFingerprint: catalogFingerprint
        );

        var compiled = compiledWorlds?.For(
            catalogFingerprint: catalogFingerprint,
            documentPath: path
        );

        if (TryLoadFileForAdmission(
            keys: keys,
            path: path,
            admission: out var loaded,
            contentHash: out _,
            reason: out var reason,
            neighbours: neighbours,
            catalogFingerprint: catalogFingerprint,
            catalog: catalog,
            overrides: overrides,
            compiled: compiled
        )) {
            EngineDiagnostics.For(source: "Puck.World.Schema")?.WriteLine(value: $"[world] definition: {path} (--world)");
            if (compiled?.Resolution is { } resolution) {
                EngineDiagnostics.For(source: "Puck.World.Schema")?.WriteLine(value: resolution.Describe());
            }

            source = new WorldDefinitionSource(
                Definition: loaded!.Definition,
                SourcePath: path
            ) { Admission = loaded, DrawKeys = keys };
            failure = string.Empty;

            return true;
        }

        source = null!;
        failure = $"[world] definition refused: {reason}";

        return false;
    }

    private sealed class ResolvedNeighbours : IWorldNeighbourResolver {
        internal Dictionary<string, WorldNeighbourResolution> Values { get; } = new(comparer: StringComparer.Ordinal);

        public WorldNeighbourResolution Resolve(string document) => (Values.TryGetValue(
            key: document,
            value: out var value
        )
            ? value
            : WorldNeighbourResolution.Unavailable(reason: $"'{document}' was not declared by the loaded world")
        );
    }
}
