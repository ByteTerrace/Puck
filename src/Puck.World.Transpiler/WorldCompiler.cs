using Puck.Assets;
using Puck.Confinement;
using System.Text.Json.Nodes;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;
using Puck.Transpiler.Ast;
using Puck.World.Transpiler.Embeddings;
using Puck.World.Transpiler.Lowering;
using Puck.World.Transpiler.Assets;

namespace Puck.World.Transpiler;

/// <summary>What a <c>.puck</c> world source's imports are worth to a compile. Every mode but
/// <see cref="Ignore"/> also reads the enums the source's imported documents declare, so the source lowers an enum
/// member it writes as they read it.</summary>
public enum ImportHandling {
    /// <summary>Walk the import graph, reporting a name that resolves to nothing or a cycle, bring every module
    /// library's declarations into the root, and lower it — <c>puck compile</c>'s own default.</summary>
    Validate = 0,
    /// <summary>Lower the document as it stands, without walking its imports. The only mode a source with no path of
    /// its own can use.</summary>
    Ignore = 2,
}
/// <summary>One <c>.puck</c> world source compiled: the tree it parsed to, the document it lowered to, the map from
/// that document's pointers back to the source, everything either stage reported, and the embedding texts the
/// lowering discovered.</summary>
/// <param name="Document">The parsed tree, or <see langword="null"/> when the source did not parse.</param>
/// <param name="Json">The canonical document, or <see langword="null"/> when nothing was lowered.</param>
/// <param name="SourceMap">JSON pointers back to the spans that authored them.</param>
/// <param name="Diagnostics">Every diagnostic the parse, the import walk and the lowering reported.</param>
/// <param name="DiscoveredEmbeddings">Authored texts per embedding space, the input <c>puck embed</c> writes a lock
/// from.</param>
/// <param name="TestWorlds">One generated test world per <c>test</c> block the source wrote, in written order.
/// <see cref="Json"/> carries no trace of them.</param>
public sealed record WorldCompilation(
    DocumentNode? Document,
    JsonObject? Json,
    SourceMap SourceMap,
    DiagnosticBag Diagnostics,
    IReadOnlyDictionary<string, HashSet<string>> DiscoveredEmbeddings,
    IReadOnlyList<WorldTestWorld> TestWorlds
) {
    /// <summary>Gets the source content and every file fact this compile depends on. Text supplied by an editor
    /// records that text's content, so an unsaved buffer cannot stand as the different file on disk.</summary>
    public IReadOnlyList<CompileInput> Inputs { get; init; } = [];
    /// <summary>Gets every named world emitted by a composition, in declaration order. Empty for a single-document source.</summary>
    public IReadOnlyList<WorldOutput> Worlds { get; init; } = [];
    /// <summary>Gets the work units the lowering charged its <see cref="Puck.Transpiler.Lowering.DocumentEvaluationBudget"/>,
    /// of the <see cref="Puck.Transpiler.Lowering.DocumentEvaluationBudget.WorkLimit"/> (PUCK047) it may spend.</summary>
    public long EvaluationWork { get; init; }
    /// <summary>Gets the part of <see cref="EvaluationWork"/> that kept evaluations served from the session charged
    /// (<see cref="Puck.Transpiler.Lowering.DocumentKeptEvaluations"/>): work counted, as a compile from nothing counts
    /// it, but not done.</summary>
    public long KeptWork { get; init; }
    /// <summary>Gets how many kept evaluations the session served this compile.</summary>
    public long KeptServed { get; init; }
    /// <summary>Gets the asset verification context. An explicit refresh is saved by the caller after validation.</summary>
    public AssetCompilationContext? Assets { get; init; }
    /// <summary>Gets the <c>allow</c> lines of the compiled tree and of the libraries it imported, read once from
    /// <see cref="Document"/> after the import walk. Every reporter of this source's findings applies them
    /// (<see cref="SourceAcknowledgements.Acknowledge"/>) before printing; none re-reads the source for them.</summary>
    public SourceAcknowledgements Acknowledgements { get; init; } = SourceAcknowledgements.None;
    /// <summary>Gets whether a document was lowered and nothing refused it.</summary>
    public bool Success => (!Diagnostics.HasErrors && ((Json is not null) || (Worlds.Count > 0)));
    /// <summary>Gets the schema the source declared (<see cref="Document"/>'s), or <see langword="null"/> when it
    /// declared none or did not parse; a compilation served from a held one carries it without its tree.</summary>
    public string? Schema { get => (field ?? Document?.Schema); init; }
    /// <summary>Gets what the compiled tree declares about the documents it emits (<see cref="WorldSourceDeclaration"/>),
    /// the same reading the name index takes from a parse alone; <see langword="null"/> when the source did not
    /// parse.</summary>
    public WorldSourceDeclaration? Declaration { get; init; }
    /// <summary>Gets whether the source emits a document: each world it declares, or else the one document its top
    /// level lowers to. A module library, whose modules, templates and <c>let</c>s only the sources importing it
    /// expand, emits none and carries no document name (<see cref="WorldSourceDeclaration.EmitsDocument"/>).</summary>
    public bool EmitsDocument => (Declaration?.EmitsDocument ?? false);

    /// <summary>Returns the document names a compiled source emits, relative to its directory: each world a
    /// composition declares, under the name it declares; else the source's own file stem, for an ordinary source;
    /// else none, for a module library. These are exactly the names the source carries, the one reading every door
    /// that resolves or ships a name by emission asks: the name index (<see cref="Composition.WorldSourceIndex"/>)
    /// through which the compile session's composition (<see cref="WorldCompileSession"/>), a tree compile and the
    /// official build resolve names, and every writer of a compiled source's documents.</summary>
    /// <param name="sourcePath">The source's path, spelled as the file system spells its file name; its stem is the
    /// file name without its <c>.puck</c> suffix.</param>
    /// <param name="emitsDocument">Whether the source emits a document (<see cref="EmitsDocument"/>).</param>
    /// <param name="declaredWorlds">The names of the worlds the source declares, in declaration order.</param>
    /// <returns>The emitted document names, in declaration order.</returns>
    public static IReadOnlyList<string> EmittedNames(string sourcePath, bool emitsDocument, IEnumerable<string> declaredWorlds) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: sourcePath);
        ArgumentNullException.ThrowIfNull(argument: declaredWorlds);

        if (!emitsDocument) {
            return [];
        }

        IReadOnlyList<string> worlds = [.. declaredWorlds];

        return ((worlds.Count > 0)
            ? worlds
            : [Path.GetFileNameWithoutExtension(path: sourcePath)]
        );
    }
    /// <summary>Returns the document names this compile emits, relative to the source's directory
    /// (<see cref="EmittedNames"/> over <see cref="Declaration"/>).</summary>
    /// <param name="sourcePath">The compiled source's path.</param>
    /// <returns>The emitted document names, in declaration order.</returns>
    public IReadOnlyList<string> DocumentNames(string sourcePath) => EmittedNames(
        declaredWorlds: (Declaration?.Worlds ?? []),
        emitsDocument: EmitsDocument,
        sourcePath: sourcePath
    );
    /// <summary>Returns the lowered document, refusing to hand back partial output after an error.</summary>
    /// <returns>The canonical document.</returns>
    /// <exception cref="InvalidOperationException">The compile reported an error, or lowered nothing.</exception>
    public JsonObject RequireJson() {
        if (!Success || (Json is null)) {
            throw new InvalidOperationException(message: string.Join(
                separator: Environment.NewLine,
                values: Diagnostics.Select(selector: static diagnostic => $"{diagnostic.Code}: {diagnostic.Message}").Append(element: "A single world document is required; select an emitted world from Worlds.")
            ));
        }

        return Json!;
    }
}
/// <summary>The order <c>puck.world.definition.v1</c> compilation runs its stages in: source text in, canonical
/// document out. Only <see cref="WorldCompileSession"/> calls it, so every host compiles through a session and no
/// caller can hold a stage the others do not — a parse without its import walk, a lowering without the embedding lock
/// beside the source, a compile whose diagnostics go nowhere, an import walk that reads around the session's
/// parses.</summary>
/// <remarks>The stages themselves stay where they live: <see cref="PuckParser"/>, <see cref="ModuleResolver"/>,
/// <see cref="EmbeddingLock"/> and <see cref="WorldDocumentEmitter"/>, whose lowering is reachable only from inside
/// this assembly. This type owns the order they run in and the defaults they run under.</remarks>
internal static class WorldCompiler {
    /// <summary>Compiles <paramref name="source"/> to its canonical world document.</summary>
    /// <param name="session">The session whose parses the import walk reads and through which an import is
    /// composed.</param>
    /// <param name="source">The <c>.puck</c> source text.</param>
    /// <param name="sourcePath">The file the text came from, when it came from one. It roots relative asset paths,
    /// the import walk, and the <c>.embeddings.json</c> lock beside it.</param>
    /// <param name="basePath">The directory relative assets resolve against; defaults to
    /// <paramref name="sourcePath"/>'s own directory.</param>
    /// <param name="imports">What the import graph is worth to this compile.</param>
    /// <param name="embeddings">An embedding lock to resolve authored vector text against; defaults to the one
    /// beside <paramref name="sourcePath"/>.</param>
    /// <param name="defaultSchema">The schema to assume when the source declares none.</param>
    /// <param name="diagnostics">The bag every stage reports into; a fresh one when omitted.</param>
    /// <param name="sourceMap">The map the lowering registers pointers in; a fresh one when omitted.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <param name="vocabulary">The described vocabulary every stage parses and lowers against; the shipped
    /// <see cref="WorldDocumentVocabulary.Instance"/> when omitted.</param>
    /// <param name="allowMultiple">Whether this consumer accepts every emitted world through <see cref="WorldCompilation.Worlds"/>.</param>
    /// <param name="includeTests">Whether to lower test blocks into generated worlds.</param>
    /// <param name="updateAssets">Prepares refreshed asset pins without writing them. The caller saves the lock only after validation succeeds.</param>
    /// <returns>The compilation.</returns>
    public static WorldCompilation Compile(
        WorldCompileSession session,
        string source,
        string? sourcePath = null,
        string? basePath = null,
        ImportHandling imports = ImportHandling.Validate,
        EmbeddingLock? embeddings = null,
        string? defaultSchema = null,
        DiagnosticBag? diagnostics = null,
        SourceMap? sourceMap = null,
        CancellationToken cancellationToken = default,
        WorldDocumentVocabulary? vocabulary = null,
        bool allowMultiple = false,
        bool updateAssets = false,
        bool includeTests = true
    ) {
        ArgumentNullException.ThrowIfNull(argument: session);
        ArgumentNullException.ThrowIfNull(argument: source);

        diagnostics ??= new DiagnosticBag();
        sourceMap ??= new SourceMap();
        vocabulary ??= WorldDocumentVocabulary.Instance;
        using var publishing = WorldCompileSession.BeginKeptCompile();
        return DocumentEvaluationBudget.RunLowering(lower: CompileOnStack);

        WorldCompilation CompileOnStack() {
            WorldBootWork.Count(kind: WorldBootWork.Compiles);
            using var compilationWork = WorldBootWork.AttributeCompilation();

            var reads = new CompileInputLog();
            // The source itself and every library parsed instead of found in the session's parses.
            var parses = 1L;
            using var pass = CompileInputs.Pass();
            using var recording = CompileInputs.Record(log: reads);
            var inputPath = ((sourcePath is null) ? null : Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: sourcePath)));

            if (inputPath is not null) {
                CompileInputs.Note(path: inputPath, content: System.Text.Encoding.UTF8.GetBytes(s: source));
            }

            try {
                var result = CompileRecorded(
                    allowMultiple: allowMultiple,
                    basePath: basePath,
                    parses: ref parses,
                    session: session,
                    cancellationToken: cancellationToken,
                    defaultSchema: defaultSchema,
                    diagnostics: diagnostics,
                    embeddings: embeddings,
                    imports: imports,
                    includeTests: includeTests,
                    source: source,
                    sourceMap: sourceMap,
                    sourcePath: sourcePath,
                    updateAssets: updateAssets,
                    vocabulary: vocabulary
                );

                return result with { Inputs = reads.Inputs };
            } finally {
                WorldBootWork.Current.Add(amount: parses, kind: WorldBootWork.PuckParses);
            }
        }
    }

    private static WorldCompilation CompileRecorded(WorldCompileSession session, string source, string? sourcePath, string? basePath, ImportHandling imports, EmbeddingLock? embeddings, string? defaultSchema, DiagnosticBag diagnostics, SourceMap sourceMap,
        CancellationToken cancellationToken, WorldDocumentVocabulary vocabulary, bool allowMultiple, bool updateAssets, ref long parses, bool includeTests) {
        var parseResult = PuckParser.ParseDocumentWithDiagnostics(
            defaultSchema: defaultSchema,
            diagnostics: diagnostics,
            source: source,
            vocabulary: vocabulary
        );
        var document = parseResult.Value;

        if (document is null) {
            return new WorldCompilation(
                Diagnostics: diagnostics,
                DiscoveredEmbeddings: EmptyEmbeddings,
                Document: null,
                Json: null,
                SourceMap: sourceMap,
                TestWorlds: []
            );
        }

        // An import is a path, so a source with no path of its own has no graph to walk whatever the caller asked
        // for. Saying so here keeps every caller from repeating the same null check.
        var effectiveImports = ((sourcePath is null)
            ? ImportHandling.Ignore
            : imports
        );

        var declaration = WorldSourceDeclaration.Of(document: document);
        var walkedImports = false;
        // One budget for the whole compile: the import walk charges it first and the lowering goes on charging it. A
        // profiled compile is served no kept evaluation, so every expansion's work is charged where it is spent.
        using var kept = session.OpenKept(vocabulary: vocabulary);
        var profile = DocumentEvaluationProfile.Active;
        var budget = new DocumentEvaluationBudget {
            CancellationToken = cancellationToken,
            Kept = ((profile is null) ? session.Kept : null),
            KeptPersistence = ((profile is null) ? kept : null),
            Profile = profile,
        };

        if (effectiveImports == ImportHandling.Validate) {
            var withModules = ModuleResolver.ImportModules(
                budget: budget,
                diagnostics: diagnostics,
                parsed: out var parsed,
                rootDoc: document,
                rootPath: sourcePath!,
                sources: session.Sources,
                vocabulary: vocabulary
            );

            parses += parsed;

            if (withModules is not null) {
                document = withModules;
                walkedImports = true;
            }
        }

        var (inheritedEnums, inheritedState) = ((effectiveImports == ImportHandling.Ignore)
            ? (Enums: [], State: null)
            : InheritedState(
                imports: (walkedImports
                    ? [.. document.Statements.OfType<ImportNode>().Where(predicate: static import => !import.NamesFile)]
                    : []),
                session: session,
                sourcePath: sourcePath
            ));

        using var rootOrigin = sourceMap.PushOrigin(sourcePath: sourcePath);
        var worlds = new List<WorldOutput>();
        var assets = ((sourcePath is null) ? null : new AssetCompilationContext(rootSourcePath: sourcePath, updateLock: updateAssets));
        var documentDirectory = (basePath ?? ((sourcePath is null)
            ? null
            : Path.GetDirectoryName(path: sourcePath)));
        var loweringResult = WorldDocumentEmitter.LowerWithDiagnostics(
            budget: budget,
            declaration: declaration,
            includeTests: includeTests,
            basePath: documentDirectory,
            cancellationToken: cancellationToken,
            diagnostics: diagnostics,
            discoveredEmbeddings: out var discovered,
            document: document,
            embeddings: (embeddings ?? ((sourcePath is null)
                ? null
                : EmbeddingLock.TryLoad(rootSourcePath: sourcePath))),
            sourceMap: sourceMap,
            testStem: TestStem(sourcePath: sourcePath),
            testWorlds: out var testWorlds,
            vocabulary: vocabulary,
            worldOutputs: worlds,
            assets: assets,
            inheritedEnums: inheritedEnums,
            inheritedState: inheritedState
        );

        WorldBootWork.Current.Add(amount: budget.KeptServed, kind: WorldBootWork.KeptServed);
        WorldBootWork.Current.Add(amount: budget.KeptRecorded, kind: WorldBootWork.KeptRecorded);
        WorldBootWork.Current.Add(amount: budget.KeptMissed, kind: WorldBootWork.KeptMissed);
        WorldBootWork.Current.Add(amount: budget.KeptWork, kind: WorldBootWork.KeptWork);
        if (!allowMultiple && (worlds.Count > 1)) {
            diagnostics.ReportError(code: PuckDiagnosticCodes.InvalidValue, message: "This source emits several worlds. Compile them to individual documents before selecting one for this consumer.", span: document.Span);
        }
        assets?.Validate(diagnostics: diagnostics);

        // Every document the source emits takes its shade programs here, each keeping the rows its uses name.
        var programs = WorldShadeLowering.ProgramsOf(budget: budget);

        if (worlds.Count == 0) {
            WorldDocumentMembers.Canonicalize(document: loweringResult.Value, sourceMap: sourceMap, diagnostics: diagnostics, basePath: documentDirectory, programs: programs);
        } else {
            foreach (var world in worlds) {
                WorldDocumentMembers.Canonicalize(document: world.Json, sourceMap: world.SourceMap, diagnostics: diagnostics, basePath: documentDirectory, programs: programs);
            }
        }
        // A generated test world composes the documents above; it and every sibling it boots beside take their canonical
        // form, and their refusals were already reported against them.
        foreach (var test in testWorlds.Concat(second: worlds.SelectMany(selector: static world => world.TestWorlds)).Distinct()) {
            WorldDocumentMembers.Canonicalize(document: test.Json, sourceMap: sourceMap, diagnostics: null, basePath: documentDirectory, programs: programs);
            foreach (var sibling in test.Siblings) {
                WorldDocumentMembers.Canonicalize(document: sibling.Json, sourceMap: sourceMap, diagnostics: null, basePath: documentDirectory, programs: programs);
            }

            if ((sourcePath is not null) && (test.Foreign.Count > 0)) {
                RefuseUnreachedExpectations(diagnostics: diagnostics, session: session, sourcePath: sourcePath, test: test);
            }
        }

        if (!diagnostics.HasErrors) { kept?.Complete(); }
        return new WorldCompilation(
            Diagnostics: diagnostics,
            DiscoveredEmbeddings: discovered,
            Document: document,
            Json: ((worlds.Count == 0) ? loweringResult.Value : ((worlds.Count == 1) ? worlds[0].Json : null)),
            SourceMap: ((worlds.Count == 1) ? worlds[0].SourceMap : sourceMap),
            TestWorlds: testWorlds
        ) { Declaration = declaration, Acknowledgements = SourceAcknowledgements.Of(document: document, sourcePath: sourcePath), Assets = assets, EvaluationWork = loweringResult.EvaluationWork, KeptServed = budget.KeptServed, KeptWork = budget.KeptWork, Worlds = worlds };
    }

    // A test's expectation about a sibling document is judged in the document a crossing starts, so one naming a
    // document no reference of the test's world reaches has nothing to carry it. The reach is the walk `puck test`
    // stages the documents by (WorldCompileSession.ReachDocuments), so every door that compiles refuses what it would.
    private static void RefuseUnreachedExpectations(WorldCompileSession session, WorldTestWorld test, string sourcePath, DiagnosticBag diagnostics) {
        var directory = (Path.GetDirectoryName(path: Path.GetFullPath(path: sourcePath)) ?? ".");
        var ownId = (((test.Json["documentId"]?.GetValue<string>() is { } documentId) && WorldDocumentName.TryValidate(name: documentId, reason: out _)) ? documentId : test.Name);
        var roots = new List<(JsonObject World, string Path)>();

        foreach (var (name, world) in ((IEnumerable<(string, JsonObject)>)[(ownId, test.Json), .. test.Siblings.Select(selector: static sibling => (sibling.Name, sibling.Json))])) {
            var path = Path.Combine(path1: directory, path2: WorldDocumentName.DocumentFile(name: name));
            var composed = ((world["imports"] is not null) &&
                session.TryCompose(composed: out var layered, reason: out _, rootBytes: System.Text.Encoding.UTF8.GetBytes(s: world.ToJsonString()), rootResolvedPath: path) && (layered is not null))
                ? layered
                : world;

            roots.Add(item: (composed, path));
        }
        var unreached = new HashSet<string>(collection: test.Foreign.Select(selector: static expectation => expectation.Document), comparer: StringComparer.Ordinal);

        foreach (var (name, _, _, _) in session.ReachDocuments(roots: roots)) {
            if (unreached.Remove(item: name) && (unreached.Count == 0)) {
                return;
            }
        }
        foreach (var expectation in test.Foreign.Where(predicate: expectation => unreached.Contains(item: expectation.Document))) {
            diagnostics.ReportError(
                code: PuckDiagnosticCodes.TestStepInadmissible,
                message: $"test '{test.Test}' expects verdicts from the document '{expectation.Document}', which no reference of the world reaches from {directory}, so there is no document to carry them",
                span: expectation.Span
            );
        }
    }

    /// <summary>Reads <paramref name="path"/> and compiles it.</summary>
    /// <param name="session">The session the compile runs through (<see cref="Compile"/>).</param>
    /// <param name="path">The <c>.puck</c> source file.</param>
    /// <param name="imports">What the import graph is worth to this compile.</param>
    /// <param name="embeddings">An embedding lock to resolve authored vector text against; defaults to the one
    /// beside <paramref name="path"/>.</param>
    /// <param name="diagnostics">The bag every stage reports into; a fresh one when omitted.</param>
    /// <param name="sourceMap">The map the lowering registers pointers in; a fresh one when omitted.</param>
    /// <param name="cancellationToken">Cancels evaluation and expansion.</param>
    /// <param name="allowMultiple">Whether the caller accepts every emitted world through <see cref="WorldCompilation.Worlds"/>.</param>
    /// <param name="includeTests">Whether to lower test blocks into generated worlds.</param>
    /// <param name="updateAssets">Prepares refreshed asset pins for an explicit save after validation.</param>
    /// <returns>The compilation.</returns>
    /// <exception cref="IOException">The file could not be read.</exception>
    public static WorldCompilation CompileFile(
        WorldCompileSession session,
        string path,
        ImportHandling imports = ImportHandling.Validate,
        EmbeddingLock? embeddings = null,
        DiagnosticBag? diagnostics = null,
        SourceMap? sourceMap = null,
        CancellationToken cancellationToken = default,
        bool allowMultiple = false,
        bool updateAssets = false,
        bool includeTests = true
    ) {
        ArgumentNullException.ThrowIfNull(argument: path);

        var fullPath = Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: path));
        var reads = new CompileInputLog();
        using var recording = CompileInputs.Record(log: reads);
        var result = Compile(
            session: session,
            includeTests: includeTests,
            allowMultiple: allowMultiple,
            updateAssets: updateAssets,
            cancellationToken: cancellationToken,
            diagnostics: diagnostics,
            embeddings: embeddings,
            imports: imports,
            source: CompileInputs.ReadAllText(path: fullPath),
            sourceMap: sourceMap,
            sourcePath: path
        );
        // The file reader records its original bytes before decoding, including an encoding's byte-order mark.
        return result with { Inputs = reads.Inputs };
    }

    // The state rows and enums a source's document imports declare, read through the composer. Module arguments and
    // test programs see the same inherited state as the composed world. An import that does not resolve or compose
    // leaves the source to lower alone: the source's own composition reports why (PUCK035). A cycle stops at the
    // source already being read, whose composition refuses the cycle by name.
    private static (IReadOnlyList<WorldDocumentEmitter.EnumDefinition> Enums, JsonObject? State) InheritedState(
        IReadOnlyList<ImportNode> imports,
        string? sourcePath,
        WorldCompileSession session
    ) {
        if ((imports.Count == 0) || (sourcePath is null)) {
            return ([], null);
        }

        var referrer = Puck.Abstractions.PuckPaths.Normalize(path: Path.GetFullPath(path: sourcePath));
        var reading = (ReadingComposition.Value ?? []);

        if (reading.Contains(item: referrer) || (reading.Count >= WorldDocumentBasis.MaxChainDepth)) {
            return ([], null);
        }

        var previous = ReadingComposition.Value;

        ReadingComposition.Value = reading.Add(item: referrer);

        try {
            var inherited = new JsonObject { ["state"] = null };
            var enums = new Dictionary<string, WorldDocumentEmitter.EnumDefinition>(StringComparer.Ordinal);

            foreach (var import in imports.OrderByDescending(static import => import.Defaults)) {
                JsonObject? importedState;

                if (string.IsNullOrEmpty(value: import.Alias)) {
                    importedState = TryReadComposedState(name: import.Path, referrer: referrer, session: session);
                } else {
                    // An alias renames across the whole module, so the namespace is applied to the whole document.
                    if ((TryReadComposed(name: import.Path, referrer: referrer, session: session) is not { } composed) ||
                        (JsonNode.Parse(utf8Json: composed) is not JsonObject importedDoc) ||
                        !WorldModuleNamespace.TryApply(alias: import.Alias, module: importedDoc, reason: out _)) {
                        continue;
                    }
                    importedState = (importedDoc["state"]?.DeepClone() as JsonObject);
                }
                if (importedState is null) {
                    continue;
                }

                ReadEnums(importedState, import);
                if (inherited["state"] is null) {
                    inherited["state"] = importedState;
                } else {
                    if (WorldDocumentBasis.TryMerge(
                        basis: inherited,
                        composed: out var merged,
                        overlay: new JsonObject { ["state"] = importedState },
                        reason: out _
                    )) {
                        inherited = merged!;
                    }
                }
            }

            return ([.. enums.Values], inherited["state"] as JsonObject);

            void ReadEnums(JsonObject? state, ImportNode? import) {
                if (state?["enums"] is not JsonArray rows) { return; }
                foreach (var entry in rows.OfType<JsonObject>()) {
                    if (entry["name"] is JsonValue value && value.TryGetValue<string>(out var name) &&
                        name is not null && entry["members"] is JsonArray members) {
                        enums[name] = new WorldDocumentEmitter.EnumDefinition(
                            Name: name,
                            Members: [.. members.Select(static member => member?.ToString() ?? string.Empty)],
                            Inherited: true,
                            Import: (import is null ? null : new WorldDocumentEmitter.EnumImport(import.Path, import.Alias, import.Span))
                        );
                    }
                }
            }
        } catch (System.Text.Json.JsonException) {
            return ([], null);
        } finally {
            ReadingComposition.Value = previous;
        }

    }
    // The composed bytes of the document an import names, through the one composer; a held composition's image is
    // shared and never written, and is sliced once (WorldDefinitionFileSource.MemberTree), so a language-server edit
    // to a source over a large import parses only that import's state, never its whole image.
    private static byte[]? TryReadComposed(string name, string referrer, WorldCompileSession session) => (
        (
            session.TryRead(
                content: out var content,
                name: name,
                reason: out _,
                referrerName: referrer,
                resolvedName: out var resolved
            ) &&
            (content is not null) &&
            session.TryComposeBytes(
                catalog: session.Composition.Catalog,
                catalogFingerprint: session.Composition.Fingerprint,
                contentPin: out _,
                document: content,
                json: out var composed,
                path: resolved,
                reason: out _
            )
        )
            ? composed
            : null
    );
    private static JsonObject? TryReadComposedState(string name, string referrer, WorldCompileSession session) => (
        (TryReadComposed(name: name, referrer: referrer, session: session) is { } composed)
            ? (WorldDefinitionFileSource.MemberTree(json: composed, name: WorldDefinitionMembers.StateMemberName) as JsonObject)
            : null
    );

    private static readonly AsyncLocal<System.Collections.Immutable.ImmutableHashSet<string>?> ReadingComposition = new();

    internal static bool ReadingInheritedState => ReadingComposition.Value is not null;

    // A source's stem with every compound extension dropped, so `chinese-checkers.puck` and
    // `paddleball.world.puck` both name their generated test worlds `<stem>~<slug>.world.json`.
    private static string TestStem(string? sourcePath) {
        if (sourcePath is null) {
            return "world";
        }

        return PortablePath.StemOf(name: Path.GetFileName(path: sourcePath));
    }

    private static readonly IReadOnlyDictionary<string, HashSet<string>> EmptyEmbeddings =
        new Dictionary<string, HashSet<string>>(comparer: StringComparer.Ordinal);
}
