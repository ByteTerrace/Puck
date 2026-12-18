using Puck.Assets;
using System.Text.Json.Nodes;
using Puck.Abstractions.Machines;
using Puck.Transpiler.Diagnostics;
using Puck.World.Transpiler.Composition;

namespace Puck.World.Transpiler;

// The session as the one IWorldDocumentSource: it resolves a `basis`/`imports` document name beside the referrer to the
// `.puck` source there that emits that name, whatever the source's stem, compiled through the session, and to its
// `.world.json` document otherwise (WorldDocumentName), before handing the bytes to
// WorldDefinitionFileSource.TryComposeChainWithImports. A source carries exactly the names it emits
// (WorldCompilation.EmittedNames): an ordinary source its own stem, a composition the worlds it declares and not its
// stem unless it declares a world of that name, and a module library none. Which source emits a name is read from the
// directory's one name index (WorldSourceIndex), which parses each source and compiles none. A document file beside the
// source of its exact name that emits that name is never read; beside a source that emits another name, it is the
// name's carrier. Two files that carry one name, other than a source beside its own document, are refused by name
// (TryCarriers holds a whole directory to the same rule). The game's boot path, `puck compile` and the
// language server compose through here, so a `.puck` source and the running game resolve a basis or import chain
// identically. A view rooted at a compiled source (WithRoot) retains that compile's input facts through composition.
// Resolved names use forward slashes on every platform.
public sealed partial class WorldCompileSession {
    /// <inheritdoc />
    public bool ResolvesFiles => true;
    /// <inheritdoc />
    public IWorldCompositionStore? Compositions => ((Directory is null) ? null : this);

    /// <inheritdoc />
    public bool RecordInputs(string resolvedName, byte[] content) => StillReads(content: content, resolvedName: resolvedName);

    // Reuses the supplied root or compiles a source through the cache for what it emits. A source that cannot be read reports nothing
    // here: like a source that does not compile, it is left to the door that reads it to say why.
    private bool TryCompileSource(string path, out WorldCompiledSource? compiled, out WorldCompilation? failure) {
        try {
            if ((m_rootCompilation is { } root) && Puck.Abstractions.PuckPaths.Comparer.Equals(
                x: m_rootPath, y: Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: path)))) {
                // An already lowered root carries its own facts. A changed file or unsaved buffer cannot lend
                // them to a held composition, and recompiling disk text would not prove that buffer's output.
                failure = null;
                compiled = null;
                if ((root.Inputs.Count == 0) || (root.Inputs[0].Kind != CompileInputKind.Content) ||
                    !Puck.Abstractions.PuckPaths.Comparer.Equals(x: m_rootPath, y: Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: root.Inputs[0].Path))) ||
                    !CompileInputs.Stand(inputs: root.Inputs)) {
                    return false;
                }
                compiled = root;
                return true;
            }
            return TryCompile(
                compiled: out compiled,
                failure: out failure,
                path: path
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            compiled = null;
            failure = null;

            return false;
        }
    }

    /// <summary>Enumerates the documents a directory carries, one per document name, as this composer resolves them:
    /// <see cref="WorldDocumentName.TryCarriers(IEnumerable{WorldDocumentCarrier}, out IReadOnlyList{WorldDocumentCarrier}, out string)"/>
    /// over every name the files there claim (<see cref="WorldSourceIndex"/>): each document file the name it spells,
    /// and each source exactly the names it emits, whatever its stem. A module library carries no document name, so a
    /// <c>.world.json</c> document named like it is its name's carrier, and a name differing from it only in letter case
    /// collides with nothing. A composition carries the worlds it declares, each a carrier sharing its file, and its
    /// own stem only when it declares a world of that name.</summary>
    /// <remarks>Nothing is compiled: each source is parsed to read what it declares. A source that does not parse
    /// cannot say what it emits, so it carries its stem, and the door that compiles it reports why. A recursive walk
    /// stays inside the checkout it starts in: it does not descend into a directory that is another checkout's root
    /// (one holding a <c>Puck.slnx</c>, such as a worktree under <c>.claude/worktrees</c>), whose documents belong to
    /// another build, and it follows no link (a junction or symbolic link), whose target may lie anywhere.</remarks>
    /// <param name="directory">The directory to enumerate.</param>
    /// <param name="option">Whether subdirectories are enumerated.</param>
    /// <param name="carriers">On success, one carrier per document, in ordinal order of its path, then its name.</param>
    /// <param name="libraries">The module libraries: the sources that emit no document, forward-slashed, in ordinal
    /// order of their paths.</param>
    /// <param name="reason">The named refusal (<see cref="Puck.Assets.Documents.DocumentName.Collision"/>), or empty
    /// on success.</param>
    /// <returns><see langword="true"/> when no two files carrying a document name name one document.</returns>
    public static bool TryCarriers(string directory, SearchOption option, out IReadOnlyList<WorldDocumentCarrier> carriers, out IReadOnlyList<string> libraries, out string reason) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: directory);

        var files = new List<(WorldDocumentClaims File, string Beside)>();
        var directories = new List<string> { directory };

        if (option == SearchOption.AllDirectories) {
            // Hidden directories are walked; links and other checkouts are not.
            var level = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = false };
            var pending = new Stack<string>(collection: [directory]);

            while (pending.TryPop(result: out var parent)) {
                foreach (var child in System.IO.Directory.EnumerateDirectories(enumerationOptions: level, path: parent, searchPattern: "*")) {
                    if (File.Exists(path: Path.Combine(path1: child, path2: "Puck.slnx"))) { continue; }
                    directories.Add(item: child);
                    pending.Push(item: child);
                }
            }
        }

        foreach (var listed in directories) {
            var relative = Puck.Abstractions.PuckPaths.Relative(
                path: listed,
                relativeTo: directory
            );
            var beside = ((relative == ".")
                ? string.Empty
                : (relative + "/")
            );

            files.AddRange(collection: WorldSourceIndex.Claims(directory: listed).Select(selector: file => (file, beside)));
        }

        var claims = new List<WorldDocumentCarrier>();
        var modules = new List<string>();

        foreach (var (file, beside) in files.OrderBy(
            comparer: StringComparer.Ordinal,
            keySelector: static entry => entry.File.Path
        )) {
            if (file.Names.Count == 0) {
                modules.Add(item: file.Path);
            }

            claims.AddRange(collection: file.Names.Select(selector: name => new WorldDocumentCarrier(
                Name: (beside + name),
                Path: file.Path
            )));
        }

        libraries = [.. modules.Order(comparer: StringComparer.Ordinal)];

        return WorldDocumentName.TryCarriers(
            carriers: out carriers,
            claims: claims,
            reason: out reason
        );
    }

    // The one file carrying the document named `leaf` in `directory` (forward-slashed): the carriers rule
    // (WorldDocumentName.TryCarriers) over every claim to the name, ignoring case, that a file there makes
    // (WorldSourceIndex), whatever that file's stem. `carrier` is that claim, its path spelled as the file system spells
    // it, or null when none carries the name; `compiled`/`failure` are its compile when it is a source; `passed` says
    // why a source whose stem spells the name carries no document of it, for a refusal to name. The index reads the
    // directory's listing and every source's bytes through CompileInputs, and the carrier compiles through the compile
    // cache, so a compile that resolves a name here rests on everything that decided it.
    private bool TrySelectCarrier(string directory, string leaf, out WorldDocumentCarrier? carrier, out WorldCompiledSource? compiled, out WorldCompilation? failure, out string? passed, out string reason) {
        carrier = null;
        compiled = null;
        failure = null;
        passed = null;

        var index = WorldSourceIndex.Index(directory: directory);

        if (!index.TrySelectDocument(carrier: out carrier, name: leaf, reason: out reason)) { return false; }

        if (carrier is not { } found) {
            if (index.PassedSource(name: leaf) is { } file) {
                passed = ((file.Names.Count == 0)
                    ? $"its source {WorldDocumentLabel.Of(path: file.Path)} is a module library, which emits no document"
                    : $"its source {WorldDocumentLabel.Of(path: file.Path)} is a composition, which declares no world named '{leaf}'"
                );
            }

            return true;
        }

        if (found.IsSource) {
            _ = TryCompileSource(
                compiled: out compiled,
                failure: out failure,
                path: found.Path
            );
        }

        return true;
    }
    // The spelling a resolved file is named by: the spelling the reference resolved to wherever the file system reads
    // it as the file found there, so a name keeps the spelling its referrer gave it, and the file's own spelling
    // otherwise.
    private static string Spelled(string found, string spelled) => (Puck.Abstractions.PuckPaths.Comparer.Equals(
        x: found,
        y: spelled
    )
        ? spelled
        : found
    );

    /// <inheritdoc />
    /// <remarks>The name is resolved again (<see cref="TryRead"/>), so a read stands only while the same file still
    /// carries the name: a document file read earlier no longer stands once a source emitting its name has appeared
    /// beside it, since the source now wins or the pair is refused, and a source read earlier no longer stands once it
    /// no longer emits the name. A source is resolved under each name it now emits, since a composition carries several
    /// and none need be its stem, and stands when one of them still selects it and compiles to
    /// <paramref name="content"/>. A <c>.puck</c> source's supplied compilation or cached document is compared, so
    /// an edit to a module it imports is seen as surely as an edit to the source itself, and an unchanged source is not
    /// compiled again.</remarks>
    public bool StillReads(string resolvedName, byte[] content) {
        try {
            var path = Puck.Abstractions.PuckPaths.Slashed(path: resolvedName);

            if (!(WorldDocumentName.IsSourceFile(path: path) || WorldDocumentName.IsDocumentFile(path: path))) {
                return CompileInputs.ReadAllBytes(path: path).AsSpan().SequenceEqual(other: content);
            }

            var slash = path.LastIndexOf(value: '/');
            var directory = ((slash < 0)
                ? "."
                : path[..slash]
            );
            var names = (WorldDocumentName.IsSourceFile(path: path)
                ? (WorldSourceIndex.Declaration(path: path)?.Names(sourcePath: path) ?? [])
                : [WorldDocumentName.OfDocumentFile(path: path[(slash + 1)..])]
            );

            foreach (var name in names) {
                if (
                    !TrySelectCarrier(
                        carrier: out var carrier,
                        compiled: out var compiled,
                        directory: directory,
                        failure: out _,
                        leaf: name,
                        passed: out _,
                        reason: out _
                    ) ||
                    (carrier is not { } found) ||
                    !Puck.Abstractions.PuckPaths.Comparer.Equals(
                        x: found.Path,
                        y: path
                    )
                ) {
                    continue;
                }

                if (found.IsSource
                    ? ((compiled?.DocumentNamed(name: found.Name) is { } document) && document.AsSpan().SequenceEqual(other: content))
                    : CompileInputs.ReadAllBytes(path: path).AsSpan().SequenceEqual(other: content)) {
                    return true;
                }
            }

            return false;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return false;
        }
    }
    /// <summary>Composes <paramref name="rootBytes"/>' whole basis-and-imports graph through this session, rooted beside
    /// <paramref name="rootResolvedPath"/>, compiling every basis/import whose <c>.puck</c> source exists along the
    /// way. Returns <paramref name="rootBytes"/>'s own re-parse (as <paramref name="composed"/> being
    /// <see langword="null"/>) when the root names neither — see
    /// <see cref="WorldDefinitionFileSource.TryComposeChainWithImports"/>.</summary>
    /// <param name="rootResolvedPath">The root document's own resolved path — a basis/import reference resolves
    /// relative to its directory.</param>
    /// <param name="rootBytes">The root document's already-read raw bytes (JSON, whether hand-authored or already
    /// lowered from a <c>.puck</c> source).</param>
    /// <param name="origins">Optional authored scalar origins. When supplied, even a flat root returns a composed
    /// tree. Reused import images preserve the origins of their authored values.</param>
    /// <param name="composed">The composed tree (basis/imports members stripped) on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog used for provider rewriting, or null for structural composition.</param>
    /// <param name="sourceCompilation">The root's already completed compile, when available. Carrier identity,
    /// output bytes and every input fact are still checked before composition can retain its provenance.</param>
    /// <returns><see langword="true"/> when the graph composed (or the root names neither basis nor imports).</returns>
    /// <param name="retainRoot">Whether to retain the root image after composition; staging consumes it once and passes false.</param>
    public bool TryCompose(
        string rootResolvedPath,
        byte[] rootBytes,
        out JsonObject? composed,
        out string reason,
        string catalogFingerprint = "",
        IMachineValidationCatalog? catalog = null,
        WorldDocumentOrigins? origins = null,
        WorldCompiledSource? sourceCompilation = null,
        bool retainRoot = true
    ) => TryComposeWithChain(catalog: catalog, catalogFingerprint: catalogFingerprint, chain: out _, composed: out composed, composedJson: out _, origins: origins, reason: out reason, retainRoot: retainRoot,
        rootBytes: rootBytes, rootResolvedPath: rootResolvedPath, sourceCompilation: sourceCompilation);
    /// <summary>Composes as <see cref="TryCompose"/> does, and hands back every document the composition read.</summary>
    /// <param name="rootResolvedPath">The root's resolved path.</param>
    /// <param name="rootBytes">The root document's bytes.</param>
    /// <param name="composed">The composed tree.</param>
    /// <param name="composedJson">The composed tree's compact UTF-8 JSON as its held image keeps it, or
    /// <see langword="null"/> (<see cref="WorldDefinitionFileSource.TryComposeChainWithImports"/>).</param>
    /// <param name="chain">Every document the composition read, the root first, or <see langword="null"/> when nothing
    /// composed.</param>
    /// <param name="reason">The refusal, or empty on success.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for the selected host catalog.</param>
    /// <param name="catalog">The selected host machine catalog, or <see langword="null"/>.</param>
    /// <param name="origins">Collects authored origins, or <see langword="null"/>.</param>
    /// <param name="sourceCompilation">The compile of the root's own source, or <see langword="null"/>.</param>
    /// <param name="retainRoot">Whether to retain the root image after composition.</param>
    /// <returns><see langword="true"/> when the graph composed.</returns>
    public bool TryComposeWithChain(
        string rootResolvedPath,
        byte[] rootBytes,
        out JsonObject? composed,
        out byte[]? composedJson,
        out IReadOnlyList<WorldComposedLink>? chain,
        out string reason,
        string catalogFingerprint = "",
        IMachineValidationCatalog? catalog = null,
        WorldDocumentOrigins? origins = null,
        WorldCompiledSource? sourceCompilation = null,
        bool retainRoot = true
    ) {
        // Every import is resolved, compiled and its held image proved through the same directories' files: one pass
        // reads each once.
        using var pass = CompileInputs.Pass();

        return WorldDefinitionFileSource.TryComposeChainWithImports(
            origins: origins,
            retainRoot: retainRoot,
            chain: out chain,
            composed: out composed,
            composedJson: out composedJson,
            reason: out reason,
            rootBytes: rootBytes,
            rootResolvedName: Puck.Abstractions.PuckPaths.Slashed(path: rootResolvedPath),
            source: ((sourceCompilation is null) ? this : WithRoot(sourceCompilation: sourceCompilation)),
            catalogFingerprint: catalogFingerprint,
            catalog: catalog
        );
    }
    /// <summary>Returns the documents a composition read, each as the composition read it: the bytes its link kept,
    /// else a source's held compile of the one document it emits, else a document file's bytes, each read again only
    /// while its digest is the one the link recorded. Every document must be had, or none is answered.</summary>
    /// <param name="chain">The chain a composition handed back.</param>
    /// <returns>The documents, or <see langword="null"/> when one cannot be had as it was read (it changed since, a
    /// source no longer compiles, or a source that declares several worlds kept no bytes).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="chain"/> is <see langword="null"/>.</exception>
    public WorldComposedReads? ComposedReads(IReadOnlyList<WorldComposedLink> chain) {
        ArgumentNullException.ThrowIfNull(argument: chain);

        var documents = new (string Path, byte[] Json)[chain.Count];

        try {
            for (var index = 0; (index < chain.Count); index++) {
                var link = chain[index];

                if (link.Bytes is { } kept) {
                    documents[index] = (link.Path, kept);

                    continue;
                }

                byte[] bytes;

                if (WorldDocumentName.IsSourceFile(path: link.Path)) {
                    if (!TryCompile(compiled: out var compiled, failure: out _, path: link.Path) || (compiled!.Worlds.Count > 0) || (compiled.Document is not { } document)) {
                        return null;
                    }
                    bytes = document;
                } else {
                    bytes = CompileInputs.ReadAllBytes(path: link.Path);
                }
                if (!new WorldComposedLink(bytes: bytes, path: link.Path).Digest.AsSpan().SequenceEqual(other: link.Digest)) {
                    return null;
                }
                documents[index] = (link.Path, bytes);
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }

        return new WorldComposedReads(documents: documents);
    }
    /// <inheritdoc />
    public bool TryRead(string name, string referrerName, out string resolvedName, out byte[]? content, out string reason) {
        content = null;
        referrerName = Puck.Abstractions.PuckPaths.Slashed(path: referrerName);

        if (!WorldDefinitionFileSource.TryResolveDocumentBeside(
            documentPath: out var documentPath,
            name: name,
            reason: out reason,
            referrerName: referrerName,
            sourcePath: out var sourcePath
        )) {
            resolvedName = name;

            return false;
        }

        // The name resolves to the file that carries it among every claim in its directory (WorldSourceIndex): the source
        // that emits it, whatever its stem, and its document file otherwise. A source beside its own document wins, its
        // document a stale or foreign copy never read; a module library emits no name and a composition only the worlds
        // it declares, so a document file beside either one under another name is that name's carrier. A compile that
        // reads a basis through here rests on the directory's listing and every source there (CompileInputs).
        var slash = documentPath.LastIndexOf(value: '/');

        resolvedName = documentPath;

        try {
            if (!TrySelectCarrier(
                carrier: out var carrier,
                compiled: out var compiled,
                directory: documentPath[..slash],
                failure: out var failure,
                leaf: WorldDocumentName.OfDocumentFile(path: documentPath[(slash + 1)..]),
                passed: out var passed,
                reason: out var collision
            )) {
                reason = $"document '{name}' (named by {WorldDocumentLabel.Of(path: referrerName)}) names more than one document: {collision}";

                return false;
            }

            if (carrier is not { } found) {
                reason = ((passed is null)
                    ? $"document '{name}' (named by {WorldDocumentLabel.Of(path: referrerName)}) has neither a source nor a document."
                    : $"document '{name}' (named by {WorldDocumentLabel.Of(path: referrerName)}) has no document, and {passed}."
                );

                return false;
            }

            resolvedName = Spelled(
                found: found.Path,
                spelled: (found.IsSource
                    ? sourcePath
                    : documentPath
                )
            );

            if (found.IsSource) {
                // A source that carries the name emits a document under it, so only a source that does not compile has
                // none; compiling it again is what says why, with the diagnostic every other door reports.
                if (compiled?.DocumentNamed(name: found.Name) is not { } document) {
                    var compilation = (failure ?? CompileFile(path: resolvedName));
                    var error = compilation.Diagnostics.FirstOrDefault(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error));

                    reason = ((error is null)
                        ? $"{WorldDocumentLabel.Of(path: resolvedName)} does not compile."
                        : $"{WorldDocumentLabel.Of(path: resolvedName)}({error.Span.Line},{error.Span.Column}) does not compile: {error.Code} {error.Message.ReplaceLineEndings(replacementText: " ")}"
                    );

                    return false;
                }

                content = document;
            } else {
                content = CompileInputs.ReadAllBytes(path: resolvedName);
            }

            reason = string.Empty;

            return true;
        } catch (Exception ex) {
            reason = $"cannot read document '{name}': {WorldDocumentLabel.Failure(exception: ex)}";

            return false;
        }
    }
    /// <summary>Walks the documents the references of <paramref name="roots"/> reach, as crossings would load them:
    /// every name a reached document's <c>references</c> name, resolved beside that document (<see cref="TryRead"/>)
    /// and composed (<see cref="TryCompose"/>) for the references it adds in turn. A name nothing answers as one
    /// document is passed over, as the crossing reaching for it is refused by name at run time. A test's
    /// expectations about a sibling document are checked against this walk when its source compiles, and
    /// <c>puck test</c> stages the documents it yields.</summary>
    /// <param name="roots">The composed worlds the walk starts from, each with the path it stands at; the walk neither
    /// reads nor yields a document standing at a root's path.</param>
    /// <returns>Each reached document once, in reach order: its name, its resolved path, the directory its name is
    /// relative to (the referring document's, so a name such as <c>labs/climbing</c> does not lead from its own
    /// directory) and the tree as read, which the caller owns. A document is one by where it stands, never by the
    /// name that reaches it, so two documents of one name in different directories are both reached.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="roots"/> is <see langword="null"/>.</exception>
    public IEnumerable<(string Name, string Path, string NamedFrom, JsonObject Document)> ReachDocuments(IEnumerable<(JsonObject World, string Path)> roots) {
        ArgumentNullException.ThrowIfNull(argument: roots);

        var queued = roots.ToList();
        var reached = new HashSet<string>(
            collection: queued.Select(selector: static root => Standing(carrier: root.Path)),
            comparer: Puck.Abstractions.PuckPaths.Comparer
        );
        var pending = new Queue<(JsonObject World, string Path)>(collection: queued);

        while (pending.TryDequeue(result: out var next)) {
            foreach (var reference in ((next.World["references"] as JsonArray) ?? []).OfType<JsonObject>()) {
                if ((reference["document"]?.GetValue<string>() is not { } name) || !WorldDocumentName.TryValidate(name: name, reason: out _) ||
                    !reached.Add(item: Standing(carrier: Path.Combine(path1: (Path.GetDirectoryName(path: next.Path) ?? string.Empty), path2: WorldDocumentName.DocumentFile(name: name)))) ||
                    !TryRead(content: out var content, name: name, reason: out _, referrerName: next.Path, resolvedName: out var resolved) ||
                    (ParseObject(bytes: content!) is not { } found)) {
                    continue;
                }
                var composed = (((found["imports"] is not null) &&
                    TryCompose(composed: out var layered, reason: out _, rootBytes: content!, rootResolvedPath: resolved) && (layered is not null))
                    ? layered
                    : found);

                pending.Enqueue(item: (composed, resolved));

                yield return (name, resolved, (Path.GetDirectoryName(path: next.Path) ?? string.Empty), ((JsonObject)found.DeepClone()));
            }
        }

        // The full path a document stands at, without the carrier suffix, so its source and its document are one.
        static string Standing(string carrier) => Puck.Abstractions.PuckPaths.Normalize(path: WorldDocumentName.OfCarrierFile(path: carrier));
        static JsonObject? ParseObject(byte[] bytes) {
            try {
                return (JsonNode.Parse(utf8Json: bytes) as JsonObject);
            } catch (System.Text.Json.JsonException) {
                return null;
            }
        }
    }
}
