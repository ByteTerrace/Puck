using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.World;
using Puck.World.Transpiler;
using Puck.World.Transpiler.Composition;

namespace Puck.Testing;

/// <summary>A worlds directory's documents as the game resolves them (<see cref="WorldDocumentName"/>): one per
/// document name, carried by the <c>.puck</c> source that emits it where one does and by its <c>.world.json</c> document
/// otherwise, so a document file sitting beside the source of its name emitting that name is never one of them.</summary>
internal static class ShippedWorldDocuments {
    // A test host resolves local documents as the game does: a document with a .puck source is that source.
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void InstallDocumentSource() => WorldDefinitionFileSource.UseLocalDocuments(source: Puck.World.Transpiler.WorldCompileSession.Shared);

    /// <summary>The repository-relative directory of the world packages.</summary>
    public const string WorldDirectory = "worlds";

    /// <summary>Returns the file that carries each document under <paramref name="directory"/>, once however many
    /// names it carries, and every module library there, which carries no document name but is a source all the same
    /// (<see cref="Puck.World.Transpiler.WorldCompileSession.TryCarriers"/>), as full forward-slashed paths
    /// in ordinal order.</summary>
    /// <param name="directory">The full path of the directory to enumerate.</param>
    /// <param name="option">Whether subdirectories are enumerated.</param>
    /// <returns>The carrying files and the module libraries.</returns>
    /// <exception cref="InvalidDataException">Two files carry one document name.</exception>
    public static IReadOnlyList<string> Files(string directory, SearchOption option = SearchOption.AllDirectories) => (Puck.World.Transpiler.WorldCompileSession.TryCarriers(
        carriers: out var carriers,
        directory: directory,
        libraries: out var libraries,
        option: option,
        reason: out var reason
    )
        ? [.. carriers
            .Select(selector: static carrier => carrier.Path)
            .Distinct(comparer: StringComparer.Ordinal)
            .Concat(second: libraries)
            .Where(predicate: static path => !ReachesQuarantined(path: path))
            .Order(comparer: StringComparer.Ordinal)]
        : throw new InvalidDataException(message: reason)
    );
    /// <summary>Determines whether <paramref name="path"/> names a document the checkout holds out of validation
    /// (<c>build/HeldWorlds.txt</c>, the debug world while the gallery is the focus) or a world whose basis chain
    /// reaches one. Compiling such a world compiles the held one, which automated verification must never do, so the
    /// chain is read from each file's parsed <c>basis:</c> header and resolved as the composer resolves a name beside
    /// its referrer, compiling nothing. A gate that only compiles filters on this; a law that boots a world filters on
    /// <see cref="ReachesQuarantined"/>.</summary>
    /// <param name="path">The file path to inspect.</param>
    /// <returns><see langword="true"/> when the file is quarantined.</returns>
    public static bool IsQuarantined(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        return Reaches(
            followReferences: false,
            held: HeldDocuments(path: path),
            indices: new Dictionary<string, WorldDirectoryClaims>(comparer: StringComparer.OrdinalIgnoreCase),
            path: Path.GetFullPath(path: path),
            visited: new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase)
        );
    }
    /// <summary>Determines whether booting the world at <paramref name="path"/> would start a quarantined one
    /// (<see cref="IsQuarantined"/>): the world is quarantined itself, or its references reach one, directly or through
    /// the documents they reach in turn. A portal, a screen, a sky layer, an adjacency or a followed row starts the
    /// world it names, and a boot proves its borders against its neighbours' documents, so a world that names a held
    /// document composes it. Only a world whose basis chain is clear is composed, to read the references it holds, and
    /// a held document is never composed.</summary>
    /// <param name="path">The file path to inspect.</param>
    /// <returns><see langword="true"/> when booting the world would reach a quarantined document.</returns>
    public static bool ReachesQuarantined(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        return Reaches(
            followReferences: true,
            held: HeldDocuments(path: path),
            indices: new Dictionary<string, WorldDirectoryClaims>(comparer: StringComparer.OrdinalIgnoreCase),
            path: Path.GetFullPath(path: path),
            visited: new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase)
        );
    }
    /// <summary>Determines whether the file at <paramref name="path"/> is one automated verification proves: a file
    /// outside the debug world's package (<c>worlds/debug</c>), or one a proving root composes or imports, directly or
    /// through what it reaches (AGENTS.md, "Puck's purpose"). The proving roots are the gallery roots
    /// (<c>gallery-root.puck</c> and its variants), every lab under <c>worlds/debug/labs</c>, and each test world whose
    /// basis chain reaches one of those. The rest of the debug package is the quarantined debug world being retired: a
    /// law that judges a source as committed text (its format, its projection) judges only proven files.</summary>
    /// <param name="path">The file path to inspect.</param>
    /// <returns><see langword="true"/> when the file is proven.</returns>
    public static bool IsProven(string path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        var full = Path.GetFullPath(path: path);

        if ((RepositoryPaths.FindRootAbove(start: (Path.GetDirectoryName(path: full) ?? full)) is not { } root)) {
            return true;
        }

        var package = Path.GetFullPath(path: Path.Combine(path1: root, path2: "worlds/debug"));

        return (!full.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: (package + Path.DirectorySeparatorChar)) ||
            ProvenFiles.GetOrAdd(key: package, valueFactory: static directory => new Lazy<IReadOnlySet<string>>(valueFactory: () => Proven(package: directory))).Value.Contains(item: full));
    }

    // The gallery roots, by file name in the debug package; the labs are every source under its `labs` directory.
    private static readonly string[] GalleryRoots = ["gallery-root.puck", "gallery-shell.puck", "gallery-half.puck", "gallery-double.puck"];
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<IReadOnlySet<string>>> ProvenFiles = new(comparer: StringComparer.OrdinalIgnoreCase);

    // Every file the proving roots of `package` reach through a basis or an import, the roots included.
    private static IReadOnlySet<string> Proven(string package) {
        var indices = new Dictionary<string, WorldDirectoryClaims>(comparer: StringComparer.OrdinalIgnoreCase);
        var sources = Directory.EnumerateFiles(path: package, searchOption: SearchOption.AllDirectories, searchPattern: "*")
            .Where(predicate: WorldDocumentName.IsSourceFile)
            .Select(selector: Path.GetFullPath)
            .ToArray();
        var labs = (Path.Combine(path1: package, path2: "labs") + Path.DirectorySeparatorChar);
        var roots = new HashSet<string>(
            collection: sources.Where(predicate: source => (GalleryRoots.Contains(value: Path.GetFileName(path: source), comparer: StringComparer.OrdinalIgnoreCase) ||
                source.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: labs))),
            comparer: StringComparer.OrdinalIgnoreCase
        );

        // A test world based on a root, at any depth of its basis chain, is proven with it.
        foreach (var source in sources) {
            var chain = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

            for (var current = source; (current is not null) && chain.Add(item: current);) {
                if (roots.Contains(item: current)) {
                    roots.UnionWith(other: chain);
                    break;
                }

                current = ((References(path: current).Basis is { } basis) ? TryResolveImportedPath(indices: indices, reference: basis, referrer: current) : null);
            }
        }

        var proven = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>(collection: roots);

        while (queue.TryDequeue(result: out var current)) {
            if (!proven.Add(item: current)) {
                continue;
            }

            var (basis, imports) = References(path: current);

            foreach (var reference in ((basis is null) ? imports : imports.Prepend(element: basis))) {
                if (TryResolveImportedPath(indices: indices, reference: reference, referrer: current) is { } target) {
                    queue.Enqueue(item: target);
                }
            }
        }

        return proven;
    }
    /// <summary>Walks syntactic <c>import</c> declarations starting from the documents under
    /// <paramref name="directory"/> that <see cref="Files"/> leaves out (<see cref="ReachesQuarantined"/>), and
    /// recursively through imported fragments, without compiling any quarantined file, returning the resolved full file
    /// paths of imported fragments and libraries they account for.</summary>
    /// <param name="directory">The directory to scan (typically <see cref="WorldDirectory"/>).</param>
    /// <returns>The resolved file paths referenced by quarantined worlds.</returns>
    public static IReadOnlySet<string> QuarantinedImportTargets(string directory) {
        var targets = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        if (!Directory.Exists(path: directory)) {
            return targets;
        }

        var visited = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();
        var indices = new Dictionary<string, WorldDirectoryClaims>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in Directory.EnumerateFiles(
            path: directory,
            searchOption: SearchOption.AllDirectories,
            searchPattern: "*"
        )) {
            if (
                (WorldDocumentName.IsSourceFile(path: candidate) || candidate.EndsWith(
                    comparisonType: StringComparison.OrdinalIgnoreCase,
                    value: ".world.json"
                )) &&
                ReachesQuarantined(path: candidate)
            ) {
                var full = Path.GetFullPath(path: candidate);

                if (visited.Add(item: full)) {
                    queue.Enqueue(item: full);
                }
            }
        }

        while (queue.TryDequeue(result: out var current)) {
            foreach (var reference in References(path: current).Imports) {
                if (TryResolveImportedPath(
                    indices: indices,
                    reference: reference,
                    referrer: current
                ) is not { } target) {
                    continue;
                }

                _ = targets.Add(item: target);
                if (
                    (WorldDocumentName.IsSourceFile(path: target) || target.EndsWith(
                        comparisonType: StringComparison.OrdinalIgnoreCase,
                        value: ".world.json"
                    )) &&
                    visited.Add(item: target)
                ) {
                    queue.Enqueue(item: target);
                }
            }
        }

        return targets;
    }

    // The documents the checkout holding `path` holds out of validation, named by the document each carries (the full
    // path without the source's or the document file's suffix): none outside a checkout or in one without the list.
    private static HashSet<string> HeldDocuments(string path) {
        var held = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        if (RepositoryPaths.FindRootAbove(start: (Path.GetDirectoryName(path: Path.GetFullPath(path: path)) ?? path)) is not { } root) {
            return held;
        }

        var list = Path.Combine(path1: root, path2: "build/HeldWorlds.txt");

        if (File.Exists(path: list)) {
            foreach (var line in File.ReadAllLines(path: list).Select(selector: static line => line.Trim())) {
                if ((line.Length > 0) && !line.StartsWith(value: '#')) {
                    _ = held.Add(item: DocumentOf(path: Path.GetFullPath(path: Path.Combine(path1: root, path2: line))));
                }
            }
        }

        return held;
    }
    private static string DocumentOf(string path) => ((WorldDocumentName.IsSourceFile(path: path) || WorldDocumentName.IsDocumentFile(path: path))
        ? WorldDocumentName.OfCarrierFile(path: path)
        : path
    );
    // Whether the document at `path` is held or its basis chain reaches a held document, and, with `followReferences`,
    // whether the references of the world it composes to reach one, through the documents they reach in turn.
    // `visited` keeps a reference cycle from looping: a document already on the walk adds nothing the walk has not
    // already asked, since a derived document's composition carries its basis chain's references.
    private static bool Reaches(bool followReferences, string path, HashSet<string> held, Dictionary<string, WorldDirectoryClaims> indices, HashSet<string> visited) {
        if (visited.Contains(item: path)) {
            return false;
        }

        var current = path;

        while (true) {
            if (held.Contains(item: DocumentOf(path: current))) {
                return true;
            }
            if (
                !visited.Add(item: current) ||
                (References(path: current).Basis is not { } basis) ||
                (TryResolveImportedPath(indices: indices, reference: basis, referrer: current) is not { } next)
            ) {
                break;
            }

            current = next;
        }

        // A module library emits no document and holds no references of its own; the sources importing it carry them.
        // Without `followReferences` the basis chain is all the walk reads.
        if (!followReferences || (WorldDocumentName.IsSourceFile(path: path) && (WorldSourceIndex.Declaration(path: path) is { EmitsDocument: false, Worlds.Count: 0 }))) {
            return false;
        }

        JsonObject? composed;

        try {
            composed = (JsonNode.Parse(utf8Json: Composed(path: path)) as JsonObject);
        } catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or JsonException) {
            // A document that does not compose names no reference; its own law reports why it does not.
            return false;
        }

        foreach (var row in ((composed?["references"] as JsonArray) ?? [])) {
            if (
                ((row?["document"] as JsonValue)?.TryGetValue<string>(value: out var reference) is true) &&
                (TryResolveImportedPath(indices: indices, reference: reference, referrer: path) is { } target) &&
                Reaches(followReferences: true, held: held, indices: indices, path: target, visited: visited)
            ) {
                return true;
            }
        }

        return false;
    }
    // The basis and imports a file names: a source's from its parse (a source that does not parse names none, and its
    // compile reports why), a document's from its JSON.
    private static (string? Basis, IReadOnlyList<string> Imports) References(string path) {
        if (!File.Exists(path: path)) {
            return (null, []);
        }
        if (WorldDocumentName.IsSourceFile(path: path)) {
            var parsed = Puck.Transpiler.Parsing.PuckParser.ParseDocumentWithDiagnostics(
                source: File.ReadAllText(path: path),
                vocabulary: Puck.World.Transpiler.Lowering.WorldDocumentVocabulary.Instance
            ).Value;

            return ((parsed is null)
                ? (null, [])
                : (parsed.Basis, [.. parsed.Statements.OfType<Puck.Transpiler.Ast.ImportNode>().Select(selector: static import => import.Path)]));
        }

        using var document = JsonDocument.Parse(utf8Json: File.ReadAllBytes(path: path));
        var root = document.RootElement;
        var basis = ((root.TryGetProperty(propertyName: "basis", value: out var named) && (named.ValueKind == JsonValueKind.String))
            ? named.GetString()
            : null);
        var imports = ((root.TryGetProperty(propertyName: "imports", value: out var list) && (list.ValueKind == JsonValueKind.Array))
            ? list.EnumerateArray().Where(predicate: static item => (item.ValueKind == JsonValueKind.String)).Select(selector: static item => item.GetString()!).ToArray()
            : []);

        return (basis, imports);
    }
    private static string? TryResolveImportedPath(string referrer, string reference, Dictionary<string, WorldDirectoryClaims> indices) {
        if (!WorldDefinitionFileSource.TryResolveDocumentBeside(
            documentPath: out var documentPath,
            name: reference,
            reason: out _,
            referrerName: referrer,
            sourcePath: out var sourcePath
        )) {
            return null;
        }

        if (File.Exists(path: sourcePath)) {
            return Path.GetFullPath(path: sourcePath);
        }

        if (File.Exists(path: documentPath)) {
            return Path.GetFullPath(path: documentPath);
        }

        var fullSource = Path.GetFullPath(path: sourcePath);
        var leaf = Path.GetFileNameWithoutExtension(path: fullSource);
        var directory = (Path.GetDirectoryName(path: fullSource) ?? ".");

        if (!indices.TryGetValue(key: directory, value: out var claims)) {
            claims = WorldSourceIndex.Index(directory: directory);
            indices[directory] = claims;
        }

        if ((claims.PassedSource(name: leaf) is { Path: var libraryPath }) && File.Exists(path: libraryPath)) {
            return Path.GetFullPath(path: libraryPath);
        }

        return null;
    }

    /// <summary>Returns the file that carries the document <paramref name="name"/> names beside
    /// <paramref name="referrer"/>, as the composer resolves it: the source that emits it where one does, its document
    /// file otherwise.</summary>
    /// <param name="referrer">The full path of the referring file.</param>
    /// <param name="name">The authored document name.</param>
    /// <returns>The full path of the carrying file.</returns>
    /// <exception cref="InvalidDataException">No file carries the name, or two do.</exception>
    public static string Carrier(string referrer, string name) => Path.GetFullPath(path: (Puck.World.Transpiler.WorldCompileSession.Shared.TryRead(
        content: out _,
        name: name,
        reason: out var reason,
        referrerName: referrer,
        resolvedName: out var resolved
    )
        ? resolved
        : throw new InvalidDataException(message: reason)
    ));
    /// <summary>Copies every file a document composes from, its basis chain and its imports as the loader resolves
    /// them (<see cref="WorldDefinitionFileSource.TryDescribeComposition"/> through the composer), into
    /// <paramref name="directory"/>, each at its place relative to the others, and returns where the document itself
    /// belongs there. A copy of the document placed at that path composes exactly as the shipped one does, so a test
    /// that moves a shipped document never keeps its own list of what the document imports.</summary>
    /// <param name="path">The full path of the document's carrying file.</param>
    /// <param name="directory">The full path of the directory to copy into.</param>
    /// <returns>The full path the document's copy belongs at, its carrying file's name kept.</returns>
    /// <exception cref="InvalidDataException">The document's composition does not resolve.</exception>
    public static string CopyComposition(string path, string directory) {
        var document = Path.GetFullPath(path: path);

        if (!WorldDefinitionFileSource.TryDescribeComposition(
            content: Read(path: document),
            documents: Puck.World.Transpiler.WorldCompileSession.Shared,
            layers: out var layers,
            path: document,
            reason: out var reason
        )) {
            throw new InvalidDataException(message: reason);
        }

        var files = layers.Select(selector: static layer => Path.GetFullPath(path: layer.Path)).Append(element: document).Distinct(comparer: StringComparer.Ordinal).ToArray();
        var root = Path.GetDirectoryName(path: document)!;

        // The deepest directory every file sits under, so each keeps its place relative to the others.
        while (!files.All(predicate: file => file.StartsWith(
            comparisonType: StringComparison.Ordinal,
            value: (root.TrimEnd(trimChar: Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
        ))) {
            root = (Path.GetDirectoryName(path: root) ?? throw new InvalidDataException(message: $"{document} composes from files on no common root."));
        }

        // A module library an import names is no layer (it emits no document), but the composer reads it beside its
        // importer, so each directory a composed file sits in brings its libraries along.
        files = [.. files.Concat(second: files.Select(selector: static file => Path.GetDirectoryName(path: file)!).Distinct(comparer: StringComparer.Ordinal).SelectMany(selector: static directory => (Puck.World.Transpiler.WorldCompileSession.TryCarriers(
            carriers: out _,
            directory: directory,
            libraries: out var libraries,
            option: SearchOption.TopDirectoryOnly,
            reason: out _
        )
            ? libraries.Select(selector: static library => Path.GetFullPath(path: library))
            : []
        ))).Distinct(comparer: StringComparer.Ordinal)];

        foreach (var file in files.Where(predicate: file => !string.Equals(
            a: file,
            b: document,
            comparisonType: StringComparison.Ordinal
        ))) {
            var target = Path.Combine(
                path1: directory,
                path2: Path.GetRelativePath(
                    path: file,
                    relativeTo: root
                )
            );

            _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: target)!);
            File.Copy(
                destFileName: target,
                overwrite: true,
                sourceFileName: file
            );
        }

        var placed = Path.Combine(
            path1: directory,
            path2: Path.GetRelativePath(
                path: document,
                relativeTo: root
            )
        );

        _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: placed)!);

        return placed;
    }
    /// <summary>Returns a shipped document composed where it lies, through its whole basis chain and every import as the
    /// loader resolves them (<see cref="WorldDefinitionFileSource.TryComposeDocumentTree"/> through the composer): the
    /// standalone document a test hands an in-memory composition as its host, so the test never carries its own copy
    /// of what the document imports.</summary>
    /// <param name="path">The full path of the document's carrying file.</param>
    /// <returns>The composed document's UTF-8 JSON.</returns>
    /// <exception cref="InvalidDataException">The document's composition does not resolve.</exception>
    public static byte[] Composed(string path) => (WorldDefinitionFileSource.TryComposeDocumentTree(
        content: Read(path: path),
        documents: Puck.World.Transpiler.WorldCompileSession.Shared,
        path: path,
        reason: out var reason,
        tree: out var tree
    )
        ? Encoding.UTF8.GetBytes(s: tree!.ToJsonString())
        : throw new InvalidDataException(message: reason)
    );
    /// <summary>Returns the document a carrying file holds, compiling a <c>.puck</c> source.</summary>
    /// <param name="path">The full path of the carrying file.</param>
    /// <returns>The document's UTF-8 JSON.</returns>
    public static byte[] Read(string path) => (WorldDocumentName.IsSourceFile(path: path)
        ? Encoding.UTF8.GetBytes(s: WorldCompileSession.Shared.CompileFile(path: path).RequireJson().ToJsonString())
        : File.ReadAllBytes(path: path)
    );
}
