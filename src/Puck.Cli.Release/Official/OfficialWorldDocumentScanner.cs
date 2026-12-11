using System.Text.Json.Nodes;

using Puck.Launcher.Release;
using Puck.Cli.Automation;
using Puck.World;
using Puck.World.Transpiler.Assets;
using Puck.World.Transpiler.Embeddings;
using Puck.World.Transpiler;

namespace Puck.Cli.Official;

// Resolves sources[] (the authoring workspace: every package the published package's worlds read — the package itself
// and each one their compositions import, base on or reference a file of — with every .puck source in each,
// recursively, the embedding and asset locks a compile reads beside one, and every .world.json document with no .puck
// source emitting its name, each published byte for byte and keyed relative to the worlds tree that holds the
// packages), documents[] (every document that workspace authors, named by its document name
// (WorldDocumentName) and described by its own JSON — never a full WorldDefinition parse, which most fragments refuse
// standalone by design — each naming the sources[] file that authors it), and composed[] (every world document the
// published package itself authors, its manifest's entry first and named as the manifest's entry, each resolved through
// its whole imports graph, parsed, migrated, validated, and re-serialized — the documents this tree proves boot). A
// .puck source authors exactly the names it emits (WorldCompilation.DocumentNames):
// its stem, or one per world a composition source declares, or none for a module library, so a .world.json file named
// like a library, or like a composition that declares no world of its stem, is that name's carrier; a .world.json file
// beside the source of its name emitting that name is never read. Every authored document name is unique ignoring
// case (DocumentName.Comparer), a composition's declared worlds included, under the carriers' own rule.
public static class OfficialWorldDocumentScanner {
    private const string StandardDocumentName = "standard/standard";
    private const string ImportsMemberName = "imports";

    // One document the workspace authors: its document name, the sources[] file that authors it, and its JSON.
    private readonly record struct AuthoredDocument(string Name, string Source, byte[] Bytes);

    // The authoring workspace a compile reads, keyed by worlds-relative name and sorted ordinally: the file carrying
    // each document anywhere under the worlds directory, as the composer resolves a name (WorldCompileSession.TryCarriers
    // — the .puck source that emits it where one does, whatever its stem, its .world.json document otherwise; a document beside the source
    // of its name emitting that name is never read, so it is no part of the workspace), every module library, which carries no document name
    // but is read by the sources importing it, and each lock a source's compile reads beside it (EmbeddingLock and
    // AssetLock own the sidecar suffixes).
    // One package's files, keyed relative to the worlds tree that holds the packages (`official/official.puck`,
    // `standard/skin.puck`), so a source's relative import (`../gallery/...`) names another workspace key.
    private static bool TrySourcesIn(string package, string tree, out SortedDictionary<string, string> sources, out string reason) {
        sources = new SortedDictionary<string, string>(comparer: StringComparer.Ordinal);

        if (!WorldCompileSession.TryCarriers(
            carriers: out var carriers,
            directory: package,
            libraries: out var libraries,
            option: SearchOption.AllDirectories,
            reason: out reason
        )) {
            return false;
        }

        foreach (var path in carriers.Select(selector: static carrier => carrier.Path).Concat(second: libraries)) {
            sources[Puck.Abstractions.PuckPaths.Relative(
                relativeTo: tree,
                path: path
            )] = path;

            if (!WorldDocumentName.IsSourceFile(path: path)) {
                continue;
            }

            foreach (var sidecar in ((ReadOnlySpan<string>)[EmbeddingLock.DeriveLockPath(sourcePath: path), AssetLock.DeriveLockPath(sourcePath: path)])) {
                if (File.Exists(path: sidecar)) {
                    sources[Puck.Abstractions.PuckPaths.Relative(
                        relativeTo: tree,
                        path: sidecar
                    )] = sidecar;
                }
            }
        }

        return true;
    }
    // Publishes one package's files as sources[] and authors every document they carry; a file an earlier package
    // already published (a package nested in another) is not published twice.
    private static bool TryAddPackage(string package, string tree, OfficialObjectWriter writer, Dictionary<string, OfficialSourceEntry> published, List<AuthoredDocument> authored, out string reason) {
        if (!TrySourcesIn(
            package: package,
            reason: out reason,
            sources: out var workspace,
            tree: tree
        )) {
            return false;
        }

        foreach (var (name, path) in workspace) {
            if (published.ContainsKey(key: name)) {
                continue;
            }

            byte[] bytes;

            try {
                bytes = File.ReadAllBytes(path: path);
            } catch (IOException exception) {
                reason = $"cannot read {path}: {exception.Message}";

                return false;
            }

            var (sourcePath, sourceHash, sourceSize) = writer.Put(bytes: bytes);

            published[name] = new OfficialSourceEntry(
                ContentType: (WorldDocumentName.IsSourceFile(path: name)
                    ? OfficialSourceContentTypes.Puck
                    : OfficialSourceContentTypes.Json
                ),
                Hash: sourceHash,
                Name: name,
                Path: sourcePath,
                Size: sourceSize
            );

            if (!TryAuthor(
                documents: authored,
                name: name,
                path: path,
                reason: out reason
            )) {
                return false;
            }
        }

        return true;
    }
    // Every document one workspace file authors. A sourceless .world.json authors itself; a .puck source authors one
    // document per name it emits (WorldCompilation.DocumentNames), beside it the way `puck compile` writes them: the
    // document an ordinary source lowers to under its stem, or each world a composition declares. A module library
    // emits no name and authors nothing; a lock authors nothing either.
    private static bool TryAuthor(string name, string path, List<AuthoredDocument> documents, out string reason) {
        reason = string.Empty;

        if (WorldDocumentName.IsDocumentFile(path: name)) {
            try {
                documents.Add(item: new AuthoredDocument(
                    Bytes: File.ReadAllBytes(path: path),
                    Name: WorldDocumentName.OfDocumentFile(path: name),
                    Source: name
                ));
            } catch (IOException exception) {
                reason = $"cannot read {path}: {exception.Message}";

                return false;
            }

            return true;
        }

        if (!WorldDocumentName.IsSourceFile(path: name)) {
            return true;
        }

        // The workspace enumeration only parsed this source to learn the names it emits (WorldSourceIndex); its compile
        // reads the same declaration from the same tree, so it authors a document under exactly those names.
        if (!WorldCompileSession.Shared.TryCompile(
            compiled: out var compiled,
            failure: out var failure,
            path: path
        )) {
            reason = $"{path} does not compile: {string.Join(separator: "; ", values: failure!.Diagnostics.Select(selector: static diagnostic => $"{diagnostic.Code} {diagnostic.Message}"))}";

            return false;
        }

        var directory = name[..(name.LastIndexOf(value: '/') + 1)];

        foreach (var emitted in compiled!.DocumentNames(sourcePath: path)) {
            documents.Add(item: new AuthoredDocument(
                Bytes: compiled.DocumentNamed(name: emitted)!,
                Name: (directory + emitted),
                Source: name
            ));
        }

        return true;
    }
    // A document's role (OfficialDocumentRoles): a shard by its folder, the standard by its name, a world by declaring
    // a document id, and a fragment otherwise.
    private static string RoleOf(string name, string? documentId) => (name.Contains(
        comparisonType: StringComparison.Ordinal,
        value: "/shards/"
    )
        ? OfficialDocumentRoles.Shard
        : (string.Equals(
            a: name,
            b: StandardDocumentName,
            comparisonType: StringComparison.Ordinal
        )
            ? OfficialDocumentRoles.Standard
            : ((documentId is { Length: > 0 })
                ? OfficialDocumentRoles.World
                : OfficialDocumentRoles.Fragment
    )));
    // The document id a document's JSON declares, or null for one that declares none or does not parse (which its
    // description refuses by name).
    private static string? DocumentIdOf(byte[] bytes) {
        try {
            return ((JsonNode.Parse(utf8Json: bytes) as JsonObject)?["documentId"] as JsonValue)?.GetValue<string>();
        } catch (Exception exception) when ((exception is System.Text.Json.JsonException or ArgumentException or InvalidOperationException)) {
            return null;
        }
    }
    private static bool TryDescribeDocument(AuthoredDocument document, OfficialObjectWriter writer, out OfficialDocumentEntry? entry, out string reason) {
        entry = null;

        JsonObject? root;

        try {
            root = (JsonNode.Parse(utf8Json: document.Bytes) as JsonObject);
        } catch (Exception exception) when ((exception is System.Text.Json.JsonException or ArgumentException)) {
            reason = $"document '{document.Name}' ({document.Source}) is not valid JSON: {exception.Message}";

            return false;
        }

        if (root is null) {
            reason = $"document '{document.Name}' ({document.Source}) does not hold a JSON object.";

            return false;
        }

        var documentId = (root["documentId"] as JsonValue)?.GetValue<string>();
        var hasImports = root.ContainsKey(propertyName: ImportsMemberName);
        var role = RoleOf(
            documentId: documentId,
            name: document.Name
        );
        var imports = new List<OfficialImportRef>();

        if ((root[ImportsMemberName] as JsonArray) is { } importsArray) {
            foreach (var item in importsArray) {
                if (item is JsonObject importObject) {
                    var imported = ((importObject["document"] as JsonValue)?.GetValue<string>() ?? string.Empty);
                    var alias = (importObject["as"] as JsonValue)?.GetValue<string>();

                    imports.Add(item: new OfficialImportRef(
                        As: alias,
                        Document: imported
                    ));
                }
            }
        }

        var exports = new List<string>();

        if ((root["exports"] as JsonObject) is { } exportsObject) {
            foreach (var facet in ((ReadOnlySpan<string>)["reads", "actions", "bindings"])) {
                if ((exportsObject[facet] as JsonArray) is { } facetArray) {
                    foreach (var item in facetArray) {
                        if ((item as JsonValue)?.GetValue<string>() is { Length: > 0 } exportName) {
                            exports.Add(item: exportName);
                        }
                    }
                }
            }
        }

        var pin = (hasImports
            ? null
            : WorldDefinitionFileSource.ComputeContentHash(content: document.Bytes)
        );

        var (objectPath, hash, size) = writer.Put(bytes: document.Bytes);

        entry = new OfficialDocumentEntry(
            ContentType: "application/json",
            DocumentId: documentId,
            Exports: exports,
            Hash: hash,
            Imports: imports,
            Name: document.Name,
            Path: objectPath,
            Pin: pin,
            Role: role,
            Size: size,
            Source: document.Source
        );
        reason = string.Empty;

        return true;
    }
    public static bool TryScan(
        string worldsDirectory,
        OfficialObjectWriter writer,
        out IReadOnlyList<OfficialSourceEntry> sources,
        out IReadOnlyList<OfficialDocumentEntry> documents,
        out IReadOnlyList<OfficialComposedEntry> composed,
        out IReadOnlyList<WorldDefinition> composedDefinitions,
        out string entry,
        out string workspaceRoot,
        out string reason
    ) {
        sources = [];
        documents = [];
        composed = [];
        composedDefinitions = [];
        entry = string.Empty;
        workspaceRoot = string.Empty;

        var package = Path.GetFullPath(path: worldsDirectory);

        if (!WorldPackageManifest.TryFindRoot(manifest: out var manifest, path: package, root: out var packageRoot) || !string.Equals(a: Puck.Abstractions.PuckPaths.Normalize(path: packageRoot), b: Puck.Abstractions.PuckPaths.Normalize(path: package), comparisonType: StringComparison.Ordinal)) {
            reason = $"{package} is no asset package folder: it holds no {WorldPackageManifest.FileName} naming the world the tree publishes.";

            return false;
        }

        var tree = Path.GetDirectoryName(path: package)!;
        var published = new Dictionary<string, OfficialSourceEntry>(comparer: StringComparer.Ordinal);
        var authored = new List<AuthoredDocument>();

        if (!TryAddPackage(
            authored: authored,
            package: package,
            published: published,
            reason: out reason,
            tree: tree,
            writer: writer
        )) {
            return false;
        }

        // The package's worlds are every world document it authors, its entry first: the entry is the world it boots, and
        // each other world (a website's table) is one a player opens on its own. Each resolves by name to its source
        // when it has one.
        var rootName = $"{Puck.Abstractions.PuckPaths.Relative(relativeTo: tree, path: package)}/{manifest.Entry}";
        var root = authored.Find(match: document => string.Equals(
            a: document.Name,
            b: rootName,
            comparisonType: StringComparison.Ordinal
        ));

        if (root.Name is null) {
            reason = $"no document named '{rootName}' ({WorldDocumentName.SourceFile(name: manifest.Entry)} or {WorldDocumentName.DocumentFile(name: manifest.Entry)}, the entry of package '{manifest.Id}') is authored under {package}.";

            return false;
        }

        var worlds = authored
            .Where(predicate: document => !string.Equals(a: document.Name, b: rootName, comparisonType: StringComparison.Ordinal) &&
                string.Equals(a: RoleOf(documentId: DocumentIdOf(bytes: document.Bytes), name: document.Name), b: OfficialDocumentRoles.World, comparisonType: StringComparison.Ordinal))
            .OrderBy(keySelector: static document => document.Name, comparer: StringComparer.Ordinal)
            .Prepend(element: root)
            .ToList();
        var definitions = new List<WorldDefinition>(capacity: worlds.Count);

        // The engine's composer validates each world as publishable and records every file it read, and the packages
        // those files lie in are the rest of the workspace: the standard, the gallery and whatever else a world
        // imports, bases on or references (WorldShipment, the rule a player build ships by).
        foreach (var world in worlds) {
            try {
                var composition = WorldPrepareCommand.Compose(primary: Path.Combine(
                    path1: tree,
                    path2: world.Source
                ));

                definitions.Add(item: composition.Worlds[0].Definition);

                foreach (var read in WorldShipment.Of(composed: composition, tree: tree).Packages) {
                    if (!TryAddPackage(
                        authored: authored,
                        package: read,
                        published: published,
                        reason: out reason,
                        tree: tree,
                        writer: writer
                    )) {
                        return false;
                    }
                }
            } catch (InvalidDataException exception) {
                reason = $"composing '{world.Name}' ({world.Source}): {exception.Message}";

                return false;
            }
        }

        var entries = new List<OfficialDocumentEntry>();

        foreach (var document in authored) {
            if (!TryDescribeDocument(
                document: document,
                entry: out var described,
                reason: out reason,
                writer: writer
            )) {
                return false;
            }

            entries.Add(item: described!);
        }

        sources = [.. published.Values.OrderBy(keySelector: static source => source.Name, comparer: StringComparer.Ordinal)];
        documents = entries;
        workspaceRoot = tree;
        composed = [.. worlds.Select(selector: (world, index) => Composed(
            definition: definitions[index],
            name: world.Name,
            writer: writer
        ))];
        composedDefinitions = definitions;
        entry = rootName;
        reason = string.Empty;

        return true;
    }
    // Stores one composed world's canonical bytes and describes them under its document name.
    private static OfficialComposedEntry Composed(WorldDefinition definition, string name, OfficialObjectWriter writer) {
        var canonicalBytes = WorldDefinitionSerialization.Serialize(definition: definition);
        var pin = WorldDefinitionFileSource.ComputeContentHash(content: canonicalBytes);
        var (objectPath, hash, size) = writer.Put(bytes: canonicalBytes);
        var identity = (string.IsNullOrWhiteSpace(value: definition.DocumentId)
            ? null
            : $"puck:world/{Uri.EscapeDataString(stringToEscape: definition.DocumentId)}?schema={definition.Schema}&hash={pin}"
        );

        return new OfficialComposedEntry(
            ContentType: "application/json",
            DocumentId: (definition.DocumentId ?? string.Empty),
            Hash: hash,
            Identity: ((identity is null)
                ? null
                : JsonValue.Create(value: identity)),
            Name: name,
            Path: objectPath,
            Pin: pin,
            Size: size
        );
    }
}
