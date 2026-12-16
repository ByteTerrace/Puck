using System.Text;
using Puck.Abstractions;
using Puck.Assets.Documents;
using Puck.Cli.Shaders;
using Puck.Confinement;
using Puck.Shaders;
using Puck.World;
using Puck.Cli.Transpiler;
using Puck.World.Transpiler.Composition;
using Puck.World.Transpiler;

namespace Puck.Cli.Assemble;

public static partial class WorldAssembly {
    /// <summary>Lays a worlds tree out as a bootable package: the sources, which must lie under <paramref name="tree"/>,
    /// compiled (and validated, as every compile is) into <paramref name="destination"/> outside it in the tree's own
    /// layout, every pipeline their compiled worlds name packaged into the store at its root, and every other file of the
    /// tree (or with <paramref name="copy"/>, of the folders and files it names) copied beside them; every document,
    /// compiled world and stored package under <paramref name="destination"/> the run did not write is removed.</summary>
    /// <param name="tree">The authored worlds directory.</param>
    /// <param name="destination">The directory that receives the layout: an assembled folder's <c>worlds/</c>.</param>
    /// <param name="report">A file that receives the destination-relative path of every file the run left, once it
    /// succeeds, or <see langword="null"/>.</param>
    /// <param name="paths">The world sources and documents to compile (<see cref="TreeSources"/> selects every one).</param>
    /// <param name="copy">The folders and files of the tree that ship beside the compiled documents, or
    /// <see langword="null"/> for every other file of the tree.</param>
    /// <returns>0 laid out; 1 a source did not compile, a name collided or a pipeline did not package; 2 a path was
    /// refused or a file could not be read or written.</returns>
    // An asset package compiled into a bootable copy of itself, as a release ships it. Each source's documents land at the same relative place under the output directory that the source holds
    // under the tree, so a document's relative basis, import, reference and asset paths resolve there as they do beside
    // its source; each document that draws as a world has its compiled world beside it, and every pipeline source a
    // compiled world names ships as a package in the store at the output's root (WritePipelinePackages). Every name resolves first, as the
    // composer resolves it: to the source that emits it, whatever its stem, and to its document otherwise. A
    // hand-authored `.world.json` given as a source ships as it stands, with its compiled world, unless the `.puck`
    // source of its exact name emits that name, which wins; a composition beside it that declares other worlds leaves it shipping, and a source of
    // another stem emitting its name is refused with it before anything is written. The output directory is the tree's
    // alone: after every source compiled, a world document or compiled world there that this run did not
    // write belongs to a source that was renamed or deleted, and is removed so nothing can load it. Every other file of
    // the tree is copied beside them (CopyTreeFiles), or with `copy` only the folders and files it names, which is how a
    // build ships the packages one world reads and no others (the names a run checks for collisions are then those of
    // the folders `copy` names). Which documents a source emits is not its file name, so the run
    // reports what it wrote rather than leaving a caller to derive it from the sources' names.
    public static int LayTree(string tree, string destination, IReadOnlyList<string> paths, IReadOnlyList<string>? copy = null, string? report = null) {
        var root = Path.GetFullPath(path: tree);
        var directory = Path.GetFullPath(path: destination);
        // Each file this run wrote and the source that wrote it, so a second source claiming a document is refused.
        var written = new Dictionary<string, string>(comparer: DocumentName.Comparer);
        // The output is swept of every document this run did not write, so it may never hold the tree's own
        // hand-authored documents.
        if (ConfinedDirectory.Contains(root: root, path: directory)) {
            Console.Error.WriteLine(value: $"error: the output '{CliPaths.ToDisplay(fullPath: directory)}' lies inside the tree '{CliPaths.ToDisplay(fullPath: root)}'; a tree run writes outside the sources it compiles.");

            return 2;
        }

        var reportPath = ((report is not null)
            ? Path.GetFullPath(path: report)
            : null
        );

        // A run that fails leaves no report, so a build reading it never ships a partial run as a whole one.
        if (reportPath is not null) {
            try {
                _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: reportPath)!);
                File.Delete(path: reportPath);
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"error: the report '{CliPaths.ToDisplay(fullPath: reportPath)}' could not be removed before the run: {exception.Message}");

                return 2;
            }
        }

        // Every name the tree carries resolves before anything is written, by the one rule the composer resolves a name
        // by (WorldCompileSession.TryCarriers over the name index): the source that emits it, whatever its stem, and
        // its document otherwise. Two files carrying one name are refused here, the one refusal this run gives them,
        // except a source beside the document of its own exact name, which wins.
        if (copy is not null) {
            foreach (var entry in copy) {
                var full = Path.GetFullPath(path: entry);

                if (!PuckPaths.IsWithin(path: full, root: root) || !(Directory.Exists(path: full) || File.Exists(path: full))) {
                    Console.Error.WriteLine(value: $"error: the shipped path '{CliPaths.ToDisplay(fullPath: full)}' names no file or folder under the tree '{CliPaths.ToDisplay(fullPath: root)}'.");

                    return 2;
                }
            }
        }

        if (!TryTreeCarriers(
            carriers: out var carriers,
            copy: copy,
            reason: out var collision,
            root: root
        )) {
            Console.Error.WriteLine(value: $"error: {collision} Nothing was written.");

            return 1;
        }

        var carrierOf = new Dictionary<string, string>(comparer: DocumentName.Comparer);

        foreach (var carrier in carriers) {
            carrierOf[carrier.Name] = carrier.Path;
        }

        foreach (var path in paths) {
            var source = Path.GetFullPath(path: path);
            var relative = Path.GetRelativePath(
                path: source,
                relativeTo: root
            );

            if (!Puck.Abstractions.PuckPaths.IsWithin(path: source, root: root)) {
                Console.Error.WriteLine(value: $"error: '{CliPaths.ToDisplay(fullPath: source)}' does not lie under the tree '{CliPaths.ToDisplay(fullPath: root)}'.");

                return 2;
            }

            var exitCode = (WorldDocumentName.IsDocumentFile(path: relative)
                ? ShipDocument(
                    carrierOf: carrierOf,
                    destination: Path.Combine(
                        path1: directory,
                        path2: relative
                    ),
                    relative: relative,
                    source: source,
                    written: written
                )
                : CompileCommand.Run(
                    output: Path.Combine(
                        path1: directory,
                        path2: Path.ChangeExtension(
                            extension: WorldDocumentName.DocumentSuffix,
                            path: relative
                        )
                    ),
                    path: source,
                    strict: false,
                    written: written
                ));

            if (exitCode != 0) {
                return exitCode;
            }
        }

        var copied = CopyTreeFiles(
            copy: copy,
            directory: directory,
            root: root,
            written: written
        );

        if (copied != 0) {
            return copied;
        }

        var pipelines = WritePipelinePackages(
            directory: directory,
            root: root,
            written: written
        );

        if (pipelines != 0) {
            return pipelines;
        }

        if (Directory.Exists(path: directory)) {
            var kept = new HashSet<string>(
                collection: written.Keys,
                comparer: PuckPaths.Comparer
            );

            foreach (var stale in ((string[])[WorldDocumentName.DocumentSuffix, CompiledWorld.Extension]).SelectMany(selector: suffix => Directory.EnumerateFiles(
                path: directory,
                searchOption: SearchOption.AllDirectories,
                searchPattern: ("*" + suffix)
            )).Where(predicate: file => !kept.Contains(item: Path.GetFullPath(path: file))).ToArray()) {
                if (!FileRemoval.TryDelete(failure: out var failure, path: stale)) {
                    Console.Error.WriteLine(value: $"error: '{CliPaths.ToDisplay(fullPath: stale)}' has no source in the tree and could not be removed: {failure.Message}");

                    return 2;
                }

                Console.WriteLine(value: $"Removed '{CliPaths.ToDisplay(fullPath: stale)}': no source in the tree compiles to it.");
            }
        }

        if (reportPath is null) {
            return 0;
        }

        // One output-relative, forward-slashed path per line, in ordinal order: exactly the files the output holds.
        var lines = written.Keys.Select(selector: file => (Puck.Abstractions.PuckPaths.Relative(path: file, relativeTo: directory) + "\n")).Order(comparer: StringComparer.Ordinal);

        try {
            AtomicFile.WriteAllText(
                contents: string.Concat(values: lines),
                path: reportPath
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            Console.Error.WriteLine(value: $"error: Could not write the report '{CliPaths.ToDisplay(fullPath: reportPath)}': {exception.Message}");

            return 2;
        }

        Console.WriteLine(value: $"Reported {written.Count:N0} written files in '{CliPaths.ToDisplay(fullPath: reportPath)}'.");

        return 0;
    }
    /// <summary>Whether a tree file is a source a tree run compiles: a world <c>.puck</c> source, selected by its
    /// <c>schema:</c> line and never by folder or suffix, or a <c>.world.json</c> document. A cartridge source is the
    /// package's content, copied as it stands.</summary>
    /// <param name="file">The file.</param>
    /// <returns><see langword="true"/> for a source a tree run compiles.</returns>
    public static bool IsTreeSource(string file) => (WorldDocumentName.IsDocumentFile(path: file) || (
        WorldDocumentName.IsSourceFile(path: file) &&
        WorldSourceIndex.IsWorldSourceFile(path: file)
    ));
    // Every other file of the tree lands at its own place under the output, so the output is the tree as a bootable
    // package: its manifest, the files its documents name (fonts, tunes, cartridges, pipeline sources a package key
    // reads beside the document), and anything else it carries. A world source, a compiled world, or a document a
    // source carries, is the run's to compile or write, never a copy. With `copy`, the files are those of the folders
    // and the files it names.
    private static int CopyTreeFiles(string root, string directory, IReadOnlyList<string>? copy, Dictionary<string, string> written) {
        foreach (var file in TreeFiles(copy: copy, root: root)) {
            if (IsTreeSource(file: file) || file.EndsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: CompiledWorld.Extension)) {
                continue;
            }

            var target = Path.GetFullPath(path: Path.Combine(
                path1: directory,
                path2: Path.GetRelativePath(
                    path: file,
                    relativeTo: root
                )
            ));

            try {
                _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: target)!);
                File.Copy(
                    destFileName: target,
                    overwrite: true,
                    sourceFileName: file
                );
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"error: Could not copy '{CliPaths.ToDisplay(fullPath: file)}' to '{CliPaths.ToDisplay(fullPath: target)}': {exception.Message}");

                return 2;
            }

            written[target] = file;
        }

        return 0;
    }
    /// <summary>Selects the sources a tree run compiles (<see cref="IsTreeSource"/>), in ordinal order: those of the whole
    /// tree, or with <paramref name="copy"/> those of the folders and files it names.</summary>
    /// <param name="root">The tree.</param>
    /// <param name="copy">The folders and files the run ships, or <see langword="null"/> for the whole tree.</param>
    /// <returns>The sources' full paths.</returns>
    public static IEnumerable<string> TreeSources(string root, IReadOnlyList<string>? copy = null) => TreeFiles(copy: copy, root: Path.GetFullPath(path: root)).Where(predicate: IsTreeSource);
    // The files a run considers, in ordinal order: every file of the tree, or each file of the folders `copy` names
    // (recursively) and each file it names itself.
    private static IEnumerable<string> TreeFiles(string root, IReadOnlyList<string>? copy) => ((copy is null)
        ? Directory.EnumerateFiles(path: root, searchOption: SearchOption.AllDirectories, searchPattern: "*").Order(comparer: StringComparer.Ordinal)
        : copy.Select(selector: static entry => Path.GetFullPath(path: entry))
            .SelectMany(selector: static full => (Directory.Exists(path: full)
                ? Directory.EnumerateFiles(path: full, searchOption: SearchOption.AllDirectories, searchPattern: "*")
                : [full]))
            .Distinct(comparer: PuckPaths.Comparer)
            .Order(comparer: StringComparer.Ordinal));
    // The document names the tree carries (WorldCompileSession.TryCarriers), prefixed by their directory's place under the
    // tree: those of the whole tree, or with `copy` those of each folder it names.
    private static bool TryTreeCarriers(string root, IReadOnlyList<string>? copy, out IReadOnlyList<WorldDocumentCarrier> carriers, out string reason) {
        var scopes = ((copy is null)
            ? [root]
            : copy.Select(selector: static entry => Path.GetFullPath(path: entry)).Where(predicate: static full => Directory.Exists(path: full)).Distinct(comparer: PuckPaths.Comparer).ToArray());
        var all = new List<WorldDocumentCarrier>();

        foreach (var scope in scopes) {
            if (!WorldCompileSession.TryCarriers(
                carriers: out var scoped,
                directory: scope,
                libraries: out _,
                option: SearchOption.AllDirectories,
                reason: out reason
            )) {
                carriers = [];

                return false;
            }

            var relative = PuckPaths.Relative(path: scope, relativeTo: root);
            var beside = ((relative == ".") ? string.Empty : (relative + "/"));

            all.AddRange(collection: scoped.Select(selector: carrier => new WorldDocumentCarrier(Name: (beside + carrier.Name), Path: carrier.Path)));
        }

        carriers = all;
        reason = string.Empty;

        return true;
    }
    // Every pipeline a compiled world of the run names by source ships compiled, so no device compiles a shipped world's
    // pipeline: the source, resolved from the document's place in the tree as the World resolves it beside the shipped
    // document, is packaged into the store at the output's root under its key (ShaderPackager.StoreAsync), which the
    // World's packager loads in place of compiling it. A row naming a package directory ships that package as it
    // stands. A source that is missing, does not fit a package or does not compile fails the run, and a package in the
    // store that no row of this run names is removed.
    private static int WritePipelinePackages(string root, string directory, Dictionary<string, string> written) {
        var store = Path.Combine(
            path1: directory,
            path2: ShaderPackager.StoreDirectoryName
        );
        var packager = new ShaderPackager(
            compiler: new ShaderCompiler(cacheDirectory: PackageCommand.DefaultCacheDirectory),
            removingAbandoned: static package => Console.WriteLine(value: $"Removing '{CliPaths.ToDisplay(fullPath: package)}': it holds no {ShaderPackageManifest.FileName}, so a publication or a clean stopped part way through it."),
            store: store
        );
        var packages = new Dictionary<string, string>(comparer: PuckPaths.Comparer);

        foreach (var (compiledWorld, owner) in written.Where(predicate: static entry => entry.Key.EndsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: CompiledWorld.Extension
        )).OrderBy(
            comparer: StringComparer.Ordinal,
            keySelector: static entry => entry.Key
        ).ToArray()) {
            if (!TryReadDrawn(
                compiledWorld: compiledWorld,
                definition: out var definition,
                reason: out var reason
            )) {
                Console.Error.WriteLine(value: $"error: the compiled world '{CliPaths.ToDisplay(fullPath: compiledWorld)}' of '{CliPaths.ToDisplay(fullPath: owner)}' cannot be read for its pipelines: {reason}");

                return 2;
            }

            var sourceDirectory = Path.GetFullPath(path: Path.Combine(
                path1: root,
                path2: Path.GetRelativePath(
                    path: Path.GetDirectoryName(path: compiledWorld)!,
                    relativeTo: directory
                )
            ));

            foreach (var row in (definition.Views.Graphs ?? [])) {
                if (row.Source is null) {
                    continue;
                }
                if (!WorldDocumentPaths.TryResolve(
                    documentDirectory: sourceDirectory,
                    path: row.Source,
                    reason: out var unresolved,
                    resolved: out var source
                )) {
                    Console.Error.WriteLine(value: $"error: '{CliPaths.ToDisplay(fullPath: owner)}' names graph instance '{row.Name}' by a source that does not resolve: {unresolved}.");

                    return 1;
                }

                if (ShaderPackager.IsPackage(path: source)) {
                    continue;
                }

                if (!File.Exists(path: source)) {
                    Console.Error.WriteLine(value: $"error: '{CliPaths.ToDisplay(fullPath: owner)}' names graph instance '{row.Name}' by the source '{row.Source}', and no file exists at '{CliPaths.ToDisplay(fullPath: source)}'.");

                    return 1;
                }

                var (result, package) = packager.StoreAsync(
                    name: row.Name,
                    source: source
                ).GetAwaiter().GetResult();

                if (result.Status != ShaderPipelineLoadStatus.Compiled) {
                    Console.Error.WriteLine(value: $"error: graph instance '{row.Name}' of '{CliPaths.ToDisplay(fullPath: owner)}' could not be packaged from '{CliPaths.ToDisplay(fullPath: source)}' ({result.Status}): {result.Message.ReplaceLineEndings(replacementText: " ")}");

                    return ((result.Status == ShaderPipelineLoadStatus.Unsupported)
                        ? 2
                        : 1);
                }

                if (packages.TryAdd(
                    key: package,
                    value: owner
                )) {
                    Console.WriteLine(value: $"Packaged pipeline '{row.Name}' from '{CliPaths.ToDisplay(fullPath: source)}' into '{CliPaths.ToDisplay(fullPath: package)}'.");
                }
            }
        }

        foreach (var (package, owner) in packages) {
            foreach (var file in Directory.EnumerateFiles(
                path: package,
                searchOption: SearchOption.AllDirectories,
                searchPattern: "*"
            )) {
                written[Path.GetFullPath(path: file)] = owner;
            }
        }

        if (!Directory.Exists(path: store)) {
            return 0;
        }

        // Staging and replacement siblings belong to their writer, which can still be publishing another tree's run. The
        // store itself may be reached through a link; a package inside it may not.
        foreach (var stale in Directory.EnumerateDirectories(path: store).Where(predicate: package =>
            (ShaderPackager.IsStorePackageName(name: Path.GetFileName(path: package)) &&
            !packages.ContainsKey(key: Path.GetFullPath(path: package)))
        ).ToArray()) {
            try {
                ShaderPackager.RequireUnlinkedStorePath(
                    package: stale,
                    store: store
                );

                // Removal holds the package's lock, as recovery and publication do, so it never removes a package
                // another writer is publishing.
                using (ShaderPackager.LockPackageAsync(package: stale).GetAwaiter().GetResult()) {
                    ConfinedDirectory.RemoveTree(path: stale);
                }
            } catch (Exception exception) when ((exception is ShaderClosureRefusedException or IOException or UnauthorizedAccessException)) {
                Console.Error.WriteLine(value: $"error: the package '{CliPaths.ToDisplay(fullPath: stale)}' has no pipeline in the tree naming it and could not be removed: {exception.Message}");

                return 2;
            }

            Console.WriteLine(value: $"Removed '{CliPaths.ToDisplay(fullPath: stale)}': no pipeline in the tree names it.");
        }

        return 0;
    }
    // The drawn definition a compiled world carries in its DEFN chunk: the rows the World runs.
    private static bool TryReadDrawn(string compiledWorld, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldDefinition? definition, out string reason) {
        definition = null;

        byte[] bytes;

        try {
            bytes = File.ReadAllBytes(path: compiledWorld);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            reason = exception.Message;

            return false;
        }

        if (!CompiledWorld.TryDecode(
            container: out var container,
            content: bytes,
            header: out _,
            reason: out reason
        )) {
            return false;
        }

        if (!container.TryFind(
            chunk: out var chunk,
            code: DefinitionChunk.Instance.Code
        )) {
            reason = "it holds no DEFN chunk.";

            return false;
        }

        return WorldDefinitionFileSource.TryParseDocument(
            definition: out definition,
            json: Encoding.UTF8.GetString(bytes: chunk.Payload.Span),
            reason: out reason,
            sourceName: compiledWorld
        );
    }
    // A hand-authored document ships under the output as it stands, with its compiled world beside it, when it carries
    // its name among the tree's carriers (`carrierOf`, resolved before anything was written): a source emitting the
    // name wins only beside the document of its own exact stem, and carries the document, which is skipped. A document
    // file the run already wrote, given twice, is two claims to one name, refused in the words every door uses.
    private static int ShipDocument(string source, string relative, string destination, IReadOnlyDictionary<string, string> carrierOf, Dictionary<string, string> written) {
        var target = Path.GetFullPath(path: destination);
        var name = WorldDocumentName.OfDocumentFile(path: Puck.Abstractions.PuckPaths.Slashed(path: relative));

        if (carrierOf.TryGetValue(
            key: name,
            value: out var carrier
        ) && !PuckPaths.Comparer.Equals(
            x: carrier,
            y: PuckPaths.Normalize(path: source)
        )) {
            Console.WriteLine(value: $"Skipped '{CliPaths.ToDisplay(fullPath: source)}': its source '{CliPaths.ToDisplay(fullPath: carrier)}' carries the document.");

            return 0;
        }

        if (written.TryGetValue(
            key: target,
            value: out var owner
        )) {
            var collision = DocumentName.Collision(
                heldFile: PuckPaths.Normalize(path: owner),
                heldName: name,
                otherFile: PuckPaths.Normalize(path: source),
                otherName: name
            );

            Console.Error.WriteLine(value: $"error: {collision} Nothing from '{Path.GetFileName(path: source)}' was written.");

            return 1;
        }

        try {
            AtomicFile.WriteAllBytes(
                bytes: File.ReadAllBytes(path: source),
                path: target
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            Console.Error.WriteLine(value: $"error: Could not ship document '{CliPaths.ToDisplay(fullPath: source)}' as '{CliPaths.ToDisplay(fullPath: target)}': {exception.Message}");

            return 2;
        }

        written.Add(
            key: target,
            value: source
        );
        Console.WriteLine(value: $"Shipped '{CliPaths.ToDisplay(fullPath: source)}' -> '{CliPaths.ToDisplay(fullPath: target)}'.");

        return CompileCommand.CompileDocument(
            besidePath: target,
            documentPath: source,
            written: written
        );
    }
}
