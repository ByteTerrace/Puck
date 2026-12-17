using Puck.Confinement;
using System.Text.Json.Nodes;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Machines;
using Puck.Assets;

namespace Puck.World.Transpiler.Composition;

/// <summary>Writes a world a source compiled into a directory outside the tree the source sits in: the one staging
/// step shared by <c>puck test</c>, which boots the worlds a source's tests generate, and the game's boot of a
/// composition source, which boots one world of the set a source declares. Worlds staged into one directory reach each
/// other by document name, as they did beside their source.</summary>
public static class WorldStaging {
    /// <summary>Stages every world a composition source declares into <paramref name="directory"/>, restaged whole so
    /// a world the source no longer declares cannot be reached, and answers the staged document of the world a boot
    /// starts in: the one <paramref name="entry"/> names, else the one the source declares its entry. The worlds reach
    /// each other across their borders by document name, so they share one staging directory.</summary>
    /// <param name="path">The composition source, as the refusals name it.</param>
    /// <param name="worlds">The worlds the source's compile declared.</param>
    /// <param name="entry">The world a boot was asked to start in, or <see langword="null"/> for the declared entry.</param>
    /// <param name="directory">The directory the source's worlds are staged into; deleted and recreated.</param>
    /// <param name="portable">Receives the composed document relative to the source before device-local paths are materialized.</param>
    /// <param name="catalog">The host's machine catalog, whose providers name the content and asset paths of each
    /// world's machine configurations, which staging relocates.</param>
    /// <param name="entryPath">The full path of the entry world's staged document on success.</param>
    /// <param name="entryName">The entry world's declared name on success.</param>
    /// <param name="reason">The named refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when an entry was chosen and every world composed and was written.</returns>
    public static bool TryStageComposition(string path, IReadOnlyList<WorldCompiledWorld> worlds, string? entry, string directory, IMachineValidationCatalog catalog, out string entryPath, out string entryName, out string reason, Action<string, byte[]>? portable = null) {
        entryPath = string.Empty;
        entryName = string.Empty;

        var declared = string.Join(
            separator: ", ",
            values: worlds.Select(selector: static world => world.Name)
        );
        WorldCompiledWorld chosen;

        if (entry is not null) {
            if (worlds.FirstOrDefault(predicate: world => string.Equals(
                a: world.Name,
                b: entry,
                comparisonType: StringComparison.Ordinal
            )) is not { } named) {
                reason = $"--entry '{entry}' names no world '{path}' declares; it declares {declared}.";

                return false;
            }

            chosen = named;
        } else if (worlds.FirstOrDefault(predicate: static world => world.Entry) is { } declaredEntry) {
            chosen = declaredEntry;
        } else {
            reason = $"'{path}' declares worlds {declared} and none is its entry — write `entry world <name> = ...` for the world a boot starts in, or name one with --entry.";

            return false;
        }

        try {
            directory = Path.GetFullPath(path: directory);
            var sourcePath = Path.GetFullPath(path: path);
            var sourceDirectory = Path.GetDirectoryName(path: sourcePath)!;

            if (
                (Path.GetDirectoryName(path: Path.TrimEndingDirectorySeparator(path: directory)) is null) ||
                ConfinedDirectory.Contains(root: directory, path: sourcePath)
            ) {
                reason = $"'{path}' cannot be staged under {directory}: the staging directory must not be a filesystem root or contain the composition source.";
                return false;
            }
            ConfinedDirectory.RemoveTree(path: directory);

            foreach (var world in worlds) {
                if (!TryWrite(
                    portable: portable,
                    catalog: catalog,
                    directory: directory,
                    name: world.Name,
                    path: out var staged,
                    reason: out var composeReason,
                    sourceDirectory: sourceDirectory,
                    world: ((JsonObject)JsonNode.Parse(utf8Json: world.Json)!)
                )) {
                    reason = $"'{path}' world '{world.Name}' does not compose: {composeReason}";

                    return false;
                }

                if (world == chosen) {
                    entryPath = staged;
                }
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
            reason = $"'{path}' could not be staged under {directory}: {exception.Message}";

            return false;
        }

        entryName = chosen.Name;
        reason = string.Empty;

        return true;
    }
    /// <summary>Stages one world into a directory of its own, as the documents it reaches stand beside each other: the
    /// world as the file its <c>documentId</c> names, the siblings the caller supplies, and every document a staged
    /// world's <c>references</c> reach from the directory that world was authored in, each composed beside its source
    /// (<see cref="TryWrite"/>). A crossing onto a sibling lands in a world staged here, and a sibling's way back naming
    /// the world's id resolves to the world's own file, so the crossing returns to the instance the boot started rather
    /// than starting a second one. A world may therefore be a delta whose <c>basis</c> names a document in
    /// <paramref name="sourceDirectory"/>: the staged world is the composition, and nothing is written beside the
    /// source.</summary>
    /// <param name="world">The world document, which may name a basis and imports that resolve from
    /// <paramref name="sourceDirectory"/>.</param>
    /// <param name="name">The world's document name; a valid <c>documentId</c> of its composition names the staged file
    /// instead.</param>
    /// <param name="sourceDirectory">The full path of the directory the world was authored in.</param>
    /// <param name="directory">The directory the world and everything it reaches are staged into; created when absent
    /// and never cleaned, so a caller that restages removes the old staging first.</param>
    /// <param name="catalog">The host's machine catalog (<see cref="TryWrite"/>).</param>
    /// <param name="path">The full path of the world's staged document on success.</param>
    /// <param name="reason">The named refusal, such as a reference by a full path, or empty on success.</param>
    /// <param name="siblings">Documents staged beside the world as the caller authored them, each by name; they are
    /// not reached again.</param>
    /// <param name="reached">Called with each reached document's name, resolved path and tree before it is staged, and
    /// may change the tree; answers a refusal, or <see langword="null"/> to stage it as it stands.</param>
    /// <returns><see langword="true"/> when every document composed and was written.</returns>
    public static bool TryStageReaching(JsonObject world, string name, string sourceDirectory, string directory, IMachineValidationCatalog catalog, out string path, out string reason, IReadOnlyList<(string Name, byte[] Json)>? siblings = null, Func<string, string, JsonObject, string?>? reached = null) {
        siblings ??= [];
        path = string.Empty;

        if (!TryWrite(
            catalog: catalog,
            directory: directory,
            name: name,
            path: out var staged,
            reason: out reason,
            sourceDirectory: sourceDirectory,
            world: world
        )) {
            return false;
        }

        // A documentId that cannot name a file stays under the generated name, and the boot refuses it by name. One that
        // leads out of the staging directory names a file of someone else's, which staging would replace.
        var ownId = (((Read(file: staged)["documentId"]?.GetValue<string>() is { } documentId) && WorldDocumentName.TryValidate(name: documentId, reason: out _) &&
            Puck.Confinement.PortablePath.IsRelative(allowParentSegments: false, path: documentId))
            ? documentId
            : name
        );

        path = Path.Combine(
            path1: directory,
            path2: WorldDocumentName.DocumentFile(name: ownId)
        );
        if (!Puck.Abstractions.PuckPaths.Comparer.Equals(x: path, y: staged)) {
            File.Move(
                destFileName: path,
                overwrite: true,
                sourceFileName: staged
            );
        }

        // The staged worlds' references resolve beside the directory they were authored in.
        string Beside(string document) => Path.Combine(path1: sourceDirectory, path2: WorldDocumentName.DocumentFile(name: document));
        var roots = new List<(JsonObject World, string Path)> { (Read(file: path), Beside(document: ownId)) };

        foreach (var (siblingName, siblingJson) in siblings) {
            if (!Stage(document: siblingName, tree: ((JsonObject)JsonNode.Parse(utf8Json: siblingJson)!), from: sourceDirectory, staged: out var siblingPath, reason: out reason)) {
                return false;
            }
            roots.Add(item: (Read(file: siblingPath), Beside(document: siblingName)));
        }
        foreach (var (document, resolved, namedFrom, found) in WorldCompileSession.Shared.ReachDocuments(roots: roots)) {
            if (reached?.Invoke(document, resolved, found) is { } refusal) {
                reason = refusal;

                return false;
            }
            // A full path has no place in the staged tree: combined with one, it is that path still, so staging it would
            // replace the very file it names.
            if (Path.IsPathRooted(path: document)) {
                reason = $"the document '{document}' is named by its full path, and a staged world reaches only documents named relative to it; name it relative to the world that references it";

                return false;
            }
            // The name leads from the referring document's directory, so the document is staged where that directory
            // stands in the tree (the staged tree mirrors the authored one from the entry's directory), and a name that
            // nests (`labs/climbing`) or climbs (`../debug/debug`) composes at its own path with its relative basis and
            // imports as authored.
            if (!Stage(document: document, tree: found, from: namedFrom, into: Path.GetFullPath(path: Path.Combine(path1: directory, path2: Path.GetRelativePath(relativeTo: sourceDirectory, path: namedFrom))), staged: out _, reason: out reason)) {
                return false;
            }
        }

        reason = string.Empty;

        return true;

        bool Stage(string document, JsonObject tree, string from, out string staged, out string reason, string? into = null) {
            if (TryWrite(catalog: catalog, directory: (into ?? directory), name: document, path: out staged, reason: out var stageReason, sourceDirectory: from, world: tree)) {
                reason = string.Empty;

                return true;
            }
            reason = $"the document '{document}' beside it does not compose: {stageReason}";

            return false;
        }
        static JsonObject Read(string file) => JsonNode.Parse(utf8Json: File.ReadAllBytes(path: file))!.AsObject();
    }
    /// <summary>Writes one compiled world into <paramref name="directory"/> as its document file, its basis and
    /// imports composed beside its source first. File references are relocated once, a machine configuration's content
    /// and asset paths among them, and fonts that cannot retain a relative path across drives are stored beneath the
    /// staging directory without changing their declared pins.</summary>
    /// <param name="world">The compiled world document.</param>
    /// <param name="name">The world's document name, which names the file it is written to.</param>
    /// <param name="sourceDirectory">The full path of the directory <paramref name="name"/> leads from, so that the
    /// two together give the world's authored location, against which its basis, imports and file references resolve;
    /// for a document reached by a reference, the referring document's directory, not the document's own.</param>
    /// <param name="directory">The directory the world is staged into; created when absent.</param>
    /// <param name="portable">Receives the composed document relative to the source before device-local paths are materialized.</param>
    /// <param name="catalog">The host's machine catalog, whose providers name the content and asset paths of the
    /// world's machine configurations.</param>
    /// <param name="path">The full path of the written document on success.</param>
    /// <param name="reason">The composition, machine-path or font-staging refusal, or empty on success.</param>
    /// <returns><see langword="true"/> when the world composed and was written.</returns>
    public static bool TryWrite(JsonObject world, string name, string sourceDirectory, string directory, IMachineValidationCatalog catalog, out string path, out string reason, Action<string, byte[]>? portable = null) {
        ArgumentNullException.ThrowIfNull(argument: catalog);

        path = Path.GetFullPath(path: Path.Combine(
            path1: directory,
            path2: WorldDocumentName.DocumentFile(name: name)
        ));
        // A nested name (`labs/climbing`) is staged in the subdirectory it names, as it stands beside its referrer, and
        // what staging stores for the document (content folders, fonts) sits beside it there.
        var home = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!).FullName;
        var authored = Path.Combine(
            path1: sourceDirectory,
            // This root is generated, not the source's same-named basis file. The resolver returns only .puck or
            // .world.json carriers, so this virtual identity cannot falsely cycle with a real chain member.
            path2: (WorldDocumentName.DocumentFile(name: name) + ".staged")
        );
        var origins = new WorldDocumentOrigins();

        // Staging consumes its root once. Retain shared imports and bases, without allocating one full root
        // image and per-value origin snapshot for every generated test world in a directory sweep.
        if (!WorldCompileSession.Shared.TryCompose(
            catalog: catalog,
            origins: origins,
            retainRoot: false,
            composed: out var composed,
            reason: out reason,
            rootBytes: CanonicalJsonDocument.Serialize(node: world),
            rootResolvedPath: authored
        )) {
            return false;
        }

        var document = (composed ?? world);

        if (portable is not null) {
            var local = (JsonObject)document.DeepClone();
            WorldDocumentPaths.RelocateDocumentFields(local, authored, authored, origins);
            portable(name, CanonicalJsonDocument.Serialize(local));
        }
        WorldDocumentPaths.RelocateDocumentFields(module: document, origins: origins, sourceDocumentPath: authored, targetDocumentPath: path);

        if (!WorldModuleNamespace.TryRelocateConfigurationAssets(
            catalog: catalog,
            module: document,
            reason: out reason,
            sourceDocumentPath: authored,
            targetDocumentPath: path
        )) {
            return false;
        }

        if (!TryStageUnrelatableContentFolders(
            directory: home,
            document: document,
            name: name[(name.LastIndexOf(value: '/') + 1)..],
            reason: out reason
        )) {
            return false;
        }

        ContentAddressedStore? assets = null;

        foreach (var row in ((document["text"]?["fonts"] as JsonArray) ?? []).OfType<JsonObject>()) {
            // The winning scalar's authored spelling survives basis/import merges and every relocation. An authored
            // absolute path stays invalid, even when it happens to name the same file as an inherited relative path.
            if (!origins.TryGetOrigin(value: row["source"], origin: out var origin) ||
                (JsonNode.Parse(json: origin.Json) is not JsonValue original) || !original.TryGetValue<string>(value: out var source)) {
                continue;
            }
            if (!Puck.Confinement.PortablePath.IsRelative(allowParentSegments: true, path: source)) {
                row["source"] = source;
                continue;
            }
            if ((row["source"] is not JsonValue current) ||
                !current.TryGetValue<string>(value: out var relocated) || !Path.IsPathRooted(path: relocated)) {
                continue;
            }
            try {
                assets ??= new ContentAddressedStore(root: Path.Combine(path1: home, path2: "assets"));
                var pin = assets.Put(content: File.ReadAllBytes(path: relocated));

                row["source"] = $"assets/{ContentAddressedStore.ObjectRelativePath(pin: pin)}";
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                reason = $"font source '{source}' could not be staged: {exception.Message.ReplaceLineEndings(replacementText: " ")}";
                return false;
            }
        }

        File.WriteAllBytes(
            bytes: CanonicalJsonDocument.Serialize(node: document),
            path: path
        );

        return true;
    }

    // A machine's content folder that relocation could only spell rooted (a staging directory on another volume than
    // the source) would fail the validator's relative-folder rule. Its files are copied beside the staged document
    // (`directory`) instead, as `content/<world>/<machine>-<folder>`, keeping the folder's position in the list because the first folder
    // naming a default decides it. A folder that is absent stays absent there too: a device's local folders may be.
    private static bool TryStageUnrelatableContentFolders(JsonObject document, string name, string directory, out string reason) {
        reason = string.Empty;

        if (document["machines"] is not JsonArray machines) {
            return true;
        }

        for (var machineIndex = 0; (machineIndex < machines.Count); machineIndex++) {
            if (machines[machineIndex]?["contentFolders"] is not JsonArray folders) {
                continue;
            }

            for (var folderIndex = 0; (folderIndex < folders.Count); folderIndex++) {
                if (
                    (folders[folderIndex] is not JsonValue value) ||
                    !value.TryGetValue<string>(value: out var folder) ||
                    !Path.IsPathRooted(path: folder)
                ) {
                    continue;
                }

                var staged = $"content/{WorldDocumentName.DocumentFile(name: name)}/{machineIndex}-{folderIndex}";

                try {
                    var destination = Path.Combine(path1: directory, path2: staged);

                    ConfinedDirectory.RemoveTree(path: destination);
                    if (Directory.Exists(path: folder)) {
                        var target = Directory.CreateDirectory(path: Path.Combine(
                            path1: directory,
                            path2: staged
                        )).FullName;

                        foreach (var file in Directory.EnumerateFiles(path: folder)) {
                            File.Copy(
                                destFileName: Path.Combine(
                                    path1: target,
                                    path2: Path.GetFileName(path: file)
                                ),
                                overwrite: true,
                                sourceFileName: file
                            );
                        }
                    }
                } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)) {
                    reason = $"content folder '{folder}' could not be staged: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

                    return false;
                }

                folders[folderIndex] = staged;
            }
        }

        return true;
    }
}
