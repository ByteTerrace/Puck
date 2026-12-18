using System.Text;
using System.Text.Json.Nodes;
using Puck.World.Transpiler.Composition;
using Puck.World.Transpiler.Lowering;
using Puck.Transpiler.Diagnostics;
using Puck.Abstractions.Machines;
using Puck.World.Authoring;

namespace Puck.World.Transpiler.Validation;

/// <summary>Validates lowered world definitions against engine semantic rules and maps errors to source spans.</summary>
public static class WorldSemanticValidator {
    /// <summary>Compiles the rules each generated test world adds to its world (its expectations and the state rows they
    /// write) over the composed root, as installing that test world does, and reports a rule the compiler refuses as
    /// PUCK030 naming the test. A test world is its world's own document plus what its <c>test</c> block asked for,
    /// so the rules and rows it carries beyond the root's are exactly what the root's own validation never compiled
    /// (an expectation reading a cell an aliased row does not declare). The root is composed once; each test costs one
    /// read of the composed document and the compilation of the rules it adds. The root's own rules compile against a
    /// test world's catalog as they did against the root's unless a row the test adds refines one the composed root
    /// already declares, so only such a test compiles the whole document again.</summary>
    /// <param name="loweredRoot">The root's lowered document, which names the rules and rows the root itself carries.</param>
    /// <param name="composedRoot">The root composed with its basis and imports, as
    /// <see cref="ValidateComposedWorld"/> returned it.</param>
    /// <param name="tests">The root's generated test worlds.</param>
    /// <param name="diagnostics">The bag the refusals are reported into.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public static void ValidateTestRules(JsonObject loweredRoot, JsonObject composedRoot, IReadOnlyList<WorldTestWorld> tests, DiagnosticBag diagnostics) {
        ArgumentNullException.ThrowIfNull(loweredRoot);
        ArgumentNullException.ThrowIfNull(composedRoot);
        ArgumentNullException.ThrowIfNull(tests);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var rootRows = Names(array: ((loweredRoot["state"] as JsonObject)?["world"] as JsonArray));
        var rootRules = Names(array: (loweredRoot["rules"] as JsonArray));
        var composedRows = Names(array: ((composedRoot["state"] as JsonObject)?["world"] as JsonArray));

        foreach (var test in tests) {
            var rules = Added(array: (test.Json["rules"] as JsonArray), known: rootRules);

            if (rules.Count == 0) {
                continue;
            }

            // A row the test writes that the root's own body does not declare is either new or a refinement of a row
            // the root inherits through its basis or imports (a given line on an imported row), so the rows compose
            // over the composed root by the one overlay rule a document's body composes by, refining by name.
            var testRows = Added(array: ((test.Json["state"] as JsonObject)?["world"] as JsonArray), known: rootRows);
            var overlay = ((testRows.Count == 0)
                ? []
                : new JsonObject { ["state"] = new JsonObject { ["world"] = new JsonArray(items: [.. testRows.Select(selector: static row => row.DeepClone())]) } });

            if (!WorldDocumentBasis.TryMerge(basis: composedRoot, composed: out var candidate, overlay: overlay, reason: out var mergeReason) || (candidate is null)) {
                diagnostics.ReportError(code: PuckDiagnosticCodes.SemanticValidation, message: $"test '{test.Test}' does not compose over its world: {mergeReason}", span: SourceSpan.None);
                continue;
            }
            if (candidate["rules"] is not JsonArray candidateRules) {
                candidateRules = [];
                candidate["rules"] = candidateRules;
            }
            foreach (var rule in rules) {
                candidateRules.Add(item: rule.DeepClone());
            }

            if (!WorldDefinitionFileSource.TryReadDocument(definition: out var definition, json: candidate.ToJsonString(), reason: out var reason, refusal: out _, sourceName: test.Name) || (definition is null)) {
                diagnostics.ReportError(code: PuckDiagnosticCodes.SemanticValidation, message: $"test '{test.Test}' does not read as a world: {reason}", span: SourceSpan.None);
                continue;
            }

            try {
                if (testRows.Any(predicate: row => composedRows.Contains(item: (row["name"]?.GetValue<string>() ?? string.Empty)))) {
                    _ = WorldRuleCompilation.Compile(definition: definition);
                } else {
                    var added = Names(array: [.. rules.Select(selector: static rule => rule.DeepClone())]);
                    var context = WorldFactsCompiler.Context(definition: definition);

                    foreach (var rule in (definition.Rules ?? [])) {
                        if ((rule is not null) && added.Contains(item: rule.Name.Value)) {
                            _ = WorldFactsCompiler.Compile(context: context, rule: rule);
                        }
                    }
                }
            } catch (Puck.State.RuleException exception) {
                diagnostics.ReportError(code: PuckDiagnosticCodes.SemanticValidation, message: $"test '{test.Test}': {exception.Message}", span: SourceSpan.None);
            }
        }

        static HashSet<string> Names(JsonArray? array) => [.. (array ?? []).Select(selector: static node => (node?["name"]?.GetValue<string>() ?? string.Empty))];
        static List<JsonNode> Added(JsonArray? array, HashSet<string> known) => [.. (array ?? []).OfType<JsonNode>().Where(predicate: node => !known.Contains(item: (node["name"]?.GetValue<string>() ?? string.Empty)))];
    }
    /// <summary>Refuses, of a validated root, what a running World would refuse once it starts: each <c>test</c> block's
    /// expectations compiled over the composed world (<see cref="ValidateTestRules"/>), and every document its references
    /// reach admitted as the World admits it (<see cref="ValidateReachedDocuments"/>). The one definition of what a
    /// whole-source check adds to a root's own validation, which <c>puck compile</c> and <c>puck lint</c>
    /// both run.</summary>
    /// <param name="loweredRoot">The root's lowered document.</param>
    /// <param name="composedRoot">The root composed with its basis and imports, as <see cref="ValidateComposedWorld"/>
    /// returned it.</param>
    /// <param name="tests">The root's generated test worlds.</param>
    /// <param name="known">The document names the root's source emits, which stand beside it.</param>
    /// <param name="sourcePath">The root's source path, beside which its references resolve.</param>
    /// <param name="sourceMap">The root's source map.</param>
    /// <param name="diagnostics">The bag the refusals are reported into.</param>
    /// <param name="machines">The deployment's machine vocabulary.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under <paramref name="machines"/>.</param>
    /// <param name="held">The full paths of documents held out of every validation but their own.</param>
    /// <param name="heldBy">What holds the <paramref name="held"/> documents.</param>
    public static void ValidateRuntimeReach(JsonObject loweredRoot, JsonObject composedRoot, IReadOnlyList<WorldTestWorld> tests, IEnumerable<string> known, string sourcePath, SourceMap? sourceMap, DiagnosticBag diagnostics, IMachineValidationCatalog? machines = null, string catalogFingerprint = "", IReadOnlyCollection<string>? held = null, string heldBy = "") {
        ValidateTestRules(composedRoot: composedRoot, diagnostics: diagnostics, loweredRoot: loweredRoot, tests: tests);
        ValidateReachedDocuments(catalogFingerprint: catalogFingerprint, composedRoot: composedRoot, diagnostics: diagnostics, held: held, heldBy: heldBy, known: known,
            machines: machines, sourceMap: sourceMap, sourcePath: sourcePath);
    }
    /// <summary>Admits every document the references of <paramref name="composedRoot"/> reach, each once, through the
    /// door the World admits it through when a portal, a screen, a sky layer, an adjacency or a followed row first
    /// resolves it (<see cref="WorldDefinitionLoader.TryLoadFileForAdmission"/>, its adjacency neighbours proved beside
    /// it), and reports each refusal as PUCK030 at the root's <c>references</c>. A reached document's own references are
    /// followed in turn, since a world the root starts observes and starts the documents it names. A document
    /// <paramref name="known"/> names, the root's own included, is not admitted again.</summary>
    /// <param name="composedRoot">The root composed with its basis and imports, as
    /// <see cref="ValidateComposedWorld"/> returned it.</param>
    /// <param name="sourcePath">The root's source path, beside which its references resolve.</param>
    /// <param name="known">The document names the root's source emits, which stand beside it.</param>
    /// <param name="sourceMap">The root's source map, which places a refusal on its <c>references</c>.</param>
    /// <param name="diagnostics">The bag the refusals are reported into.</param>
    /// <param name="machines">The deployment's machine vocabulary.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under <paramref name="machines"/>.</param>
    /// <param name="held">The full paths of documents held out of every validation but their own: a reference that
    /// reaches one is refused as PUCK030, naming the document that holds the reference, its key and the chain of
    /// documents from the root, and the walk does not follow the held document's own references. A held document that
    /// is itself the root, or one <paramref name="known"/> names, is not refused. <see langword="null"/> holds none.</param>
    /// <param name="heldBy">What holds the <paramref name="held"/> documents, named in each refusal.</param>
    /// <exception cref="ArgumentNullException"><paramref name="composedRoot"/>, <paramref name="known"/> or
    /// <paramref name="diagnostics"/> is <see langword="null"/>.</exception>
    public static void ValidateReachedDocuments(JsonObject composedRoot, string sourcePath, IEnumerable<string> known, SourceMap? sourceMap, DiagnosticBag diagnostics, IMachineValidationCatalog? machines = null, string catalogFingerprint = "", IReadOnlyCollection<string>? held = null, string heldBy = "") {
        ArgumentNullException.ThrowIfNull(composedRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(diagnostics);

        var span = (((sourceMap is not null) && sourceMap.TryGetSpan(jsonPointer: "/references", span: out var references)) ? references : SourceSpan.None);
        var rootPath = Path.GetFullPath(path: sourcePath);
        var rootDirectory = (Path.GetDirectoryName(path: rootPath) ?? rootPath);
        // Every set is keyed by the document a path carries, so a reference's document file and the root's source name
        // one document.
        var admitted = new HashSet<string>(comparer: Puck.Abstractions.PuckPaths.Comparer) { Document(path: rootPath) };
        var holds = new HashSet<string>(collection: (held ?? []).Select(selector: Document), comparer: Puck.Abstractions.PuckPaths.Comparer);
        // The document each admitted one was first reached from, so a refusal names the chain that reaches it.
        var reachedFrom = new Dictionary<string, string>(comparer: Puck.Abstractions.PuckPaths.Comparer);
        var refused = new HashSet<(string Referrer, string Held)>();
        var pending = new Queue<(string Referrer, string? DocumentId, IEnumerable<string> Keys)>();

        foreach (var name in known) {
            _ = admitted.Add(item: Document(path: WorldReference.DocumentPath(neighbourKey: name, sourceDocumentId: null, sourcePath: rootPath)));
        }
        pending.Enqueue(item: (rootPath, composedRoot["documentId"]?.GetValue<string>(), ((composedRoot["references"] as JsonArray) ?? [])
            .Select(selector: static row => (row?["document"] as JsonValue)?.GetValue<string>()).OfType<string>().ToArray()));

        while (pending.TryDequeue(result: out var next)) {
            foreach (var key in next.Keys) {
                var path = WorldReference.DocumentPath(neighbourKey: key, sourceDocumentId: next.DocumentId, sourcePath: next.Referrer);
                var document = Document(path: path);

                if (holds.Contains(item: document) && !admitted.Contains(item: document)) {
                    if (refused.Add(item: (Document(path: next.Referrer), document))) {
                        diagnostics.ReportError(code: PuckDiagnosticCodes.SemanticValidation, message: $"the world reaches '{Shown(path: path)}', which {heldBy} holds out of validation, through {Shown(path: next.Referrer)}'s reference '{key}' ({Chain(referrer: next.Referrer)} -> {Shown(path: path)})", span: span);
                    }
                    continue;
                }

                // A document that does not exist is a destination an author may name on purpose: a portal that cannot
                // reach it falls back to its mirror. One that exists and refuses is the drift this walk exists to find.
                if (!admitted.Add(item: document) || !WorldDefinitionFileSource.DocumentFileExists(path: path)) {
                    continue;
                }
                reachedFrom[document] = next.Referrer;

                var neighbours = new WorldFileNeighbourResolver(baseDirectory: () => WorldDocumentPaths.DirectoryOf(documentPath: path), catalog: machines, catalogFingerprint: catalogFingerprint);

                if (!WorldDefinitionLoader.TryLoadFileForAdmission(admission: out var admission, catalog: machines, catalogFingerprint: catalogFingerprint, contentHash: out _,
                    keys: WorldDrawSampler.Preview, neighbours: neighbours, path: path, reason: out var reason) || (admission is null)) {
                    diagnostics.ReportError(code: PuckDiagnosticCodes.SemanticValidation, message: $"the world reaches document '{key}' through its references, and its admission refuses it: {reason}", span: span);
                    continue;
                }
                pending.Enqueue(item: (path, admission.Definition.DocumentId, (admission.Definition.References ?? []).Select(selector: static row => row.Document).OfType<string>().ToArray()));
            }
        }

        // The document a path carries: its full path without the source's or the document file's suffix.
        static string Document(string path) {
            var full = Puck.Abstractions.PuckPaths.Normalize(path: path);

            return ((WorldDocumentName.IsSourceFile(path: full) || WorldDocumentName.IsDocumentFile(path: full)) ? WorldDocumentName.OfCarrierFile(path: full) : full);
        }
        // A document as a refusal names it: its source where one exists, else the file the path names, from the root's
        // directory.
        string Shown(string path) {
            var source = WorldDocumentName.SourceFile(name: Document(path: path));

            return Puck.Abstractions.PuckPaths.Relative(path: (File.Exists(path: source) ? source : path), relativeTo: rootDirectory);
        }
        string Chain(string referrer) {
            var links = new List<string> { Shown(path: referrer) };

            for (var at = referrer; reachedFrom.TryGetValue(key: Document(path: at), value: out var from); at = from) {
                links.Add(item: Shown(path: from));
            }
            links.Reverse();

            return string.Join(separator: " -> ", values: links);
        }
    }
    /// <summary>Returns a value indicating whether <paramref name="loweredJson"/> is a ROOT — a whole world that
    /// stands on its own or on the documents it imports — rather than a MODULE, a fragment some other root imports.</summary>
    /// <remarks>A root declares <see cref="WorldDefinition.SchemaVersion"/>; every other document is a module. Only a
    /// root is worth validating as a world (a module reports as missing every field its importer supplies) and only a
    /// root's unresolvable names are real findings. <c>imports</c> alone does not make a root: a module may itself
    /// import sibling modules.</remarks>
    /// <param name="loweredJson">The lowered document.</param>
    /// <returns><see langword="true"/> when the document is a root.</returns>
    public static bool IsRootDocument(JsonObject loweredJson) {
        ArgumentNullException.ThrowIfNull(loweredJson);

        return string.Equals(
            a: loweredJson["schema"]?.ToString(),
            b: WorldDefinition.SchemaVersion,
            comparisonType: StringComparison.Ordinal
        );
    }
    /// <summary>Composes <paramref name="loweredJson"/>'s <c>basis</c>/<c>imports</c> graph, rooted beside
    /// <paramref name="sourcePath"/>, through <see cref="WorldCompileSession"/> — the same composition the game
    /// boot path runs — and validates the composed document when <paramref name="loweredJson"/> is a root
    /// (<see cref="IsRootDocument"/>; validating a module as a world reports as missing every field the root that
    /// imports it supplies). A document naming neither composes to itself. This is the one compose-and-validate path:
    /// a consumer that also needs the composed document (the reference lint) reads it from the result instead of
    /// composing again. A finding against a row only a basis or an import document authors is placed on that
    /// document's line, and dropped when an <c>allow</c> line there acknowledges it (<see cref="WorldFindingLocator"/>);
    /// one the source or a library it imports acknowledges is dropped by
    /// <see cref="WorldCompilation.Acknowledgements"/>, which the caller runs over every finding it reports.</summary>
    /// <param name="loweredJson">The lowered JsonObject, not yet composed with its basis or imports.</param>
    /// <param name="sourceMap">The SourceMap linking JSON pointer paths to source AST spans.</param>
    /// <param name="diagnostics">The DiagnosticBag to report composition and semantic errors into.</param>
    /// <param name="sourcePath">The <c>.puck</c> source file's own resolved path — basis and import references
    /// resolve relative to its directory.</param>
    /// <param name="machines">The deployment's machine vocabulary, supplied without loading code from the document.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under <paramref name="machines"/>.</param>
    /// <param name="sourceCompilation">The already compiled root and its input facts, when available.</param>
    /// <returns>The composed document, validated when it is a root, with its bytes and its parsed definition for the
    /// consumers that read them (a compiled world); <see langword="null"/> when the composition was refused (reported as
    /// PUCK035). Whether the validation passed is in <paramref name="diagnostics"/>.</returns>
    public static WorldComposedRoot? ValidateComposedWorld(JsonObject loweredJson, SourceMap? sourceMap, DiagnosticBag diagnostics, string sourcePath, IMachineValidationCatalog? machines = null, string catalogFingerprint = "", WorldCompiledSource? sourceCompilation = null) {
        // The composition keeps no origins: tracking where every value was written costs a large share of a compose
        // and is read only to place a finding no layer of the source authors. Such a finding is first read against the
        // documents the composition read (WorldFindingLocator's sole writer), and composes again with origins, once,
        // only when that cannot answer or the finding is reported.
        if (!TryComposeWorld(
            catalogFingerprint: catalogFingerprint,
            chain: out var chain,
            composed: out var composed,
            composedJson: out var composedJson,
            diagnostics: diagnostics,
            loweredJson: loweredJson,
            machines: machines,
            origins: null,
            sourceCompilation: sourceCompilation,
            sourceMap: sourceMap,
            sourcePath: sourcePath
        )) {
            return null;
        }

        WorldDefinition? authored = null;

        if (IsRootDocument(loweredJson: loweredJson)) {
            _ = ValidatePlaced(
                authored: out authored,
                catalogFingerprint: catalogFingerprint,
                composedJson: composedJson,
                diagnostics: diagnostics,
                documents: ((chain is null) ? null : () => WorldCompileSession.Shared.ComposedReads(chain: chain)),
                loweredJson: composed,
                machines: machines,
                provenance: () => {
                    var origins = new WorldDocumentOrigins();

                    return (TryComposeWorld(
                        catalogFingerprint: catalogFingerprint,
                        chain: out _,
                        composed: out var tracked,
                        composedJson: out _,
                        diagnostics: new DiagnosticBag(),
                        loweredJson: loweredJson,
                        machines: machines,
                        origins: origins,
                        sourceCompilation: sourceCompilation,
                        sourceMap: sourceMap,
                        sourcePath: sourcePath
                    ) ? new WorldFindingProvenance(Composed: tracked, Origins: origins) : null);
                },
                source: loweredJson,
                sourceMap: sourceMap,
                sourcePath: sourcePath
            );
        }

        return new WorldComposedRoot(Authored: authored, Json: composedJson, Tree: composed);
    }
    /// <summary>Composes <paramref name="loweredJson"/>'s <c>basis</c>/<c>imports</c> graph, rooted beside
    /// <paramref name="sourcePath"/>, through <see cref="WorldCompileSession"/>, and reports a refused composition
    /// once, as PUCK035 at the <c>basis</c>. Every consumer of a source's composed document composes it here, so one
    /// diagnosis composes it once and reports its refusal once.</summary>
    /// <param name="loweredJson">The lowered JsonObject, not yet composed with its basis or imports.</param>
    /// <param name="sourceMap">The SourceMap linking JSON pointer paths to source AST spans.</param>
    /// <param name="diagnostics">The DiagnosticBag a refused composition is reported into.</param>
    /// <param name="sourcePath">The <c>.puck</c> source file's own resolved path — basis and import references
    /// resolve relative to its directory.</param>
    /// <param name="composed">The composed document; <paramref name="loweredJson"/> itself when it names neither a
    /// basis nor imports.</param>
    /// <param name="composedJson">The composed document's compact UTF-8 JSON as the composition's held image keeps it,
    /// or <see langword="null"/> when nothing composed or no image keeps them; shared, and never to be written.</param>
    /// <param name="machines">The deployment's machine vocabulary, supplied without loading code from the document.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under <paramref name="machines"/>.</param>
    /// <param name="sourceCompilation">The already compiled root and its input facts, when available.</param>
    /// <param name="origins">Collects the authored origin of every value the composition retains, so a finding
    /// against a basis's or an import's row can be placed in the source that authored it
    /// (<see cref="ValidateWorld"/>); <see langword="null"/> to keep none.</param>
    /// <param name="chain">Every document the composition read, or <see langword="null"/> when the root names no
    /// imports.</param>
    /// <returns><see langword="true"/> when the graph composed.</returns>
    public static bool TryComposeWorld(JsonObject loweredJson, SourceMap? sourceMap, DiagnosticBag diagnostics, string sourcePath, out JsonObject composed, out byte[]? composedJson, out IReadOnlyList<WorldComposedLink>? chain,
        IMachineValidationCatalog? machines = null, string catalogFingerprint = "", WorldCompiledSource? sourceCompilation = null, WorldDocumentOrigins? origins = null) {
        ArgumentNullException.ThrowIfNull(loweredJson);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);

        composed = loweredJson;
        chain = null;
        composedJson = null;

        if (loweredJson["imports"] is null) {
            return true;
        }

        var rootBytes = Encoding.UTF8.GetBytes(s: loweredJson.ToJsonString());

        if (!WorldCompileSession.Shared.TryComposeWithChain(
            catalog: machines,
            catalogFingerprint: catalogFingerprint,
            chain: out chain,
            composed: out var composedTree,
            composedJson: out composedJson,
            origins: origins,
            reason: out var composeReason,
            rootBytes: rootBytes,
            sourceCompilation: sourceCompilation,
            rootResolvedPath: sourcePath
        )) {
            var span = CompositionRefusalSpan(
                loweredJson: loweredJson,
                reason: composeReason,
                sourceMap: sourceMap
            );

            diagnostics.ReportError(
                code: PuckDiagnosticCodes.CompositionRefused,
                message: $"Could not compose world: {composeReason}",
                span: span
            );
            return false;
        }

        composed = (composedTree ?? loweredJson);

        return true;
    }

    // Locates a composition refusal on the specific `/imports/<i>` entry named in `reason`, falling back to
    // `/imports/0`, so a composition refusal never lands on line 1.
    private static SourceSpan CompositionRefusalSpan(JsonObject loweredJson, string reason, SourceMap? sourceMap) {
        if (sourceMap is null) {
            return SourceSpan.None;
        }
        if (loweredJson["imports"] is JsonArray imports) {
            for (var index = 0; (index < imports.Count); index++) {
                var target = ((imports[index] as JsonObject)?["document"]?.ToString() ?? imports[index]?.ToString());

                if (
                    !string.IsNullOrEmpty(value: target) &&
                    reason.Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: target) &&
                    sourceMap.TryGetSpan(jsonPointer: $"/imports/{index}", span: out var importSpan)
                ) {
                    return importSpan;
                }
            }
        }
        if (sourceMap.TryGetSpan(jsonPointer: "/imports/0", span: out var firstImportSpan)) {
            return firstImportSpan;
        }

        return SourceSpan.None;
    }

    /// <summary>Validates a lowered world definition JsonObject using Puck.World.Schema's engine validator. The
    /// document is validated exactly as given — a document naming a <c>basis</c> or <c>imports</c> must already be
    /// composed (see <see cref="ValidateComposedWorld"/>), or fields the basis chain would have filled in read as
    /// missing.</summary>
    /// <param name="loweredJson">The lowered JsonObject.</param>
    /// <param name="sourceMap">The SourceMap linking JSON pointer paths to source AST spans.</param>
    /// <param name="diagnostics">The DiagnosticBag to report semantic errors into.</param>
    /// <param name="machines">The deployment's machine vocabulary; unavailable provider checks are reported as errors.</param>
    /// <param name="catalogFingerprint">The stable metadata fingerprint for composition under <paramref name="machines"/>.</param>
    /// <param name="source">The source's own lowered document when <paramref name="loweredJson"/> is its composition,
    /// the document <paramref name="sourceMap"/> indexes; a refusal's path is traced back into it
    /// (<see cref="WorldDocumentBasis.TraceToLayer"/>), so a basis's or an import's rows cannot shift the line a
    /// refusal lands on. <see langword="null"/> when <paramref name="loweredJson"/> is the source's own document.</param>
    /// <param name="sourcePath">The root document's path, when known, so referenced assets resolve beside it.</param>
    /// <returns>True if the world passed semantic validation without errors.</returns>
    /// <remarks>A finding against a row only a basis or an import authors is reported without a location; the
    /// compose-and-validate path (<see cref="ValidateComposedWorld"/>) places it on the line that authored it.</remarks>
    public static bool ValidateWorld(JsonObject loweredJson, SourceMap? sourceMap, DiagnosticBag diagnostics, IMachineValidationCatalog? machines = null, string catalogFingerprint = "", JsonObject? source = null, string? sourcePath = null) =>
        ValidatePlaced(authored: out _, catalogFingerprint: catalogFingerprint, composedJson: null, diagnostics: diagnostics, documents: null, loweredJson: loweredJson, machines: machines, provenance: null, source: source, sourceMap: sourceMap, sourcePath: sourcePath);

    // `provenance` composes the world again with its authored origins when a finding no layer of the source authors asks
    // to be placed on the basis or import line that wrote it, and dropped when that source acknowledges it with an
    // `allow` line; null reports such a finding without a location. `documents` reads the documents the composition read,
    // which answer such a finding's one writer first (WorldFindingLocator); null when there are none to read.
    // `composedJson` is the document's bytes when the composition kept them, read in place of writing the tree again;
    // `authored` the definition parsed beside the document's directory, before its mounted placements are posed.
    private static bool ValidatePlaced(JsonObject loweredJson, byte[]? composedJson, SourceMap? sourceMap, DiagnosticBag diagnostics, IMachineValidationCatalog? machines, string catalogFingerprint, JsonObject? source, string? sourcePath,
        Func<WorldFindingProvenance?>? provenance, Func<WorldComposedReads?>? documents, out WorldDefinition? authored) {
        ArgumentNullException.ThrowIfNull(loweredJson);
        ArgumentNullException.ThrowIfNull(diagnostics);

        authored = null;
        if (!WorldDefinitionFileSource.TryReadDocument(
            definition: out var definition,
            utf8: (composedJson ?? Encoding.UTF8.GetBytes(s: loweredJson.ToJsonString())),
            reason: out var parseReason,
            refusal: out var refusal,
            sourceName: "document"
        )) {
            Report(diagnostics: diagnostics, finding: new WorldFindingLocator(composed: loweredJson, documents: documents, provenance: provenance, source: source, sourceMap: sourceMap, sourcePath: sourcePath).Locate(
                code: PuckDiagnosticCodes.SchemaRejected,
                message: (refusal?.Authored ?? parseReason),
                pointer: refusal?.Pointer,
                severity: DiagnosticSeverity.Error
            ));
            return false;
        }

        if (definition is null) {
            diagnostics.ReportError(
                code: PuckDiagnosticCodes.DeserializeForValidation,
                message: "Failed to deserialize lowered world definition for validation.",
                span: SourceSpan.None
            );
            return false;
        }

        if (sourcePath is not null) {
            definition = definition with { DocumentDirectory = WorldDocumentPaths.DirectoryOf(documentPath: sourcePath) };
        }
        authored = definition;

        // A mounted placement is posed by its mount before admission (WorldStateSettlement.SettleBeforeAdmission does it
        // on every boot), so the document is validated as it boots.
        definition = WorldSocketMount.PoseMounted(definition: definition);

        var errors = new List<WorldValidationFinding>();
        var deferred = new List<WorldValidationFinding>();
        var undeclaredEnums = UndeclaredEnums(definition: definition);

        WorldDefinitionValidator.TryValidateLocally(
            definition,
            machines,
            errors,
            deferred: deferred,
            out _
        );

        var locator = new WorldFindingLocator(composed: loweredJson, documents: documents, provenance: provenance, source: source, sourceMap: sourceMap, sourcePath: sourcePath);

        foreach (var error in errors) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: (undeclaredEnums.Contains(item: error.Message)
                    ? PuckDiagnosticCodes.StateEnumUndeclared
                    : PuckDiagnosticCodes.SemanticValidation),
                message: error.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: error.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Error
            ));
        }

        // A check the validator deferred to the host that runs the world is a notice, never a finding against the
        // author: a host without that catalog cannot answer it either way.
        foreach (var notice in deferred) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: PuckDiagnosticCodes.SemanticValidationDeferred,
                message: notice.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: notice.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Information
            ));
        }

        foreach (var warning in MovingBlends(definition: definition)) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: PuckDiagnosticCodes.MovingBlend,
                message: warning.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: warning.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Warning
            ));
        }
        foreach (var warning in UngroupedBlends(definition: definition)) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: PuckDiagnosticCodes.UngroupedBlend,
                message: warning.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: warning.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Warning
            ));
        }
        foreach (var warning in UnplayedMotions(definition: definition)) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: PuckDiagnosticCodes.UnplayedMotion,
                message: warning.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: warning.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Warning
            ));
        }
        foreach (var warning in EffectorContests(definition: definition)) {
            Report(diagnostics: diagnostics, finding: locator.Locate(
                code: PuckDiagnosticCodes.EffectorContest,
                message: warning.Message,
                pointer: Vocabulary.WorldDocumentPointers.ToJsonPointer(path: warning.Path, table: Vocabulary.WorldConstructs.Table),
                severity: DiagnosticSeverity.Warning
            ));
        }

        return (errors.Count == 0);
    }
    private static void Report(DiagnosticBag diagnostics, Diagnostic? finding) {
        if (finding is not null) {
            diagnostics.Report(diagnostic: finding);
        }
    }

    /// <summary>Returns a warning for each blend of an animated creation's pooled groups that joins shapes moving
    /// independently (<see cref="CreationMotion.MovingBlends"/>) and whose group creases
    /// (<see cref="CreationMotion.Creases"/>) or which a moving cutter takes part in as an operand
    /// (<see cref="CreationMovingBlend.Operand"/>), carrying its document path as data and naming the creation, the
    /// two shapes, the blend and what the bake makes of it. A group that skins draws its seam smoothly and is not
    /// warned about.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The warnings, in prototype and shape order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldValidationFinding> MovingBlends(WorldDefinition definition) => CreationWarnings(
        definition: definition,
        warn: static document => {
            var rig = CreationRig.Of(document: document);

            return CreationMotion.MovingBlends(rig: rig).Where(predicate: blend => (blend.Operand || CreationMotion.Creases(blend: blend, rig: rig))).Select(selector: blend => ($"shapes[{blend.Shape}].blend", CreationMotion.Describe(blend: blend, rig: rig)));
        }
    );
    /// <summary>Returns a warning for each ungrouped shape of an animated creation that declares a blend other than
    /// <c>Union</c> (<see cref="CreationMotion.UngroupedBlends"/>), which the pooled bake draws as a hard union,
    /// carrying its document path as data.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The warnings, in prototype and shape order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldValidationFinding> UngroupedBlends(WorldDefinition definition) => CreationWarnings(
        definition: definition,
        warn: static document => CreationMotion.UngroupedBlends(rig: CreationRig.Of(document: document)).Select(selector: shape => ($"shapes[{shape}].blend", CreationMotion.DescribeUngrouped(document: document, shape: shape)))
    );
    /// <summary>Returns a warning for each motion a creation's driver authors on a shape its mask does not cover
    /// (<see cref="CreationRig.Unplayed"/>), which never plays, carrying its driver's document path as data.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The warnings, in prototype order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldValidationFinding> UnplayedMotions(WorldDefinition definition) => CreationWarnings(
        definition: definition,
        warn: static document => {
            var rig = CreationRig.Of(document: document);

            return rig.Unplayed.Select(selector: unplayed => ($"drivers[{unplayed.Driver}].parts", CreationMotion.DescribeUnplayed(rig: rig, unplayed: unplayed)));
        }
    );
    /// <summary>Returns a warning for each later effector of a creation that writes a shape an earlier effector's tip hangs
    /// from (<see cref="CreationRig.Contests"/>), carrying its document path as data.</summary>
    /// <param name="definition">The world.</param>
    /// <returns>The warnings, in prototype order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<WorldValidationFinding> EffectorContests(WorldDefinition definition) => CreationWarnings(
        definition: definition,
        warn: static document => {
            var rig = CreationRig.Of(document: document);

            return rig.Contests.Select(selector: contest => ($"effectors[{contest.Later}].chain", CreationMotion.DescribeContest(contest: contest, rig: rig)));
        }
    );

    // A warning for each member `warn` names in each creation, its document path carried as structured data and its
    // message written in authored terms (creation id and sentence, with no internal JSON path prefix).
    private static IReadOnlyList<WorldValidationFinding> CreationWarnings(WorldDefinition definition, Func<CreationDocument, IEnumerable<(string Path, string Text)>> warn) {
        ArgumentNullException.ThrowIfNull(definition);

        var warnings = new List<WorldValidationFinding>();
        var creations = definition.Creations;

        for (var index = 0; (index < creations.Count); index++) {
            if (creations[index]?.Document is not { } document) { continue; }
            foreach (var (path, text) in warn(arg: document)) {
                warnings.Add(item: new WorldValidationFinding(
                    Message: $"creation '{creations[index].Id}' {text}",
                    Path: $"{WorldDefinitionValidator.CreationDocumentPath(index: index)}.{path}"
                ));
            }
        }

        return warnings;
    }
    // The engine words each refusal once (WorldDefinitionValidator.UndeclaredRowEnum and UndeclaredRecordFieldEnum);
    // the ones this document draws are that refusal for each authored row and each record field naming an enum the
    // composed section does not declare, and they are the refusals coded PUCK119.
    private static HashSet<string> UndeclaredEnums(WorldDefinition definition) {
        var refusals = new HashSet<string>(comparer: StringComparer.Ordinal);
        var rows = definition.AuthoredState;

        for (var index = 0; (index < rows.Count); index++) {
            if ((rows[index] is { Enum: { } name, Kind: Puck.State.CellKind.Int } row) && (definition.EnumOf(row: row) is null)) {
                _ = refusals.Add(item: WorldDefinitionValidator.UndeclaredRowEnum(
                    enumName: name.Value,
                    path: WorldDefinitionValidator.StateRowPath(index: index),
                    row: row.Name
                ));
            }
        }

        var records = (definition.StateRaw?.Records ?? []);

        for (var recordIndex = 0; (recordIndex < records.Count); recordIndex++) {
            var fields = (records[recordIndex]?.Fields ?? []);

            for (var fieldIndex = 0; (fieldIndex < fields.Count); fieldIndex++) {
                if ((fields[fieldIndex] is { Enum: { } name, Kind: Puck.State.CellKind.Int } field) && (definition.EnumOf(field: field) is null)) {
                    _ = refusals.Add(item: WorldDefinitionValidator.UndeclaredRecordFieldEnum(
                        enumName: name.Value,
                        field: field.Name.Value,
                        path: WorldDefinitionValidator.StateRecordFieldPath(field: fieldIndex, record: recordIndex),
                        record: records[recordIndex].Name.Value
                    ));
                }
            }
        }

        return refusals;
    }
}
/// <summary>A root composed with its basis and imports (<see cref="WorldSemanticValidator.ValidateComposedWorld"/>): the
/// tree the validation read, and the bytes and parsed definition a later consumer reads in place of composing it
/// again.</summary>
/// <param name="Tree">The composed tree; the lowered root itself when it names neither a basis nor imports.</param>
/// <param name="Json">The composed document's compact UTF-8 JSON as the composition's held image keeps it, or
/// <see langword="null"/> when nothing composed or no image keeps them; shared, and never to be written.</param>
/// <param name="Authored">The definition the validation parsed from the composed document, beside the source's
/// directory and before its mounted placements were posed; <see langword="null"/> when the root was not validated or
/// did not parse.</param>
public sealed record WorldComposedRoot(JsonObject Tree, byte[]? Json, WorldDefinition? Authored);
